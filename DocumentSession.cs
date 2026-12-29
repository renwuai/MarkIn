using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MarkIn;

/// <summary>
/// 已授权的文档会话。只有初次打开、前端确认采用重载内容、保存成功才能推进保存基线。
/// </summary>
internal sealed class DocumentSession
{
    public const long MaxTextFileBytes = 10 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly object _stateLock = new();
    private volatile Snapshot? _accepted;
    private volatile Snapshot? _observed;
    private string? _pendingOverwriteHash;

    // 仅混合换行需要逐行保存原始分隔符。正文使用与编辑器一致的 LF。
    public sealed record Snapshot(string Content, Encoding Encoding, string NewLine, bool IsBinary,
        bool IsReadOnly, string Hash, DateTime LastWriteUtc, long Length, byte[]? LineBreaks = null);

    public sealed record SaveResult(bool Success, bool Conflict, string? Error, string NewHash,
        string LastWriteText, string? ConflictHash = null, bool RecoveryRequired = false);

    private sealed class RecoveryException(string message, Exception inner) : IOException(message, inner) { }

    static DocumentSession()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string FullPath { get; }
    public string DisplayName { get; }
    public bool IsBuiltInGuide { get; }
    public bool CanWrite => !IsBuiltInGuide && _accepted is { IsReadOnly: false, IsBinary: false }
        && _observed is { IsReadOnly: false, IsBinary: false };
    public string DiskHash => _accepted?.Hash ?? string.Empty;
    public string ObservedHash => _observed?.Hash ?? string.Empty;

    // 宿主用它串行化后台 I/O、会话检查和前端通知，不阻塞 UI 线程。
    public SemaphoreSlim IoGate { get; } = new(1, 1);

    public DocumentSession(string fullPath, string displayName, bool isBuiltInGuide)
    {
        FullPath = Path.GetFullPath(fullPath);
        DisplayName = displayName;
        IsBuiltInGuide = isBuiltInGuide;
    }

    public void Accept(Snapshot read)
    {
        lock (_stateLock)
        {
            _accepted = _observed = read;
            _pendingOverwriteHash = null;
        }
    }

    public void Observe(Snapshot read)
    {
        lock (_stateLock)
        {
            _observed = read;
        }
    }

    public bool AcceptObserved(string hash)
    {
        lock (_stateLock)
        {
            if (_observed is not { } latest || latest.Hash != hash) return false;
            Accept(latest);
            return true;
        }
    }

