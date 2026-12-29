using System;
using System.IO;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MarkIn;

/// <summary>同目录暂存。仅在全部内容写入并刷盘后才允许提交，失败时保留原件。</summary>
internal sealed class AtomicFile : IDisposable
{
    private readonly SafeFileHandle _directory;
    private readonly string _tempPath;
    private readonly FileStream _temp;
    private bool _ownsTemp;

    public string Destination { get; }
    public DateTime LastWriteUtc { get; }

    public AtomicFile(string path, ReadOnlySpan<byte> bytes)
    {
        Destination = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(Destination)!;
        _tempPath = Path.Combine(directory, $".markin-tmp-{Guid.NewGuid():N}");
        _directory = DocumentAccess.PinDirectory(directory);
        try
        {
            _temp = DocumentAccess.CreateNew(_tempPath);
            _ownsTemp = true;
            _temp.Write(bytes);
            _temp.Flush(flushToDisk: true);
            LastWriteUtc = File.GetLastWriteTimeUtc(_temp.SafeFileHandle);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static void WriteAllText(string path, string content)
    {
        using var staged = new AtomicFile(path, new UTF8Encoding(false, true).GetBytes(content));
        if (File.Exists(staged.Destination))
        {
            using var original = DocumentAccess.OpenRead(staged.Destination, FileShare.Read | FileShare.Delete);
            staged.Replace(original, null);
        }
        else
        {
            // 此时若其他程序已创建同名文件，禁止覆盖它。
            staged.PrepareCommit();
            File.Move(staged._tempPath, staged.Destination);
            staged._ownsTemp = false;
        }
    }

    public void Replace(FileStream original, string? backup)
    {
        // 原文件被移走时绝不退回到创建模式。文档保存还会核对实际被替换版本的哈希。
        DocumentAccess.EnsureNoReparsePoints(Destination);
        DocumentAccess.VerifyFinalPath(original.SafeFileHandle, Destination);
        PrepareCommit();
        File.Replace(_tempPath, Destination, backup);
        _ownsTemp = false;
    }

    private void PrepareCommit()
    {
        // ReplaceFile 要求独占打开替换源，只在最后一次核验完成后才释放原始写句柄。
        DocumentAccess.EnsureNoReparsePoints(_tempPath);
        DocumentAccess.VerifyFinalPath(_temp.SafeFileHandle, _tempPath);
        _temp.Dispose();
    }

    public void Dispose()
    {
        try { _temp?.Dispose(); }
        finally
        {
            if (_ownsTemp)
            {
                _ownsTemp = false;
                try { File.Delete(_tempPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            _directory.Dispose();
        }
    }
}
