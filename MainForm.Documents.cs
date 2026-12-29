using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MarkIn;

internal sealed partial class MainForm
{
    // 窗体线程管理会话和令牌。磁盘访问在后台执行，每个会话的读取、确认和保存按顺序进行。
    private async Task OpenMarkdownFileAsync(string path, string? token = null, string? ownerId = null, string? href = null)
    {
        var generation = _webGeneration;
        await _openGate.WaitAsync();
        try
        {
            if (!_isWebReady || generation != _webGeneration || _isExiting) return;
            if (token != null)
            {
                if (!_authorizedOpenTokens.TryResolve(token, out var grant) || grant.Path != path) return;
                ownerId = grant.OwnerId;
            }

            var fullPath = Path.GetFullPath(path);
            var confirmLink = false;
            if (ownerId != null)
            {
                if (!TryGetSession(ownerId, out var owner)) return;
                var directory = Path.GetDirectoryName(owner.FullPath)!;
                if (href != null)
                {
                    (fullPath, confirmLink) = await Task.Run(() =>
                        DocumentAccess.ResolveMarkdownLink(directory, href.Split('#', '?')[0]));
                }
                else
                {
                    // 目录树令牌永远不能申请扩大访问范围。
                    await Task.Run(() => DocumentAccess.EnsureWithinDirectory(directory, fullPath));
                    if (!DocumentAccess.IsMarkdown(fullPath))
                        throw new UnauthorizedAccessException("目录树只能打开目录内的 Markdown 文件。");
                }
            }

            bool ValidGrant() => _isWebReady && generation == _webGeneration && !_isExiting &&
                (ownerId == null || _sessions.ContainsKey(ownerId)) &&
                (href == null || _exitId == null) &&
                (token == null || _authorizedOpenTokens.TryResolve(token, out _));
            if (!ValidGrant()) return;
            if (confirmLink)
            {
                // 只确认这一份规范化的文件。对话框期间可能发生退出、关标签或浏览器恢复。
                var answer = MessageBox.Show(this,
                    $"此链接指向当前文档目录之外的 Markdown 文件。是否允许打开？\n\n{fullPath}",
                    "确认打开文件 - MarkIn", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes || !ValidGrant()) return;
            }

            var existing = _sessions.Values.FirstOrDefault(s => string.Equals(s.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                // 重复打开同一路径绝不能把磁盘新内容当成草稿所依据的版本。
                PostMessage(new { type = "activateDocument", docId = existing.Id });
                _ = ReloadAuthorizedDocumentAsync(existing.Id);
                return;
            }

            var guide = string.Equals(fullPath, Path.Combine(AppContext.BaseDirectory, "Assets", "guide.md"), StringComparison.OrdinalIgnoreCase);
            var session = new DocumentSession(fullPath, guide ? "使用指南.md" : Path.GetFileName(fullPath), guide);
            var read = await DocumentSession.ReadWithRetryAsync(fullPath);
            if (!ValidGrant()) return;
            session.Accept(read);
            _sessions.Add(session.Id, session);

            if (!guide)
            {
                _settings.AddRecentFile(fullPath);
                if (_settings.AutoReload) StartWatchingSession(session);
            }

            PostMessage(new
            {
                type = "fileOpened",
                docId = session.Id,
                path = fullPath,
                name = session.DisplayName,
                canWrite = session.CanWrite,
                diskHash = read.Hash,
                content = read.Content,
                baseUrl = $"https://doc-{session.Id}.markin.local/",
                lastWrite = read.LastWriteUtc.ToLocalTime().ToString("HH:mm:ss"),
                recentFiles = BuildRecentFilesPayload()
            });
        }
        catch (Exception ex)
        {
            PostMessage(new { type = "toast", message = $"读取失败：{ex.Message}" });
        }
        finally
        {
            _openGate.Release();
        }
    }

    private void OpenRelativeMarkdownLink(string docId, string? href)
    {
        if (!string.IsNullOrWhiteSpace(href) && TryGetSession(docId, out var session))
            _ = OpenMarkdownFileAsync(session.FullPath, ownerId: docId, href: href);
    }

    private async Task ReloadAuthorizedDocumentAsync(string docId, bool manual = false, long reloadRevision = -1)
    {
        if (!TryGetSession(docId, out var session)) return;
        await session.IoGate.WaitAsync();
        try
        {
            if (!_sessions.ContainsKey(docId) || _isExiting) return;
            var read = await DocumentSession.ReadWithRetryAsync(session.FullPath);
            if (!_sessions.ContainsKey(docId) || _isExiting) return;

            var recovered = _unavailable.Remove(docId);
            var canWrite = !session.IsBuiltInGuide && !read.IsBinary && !read.IsReadOnly;
            if (!manual && !recovered && read.Hash == session.ObservedHash && canWrite == session.CanWrite) return;
            session.Observe(read);
            PostMessage(new
            {
                type = "fileReloaded",
                docId,
                content = read.Content,
                diskHash = read.Hash,
                canWrite,
                forceAccept = manual,
                reloadRevision,
                lastWrite = read.LastWriteUtc.ToLocalTime().ToString("HH:mm:ss")
            });
        }
        catch (Exception ex)
        {
            if (!_sessions.ContainsKey(docId)) return;
            _unavailable.Add(docId);
            PostMessage(new { type = "fileUnavailable", docId, message = $"{session.DisplayName} 暂时无法读取，保留原内容。{ex.Message}" });
        }
        finally { session.IoGate.Release(); }
    }

    private async Task AcceptDiskVersionAsync(DocumentSession session, string hash)
    {
        await session.IoGate.WaitAsync();
        try
        {
            if (_sessions.ContainsKey(session.Id)) session.AcceptObserved(hash);
        }
        finally { session.IoGate.Release(); }
    }

    private async Task SaveAuthorizedDocumentAsync(string docId, string content, int saveSeq, string baselineHash, string? conflictHash)
    {
        void Fail(string message, bool recoveryRequired = false) =>
            PostMessage(new { type = "saveFailed", docId, saveSeq, message, recoveryRequired });
        if (!TryGetSession(docId, out var session) || saveSeq <= 0)
        {
            Fail("文档会话或保存序号无效。");
            return;
        }

        _pendingSaves++;
        await session.IoGate.WaitAsync();
        try
        {
            if (!_sessions.ContainsKey(docId) || _unavailable.Contains(docId) || _isExiting)
            {
                Fail("文档未授权或暂时不可用，请重新加载。");
                return;
            }

            // 覆盖确认仅能使用上一次冲突返回的版本，确认期间再次改变仍须询问。
            var result = await Task.Run(() => session.AtomicSave(content, conflictHash, baselineHash));
            if (!_sessions.ContainsKey(docId)) return;
            if (result.Conflict)
            {
                PostMessage(new { type = "saveConflict", docId, saveSeq, conflictHash = result.ConflictHash, path = session.FullPath, message = result.Error });
            }
            else if (!result.Success) Fail(result.Error ?? "保存失败", result.RecoveryRequired);
            else PostMessage(new { type = "fileSaved", docId, saveSeq, diskHash = result.NewHash, lastWrite = result.LastWriteText });
        }
        catch (Exception ex) { Fail(ex.Message); }
        finally
        {
            _pendingSaves--;
            session.IoGate.Release();
        }
    }

    private void CloseAuthorizedDocument(string docId)
    {
        if (!_sessions.Remove(docId, out var session)) return;
        StopWatchingSession(docId);
        _unavailable.Remove(docId);
        _authorizedOpenTokens.Revoke(docId, session.FullPath);
        if (!_isExiting && _isWebReady)
            PostMessage(new { type = "recentFilesUpdated", recentFiles = BuildRecentFilesPayload() });
    }

    private void StartWatchingSession(DocumentSession session)
    {
        var id = session.Id;
        if (_watchers.ContainsKey(id) || session.IsBuiltInGuide) return;
        try
        {
            var watcher = new FileSystemWatcher(Path.GetDirectoryName(session.FullPath)!, Path.GetFileName(session.FullPath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.Attributes,
                SynchronizingObject = this
            };
            _watchers.Add(id, watcher);
            void Changed(object sender, FileSystemEventArgs args) => ScheduleReload(id);
            watcher.Changed += Changed;
            watcher.Created += Changed;
            watcher.Deleted += Changed;
            watcher.Renamed += Changed;
            watcher.Error += (_, _) =>
            {
                if (!_watchers.TryGetValue(id, out var current) || current != watcher) return;
                StopWatchingSession(id);
                if (_settings.AutoReload && _sessions.ContainsKey(id)) StartWatchingSession(session);
                ScheduleReload(id);
            };
            watcher.EnableRaisingEvents = true;
            // 覆盖首次读取与文件监听启用之间的空隙。
            ScheduleReload(id);
        }
        catch (Exception ex)
        {
            StopWatchingSession(id);
            PostMessage(new { type = "toast", message = $"无法自动刷新 {session.DisplayName}，可手动重载。{ex.Message}" });
        }
    }

    private void StopWatchingSession(string id)
    {
        if (_reloadTimers.Remove(id, out var timer)) timer.Cancel();
        if (_watchers.Remove(id, out var watcher)) watcher.Dispose();
    }

    private async void ScheduleReload(string docId)
    {
        if (!_settings.AutoReload || !_sessions.ContainsKey(docId) || _isExiting) return;
        if (_reloadTimers.Remove(docId, out var previous)) previous.Cancel();
        using var delay = new CancellationTokenSource();
        _reloadTimers[docId] = delay;
        try { await Task.Delay(200, delay.Token); }
        catch (OperationCanceledException) { return; }
        if (delay.IsCancellationRequested) return;
        _reloadTimers.Remove(docId);
        await ReloadAuthorizedDocumentAsync(docId);
    }

    private void UpdateWatchersForAutoReload(bool enabled)
    {
        foreach (var session in _sessions.Values)
        {
            if (enabled) StartWatchingSession(session);
            else StopWatchingSession(session.Id);
        }
    }

    private sealed record TreeEntry(string Name, string Path, List<TreeEntry>? Children);

    private async Task SendDirectoryTreeAsync(string docId, int reqId)
    {
        if (!TryGetSession(docId, out var session)) return;
        var dir = Path.GetDirectoryName(session.FullPath)!;
        var generation = _authorizedOpenTokens.Generation;
        try
        {
            var tree = await Task.Run(() =>
            {
                DocumentAccess.EnsureNoReparsePoints(dir);
                var count = 0;
                return ScanMarkdownNodes(dir, 0, ref count);
            });
            if (!_sessions.ContainsKey(docId) || generation != _authorizedOpenTokens.Generation) return;

            // 仅在后台扫描完成并确认会话仍然有效后，由窗体线程签发令牌。
            object WithToken(TreeEntry item) => item.Children == null
                ? new { type = "file", name = item.Name, path = item.Path, token = _authorizedOpenTokens.Issue(item.Path, docId) }
                : new { type = "dir", name = item.Name, children = item.Children.Select(WithToken).ToArray() };
            PostMessage(new
            {
                type = "directoryTree", reqId, docId,
                rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)),
                rootPath = dir, nodes = tree.Select(WithToken).ToArray()
            });
        }
        catch (Exception ex)
        {
            PostMessage(new { type = "toast", message = $"目录读取失败：{ex.Message}" });
        }
    }

    private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".vscode", ".temp", "node_modules", "bin", "obj", "dist", "build"
    };

    private static List<TreeEntry> ScanMarkdownNodes(string dir, int depth, ref int count)
    {
        var result = new List<TreeEntry>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
        {
            if (count >= MaxDirectoryNodes) break;
            if (item is DirectoryInfo && depth < 3 && !IgnoredFolders.Contains(item.Name))
            {
                count++;
                try
                {
                    var children = ScanMarkdownNodes(item.FullName, depth + 1, ref count);
                    if (children.Count > 0) result.Add(new(item.Name, item.FullName, children));
                }
                catch (IOException) { /* 已删除的目录可跳过。 */ }
                catch (UnauthorizedAccessException) { /* 已失去权限的目录可跳过。 */ }
            }
            else if (item is FileInfo && DocumentAccess.IsMarkdown(item.Name))
            {
                count++;
                result.Add(new(item.Name, item.FullName, null));
            }
        }
        return result.OrderBy(x => x.Children == null).ThenBy(x => x.Name).ToList();
    }
}
