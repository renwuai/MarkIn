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
            string? fragment = null;
            if (ownerId == DirectoryBrowseOwner)
            {
                if (string.IsNullOrWhiteSpace(_currentBrowseRoot)) return;
                var browseRoot = _currentBrowseRoot;
                // 目录浏览令牌严格限制在当前已授权根目录内，且不允许穿透重解析点。
                await Task.Run(() => DocumentAccess.EnsureWithinDirectory(browseRoot, fullPath));
                if (!DocumentAccess.IsMarkdown(fullPath))
                    throw new UnauthorizedAccessException("目录树只能打开目录内的 Markdown 文件。");
            }
            else if (ownerId != null)
            {
                if (!TryGetSession(ownerId, out var owner)) return;
                var directory = Path.GetDirectoryName(owner.FullPath)!;
                if (href != null)
                {
                    (fullPath, confirmLink, fragment) = await Task.Run(() =>
                        DocumentAccess.ResolveMarkdownHref(directory, href));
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
                (ownerId == null || (ownerId == DirectoryBrowseOwner ? !string.IsNullOrWhiteSpace(_currentBrowseRoot) : _sessions.ContainsKey(ownerId))) &&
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
                PostMessage(new { type = "activateDocument", docId = existing.Id, fragment });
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
                fragment,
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

    private sealed record DirectEntry(string Name, string Path, bool IsDirectory, bool UnverifiedLarge = false);
    private sealed record SearchMatch(string Name, string RelativeDir, string FullPath);

    private enum MarkdownPresence { Yes, No, Unknown }

    private const int ProbeMaxDepth = 10;
    private const int ProbeMaxVisitedPerDir = 2500;
    private const int ProbeLevelBudgetMs = 1500;

    // 会话级轻量缓存：避免在同一目录上下切换时重复扫描已知结果。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (MarkdownPresence Presence, long Ticks)> _probeCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".vs", ".vscode", ".idea", ".temp",
        "node_modules", "bin", "obj", "dist", "build", "out", "target",
        "__pycache__", ".gradle", ".dart_tool", "Pods", "vendor",
        "$RECYCLE.BIN", "System Volume Information", "Windows",
        "Program Files", "Program Files (x86)", "ProgramData"
    };

    private void CancelActiveDirectorySearch()
    {
        var old = _dirSearchCts;
        _dirSearchCts = null;
        if (old != null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    private void ResetDirectoryBrowseState()
    {
        CancelActiveDirectorySearch();
        _directoryBrowseGeneration++;
        _currentBrowseRoot = null;
        _directoryTokens.Clear();
        _directoryTokenByPath.Clear();
        _authorizedOpenTokens.Revoke(DirectoryBrowseOwner, string.Empty);
    }

    private string IssueDirectoryToken(string dirPath)
    {
        var full = NormalizeDirectoryPath(dirPath);
        if (_directoryTokenByPath.TryGetValue(full, out var existing))
            return existing;

        var token = Guid.NewGuid().ToString("N");
        _directoryTokens[token] = full;
        _directoryTokenByPath[full] = token;
        return token;
    }

    private static string NormalizeDirectoryPath(string dirPath)
    {
        var full = Path.GetFullPath(dirPath);
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return full;
        return Path.TrimEndingDirectorySeparator(full);
    }

    private static string GetDirectoryDisplayName(string dirPath)
    {
        var normalized = NormalizeDirectoryPath(dirPath);
        var name = Path.GetFileName(normalized);
        return string.IsNullOrEmpty(name) ? normalized : name;
    }

    private static string? TryGetParentDirectory(string dirPath)
    {
        try
        {
            var parent = Directory.GetParent(NormalizeDirectoryPath(dirPath));
            return parent == null ? null : NormalizeDirectoryPath(parent.FullName);
        }
        catch
        {
            return null;
        }
    }

    private async Task SendPaletteFilesAsync(string docId, string? rootToken, int reqId)
    {
        // 命令面板和侧栏各自取消上一次请求，互不改变对方的搜索状态。
        _paletteScanCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _paletteScanCts = cts;
        var generation = _webGeneration;
        var openGen = _authorizedOpenTokens.Generation;
        bool Current() => !cts.IsCancellationRequested && generation == _webGeneration && !_isExiting;
        void Fail(string error) => PostMessage(new
        {
            type = "paletteFiles", reqId, items = Array.Empty<object>(), truncated = false, error
        });

        try
        {
            if (!TryGetSession(docId, out var session))
            {
                Fail("当前文档已关闭。");
                return;
            }
            var directory = rootToken == null ? Path.GetDirectoryName(session.FullPath)
                : DocumentAccess.ResolveBrowseRoot(rootToken, _directoryTokens, _currentBrowseRoot);
            if (string.IsNullOrEmpty(directory))
            {
                Fail("文件夹授权已失效，请重新定位。");
                return;
            }

            var (paths, truncated) = await Task.Run(() => DocumentAccess.ListPaletteFiles(
                directory, MaxDirectoryItemsPerLevel, MaxSearchVisited, SearchTimeoutMs, cts.Token), cts.Token);
            if (!Current()) return;
            // 关标签、重置目录树或清空历史都会撤销令牌，不得为旧请求重新签发。
            if (openGen != _authorizedOpenTokens.Generation)
            {
                Fail("文档或文件夹已更改，请重新打开命令面板。");
                return;
            }
            var owner = rootToken == null ? docId : DirectoryBrowseOwner;
            var items = paths.Select(path => new
            {
                name = Path.GetFileName(path), path, token = _authorizedOpenTokens.Issue(path, owner)
            }).ToArray();
            PostMessage(new { type = "paletteFiles", reqId, items, truncated });
        }
        catch (OperationCanceledException) { /* 更新的请求已接管面板。 */ }
        catch (Exception ex)
        {
            if (Current()) Fail($"无法读取文件夹：{ex.Message}");
        }
        finally
        {
            if (_paletteScanCts == cts) _paletteScanCts = null;
        }
    }

    /// <summary>按当前文档定位并重置侧边栏目录树根目录（仅单层懒加载）。</summary>
    private async Task SendDirectoryRootForDocAsync(string docId, int reqId)
    {
        if (!TryGetSession(docId, out var session)) return;
        var dir = Path.GetDirectoryName(session.FullPath);
        if (string.IsNullOrWhiteSpace(dir)) return;
        await SendDirectoryRootAsync(dir, reqId);
    }

    /// <summary>通过宿主签发的目录令牌切换根目录（如上一级）或展开子目录单层节点。</summary>
    private async Task SendDirectoryByTokenAsync(string dirToken, int reqId, string mode)
    {
        if (!_directoryTokens.TryGetValue(dirToken, out var dirPath)) return;

        if (string.Equals(mode, "root", StringComparison.OrdinalIgnoreCase))
        {
            await SendDirectoryRootAsync(dirPath, reqId);
            return;
        }

        // 子目录懒加载：必须位于当前根目录之下，仅读取当前这一层直接子项。
        var expectedRoot = _currentBrowseRoot;
        var browseGen = _directoryBrowseGeneration;
        var openGen = _authorizedOpenTokens.Generation;
        if (string.IsNullOrWhiteSpace(expectedRoot)) return;

        try
        {
            var (entries, truncated) = await Task.Run(() =>
            {
                DocumentAccess.EnsureWithinDirectory(expectedRoot, dirPath);
                return ScanDirectChildren(dirPath);
            });

            if (browseGen != _directoryBrowseGeneration || openGen != _authorizedOpenTokens.Generation) return;

            var nodes = entries.Select(item => item.IsDirectory
                ? (object)new { type = "dir", name = item.Name, path = item.Path, dirToken = IssueDirectoryToken(item.Path), unverifiedLarge = item.UnverifiedLarge }
                : new { type = "file", name = item.Name, path = item.Path, token = _authorizedOpenTokens.Issue(item.Path, DirectoryBrowseOwner) }
            ).ToArray();

            PostMessage(new
            {
                type = "directoryChildren",
                reqId,
                dirToken,
                dirPath,
                truncated,
                nodes
            });
        }
        catch (Exception ex)
        {
            PostMessage(new { type = "toast", message = $"子目录读取失败：{ex.Message}" });
        }
    }

    private async Task SendDirectoryRootAsync(string rawDir, int reqId)
    {
        var dir = NormalizeDirectoryPath(rawDir);
        ResetDirectoryBrowseState();
        var browseGen = _directoryBrowseGeneration;
        var openGen = _authorizedOpenTokens.Generation;

        try
        {
            var (entries, truncated) = await Task.Run(() =>
            {
                DocumentAccess.EnsureNoReparsePoints(dir);
                return ScanDirectChildren(dir);
            });

            if (browseGen != _directoryBrowseGeneration || openGen != _authorizedOpenTokens.Generation) return;

            _currentBrowseRoot = dir;
            var rootToken = IssueDirectoryToken(dir);
            var parentDir = TryGetParentDirectory(dir);
            var parentToken = parentDir != null ? IssueDirectoryToken(parentDir) : null;

            var nodes = entries.Select(item => item.IsDirectory
                ? (object)new { type = "dir", name = item.Name, path = item.Path, dirToken = IssueDirectoryToken(item.Path), unverifiedLarge = item.UnverifiedLarge }
                : new { type = "file", name = item.Name, path = item.Path, token = _authorizedOpenTokens.Issue(item.Path, DirectoryBrowseOwner) }
            ).ToArray();

            PostMessage(new
            {
                type = "directoryTree",
                reqId,
                rootName = GetDirectoryDisplayName(dir),
                rootPath = dir,
                rootToken,
                parentToken,
                parentName = parentDir != null ? GetDirectoryDisplayName(parentDir) : null,
                truncated,
                nodes
            });
        }
        catch (Exception ex)
        {
            PostMessage(new { type = "toast", message = $"目录读取失败：{ex.Message}" });
        }
    }

    /// <summary>
    /// 读取单个目录的直接子项：对子文件夹做有预算的 BFS 快速预探测（找到第 1 个 .md 即停），
    /// 自动隐藏确无 Markdown 的目录，并对单一子目录链条做路径合并以减少无效点击。
    /// </summary>
    private static (List<DirectEntry> Entries, bool Truncated) ScanDirectChildren(string dir)
    {
        var rawDirs = new List<DirectoryInfo>();
        var files = new List<DirectEntry>();
        var truncated = false;
        var count = 0;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
        {
            if (count >= MaxDirectoryItemsPerLevel)
            {
                truncated = true;
                break;
            }

            if (item is DirectoryInfo subDir)
            {
                if (IgnoredFolders.Contains(subDir.Name)) continue;
                count++;
                rawDirs.Add(subDir);
            }
            else if (item is FileInfo && DocumentAccess.IsMarkdown(item.Name))
            {
                count++;
                files.Add(new DirectEntry(item.Name, item.FullName, false));
            }
        }

        rawDirs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

        var levelSw = System.Diagnostics.Stopwatch.StartNew();
        var probed = new DirectEntry?[rawDirs.Count];

        // 多线程并发探测同层子目录，兼顾精确剪枝与大目录响应速度。
        Parallel.For(0, rawDirs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(6, Environment.ProcessorCount) }, i =>
        {
            var subDir = rawDirs[i];
            var presence = ProbeHasMarkdownCached(subDir.FullName, levelSw);

            // 确无 Markdown 的目录直接隐藏。
            if (presence == MarkdownPresence.No) return;

            if (presence == MarkdownPresence.Yes && levelSw.ElapsedMilliseconds < ProbeLevelBudgetMs)
            {
                var (compactName, compactPath) = CompactSingleChain(subDir.Name, subDir.FullName, levelSw);
                probed[i] = new DirectEntry(compactName, compactPath, true, UnverifiedLarge: false);
            }
            else
            {
                // 超出预算无法瞬间确认的巨型目录标记为 UnverifiedLarge，由前端折叠收纳到底部。
                probed[i] = new DirectEntry(subDir.Name, subDir.FullName, true, UnverifiedLarge: presence == MarkdownPresence.Unknown);
            }
        });

        var verifiedDirs = new List<DirectEntry>();
        var largeDirs = new List<DirectEntry>();
        foreach (var entry in probed)
        {
            if (entry == null) continue;
            if (entry.UnverifiedLarge) largeDirs.Add(entry);
            else verifiedDirs.Add(entry);
        }

        verifiedDirs.AddRange(files);
        verifiedDirs.AddRange(largeDirs);
        return (verifiedDirs, truncated);
    }

    private static MarkdownPresence ProbeHasMarkdownCached(string dirPath, System.Diagnostics.Stopwatch levelSw)
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        if (_probeCache.TryGetValue(dirPath, out var cached) && (nowTicks - cached.Ticks) < TimeSpan.FromMinutes(3).Ticks)
        {
            return cached.Presence;
        }

        var presence = levelSw.ElapsedMilliseconds < ProbeLevelBudgetMs
            ? ProbeHasMarkdown(dirPath, levelSw)
            : MarkdownPresence.Unknown;

        // 只缓存明确结论（Yes / No），避免因偶发超时把未知态永久缓存。
        if (presence != MarkdownPresence.Unknown)
        {
            if (_probeCache.Count > 4000) _probeCache.Clear();
            _probeCache[dirPath] = (presence, nowTicks);
        }

        return presence;
    }

    /// <summary>BFS 快速探测目录内是否存在至少一个 Markdown 文件（命中即停，带深度/数量/总耗时护栏）。</summary>
    private static MarkdownPresence ProbeHasMarkdown(string startDir, System.Diagnostics.Stopwatch levelSw)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((startDir, 0));
        var visited = 0;
        var hitDepthLimit = false;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        while (queue.Count > 0)
        {
            if (levelSw.ElapsedMilliseconds >= ProbeLevelBudgetMs)
                return MarkdownPresence.Unknown;

            var (currentDir, depth) = queue.Dequeue();
            IEnumerable<FileSystemInfo> items;
            try
            {
                items = new DirectoryInfo(currentDir).EnumerateFileSystemInfos("*", options);
            }
            catch
            {
                continue;
            }

            foreach (var item in items)
            {
                visited++;
                if (visited > ProbeMaxVisitedPerDir || levelSw.ElapsedMilliseconds >= ProbeLevelBudgetMs)
                    return MarkdownPresence.Unknown;

                if (item is FileInfo && DocumentAccess.IsMarkdown(item.Name))
                    return MarkdownPresence.Yes;

                if (item is DirectoryInfo && !IgnoredFolders.Contains(item.Name))
                {
                    if (depth + 1 < ProbeMaxDepth)
                        queue.Enqueue((item.FullName, depth + 1));
                    else
                        hitDepthLimit = true;
                }
            }
        }

        return hitDepthLimit ? MarkdownPresence.Unknown : MarkdownPresence.No;
    }

    /// <summary>若目录内无直接 .md 且仅有一个含 .md 的子目录，自动折叠合并显示路径（最多 4 段）。</summary>
    private static (string DisplayName, string TargetPath) CompactSingleChain(
        string initialName, string initialPath, System.Diagnostics.Stopwatch levelSw)
    {
        var name = initialName;
        var currentPath = initialPath;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        for (var hop = 0; hop < 3; hop++)
        {
            if (levelSw.ElapsedMilliseconds >= ProbeLevelBudgetMs) break;

            DirectoryInfo? onlyCandidate = null;
            var canCompact = true;
            try
            {
                foreach (var item in new DirectoryInfo(currentPath).EnumerateFileSystemInfos("*", options))
                {
                    if (item is FileInfo && DocumentAccess.IsMarkdown(item.Name))
                    {
                        canCompact = false;
                        break;
                    }
                    if (item is DirectoryInfo sub && !IgnoredFolders.Contains(sub.Name))
                    {
                        var subPresence = ProbeHasMarkdown(sub.FullName, levelSw);
                        if (subPresence == MarkdownPresence.No) continue;
                        if (onlyCandidate != null || subPresence == MarkdownPresence.Unknown)
                        {
                            canCompact = false;
                            break;
                        }
                        onlyCandidate = sub;
                    }
                }
            }
            catch
            {
                break;
            }

            if (!canCompact || onlyCandidate == null) break;
            name = $"{name} / {onlyCandidate.Name}";
            currentPath = onlyCandidate.FullName;
        }

        return (name, currentPath);
    }

    /// <summary>在当前根目录内按文件名/相对路径异步搜索 Markdown（带防抖取消、深度/数量/耗时护栏）。</summary>
    private async Task SearchDirectoryAsync(string rootToken, string rawQuery, int reqId)
    {
        CancelActiveDirectorySearch();
        var rootDir = DocumentAccess.ResolveBrowseRoot(rootToken, _directoryTokens, _currentBrowseRoot);
        if (rootDir == null) return;

        var query = rawQuery.Trim();
        if (string.IsNullOrEmpty(query))
        {
            PostMessage(new { type = "directorySearchResults", reqId, query = "", truncated = false, reason = "", items = Array.Empty<object>() });
            return;
        }

        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var browseGen = _directoryBrowseGeneration;
        var openGen = _authorizedOpenTokens.Generation;
        var cts = new CancellationTokenSource();
        _dirSearchCts = cts;

        try
        {
            var (matches, truncated, reason) = await Task.Run(() =>
                RunGuardedDirectorySearch(rootDir, tokens, cts.Token), cts.Token);

            if (cts.IsCancellationRequested || browseGen != _directoryBrowseGeneration || openGen != _authorizedOpenTokens.Generation)
                return;

            var items = matches.Select(m => new
            {
                name = m.Name,
                relDir = m.RelativeDir,
                path = m.FullPath,
                token = _authorizedOpenTokens.Issue(m.FullPath, DirectoryBrowseOwner)
            }).ToArray();

            PostMessage(new
            {
                type = "directorySearchResults",
                reqId,
                query,
                truncated,
                reason,
                items
            });
        }
        catch (OperationCanceledException)
        {
            // 被后续输入取消，静默忽略。
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
                PostMessage(new { type = "toast", message = $"目录搜索失败：{ex.Message}" });
        }
    }

    private static (List<SearchMatch> Matches, bool Truncated, string Reason) RunGuardedDirectorySearch(
        string rootDir, string[] queryTokens, CancellationToken ct)
    {
        DocumentAccess.EnsureNoReparsePoints(rootDir);
        var matches = new List<SearchMatch>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootDir, 0));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var visited = 0;
        var truncated = false;
        var reason = string.Empty;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (sw.ElapsedMilliseconds >= SearchTimeoutMs)
            {
                truncated = true;
                reason = "目录较大，已提前结束搜索，可缩小目录或输入更精确关键词";
                break;
            }

            var (currentDir, depth) = queue.Dequeue();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(currentDir).EnumerateFileSystemInfos("*", options);
            }
            catch
            {
                continue;
            }

            foreach (var item in entries)
            {
                ct.ThrowIfCancellationRequested();
                visited++;
                if (visited > MaxSearchVisited)
                {
                    truncated = true;
                    reason = $"目录内容过多（已扫描 {MaxSearchVisited} 项），可进入子目录或输入更精确关键词";
                    return (matches, truncated, reason);
                }

                if (item is DirectoryInfo)
                {
                    if (depth < MaxSearchDepth && !IgnoredFolders.Contains(item.Name))
                    {
                        queue.Enqueue((item.FullName, depth + 1));
                    }
                    else if (depth >= MaxSearchDepth && !IgnoredFolders.Contains(item.Name))
                    {
                        truncated = true;
                        if (string.IsNullOrEmpty(reason))
                            reason = $"已限制搜索深度（最多 {MaxSearchDepth} 层），可进入子目录继续查找";
                    }
                }
                else if (item is FileInfo && DocumentAccess.IsMarkdown(item.Name))
                {
                    var relPath = Path.GetRelativePath(rootDir, item.FullName);
                    var matched = true;
                    foreach (var q in queryTokens)
                    {
                        if (relPath.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            matched = false;
                            break;
                        }
                    }

                    if (matched)
                    {
                        var relDir = Path.GetDirectoryName(relPath) ?? string.Empty;
                        matches.Add(new SearchMatch(item.Name, relDir.Replace('\\', '/'), item.FullName));
                        if (matches.Count >= MaxSearchResults)
                        {
                            truncated = true;
                            reason = $"仅显示前 {MaxSearchResults} 条结果，可输入更精确关键词";
                            return (matches, truncated, reason);
                        }
                    }
                }
            }
        }

        return (matches, truncated, reason);
    }
}
