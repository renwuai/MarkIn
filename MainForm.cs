using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MarkIn;

/// <summary>
/// MarkIn 主窗口：宿主授权文档会话管理、WebView2 信任边界防护、托盘常驻与安全退出。
/// </summary>
internal sealed partial class MainForm : Form
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int SwRestore = 9;
    private const int MaxPastedImageBytes = 10 * 1024 * 1024;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private readonly AppSettings _settings;
    private readonly ConcurrentQueue<string> _pendingFiles = new();
    private readonly SingleInstanceBridge _ipcBridge;
    private readonly Icon _appIcon;
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _trayMenu;
    private readonly ModernTrayMenuRenderer _trayRenderer;
    private readonly ToolStripMenuItem _autoStartMenuItem;
    private readonly ToolStripMenuItem _assocMenuItem;
    private WebView2 _webView;
    private NativeLoadingOverlay? _loadingOverlay;

    // 宿主授权状态：所有前端读写操作均通过宿主签发的 docId / token 校验
    private const string DirectoryBrowseOwner = "__dir_browse__";
    private const int MaxDirectoryItemsPerLevel = 500;
    private const int MaxSearchDepth = 6;
    private const int MaxSearchResults = 200;
    private const int MaxSearchVisited = 8000;
    private const int SearchTimeoutMs = 1500;

    private readonly Dictionary<string, DocumentSession> _sessions = new(StringComparer.Ordinal);
    private readonly OpenTokens _authorizedOpenTokens = new();
    private readonly Dictionary<string, string> _directoryTokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _directoryTokenByPath = new(StringComparer.OrdinalIgnoreCase);
    private string? _currentBrowseRoot;
    private long _directoryBrowseGeneration;
    private CancellationTokenSource? _dirSearchCts;
    private CancellationTokenSource? _paletteScanCts;
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> _reloadTimers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unavailable = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _openGate = new(1, 1);
    private int _webGeneration;
    private int _pendingActivation;
    private int _pendingSaves;
    private bool _drainingFiles;
    private volatile string? _exitId;
    private bool _pdfBusy;
    private bool _recovering;

    private string[] _dirtyDocNames = Array.Empty<string>();
    private bool _isWebReady;
    private bool _webInitStarted;
    private volatile bool _isExiting;
    private bool _isSavingBeforeExit;
    private bool _allowVisible;
    private bool _checkingUpdates;
    private bool _manualUpdateRequested;
    private bool _autoUpdateTriggered;
    private bool _installingUpdate;
    private GitHubUpdater.ReleaseInfo? _availableRelease;
    private CancellationTokenSource? _updateInstallCts;
    private string? _pendingUpdateScript;

    public MainForm(IReadOnlyList<string> initialFiles, bool startHidden)
    {
        _settings = AppSettings.Load();
        foreach (var f in initialFiles)
        {
            _pendingFiles.Enqueue(f);
        }

        // 若禁用了托盘图标，不隐藏主窗口，防止变成无入口隐身进程
        _allowVisible = !(startHidden && _settings.ShowTrayIcon);

        _appIcon = AppIconFactory.CreateAppIcon(64);
        Icon = _appIcon;
        Text = "MarkIn";
        StartPosition = FormStartPosition.Manual;
        RestoreWindowBounds();
        DpiChanged += (_, e) => BeginInvoke(() => FitToScreen(e.SuggestedRectangle, e.DeviceDpiNew));
        TopMost = _settings.AlwaysOnTop;
        AllowDrop = true;

        if (_settings.WindowMaximized)
        {
            WindowState = FormWindowState.Maximized;
        }

        // 初始化现代风格系统托盘菜单
        _trayRenderer = new ModernTrayMenuRenderer(ResolveUseDarkTheme());
        _trayMenu = new ContextMenuStrip { Renderer = _trayRenderer };
        _trayMenu.Items.Add("打开 MarkIn", null, (_, _) => ShowAndActivate());
        _trayMenu.Items.Add("打开 Markdown 文件...", null, (_, _) =>
        {
            ShowAndActivate();
            OpenFileDialogAndLoad();
        });
        _trayMenu.Items.Add("设置...", null, (_, _) =>
        {
            ShowAndActivate();
            PostMessage(new { type = "openSettings" });
        });
        _trayMenu.Items.Add("检查更新...", null, (_, _) =>
        {
            ShowAndActivate();
            _ = CheckForUpdatesAsync(manual: true);
        });
        _trayMenu.Items.Add(new ToolStripSeparator());

        _autoStartMenuItem = new ToolStripMenuItem("开机静默自启（托盘常驻）")
        {
            CheckOnClick = true,
            Checked = AppSettings.IsAutoStartEnabled()
        };
        _autoStartMenuItem.Click += (_, _) => ApplyAutoStart(_autoStartMenuItem.Checked);
        _trayMenu.Items.Add(_autoStartMenuItem);

        _assocMenuItem = new ToolStripMenuItem("注册 .md 打开方式")
        {
            CheckOnClick = true,
            Checked = AppSettings.IsMarkdownAssociated()
        };
        _assocMenuItem.Click += (_, _) => ApplyFileAssociation(_assocMenuItem.Checked);
        _trayMenu.Items.Add(_assocMenuItem);

        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("退出 MarkIn", null, (_, _) => RequestExitApplication());

        _trayMenu.Opening += (_, _) =>
        {
            _autoStartMenuItem.Checked = AppSettings.IsAutoStartEnabled();
            _assocMenuItem.Checked = AppSettings.IsMarkdownAssociated();
            var isDark = ResolveUseDarkTheme();
            _trayRenderer.SetDarkMode(isDark);
            ModernTrayMenuRenderer.ApplyModernStyle(_trayMenu, isDark);
        };
        _trayMenu.HandleCreated += (_, _) =>
        {
            ModernTrayMenuRenderer.ApplyModernStyle(_trayMenu, ResolveUseDarkTheme());
        };

        _trayIcon = new NotifyIcon
        {
            Icon = _appIcon,
            Text = "MarkIn · 轻量 Markdown 查看器",
            ContextMenuStrip = _trayMenu,
            Visible = _settings.ShowTrayIcon
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowAndActivate();
            }
        };

        // 按当前主题精确设置底色，消除冷启动白闪/黑闪
        var initBg = ResolveUseDarkTheme() ? Color.FromArgb(255, 20, 22, 26) : Color.White;
        BackColor = initBg;
        _webView = CreateBrowser();

        // 若带文件冷启动，首帧即覆盖原生加载遮罩，在 WebView2 初始化及首次渲染期间展示加载视图
        if (initialFiles.Count > 0)
        {
            _loadingOverlay = new NativeLoadingOverlay(_appIcon, ResolveUseDarkTheme(), Path.GetFileName(initialFiles[0]));
            Controls.Add(_loadingOverlay);
            _loadingOverlay.BringToFront();
        }

        _ipcBridge = new SingleInstanceBridge(OnIpcFilesReceived);
        _ipcBridge.StartListening();

        Load += MainForm_Load;
        Activated += (_, _) => _webView.Focus();
        FormClosing += MainForm_FormClosing;
        ResizeEnd += (_, _) => SaveWindowBounds();
        DragEnter += MainForm_DragEnter;
        DragDrop += MainForm_DragDrop;
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!_allowVisible && value)
        {
            value = false;
            if (!IsHandleCreated)
            {
                CreateHandle();
            }
        }

        base.SetVisibleCore(value);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBarTheme();
        SchedulePendingActivation();
        if (!_webInitStarted)
        {
            _webInitStarted = true;
            _ = InitializeWebViewAsync();
        }
    }

    private void MainForm_Load(object? sender, EventArgs e)
    {
        if (!_webInitStarted)
        {
            _webInitStarted = true;
            _ = InitializeWebViewAsync();
        }
    }

    private void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // 严格核验消息来源为受信任的应用入口页
        if (!ReferenceEquals(sender, _webView.CoreWebView2) ||
            !DocumentAccess.IsEntryPage(e.Source) || !DocumentAccess.IsEntryPage(_webView.CoreWebView2.Source))
            return;

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp))
            {
                return;
            }

            var type = typeProp.GetString();
            if (!_isWebReady && type != "ready") return;
            switch (type)
            {
                case "ready":
                    if (_isWebReady) return;
                    _isWebReady = true;
                    _recovering = false;
                    SendInitPayload();
                    DrainPendingFiles();
                    ScheduleAutoUpdateCheck();
                    break;

                case "checkUpdates":
                    BeginInvoke(() => _ = CheckForUpdatesAsync(manual: true));
                    break;

                case "startUpdateInstall":
                    BeginInvoke(() => _ = StartUpdateInstallAsync());
                    break;

                case "cancelUpdateInstall":
                    CancelUpdateInstall();
                    break;

                case "openReleasePage":
                    OpenAvailableReleasePage();
                    break;

                case "viewReady":
                    DismissLoadingOverlay();
                    break;

                case "openFileDialog":
                    // 移出 WebMessageReceived 同步栈，避免 WebView2 模态对话框重入风险
                    BeginInvoke(OpenFileDialogAndLoad);
                    break;

                case "openGuide":
                    OpenBuiltInGuide();
                    break;

                case "openAuthorizedToken":
                    if (root.TryGetProperty("token", out var tokenProp) &&
                        tokenProp.GetString() is string token &&
                        _authorizedOpenTokens.TryResolve(token, out var grant))
                    {
                        _ = OpenMarkdownFileAsync(grant.Path, token);
                    }
                    break;

                case "saveFile":
                    if (root.TryGetProperty("docId", out var saveDocProp) &&
                        saveDocProp.GetString() is string saveDocId)
                    {
                        var saveSeq = root.TryGetProperty("saveSeq", out var seqProp) &&
                            seqProp.ValueKind == JsonValueKind.Number && seqProp.TryGetInt32(out var s) ? s : 0;
                        // 先取得回执标识，再独立解析正文，解析异常也必须结束这一次保存。
                        var payload = BrowserPolicy.ReadSavePayload(root, out var error);
                        if (payload == null)
                        {
                            PostMessage(new { type = "saveFailed", docId = saveDocId, saveSeq, message = error });
                            break;
                        }
                        _ = SaveAuthorizedDocumentAsync(saveDocId, payload.Content, saveSeq, payload.DiskHash, payload.ConflictHash);
                    }
                    break;

                case "reloadDocument":
                    if (root.TryGetProperty("docId", out var reloadDocProp) &&
                        reloadDocProp.GetString() is string reloadDocId)
                    {
                        var revision = root.TryGetProperty("reloadRevision", out var rev) && rev.TryGetInt64(out var n) ? n : -1;
                        _ = ReloadAuthorizedDocumentAsync(reloadDocId, true, revision);
                    }
                    break;

                case "acceptDiskVersion":
                    if (root.GetProperty("docId").GetString() is string acceptedId &&
                        root.GetProperty("diskHash").GetString() is string hash &&
                        TryGetSession(acceptedId, out var accepted))
                        _ = AcceptDiskVersionAsync(accepted, hash);
                    break;

                case "closeFile":
                    if (root.TryGetProperty("docId", out var closeDocProp) &&
                        closeDocProp.GetString() is string closeDocId)
                    {
                        CloseAuthorizedDocument(closeDocId);
                    }
                    break;

                case "dirtyStateChanged":
                    if (ReadDirtyNames(root) is { } dirtyNames) _dirtyDocNames = dirtyNames;
                    break;

                case "exitPrepared":
                case "saveAllDone":
                    HandleExitReply(root, type == "saveAllDone");
                    break;

                case "updateSettings":
                    HandleUpdateSettings(root);
                    break;

                case "togglePin":
                    TopMost = !TopMost;
                    _settings.AlwaysOnTop = TopMost;
                    _settings.Save();
                    PostMessage(new { type = "pinState", alwaysOnTop = TopMost });
                    break;

                case "openExternal":
                    if (root.TryGetProperty("url", out var urlProp))
                    {
                        OpenExternalUrl(urlProp.GetString());
                    }
                    break;

                case "revealInExplorer":
                    if (root.TryGetProperty("docId", out var revealDocProp) &&
                        revealDocProp.GetString() is string revealDocId &&
                        TryGetSession(revealDocId, out var revealSession) &&
                        File.Exists(revealSession.FullPath))
                    {
                        Process.Start("explorer.exe", $"/select,\"{revealSession.FullPath}\"");
                    }
                    break;

                case "setWindowTitle":
                    if (root.TryGetProperty("title", out var titleProp))
                    {
                        var t = titleProp.GetString();
                        Text = string.IsNullOrWhiteSpace(t) ? "MarkIn" : $"{t} - MarkIn";
                    }
                    break;

                case "clearRecentFiles":
                    _authorizedOpenTokens.Clear();
                    _settings.RecentFiles.Clear();
                    _settings.Save();
                    PostMessage(new { type = "recentFilesUpdated", recentFiles = Array.Empty<object>() });
                    break;

                case "fitWindow":
                    if (_settings.AutoFitWindow && WindowState == FormWindowState.Normal &&
                        root.TryGetProperty("width", out var fitW) &&
                        root.TryGetProperty("height", out var fitH) &&
                        fitW.TryGetInt32(out var desiredW) &&
                        fitH.TryGetInt32(out var desiredH))
                    {
                        ApplyAutoFitWindowSize(desiredW, desiredH);
                    }
                    break;

                case "listPaletteFiles":
                    if (BrowserPolicy.ReadPaletteRequest(root) is { } palette)
                        _ = SendPaletteFilesAsync(palette.DocId, palette.RootToken, palette.ReqId);
                    break;

                case "listDirectory":
                    if (root.TryGetProperty("docId", out var dirDocProp) &&
                        dirDocProp.GetString() is string dirDocId)
                    {
                        var reqId = root.TryGetProperty("reqId", out var reqProp) && reqProp.TryGetInt32(out var r) ? r : 0;
                        _ = SendDirectoryRootForDocAsync(dirDocId, reqId);
                    }
                    break;

                case "listDirectoryByToken":
                    if (root.TryGetProperty("dirToken", out var dirTokenProp) &&
                        dirTokenProp.GetString() is string dirToken)
                    {
                        var reqId = root.TryGetProperty("reqId", out var reqProp) && reqProp.TryGetInt32(out var r) ? r : 0;
                        var mode = root.TryGetProperty("mode", out var modeProp) ? modeProp.GetString() ?? "children" : "children";
                        _ = SendDirectoryByTokenAsync(dirToken, reqId, mode);
                    }
                    break;

                case "searchDirectory":
                    if (root.TryGetProperty("rootToken", out var searchRootProp) &&
                        searchRootProp.GetString() is string searchRootToken &&
                        root.TryGetProperty("query", out var queryProp) &&
                        queryProp.GetString() is string searchQuery)
                    {
                        var reqId = root.TryGetProperty("reqId", out var reqProp) && reqProp.TryGetInt32(out var r) ? r : 0;
                        _ = SearchDirectoryAsync(searchRootToken, searchQuery, reqId);
                    }
                    break;

                case "cancelDirectorySearch":
                    CancelActiveDirectorySearch();
                    break;

                case "openRelativeFile":
                    if (root.TryGetProperty("docId", out var relDocProp) &&
                        root.TryGetProperty("href", out var hrefProp) &&
                        relDocProp.GetString() is string relDocId && hrefProp.GetString() is string href)
                    {
                        // 父级链接可能需要弹窗，避开 WebView2 消息回调栈。
                        BeginInvoke(() => OpenRelativeMarkdownLink(relDocId, href));
                    }
                    break;

                case "exportPdf":
                    if (root.GetProperty("exportId").GetString() is string exportId &&
                        root.GetProperty("docId").GetString() is string pdfId)
                        BeginInvoke(() => _ = ExportPdfAsync(pdfId, exportId));
                    break;

                case "exportHtml":
                    if (root.GetProperty("docId").GetString() is string htmlId &&
                        TryGetSession(htmlId, out var htmlTab) && root.GetProperty("html").GetString() is string htmlBody)
                    {
                        if (!BrowserPolicy.FitsHtmlLimit(htmlBody))
                            PostMessage(new { type = "toast", message = "导出失败，独立 HTML 超过 32 MiB 上限。" });
                        else
                            BeginInvoke(() => ExportHtmlFile(htmlTab.DisplayName, htmlBody));
                    }
                    break;

                case "savePastedImage":
                    if (root.TryGetProperty("docId", out var imgDocProp) &&
                        root.TryGetProperty("base64", out var b64Prop) &&
                        imgDocProp.GetString() is string imgDocId)
                    {
                        var imgReqId = root.TryGetProperty("requestId", out var rProp) ? rProp.GetString() ?? string.Empty : string.Empty;
                        SavePastedImage(imgDocId, b64Prop.GetString(), imgReqId);
                    }
                    break;

                case "dropFiles":
                    if (e.AdditionalObjects is not null)
                    {
                        foreach (var obj in e.AdditionalObjects)
                        {
                            if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                            {
                                QueueOpen(file.Path);
                            }
                        }
                    }
                    break;
            }
        }
        catch
        {
            // 忽略非法报文
        }
    }

    private bool TryGetSession(string docId, out DocumentSession session) =>
        _sessions.TryGetValue(docId, out session!);

    private object[] BuildRecentFilesPayload()
    {
        // 文件存在性随时会变，点击时在后台验证，避免在 UI 线程等待离线网络盘。
        _authorizedOpenTokens.RetainHistory(_settings.RecentFiles);
        return _settings.RecentFiles.Where(Path.IsPathFullyQualified).Select(p => new
        {
            token = _authorizedOpenTokens.Issue(p),
            path = p,
            name = Path.GetFileName(p)
        }).Cast<object>().ToArray();
    }

    private void SendInitPayload()
    {
        PostMessage(new
        {
            type = "init",
            settings = new
            {
                theme = _settings.Theme,
                zoomPercent = _settings.ZoomPercent,
                showToc = _settings.ShowToc,
                smoothTocScroll = _settings.SmoothTocScroll,
                alwaysOnTop = _settings.AlwaysOnTop,
                showTrayIcon = _settings.ShowTrayIcon,
                minimizeToTray = _settings.MinimizeToTray,
                autoReload = _settings.AutoReload,
                autoFitWindow = _settings.AutoFitWindow,
                autoCheckUpdates = _settings.AutoCheckUpdates,
                contentWidth = _settings.ContentWidth,
                readingPreset = _settings.ReadingPreset,
                autoStart = AppSettings.IsAutoStartEnabled(),
                fileAssociated = AppSettings.IsMarkdownAssociated()
            },
            version = typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "0.2.0",
            hasInitialFiles = !_pendingFiles.IsEmpty,
            recentFiles = BuildRecentFilesPayload()
        });
    }

    private void DismissLoadingOverlay()
    {
        if (_loadingOverlay is null) return;
        _loadingOverlay.Dismiss();
        Controls.Remove(_loadingOverlay);
        _loadingOverlay.Dispose();
        _loadingOverlay = null;
    }

    private void NotifyOpeningIfEmpty(string? path)
    {
        if (!_isWebReady || _sessions.Count != 0) return;
        var name = string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFileName(path);
        PostMessage(new { type = "openingFile", name });
    }

    private void QueueOpen(string path)
    {
        _pendingFiles.Enqueue(path);
        NotifyOpeningIfEmpty(path);
        DrainPendingFiles();
    }

    private async void DrainPendingFiles()
    {
        if (_drainingFiles || !_isWebReady || _exitId != null || _pdfBusy || _isExiting) return;
        _drainingFiles = true;
        try
        {
            while (_isWebReady && !_isExiting && _exitId == null && !_pdfBusy && _pendingFiles.TryDequeue(out var file))
            {
                NotifyOpeningIfEmpty(file);
                await OpenMarkdownFileAsync(file);
            }

            if (_sessions.Count == 0)
            {
                DismissLoadingOverlay();
                PostMessage(new { type = "showWelcome" });
            }
        }
        finally
        {
            _drainingFiles = false;
        }
    }

    private void OpenFileDialogAndLoad()
    {
        if (IsDisposed || Disposing) return;

        using var dialog = new OpenFileDialog
        {
            Title = "选择 Markdown 文件",
            Filter = "Markdown 文件 (*.md;*.markdown;*.mdx;*.txt)|*.md;*.markdown;*.mdx;*.txt|所有文件 (*.*)|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            foreach (var file in dialog.FileNames)
            {
                QueueOpen(file);
            }
        }
    }

    private void OpenBuiltInGuide()
    {
        var guidePath = Path.Combine(AppContext.BaseDirectory, "Assets", "guide.md");
        if (!File.Exists(guidePath))
        {
            PostMessage(new { type = "toast", message = "未找到内置使用指南文件" });
            return;
        }

        QueueOpen(guidePath);
    }

    private void HandleUpdateSettings(JsonElement root)
    {
        if (root.TryGetProperty("theme", out var themeProp) && themeProp.GetString() is string theme)
        {
            _settings.Theme = theme;
            ApplyTitleBarTheme();
        }

        if (root.TryGetProperty("zoomPercent", out var zoomProp) && zoomProp.TryGetInt32(out var zoom))
        {
            _settings.ZoomPercent = Math.Clamp(zoom, 60, 200);
        }

        if (root.TryGetProperty("showToc", out var tocProp) && (tocProp.ValueKind == JsonValueKind.True || tocProp.ValueKind == JsonValueKind.False))
        {
            _settings.ShowToc = tocProp.GetBoolean();
        }

        if (root.TryGetProperty("smoothTocScroll", out var smoothProp) && (smoothProp.ValueKind == JsonValueKind.True || smoothProp.ValueKind == JsonValueKind.False))
        {
            _settings.SmoothTocScroll = smoothProp.GetBoolean();
        }

        if (root.TryGetProperty("alwaysOnTop", out var pinProp) && (pinProp.ValueKind == JsonValueKind.True || pinProp.ValueKind == JsonValueKind.False))
        {
            _settings.AlwaysOnTop = pinProp.GetBoolean();
            TopMost = _settings.AlwaysOnTop;
        }

        if (root.TryGetProperty("showTrayIcon", out var trayIconProp) && (trayIconProp.ValueKind == JsonValueKind.True || trayIconProp.ValueKind == JsonValueKind.False))
        {
            _settings.ShowTrayIcon = trayIconProp.GetBoolean();
            _trayIcon.Visible = _settings.ShowTrayIcon;
        }

        if (root.TryGetProperty("minimizeToTray", out var trayProp) && (trayProp.ValueKind == JsonValueKind.True || trayProp.ValueKind == JsonValueKind.False))
        {
            _settings.MinimizeToTray = trayProp.GetBoolean();
        }

        if (root.TryGetProperty("autoReload", out var reloadProp) && (reloadProp.ValueKind == JsonValueKind.True || reloadProp.ValueKind == JsonValueKind.False))
        {
            _settings.AutoReload = reloadProp.GetBoolean();
            UpdateWatchersForAutoReload(_settings.AutoReload);
        }

        if (root.TryGetProperty("autoFitWindow", out var fitProp) && (fitProp.ValueKind == JsonValueKind.True || fitProp.ValueKind == JsonValueKind.False))
        {
            _settings.AutoFitWindow = fitProp.GetBoolean();
        }

        if (root.TryGetProperty("autoCheckUpdates", out var updProp) && (updProp.ValueKind == JsonValueKind.True || updProp.ValueKind == JsonValueKind.False))
        {
            _settings.AutoCheckUpdates = updProp.GetBoolean();
        }

        if (root.TryGetProperty("contentWidth", out var widthProp) && widthProp.GetString() is string contentWidth)
        {
            _settings.ContentWidth = contentWidth;
        }

        if (root.TryGetProperty("readingPreset", out var presetProp) && presetProp.GetString() is string readingPreset)
        {
            _settings.ReadingPreset = readingPreset;
        }

        if (root.TryGetProperty("autoStart", out var autoProp) && (autoProp.ValueKind == JsonValueKind.True || autoProp.ValueKind == JsonValueKind.False))
        {
            ApplyAutoStart(autoProp.GetBoolean());
        }

        if (root.TryGetProperty("fileAssociated", out var assocProp) && (assocProp.ValueKind == JsonValueKind.True || assocProp.ValueKind == JsonValueKind.False))
        {
            ApplyFileAssociation(assocProp.GetBoolean());
        }

        _settings.Save();
    }

    private void ApplyAutoStart(bool enabled) => ApplySystemFlag(true, enabled);

    private void ApplyFileAssociation(bool enabled) => ApplySystemFlag(false, enabled);

    private void ApplySystemFlag(bool startup, bool enabled)
    {
        string? error = null;
        try
        {
            if (startup) AppSettings.SetAutoStart(enabled);
            else AppSettings.SetMarkdownAssociation(enabled);
        }
        catch (Exception ex) { error = ex.Message; }

        var autoStart = _autoStartMenuItem.Checked = AppSettings.IsAutoStartEnabled();
        var fileAssociated = _assocMenuItem.Checked = AppSettings.IsMarkdownAssociated();
        PostMessage(new { type = "systemFlags", autoStart, fileAssociated });
        var label = startup ? "开机自启" : "Markdown 打开方式";
        if ((startup ? autoStart : fileAssociated) != enabled) error ??= "写入后无法核实当前程序路径";
        var message = error != null ? $"更新{label}失败：{error}" : $"{label}已{(enabled ? "启用" : "关闭")}";
        PostMessage(new { type = "toast", message });
    }

    private bool ResolveUseDarkTheme()
    {
        return _settings.Theme == "dark" ||
            (_settings.Theme == "system" && IsSystemDarkMode());
    }

    private void ApplyTitleBarTheme()
    {
        if (!IsHandleCreated) return;

        var useDark = ResolveUseDarkTheme();
        var darkFlag = useDark ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref darkFlag, sizeof(int));
        var bg = useDark ? Color.FromArgb(255, 20, 22, 26) : Color.White;
        BackColor = bg;
        if (_webView is not null)
        {
            _webView.DefaultBackgroundColor = bg;
        }
        _loadingOverlay?.UpdateTheme(useDark);
        _trayRenderer.SetDarkMode(useDark);
    }

    private static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 0;
        }
        catch
        {
            return false;
        }
    }

    private bool OnIpcFilesReceived(IReadOnlyList<string> paths)
    {
        if (_isExiting || IsDisposed || Disposing || _exitId != null) return false;

        foreach (var p in paths)
        {
            _pendingFiles.Enqueue(p);
        }

        // 先登记再检查句柄。即使接收和创建句柄同时发生，两边也不会错过这次唤醒。
        Interlocked.Exchange(ref _pendingActivation, 1);
        SchedulePendingActivation();
        return true;
    }

    private void SchedulePendingActivation()
    {
        if (!IsHandleCreated || Volatile.Read(ref _pendingActivation) == 0) return;
        // 等隐藏启动的 SetVisibleCore 返回后再显示，在窗体线程合并重复请求。
        BeginInvoke(async () =>
        {
            if (IsDisposed || Disposing || _isExiting || Interlocked.Exchange(ref _pendingActivation, 0) == 0) return;
            // 若携带待打开文件且当前无打开文档，先通知前端切到加载页，避免窗口显现瞬间闪现启动页
            if (_pendingFiles.TryPeek(out var firstFile) && _isWebReady && _sessions.Count == 0)
            {
                NotifyOpeningIfEmpty(firstFile);
                if (!Visible || WindowState == FormWindowState.Minimized)
                {
                    await Task.Delay(35);
                    if (IsDisposed || Disposing || _isExiting) return;
                }
            }
            ShowAndActivate();
            DrainPendingFiles();
        });
    }

    private void ShowAndActivate()
    {
        _allowVisible = true;
        if (!Visible)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            ShowWindow(Handle, SwRestore);
            WindowState = _settings.WindowMaximized ? FormWindowState.Maximized : FormWindowState.Normal;
        }

        if (!TopMost)
        {
            TopMost = true;
            TopMost = false;
        }

        Activate();
        BringToFront();
        _ = SetForegroundWindow(Handle);
        _webView.Focus();
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        SaveWindowBounds();

        if (!_isExiting && _settings.ShowTrayIcon && _settings.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        if (!_isExiting)
        {
            e.Cancel = true;
            BeginInvoke(RequestExitApplication);
            return;
        }
        CleanupResources();
    }

    private void ForceExitNow()
    {
        _isExiting = true;
        SaveWindowBounds();
        _trayIcon.Visible = false;
        if (!string.IsNullOrWhiteSpace(_pendingUpdateScript))
        {
            var script = _pendingUpdateScript;
            _pendingUpdateScript = null;
            try { GitHubUpdater.LaunchUpdaterScript(script); } catch { /* 忽略启动失败 */ }
        }
        Close();
    }

    private void ScheduleAutoUpdateCheck()
    {
        if (_autoUpdateTriggered || !_settings.AutoCheckUpdates) return;
        _autoUpdateTriggered = true;

        // 每次新启动进程首次就绪后延迟 3 秒后台静默检查一次，不影响秒开体验。
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (_isExiting || IsDisposed || Disposing || !IsHandleCreated) return;
            try { BeginInvoke(() => _ = CheckForUpdatesAsync(manual: false)); } catch { }
        });
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_isExiting || IsDisposed || Disposing) return;
        if (manual) _manualUpdateRequested = true;
        if (_checkingUpdates)
        {
            if (manual)
                PostMessage(new { type = "updateStatus", checking = true, message = "正在连接 GitHub 检查最新版本…" });
            return;
        }

        _checkingUpdates = true;
        if (manual)
        {
            PostMessage(new { type = "updateStatus", checking = true, message = "正在连接 GitHub 检查最新版本…" });
        }

        try
        {
            var result = await GitHubUpdater.CheckLatestAsync();
            if (_isExiting || IsDisposed || Disposing) return;
            var notifyUser = manual || _manualUpdateRequested;

            if (result.Status is GitHubUpdater.CheckStatus.UpToDate or GitHubUpdater.CheckStatus.UpdateAvailable or GitHubUpdater.CheckStatus.NoReleaseYet)
            {
                _settings.LastUpdateCheckUtc = DateTime.UtcNow.ToString("O");
                _settings.Save();
            }

            switch (result.Status)
            {
                case GitHubUpdater.CheckStatus.UpdateAvailable when result.Release is not null:
                    _availableRelease = result.Release;
                    PostMessage(new { type = "updateStatus", checking = false, message = $"发现新版本 {result.Release.TagName}（当前 v{result.CurrentVersion}）" });
                    if (notifyUser || Visible)
                    {
                        ShowAndActivate();
                        var canDirect = !string.IsNullOrWhiteSpace(result.Release.ZipAssetName) &&
                            GitHubUpdater.IsAllowedGitHubUrl(result.Release.ZipDownloadUrl) &&
                            GitHubUpdater.IsAllowedGitHubUrl(result.Release.ChecksumsDownloadUrl);
                        PostMessage(new
                        {
                            type = "updateAvailable",
                            currentVersion = result.CurrentVersion,
                            tagName = result.Release.TagName,
                            releaseNotes = result.Release.ReleaseNotes,
                            canDirectUpdate = canDirect
                        });
                    }
                    else if (_settings.ShowTrayIcon)
                    {
                        _trayIcon.ShowBalloonTip(5000, "MarkIn 发现新版本",
                            $"最新版本 {result.Release.TagName} 已发布，右键托盘或打开设置即可一键更新。", ToolTipIcon.Info);
                    }
                    break;

                case GitHubUpdater.CheckStatus.UpToDate:
                    PostMessage(new { type = "updateStatus", checking = false, message = $"当前已是最新版本（v{result.CurrentVersion}）" });
                    if (notifyUser) PostMessage(new { type = "toast", message = $"当前已是最新版本 v{result.CurrentVersion}" });
                    break;

                case GitHubUpdater.CheckStatus.NoReleaseYet:
                    PostMessage(new { type = "updateStatus", checking = false, message = $"GitHub 仓库暂未发布正式版本（当前 v{result.CurrentVersion}）" });
                    if (notifyUser) PostMessage(new { type = "toast", message = "GitHub 仓库暂未发布正式版本" });
                    break;

                default:
                    PostMessage(new { type = "updateStatus", checking = false, message = notifyUser ? $"检查失败：{result.ErrorMessage}" : "从 GitHub（renwuai/MarkIn）检查并安全校验更新" });
                    if (notifyUser)
                    {
                        PostMessage(new { type = "toast", message = $"检查更新失败：{result.ErrorMessage}" });
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            if (!_isExiting && !IsDisposed && !Disposing)
            {
                PostMessage(new { type = "updateStatus", checking = false, message = $"检查失败：{ex.Message}" });
            }
        }
        finally
        {
            _checkingUpdates = false;
            _manualUpdateRequested = false;
        }
    }

    private async Task StartUpdateInstallAsync()
    {
        if (_installingUpdate || _availableRelease is null || _isExiting || IsDisposed || Disposing) return;
        _installingUpdate = true;
        _updateInstallCts?.Dispose();
        _updateInstallCts = new CancellationTokenSource();
        var ct = _updateInstallCts.Token;

        try
        {
            var progress = new Progress<(string Message, int Percent)>(p =>
            {
                if (_isExiting || IsDisposed || Disposing) return;
                PostMessage(new { type = "updateDownloadProgress", message = p.Message, percent = Math.Clamp(p.Percent, 0, 100) });
            });

            var scriptPath = await GitHubUpdater.DownloadAndPrepareUpdateAsync(_availableRelease, progress, ct);
            if (_isExiting || IsDisposed || Disposing) return;

            PostMessage(new { type = "updateDownloadProgress", message = "校验通过，正在重启并应用更新…", percent = 100 });
            _pendingUpdateScript = scriptPath;
            RequestExitApplication();
        }
        catch (OperationCanceledException)
        {
            if (!_isExiting && !IsDisposed && !Disposing)
                PostMessage(new { type = "updateDownloadFailed", cancelled = true, message = "已取消下载" });
        }
        catch (Exception ex)
        {
            if (!_isExiting && !IsDisposed && !Disposing)
                PostMessage(new { type = "updateDownloadFailed", cancelled = false, message = $"自动更新失败：{ex.Message}" });
        }
        finally
        {
            _installingUpdate = false;
            _updateInstallCts?.Dispose();
            _updateInstallCts = null;
        }
    }

    private void CancelUpdateInstall()
    {
        try { _updateInstallCts?.Cancel(); } catch { }
    }

    private void OpenAvailableReleasePage()
    {
        var url = _availableRelease?.HtmlUrl;
        if (!GitHubUpdater.IsAllowedGitHubUrl(url))
            url = GitHubUpdater.ReleasesPageUrl;
        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            PostMessage(new { type = "toast", message = $"无法打开浏览器：{ex.Message}" });
        }
    }

    private async Task ExportPdfAsync(string docId, string exportId)
    {
        if (_pdfBusy || _exitId != null || !TryGetSession(docId, out var tab))
        {
            PostMessage(new { type = "exportPdfDone", exportId });
            return;
        }

        var generation = _webGeneration;
        _pdfBusy = true;
        try
        {
            var browser = _webView.CoreWebView2;
            if (browser is null || !DocumentAccess.IsEntryPage(browser.Source)) return;
            using var dialog = new SaveFileDialog
            {
                Title = "导出为 PDF",
                Filter = "PDF 文件 (*.pdf)|*.pdf",
                FileName = Path.GetFileNameWithoutExtension(tab.DisplayName) + ".pdf"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK ||
                !_sessions.ContainsKey(docId) || browser != _webView.CoreWebView2) return;

            var settings = browser.Environment.CreatePrintSettings();
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            var ok = await browser.PrintToPdfAsync(dialog.FileName, settings);
            PostMessage(new { type = "toast", message = ok ? $"已导出 PDF：{Path.GetFileName(dialog.FileName)}" : "导出 PDF 失败" });
        }
        catch (Exception ex)
        {
            PostMessage(new { type = "toast", message = $"导出 PDF 失败：{ex.Message}" });
        }
        finally
        {
            if (generation == _webGeneration)
            {
                _pdfBusy = false;
                PostMessage(new { type = "exportPdfDone", exportId });
                DrainPendingFiles();
            }
        }
    }

    private void ExportHtmlFile(string title, string fullHtml)
    {
        if (IsDisposed || Disposing) return;

        using var dialog = new SaveFileDialog
        {
            Title = "导出为独立 HTML",
            Filter = "HTML 文件 (*.html)|*.html",
            FileName = Path.GetFileNameWithoutExtension(title) + ".html"
        };

        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            // 独立文档也随内联的主题、代码高亮、公式和字体携带许可原文。
            var notices = new StringBuilder();
            foreach (var relative in new[] { "highlight.js/LICENSE.txt", "github-markdown-css/LICENSE.txt",
                "juejin-markdown-themes/LICENSE.txt", "KaTeX/LICENSE.txt", "KaTeX/OFL.txt" })
            {
                notices.AppendLine(relative);
                notices.AppendLine(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "licenses", relative)));
            }
            var end = fullHtml.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (end < 0) throw new InvalidDataException("独立文档结构无效。");
            fullHtml = fullHtml.Insert(end, "<pre hidden id=\"third-party-notices\">" +
                System.Net.WebUtility.HtmlEncode(notices.ToString()) + "</pre>");
            AtomicFile.WriteAllText(dialog.FileName, fullHtml);
            PostMessage(new { type = "toast", message = $"已导出 HTML：{Path.GetFileName(dialog.FileName)}" });
        }
        catch (Exception ex)
        {
            PostMessage(new { type = "toast", message = $"导出 HTML 失败：{ex.Message}" });
        }
    }

    /// <summary>
    /// 仅允许对获准可写的文档保存粘贴图片，校验大小上限、图片魔数与非重解析点，使用随机名 CreateNew 创建。
    /// </summary>
    private void SavePastedImage(string docId, string? base64Data, string requestId)
    {
        try
        {
            if (!TryGetSession(docId, out var session) || _unavailable.Contains(docId) || !session.CanWrite || session.IsBuiltInGuide)
                throw new UnauthorizedAccessException("当前文档不可写。");
            if (string.IsNullOrWhiteSpace(base64Data) || base64Data.Length > 4 * ((MaxPastedImageBytes + 2) / 3))
                throw new InvalidDataException("图片为空或超过 10 MB。");

            var bytes = Convert.FromBase64String(base64Data);
            if (bytes.Length == 0 || bytes.Length > MaxPastedImageBytes)
            {
                throw new InvalidDataException("粘贴图片大小超出 10 MB 限制。");
            }

            var detectedExt = DetectImageExtension(bytes);
            if (detectedExt is null)
            {
                throw new InvalidDataException("不支持或损坏的图片格式。");
            }

            var dir = Path.GetDirectoryName(session.FullPath)!;
            using var documentDirectory = DocumentAccess.PinDirectory(dir);
            DocumentAccess.EnsureNoReparsePoints(session.FullPath);
            var assetsDir = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            using var assetsDirectory = DocumentAccess.PinDirectory(assetsDir);
            DocumentAccess.EnsureWithinDirectory(dir, assetsDir);

            var fileName = $"paste-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.{detectedExt}";
            var fullTarget = Path.Combine(assetsDir, fileName);
            using (var fs = DocumentAccess.CreateNew(fullTarget))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            PostMessage(new
            {
                type = "pastedImageSaved",
                docId,
                requestId,
                relativePath = $"assets/{fileName}"
            });
        }
        catch (Exception ex)
        {
            PostMessage(new { type = "pastedImageFailed", docId, requestId, message = $"保存粘贴图片失败：{ex.Message}" });
        }
    }

    private static string? DetectImageExtension(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b.AsSpan(1, 7).SequenceEqual("PNG\r\n\u001a\n"u8)) return "png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpg";
        if (b.AsSpan().StartsWith("GIF87a"u8) || b.AsSpan().StartsWith("GIF89a"u8)) return "gif";
        if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 &&
            b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return "webp";
        return null;
    }

    private void ApplyAutoFitWindowSize(int contentCssWidth, int contentCssHeight)
    {
        var area = Screen.FromControl(this).WorkingArea;
        var bounds = WindowPlacement.AutoFit(area, DeviceDpi, MinimumSize, Bounds, ClientSize,
            new Size(contentCssWidth, contentCssHeight));
        FitToScreen(bounds, DeviceDpi, area);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    private void RestoreWindowBounds()
    {
        var saved = Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == _settings.WindowMonitor);
        var area = (saved ?? Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty)).WorkingArea;
        var monitor = MonitorFromPoint(area.Location, 2);
        var dpi = GetDpiForMonitor(monitor, 0, out var x, out _) == 0 && x > 0 ? (int)x : 96;
        int Physical(int logical) => (int)Math.Round(logical * (dpi / 96.0));
        var width = Math.Min(area.Width, Physical(_settings.WindowWidth));
        var height = Math.Min(area.Height, Physical(_settings.WindowHeight));
        var left = saved == null ? (area.Width - width) / 2 : Physical(_settings.WindowOffsetX);
        var top = saved == null ? (area.Height - height) / 2 : Physical(_settings.WindowOffsetY);
        FitToScreen(new Rectangle(area.Left + left, area.Top + top, width, height), dpi, area);
    }

    private void FitToScreen(Rectangle bounds, int dpi, Rectangle? target = null)
    {
        var area = target ?? Screen.FromRectangle(bounds).WorkingArea;
        MinimumSize = WindowPlacement.Minimum(area, dpi);
        if (WindowState != FormWindowState.Normal) return;
        Bounds = WindowPlacement.Constrain(bounds, area, MinimumSize);
    }

    private void SaveWindowBounds()
    {
        if (WindowState == FormWindowState.Minimized) return;
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        var screen = Screen.FromRectangle(bounds);
        int Logical(int physical) => (int)Math.Round(physical * 96.0 / DeviceDpi);
        _settings.WindowMonitor = screen.DeviceName;
        _settings.WindowOffsetX = Logical(bounds.Left - screen.WorkingArea.Left);
        _settings.WindowOffsetY = Logical(bounds.Top - screen.WorkingArea.Top);
        _settings.WindowWidth = Logical(bounds.Width);
        _settings.WindowHeight = Logical(bounds.Height);
        _settings.WindowMaximized = WindowState == FormWindowState.Maximized;
        _settings.Save();
    }

    private void MainForm_DragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
        }
    }

    private void MainForm_DragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var f in files)
            {
                QueueOpen(f);
            }
        }
    }

    private static void OpenExternalUrl(string? url)
    {
        if (!DocumentAccess.IsExternalUrl(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(new Uri(url!).AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // 忽略无法打开的链接
        }
    }

    private void CleanupResources()
    {
        _ipcBridge.Dispose();
        foreach (var id in _sessions.Keys.ToArray()) CloseAuthorizedDocument(id);
        _authorizedOpenTokens.Clear();

        _trayIcon.Visible = false;
        _trayIcon.ContextMenuStrip = null;
        _trayMenu.Dispose();
        _trayIcon.Dispose();
        _appIcon.Dispose();
        DismissLoadingOverlay();
    }
}
