using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MarkIn;

/// <summary>集中校验入口、文档链接、目录树和预览图片的授权范围。</summary>
internal static class DocumentAccess
{
    public const string AppHost = "markin.app";
    public const string EntryPage = "https://" + AppHost + "/index.html";

    // 匹配原始地址，防止 URI 解析器把编码、反斜线、父路径等别名规范化成入口。
    public static bool IsEntryPage(string? source) =>
        source is EntryPage
            or EntryPage + "?theme=dark"
            or EntryPage + "?theme=light"
            or EntryPage + "?theme=dark&opening=1"
            or EntryPage + "?theme=light&opening=1";

    public static bool IsExternalUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "https" or "http" &&
        uri.UserInfo.Length == 0 && uri.Host.Length != 0 &&
        !uri.Host.TrimEnd('.').Equals(AppHost, StringComparison.OrdinalIgnoreCase) &&
        !uri.Host.TrimEnd('.').EndsWith(".markin.local", StringComparison.OrdinalIgnoreCase);

    public static bool IsMarkdown(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown" or ".mdx";

    public static string ResolveRelative(string directory, string encodedPath)
    {
        var target = ResolvePath(directory, encodedPath, allowParent: false);
        EnsureWithinDirectory(directory, target);
        return target;
    }

    // 路径和锚点在解码前分离，文件名里的 %23 不会被误当作标题分隔符。
    public static (string Path, bool RequiresConfirmation, string? Fragment) ResolveMarkdownHref(string directory, string href)
    {
        var end = href.IndexOfAny(['#', '?']);
        var (path, confirm) = ResolveMarkdownLink(directory, end < 0 ? href : href[..end]);
        var hash = href.IndexOf('#');
        return (path, confirm, hash < 0 ? null : href[(hash + 1)..]);
    }

    // 仅文档链接可申请父级文件。返回路径供宿主确认，此处不签发目录或持久令牌。
    public static (string Path, bool RequiresConfirmation) ResolveMarkdownLink(string directory, string encodedPath)
    {
        var target = ResolvePath(directory, encodedPath, allowParent: true);
        if (!IsMarkdown(target))
            throw new UnauthorizedAccessException("文档链接只能打开 Markdown 文件。");
        EnsureNoReparsePoints(directory);
        EnsureNoReparsePoints(target);
        if (!File.Exists(target))
            throw new UnauthorizedAccessException("链接目标不是可访问的文件。");
        return (target, !IsWithinDirectory(directory, target));
    }

    private static string ResolvePath(string directory, string encodedPath, bool allowParent)
    {
        var relative = Uri.UnescapeDataString(encodedPath).Replace('/', Path.DirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            relative.Split(Path.DirectorySeparatorChar).Any(segment => segment != "." &&
                !(allowParent && segment == "..") &&
                (segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)))
            throw new UnauthorizedAccessException("无效的相对路径。");

        return Path.GetFullPath(relative, Path.GetFullPath(directory));
    }

    private static bool IsWithinDirectory(string directory, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(directory), path);
        return !Path.IsPathRooted(relative) && relative is not ("." or "..") &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.Contains(':');
    }

    public static void EnsureWithinDirectory(string directory, string path)
    {
        if (!IsWithinDirectory(directory, path))
            throw new UnauthorizedAccessException("目标在授权目录之外。");

        // 对已有授权再次使用时也逐级检查，防止中间目录被改成联接或符号链接。
        EnsureNoReparsePoints(path);
    }

    // 目录树还会签发上一级和子目录令牌，搜索和命令面板只能使用当前根令牌。
    public static string? ResolveBrowseRoot(string token, IReadOnlyDictionary<string, string> tokens, string? currentRoot) =>
        tokens.TryGetValue(token, out var path) && string.Equals(path, currentRoot, StringComparison.OrdinalIgnoreCase)
            ? path : null;

    public static (List<string> Paths, bool Truncated) ListPaletteFiles(
        string directory, int maxItems, int maxVisited, int timeoutMs, CancellationToken ct)
    {
        // 只在打开面板时枚举本层，持有已核验的目录句柄，不触发子目录预扫描。
        var timer = Stopwatch.StartNew();
        using var pinned = PinDirectory(directory);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        var paths = new List<string>();
        var visited = 0;
        var truncated = false;
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
        {
            ct.ThrowIfCancellationRequested();
            if (++visited > maxVisited || timer.ElapsedMilliseconds >= timeoutMs)
            {
                truncated = true;
                break;
            }
            if (entry is not FileInfo || !IsMarkdown(entry.Name)) continue;
            if (paths.Count >= maxItems)
            {
                truncated = true;
                break;
            }
            paths.Add(entry.FullName);
        }
        paths.Sort(StringComparer.OrdinalIgnoreCase);
        return (paths, truncated);
    }