    public static async Task<Snapshot> ReadWithRetryAsync(string path, CancellationToken cancellationToken = default)
    {
        // 编辑器替换文件或短暂独占文件时稍后重试，最终保留原始错误给调用方。
        for (var retry = 0; ; retry++)
        {
            try
            {
                return await Task.Run(() => ReadSafely(path), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (retry < 4 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(75 << retry, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static Snapshot ReadSafely(string fullPath)
    {
        // 从同一只读句柄取长度并读满，不接受并发截断产生的半份快照。
        using var fs = DocumentAccess.OpenRead(fullPath);
        CheckSize(fs.Length);
        var bytes = new byte[fs.Length];
        fs.ReadExactly(bytes);
        return Decode(bytes, File.GetLastWriteTimeUtc(fs.SafeFileHandle),
            File.GetAttributes(fs.SafeFileHandle).HasFlag(FileAttributes.ReadOnly));
    }

    private static void CheckSize(long length)
    {
        if (length > MaxTextFileBytes)
            throw new InvalidOperationException($"文件过大（{length / 1024 / 1024.0:F1} MB），超过 10 MB 上限");
    }

    private static Snapshot Decode(byte[] bytes, DateTime lastWriteUtc, bool readOnly)
    {
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        Snapshot Protected(string reason) => new($"（{reason}，已禁止编辑与覆盖。）", StrictUtf8,
            "\n", true, true, hash, lastWriteUtc, bytes.Length);

        Encoding encoding = StrictUtf8;
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
            encoding = new UTF8Encoding(true, true);
        else if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble))
            encoding = new UnicodeEncoding(false, true, true);
        else if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble))
            encoding = new UnicodeEncoding(true, true, true);

        var body = bytes.AsSpan(encoding.Preamble.Length);
        string text;
        try
        {
            try
            {
                text = encoding.GetString(body);
            }
            catch (DecoderFallbackException) when (encoding == StrictUtf8)
            {
                // 只有无 BOM 的文件可以回退到 GB18030，禁止替换非法字节或近似映射。
                encoding = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                text = encoding.GetString(body);
            }

            if (text.Contains('\0')) return Protected("检测到二进制内容");
            if (encoding.CodePage == 54936 && !body.SequenceEqual(encoding.GetBytes(text)))
                return Protected("GB18030 编码无法逐字节往返");
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException)
        {
            return Protected("文件包含无法无损解码的字节");
        }

        var (preferred, breaks) = DetectLineBreaks(text);
        return new(NormalizeToLf(text), encoding, preferred, false, readOnly, hash, lastWriteUtc, bytes.Length, breaks);
    }

    public SaveResult AtomicSave(string lfContent, string? overwriteHash = null, string? expectedHash = null)
    {
        lock (_stateLock)
        {
            // 覆盖确认只能用于紧随冲突之后的一个请求。
            var pendingOverwrite = _pendingOverwriteHash;
            _pendingOverwriteHash = null;
            SaveResult Failure(string message) => new(false, false, message, DiskHash, string.Empty);
            if (!CanWrite || _accepted is not { } baseline)
                return Failure("当前文档为只读状态，禁止直接写回。");

            try
            {
                var normalized = NormalizeToLf(lfContent);
                var output = RestoreLineBreaks(normalized, baseline);
                var encoding = baseline.Encoding;
                var length = checked(encoding.Preamble.Length + encoding.GetByteCount(output));
                CheckSize(length);
                var bytes = new byte[length];
                encoding.Preamble.CopyTo(bytes);
                encoding.GetBytes(output, bytes.AsSpan(encoding.Preamble.Length));

                // 连同编码自动识别、BOM 与 CR/LF 一起校验，保证再次打开仍得到本次草稿。
                var next = Decode(bytes, DateTime.UtcNow, false);
                if (next.IsReadOnly || next.Content != normalized)
                    return Failure("以原编码或换行格式保存会丢失内容，已取消覆盖。");

                DocumentAccess.EnsureNoReparsePoints(FullPath);
                using var staged = new AtomicFile(FullPath, bytes);
                // 正文暂时只有 ASCII 或单行时，不能凭这次内容遗忘原编码和首选换行。
                next = next with
                {
                    Encoding = baseline.Encoding,
                    NewLine = normalized.Contains('\n') ? next.NewLine : baseline.NewLine,
                    LastWriteUtc = staged.LastWriteUtc
                };

                // 临时文件刷盘后才做最终校验。拒绝并发写入，允许 Windows 原子替换；
                // 目标消失、无法取哈希、只读或被改成链接时均不得改用创建或直接覆盖。
                using var original = DocumentAccess.OpenRead(FullPath, FileShare.Read | FileShare.Delete);
                var attrs = File.GetAttributes(original.SafeFileHandle);
                if ((attrs & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
                    return Failure("目标文件只读或为重解析点，无法覆盖保存。");
                CheckSize(original.Length);
                var currentHash = Convert.ToHexString(SHA256.HashData(original));

                // 连续重载时，前端实际采用的版本可能与宿主最后收到的确认不一致。
                // 普通保存须同时匹配这两份基线，覆盖确认也只对用户确认的磁盘版本有效。
                var matches = string.IsNullOrEmpty(overwriteHash)
                    ? currentHash == baseline.Hash && (expectedHash == null || expectedHash == baseline.Hash)
                    : currentHash == overwriteHash && overwriteHash == pendingOverwrite;
                if (!matches)
                {
                    _pendingOverwriteHash = currentHash;
                    return new(false, true, "检测到该文件在外部已被修改，保存会覆盖外部内容。",
                        baseline.Hash, string.Empty, currentHash);
                }

                // 关闭自动刷新时也不能用冲突确认绕过损坏编码和二进制文件的只读保护。
                if (currentHash != baseline.Hash)
                {
                    original.Position = 0;
                    var external = new byte[original.Length];
                    original.ReadExactly(external);
                    var current = Decode(external, File.GetLastWriteTimeUtc(original.SafeFileHandle), false);
                    if (current.IsReadOnly || current.Hash != currentHash)
                        return Failure("磁盘版本无法安全读取，请重新加载。");
                }

                var warning = ReplaceVerified(staged, original, currentHash);
                if (warning != null) return Failure(warning) with { RecoveryRequired = true };
                Accept(next);
                return new(true, false, null, next.Hash, next.LastWriteUtc.ToLocalTime().ToString("HH:mm:ss"));
            }
            catch (Exception ex)
            {
                return Failure(ex.Message) with { RecoveryRequired = ex is RecoveryException };
            }
        }
    }

    // Windows 原子替换需要 FileShare.Delete，其他程序也可能正好在校验后换掉路径上的文件。
    // 让系统把实际被替换的那份文件改名留存，仅当它确实是已确认的版本时才清理。
    internal static string? ReplaceVerified(AtomicFile staged, FileStream original, string expectedHash)
    {
        var backup = Path.Combine(Path.GetDirectoryName(staged.Destination)!, $".markin-recovery-{Guid.NewGuid():N}.bak");
        try
        {
            staged.Replace(original, backup);
        }
        catch (Exception ex) when (File.Exists(backup))
        {
            throw new RecoveryException($"保存未完成，请核对恢复文件 {backup}。{ex.Message}", ex);
        }

        try
        {
            using (var replaced = DocumentAccess.OpenRead(backup))
            {
                CheckSize(replaced.Length);
                if (Convert.ToHexString(SHA256.HashData(replaced)) != expectedHash)
                    return $"保存瞬间出现外部修改。草稿已写入，外部版本保留在 {backup}，请核对后处理。";
            }
            File.Delete(backup);
            return null;
        }
        catch (Exception ex)
        {
            return $"草稿已写入，但未能核实并清理被替换的文件。请检查 {backup}。{ex.Message}";
        }
    }

    private const byte Lf = 1, Cr = 2, CrLf = 3;

    private static byte ReadBreak(string text, ref int i)
    {
        if (text[i] == '\n') return Lf;
        if (text[i] != '\r') return 0;
        if (i + 1 == text.Length || text[i + 1] != '\n') return Cr;
        i++;
        return CrLf;
    }

    private static (string Preferred, byte[]? Breaks) DetectLineBreaks(string text)
    {
        int count = 0;
        byte first = 0;
        bool mixed = false;
        for (var i = 0; i < text.Length; i++)
        {
            var kind = ReadBreak(text, ref i);
            if (kind == 0) continue;
            if (first == 0) first = kind;
            if (kind != first) mixed = true;
            count++;
        }
        var preferred = first switch { CrLf => "\r\n", Cr => "\r", _ => "\n" };
        if (!mixed) return (preferred, null);

        var breaks = new byte[count];
        var index = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var kind = ReadBreak(text, ref i);
            if (kind != 0) breaks[index++] = kind;
        }
        return (preferred, breaks);
    }

    private static string RestoreLineBreaks(string content, Snapshot baseline)
    {
        if (baseline.LineBreaks is not { } breaks)
            return baseline.NewLine == "\n" ? content : content.Replace("\n", baseline.NewLine);

        // 保持共同前后缀的分隔符位置。编辑区内按原顺序沿用，多出的新行使用首个换行风格。
        var original = baseline.Content;
        int head = 0, tail = 0, suffixBreaks = 0;
        var limit = Math.Min(original.Length, content.Length);
        while (head < limit && original[head] == content[head]) head++;
        while (tail < limit - head && original[^(tail + 1)] == content[^(tail + 1)])
        {
            if (content[^(tail + 1)] == '\n') suffixBreaks++;
            tail++;
        }

        var output = new StringBuilder(content.Length);
        var index = 0;
        var suffix = breaks.Length - suffixBreaks;
        var chunk = 0;
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] != '\n') continue;
            output.Append(content, chunk, i - chunk);
            var kind = i >= content.Length - tail ? breaks[suffix++] :
                index < breaks.Length - suffixBreaks ? breaks[index++] : breaks[0];
            output.Append(kind switch { CrLf => "\r\n", Cr => "\r", _ => "\n" });
            chunk = i + 1;
        }
        return output.Append(content, chunk, content.Length - chunk).ToString();
    }

    private static string NormalizeToLf(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}
