using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MarkIn;

internal sealed partial class MainForm
{
    private WebView2 CreateBrowser()
    {
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(view);
        return view;
    }

    private async Task InitializeWebViewAsync()
    {
        var generation = ++_webGeneration;
        var view = _webView;
        bool Current() => generation == _webGeneration && !_isExiting && !IsDisposed && !Disposing;
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarkIn", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: folder).WaitAsync(TimeSpan.FromSeconds(30));
            if (!Current()) return;
            await view.EnsureCoreWebView2Async(env).WaitAsync(TimeSpan.FromSeconds(30));
            if (!Current()) return;

            var core = view.CoreWebView2;
            // 先注册过滤器。若运行时不支持过滤，保持菜单关闭。
            core.Settings.AreDefaultContextMenusEnabled = false;
            try
            {
                // 部分运行时的阅读菜单只提供复制，复用一个仅选中正文的“全选”命令。
                var selectAll = env.CreateContextMenuItem("全选", null, CoreWebView2ContextMenuItemKind.Command);
                selectAll.CustomItemSelected += (_, _) =>
                {
                    if (Current()) PostMessage(new { type = "selectPreview" });
                };
                core.ContextMenuRequested += (sender, args) => OnContextMenuRequested(sender, args, selectAll);
                core.Settings.AreDefaultContextMenusEnabled = true;
            }
            catch (NotImplementedException) { /* 旧版运行时不能安全筛选默认命令。 */ }
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            // 保持 IsPinchZoomEnabled 为默认开启，以便触控板双指捏合向前端派发 ctrlKey+wheel 事件由前端只缩放正文；
            // 同时锁定 ZoomFactor = 1.0 兜底防止整页被放大。
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            _webView.ZoomFactor = 1.0;
            _webView.ZoomFactorChanged += (_, _) =>
            {
                if (Current() && Math.Abs(_webView.ZoomFactor - 1.0) > 0.001)
                {
                    _webView.ZoomFactor = 1.0;
                }
            };
            core.SetVirtualHostNameToFolderMapping(DocumentAccess.AppHost, Path.Combine(AppContext.BaseDirectory, "Assets"),
                CoreWebView2HostResourceAccessKind.DenyCors);

            // 不映射文档目录。仅对当前会话下经过检查的位图提供只读响应。
            core.AddWebResourceRequestedFilter("https://*.markin.local/*",
                CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += OnImageRequested;
            core.WebMessageReceived += Core_WebMessageReceived;
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Current() && args.IsUserInitiated) OpenExternalUrl(args.Uri);
            };
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, args) => args.Cancel = true;
            core.FrameNavigationStarting += (_, args) =>
            {
                args.Cancel = args.Uri is not ("https://markin.app/mermaid-frame.html" or "about:blank");
            };

            var page = DocumentAccess.EntryPage +
                (ResolveUseDarkTheme() ? "?theme=dark" : "?theme=light") +
                (!_pendingFiles.IsEmpty ? "&opening=1" : string.Empty);
            ulong? startupNavigation = null;
            core.NavigationStarting += (_, args) =>
            {
                if (Current() && startupNavigation == null && args.Uri == page && DocumentAccess.IsEntryPage(args.Uri))
                {
                    startupNavigation = args.NavigationId;
                    return;
                }
                // 拦截再次导航和刷新，避免绕过草稿退出协议。
                args.Cancel = true;
                if (Current() && args.IsUserInitiated) OpenExternalUrl(args.Uri);
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (Current() && args.NavigationId == startupNavigation && !args.IsSuccess)
                    ScheduleBrowserRecovery(generation, $"加载入口页失败（{args.WebErrorStatus}）。");
            };
            core.ProcessFailed += (_, args) =>
            {
                if (!Current()) return;
                if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    ScheduleBrowserRecovery(generation, "WebView2 进程已经退出。");
                else if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                    Text = "MarkIn · 正在等待页面恢复响应";
            };
            core.Navigate(page);
            await Task.Delay(TimeSpan.FromSeconds(20));
            if (Current() && !_isWebReady) ScheduleBrowserRecovery(generation, "等待编辑器就绪超时。");
        }
        catch (Exception ex)
        {
            if (Current()) ScheduleBrowserRecovery(generation, $"初始化失败，请检查 WebView2 Runtime。\n{ex.Message}");
        }
    }

    private void ScheduleBrowserRecovery(int generation, string reason)
    {
        // 先离开 WebView2 回调，再销毁失效的控制器。连续失败时由用户决定是否重试。
        BeginInvoke(() =>
        {
            if (_isExiting || IsDisposed || generation != _webGeneration) return;
            DismissLoadingOverlay();
            _webGeneration++;
            _isWebReady = false;
            _pdfBusy = false;
            _exitId = null;
            _isSavingBeforeExit = false;
            if (_dirtyDocNames.Length != 0)
            {
                MessageBox.Show(this, reason + "\n页面进程异常中断，磁盘内容未被自动覆盖。以下文档的未保存修改可能已丢失：\n" +
                    string.Join("\n", _dirtyDocNames), "MarkIn", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            foreach (var session in _sessions.Values.ToArray())
            {
                _pendingFiles.Enqueue(session.FullPath);
                CloseAuthorizedDocument(session.Id);
            }
            _authorizedOpenTokens.Clear();
            ResetDirectoryBrowseState();
            _dirtyDocNames = Array.Empty<string>();
            if (_recovering && MessageBox.Show(this, reason + "\n是否重新初始化？", "MarkIn", MessageBoxButtons.RetryCancel,
                MessageBoxIcon.Error) != DialogResult.Retry)
            {
                if (_pendingSaves == 0) ForceExitNow();
                else _webInitStarted = false;
                return;
            }

            _recovering = true;
            _webView.Dispose();
            _webView = CreateBrowser();
            _ = InitializeWebViewAsync();
        });
    }

    private void PostMessage(object payload)
    {
        if (!_isWebReady || _isExiting || IsDisposed || Disposing) return;
        try
        {
            var core = _webView.CoreWebView2;
            if (core != null && DocumentAccess.IsEntryPage(core.Source))
                core.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
        }
        catch (InvalidOperationException) { /* 浏览器退出时由 ProcessFailed 负责恢复。 */ }
        catch (System.Runtime.InteropServices.COMException) { /* 控制器已失效，不重发旧会话消息。 */ }
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs args,
        CoreWebView2ContextMenuItem selectAll)
    {
        // 只有完整筛选成功后才允许 WebView2 显示菜单，子框架和未知命令全部拒绝。
        args.Handled = true;
        var target = args.ContextMenuTarget;
        // 部分 WebView2 在主页面也会报告 IsRequestedForMainFrame=false，直接核对页面和框架地址。
        if (!_isWebReady || _isExiting || sender is not CoreWebView2 core ||
            !ReferenceEquals(core, _webView.CoreWebView2) || !DocumentAccess.IsEntryPage(core.Source) ||
            target.PageUri != core.Source || target.FrameUri != core.Source) return;

        var items = args.MenuItems;
        var editable = target.IsEditable;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (item.Kind != CoreWebView2ContextMenuItemKind.Command ||
                !BrowserPolicy.AllowContextCommand(item.Name, editable))
                items.RemoveAt(i);
        }
        if (!editable && _sessions.Count != 0 && !items.Any(item => item.Name == "selectAll"))
            items.Add(selectAll);
        args.Handled = items.Count == 0;
    }

    private static (byte[] Data, string Mime) ReadPreviewImage(string directory, string encodedPath)
    {
        var path = DocumentAccess.ResolveRelative(directory, encodedPath);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp")) throw new InvalidDataException();
        using var stream = DocumentAccess.OpenRead(path);
        if (stream.Length is <= 0 or > MaxPastedImageBytes) throw new InvalidDataException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var detected = DetectImageExtension(bytes);
        if (detected == null || (ext == ".jpeg" ? "jpg" : ext[1..]) != detected) throw new InvalidDataException();
        return (bytes, detected == "jpg" ? "image/jpeg" : "image/" + detected);
    }

    private async void OnImageRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        using var deferral = args.GetDeferral();
        try
        {
            if (sender is not CoreWebView2 core || !ReferenceEquals(core, _webView.CoreWebView2)) return;
            var environment = core.Environment;
            args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "Cache-Control: no-store");
            if (!DocumentAccess.IsEntryPage(core.Source) || args.Request.Method != "GET" ||
                args.ResourceContext is not (CoreWebView2WebResourceContext.Image or CoreWebView2WebResourceContext.Fetch or CoreWebView2WebResourceContext.XmlHttpRequest))
                return;
            var uri = new Uri(args.Request.Uri);
            var session = _sessions.Values.FirstOrDefault(s => uri.Host == $"doc-{s.Id}.markin.local");
            if (session == null || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return;
            var image = await Task.Run(() => ReadPreviewImage(Path.GetDirectoryName(session.FullPath)!, uri.AbsolutePath[1..]));
            if (!_sessions.ContainsKey(session.Id) || !ReferenceEquals(core, _webView.CoreWebView2)) return;
            args.Response = environment.CreateWebResourceResponse(new MemoryStream(image.Data, writable: false), 200, "OK",
                $"Content-Type: {image.Mime}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: https://markin.app");
        }
        catch (Exception) { /* 访问失败或会话已关闭，保留拒绝响应。 */ }
    }
}