    public static void EnsureNoReparsePoints(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("无法通过重解析点访问文档或资源。");
        }
    }

    public static FileStream OpenRead(string path, FileShare share = FileShare.Read) =>
        OpenVerified(path, FileMode.Open, FileAccess.Read, share);

    public static FileStream CreateNew(string path) =>
        OpenVerified(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

    private static FileStream OpenVerified(string path, FileMode mode, FileAccess access, FileShare share)
    {
        var full = Path.GetFullPath(path);
        EnsureNoReparsePoints(mode == FileMode.CreateNew ? Path.GetDirectoryName(full)! : full);
        var stream = new FileStream(full, mode, access, share);
        try
        {
            // 从打开到首次读写之间若路径被换成联接，实际句柄必须与授权文件精确对应。
            VerifyFinalPath(stream.SafeFileHandle, full);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // Windows 的替换操作会重新解析路径。写入和清理完成前，禁止重命名或删除所在目录。
    public static SafeFileHandle PinDirectory(string directory)
    {
        const uint fileTraverse = 0x20, fileReadAttributes = 0x80;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        EnsureNoReparsePoints(full);
        // ReplaceFile 需要以写权限打开父目录，禁止共享删除即可阻止目录被改名换走。
        var handle = CreateFileW(full, fileTraverse | fileReadAttributes, FileShare.Read | FileShare.Write,
            IntPtr.Zero, FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid)
                throw new IOException("无法锁定写入目录。", new Win32Exception(Marshal.GetLastWin32Error()));
            VerifyFinalPath(handle, full);
            if ((File.GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new UnauthorizedAccessException("写入目录无效或为重解析点。");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static void VerifyFinalPath(SafeFileHandle handle, string expectedPath)
    {
        // 规范化 Win32 返回的长路径前缀，不能把查询失败当作授权成功。
        static string Normalize(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                path = @"\\" + path[8..];
            else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                path = path[4..];
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }

        var buffer = new StringBuilder(512);
        var size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (size >= buffer.Capacity)
        {
            buffer.EnsureCapacity(checked((int)size + 1));
            size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (size == 0 || size >= buffer.Capacity)
            throw new UnauthorizedAccessException("无法核验文件的最终路径。", new Win32Exception(Marshal.GetLastWin32Error()));
        if (!string.Equals(Normalize(buffer.ToString()), Normalize(expectedPath), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("实际打开的文件与授权路径不一致。");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode creation, uint flags, IntPtr template);
}

/// <summary>令牌只在签发它的最近记录或目录树仍有效时可用。由窗体线程维护。</summary>
internal sealed class OpenTokens
{
    internal sealed record Grant(string Path, string? OwnerId);
    private readonly Dictionary<string, Grant> _tokens = new(StringComparer.Ordinal);
    // 同一目录重复打开面板时按路径和授权来源复用令牌，避免逐个遍历存量令牌。
    private readonly Dictionary<Grant, string> _issued = new();
    public long Generation { get; private set; }

    public string Issue(string path, string? ownerId = null)
    {
        var grant = new Grant(Path.GetFullPath(path), ownerId);
        if (_issued.TryGetValue(grant, out var existing)) return existing;

        var token = Guid.NewGuid().ToString("N");
        _tokens.Add(token, grant);
        _issued.Add(grant, token);
        return token;
    }

    public bool TryResolve(string token, out Grant grant) => _tokens.TryGetValue(token, out grant!);

    public void Revoke(string ownerId, string path)
    {
        Generation++;
        foreach (var (token, grant) in _tokens)
            if (grant.OwnerId == ownerId || string.Equals(grant.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                _tokens.Remove(token);
                _issued.Remove(grant);
            }
    }

    public void RetainHistory(List<string> paths)
    {
        foreach (var (token, grant) in _tokens)
            if (grant.OwnerId == null && !paths.Contains(grant.Path, StringComparer.OrdinalIgnoreCase))
            {
                _tokens.Remove(token);
                _issued.Remove(grant);
            }
    }

    public void Clear()
    {
        Generation++;
        _tokens.Clear();
        _issued.Clear();
    }
}
