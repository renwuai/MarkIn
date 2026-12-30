using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MarkIn;

/// <summary>
/// 基于 GitHub Releases 的轻量更新检查与 SHA-256 校验安全自更新模块。
/// </summary>
internal static class GitHubUpdater
{
    public const string RepoOwner = "renwuai";
    public const string RepoName = "MarkIn";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    private const string LatestApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    private const long MaxZipBytes = 200L * 1024 * 1024;
    private const long MaxChecksumsBytes = 1024 * 1024;

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"MarkIn/{GetCurrentVersionString()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public sealed record ReleaseInfo(
        string TagName,
        Version Version,
        string HtmlUrl,
        string ReleaseNotes,
        string? ZipAssetName,
        string? ZipDownloadUrl,
        string? ChecksumsDownloadUrl);

    public enum CheckStatus
    {
        UpToDate,
        UpdateAvailable,
        NoReleaseYet,
        Failed
    }

    public sealed record CheckResult(
        CheckStatus Status,
        string CurrentVersion,
        ReleaseInfo? Release = null,
        string? ErrorMessage = null);

    public static Version GetCurrentVersion()
    {
        var v = typeof(GitHubUpdater).Assembly.GetName().Version;
        return v is null ? new Version(0, 2, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static string GetCurrentVersionString()
    {
        var v = GetCurrentVersion();
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim();
        if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase)) clean = clean[1..];
        var dashIdx = clean.IndexOfAny(new[] { '-', '+' });
        if (dashIdx > 0) clean = clean[..dashIdx];
        if (!Version.TryParse(clean, out var parsed)) return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        return true;
    }

    public static bool IsAllowedGitHubUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        var host = uri.Host.ToLowerInvariant();
        return host is "github.com" or "api.github.com" or "objects.githubusercontent.com" or "release-assets.githubusercontent.com"
            || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }

    /// <summary>
    /// 请求 GitHub Releases API 查询最新版本。
    /// </summary>
    public static async Task<CheckResult> CheckLatestAsync(CancellationToken ct = default)
    {
        var current = GetCurrentVersion();
        var currentStr = GetCurrentVersionString();
        try
        {
            using var resp = await Http.GetAsync(LatestApiUrl, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new CheckResult(CheckStatus.NoReleaseYet, currentStr);
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new CheckResult(CheckStatus.Failed, currentStr, ErrorMessage: $"GitHub 返回状态码 {(int)resp.StatusCode}");
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
            if (!TryParseVersion(tag, out var latestVer))
            {
                return new CheckResult(CheckStatus.Failed, currentStr, ErrorMessage: $"无法识别最新版本号：{tag}");
            }

            var htmlUrl = root.TryGetProperty("html_url", out var urlProp) && IsAllowedGitHubUrl(urlProp.GetString())
                ? urlProp.GetString()!
                : ReleasesPageUrl;
            var body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? string.Empty : string.Empty;

            string? zipName = null;
            string? zipUrl = null;
            string? sumUrl = null;

            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? string.Empty : string.Empty;
                    var dl = asset.TryGetProperty("browser_download_url", out var dProp) ? dProp.GetString() : null;
                    if (!IsAllowedGitHubUrl(dl)) continue;

                    if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        sumUrl = dl;
                    }
                    else if (name.StartsWith("MarkIn-", StringComparison.OrdinalIgnoreCase) &&
                             name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                    {
                        zipName = name;
                        zipUrl = dl;
                    }
                }
            }

            var info = new ReleaseInfo(tag, latestVer, htmlUrl, body, zipName, zipUrl, sumUrl);
            if (latestVer > current)
            {
                return new CheckResult(CheckStatus.UpdateAvailable, currentStr, info);
            }

            return new CheckResult(CheckStatus.UpToDate, currentStr, info);
        }
        catch (OperationCanceledException)
        {
            return new CheckResult(CheckStatus.Failed, currentStr, ErrorMessage: "连接 GitHub 超时，请稍后重试。");
        }
        catch (Exception ex)
        {
            return new CheckResult(CheckStatus.Failed, currentStr, ErrorMessage: ex.Message);
        }
    }

    /// <summary>
    /// 下载便携包 ZIP 与 SHA256SUMS.txt，强制校验 SHA-256 并安全解压，生成外部自替换脚本。
    /// </summary>
    public static async Task<string> DownloadAndPrepareUpdateAsync(
        ReleaseInfo release,
        IProgress<(string Message, int Percent)>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(release.ZipAssetName) ||
            !IsAllowedGitHubUrl(release.ZipDownloadUrl) ||
            !IsAllowedGitHubUrl(release.ChecksumsDownloadUrl))
        {
            throw new InvalidOperationException("该版本未提供完整的可校验便携包资产（需要 win-x64.zip 与 SHA256SUMS.txt），请前往 GitHub 页面手动下载。");
        }

        var installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var currentExe = Environment.ProcessPath ?? Path.Combine(installDir, "MarkIn.exe");
        if (!CanWriteToDirectory(installDir))
        {
            throw new UnauthorizedAccessException($"当前程序目录无写入权限（{installDir}），请前往 GitHub 页面手动下载覆盖。");
        }

        var workRoot = Path.Combine(Path.GetTempPath(), $"MarkIn-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workRoot);

        try
        {
            progress?.Report(("正在获取校验清单 SHA256SUMS.txt…", 5));
            var sumsText = await DownloadTextAsync(release.ChecksumsDownloadUrl!, MaxChecksumsBytes, ct);
            var expectedHash = ParseExpectedSha256(sumsText, release.ZipAssetName!);
            if (expectedHash is null)
            {
                throw new InvalidDataException($"SHA256SUMS.txt 中未找到 {release.ZipAssetName} 的校验值，已中止更新。");
            }

            var zipPath = Path.Combine(workRoot, release.ZipAssetName!);
            progress?.Report(($"正在下载 {release.ZipAssetName}…", 10));
            await DownloadFileAsync(release.ZipDownloadUrl!, zipPath, MaxZipBytes, pct =>
            {
                progress?.Report(($"正在下载 {release.ZipAssetName}（{pct}%）…", 10 + (int)(pct * 0.7)));
            }, ct);

            progress?.Report(("正在校验 SHA-256 文件完整性…", 85));
            var actualHash = ComputeFileSha256(zipPath);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("安装包 SHA-256 校验失败，文件可能已损坏或被篡改，已中止更新。");
            }

            progress?.Report(("正在安全解压新版本…", 92));
            var extractDir = Path.Combine(workRoot, "extracted");
            ExtractZipSafely(zipPath, extractDir);

            var extractedExe = Path.Combine(extractDir, "MarkIn.exe");
            if (!File.Exists(extractedExe))
            {
                throw new InvalidDataException("解压后的更新包缺少 MarkIn.exe，已中止更新。");
            }

            progress?.Report(("正在准备自动替换并重启…", 98));
            var scriptPath = Path.Combine(workRoot, "apply-update.ps1");
            WriteUpdaterScript(scriptPath, Environment.ProcessId, extractDir, installDir, currentExe, workRoot);
            return scriptPath;
        }
        catch
        {
            try { Directory.Delete(workRoot, recursive: true); } catch { /* 忽略临时目录清理失败 */ }
            throw;
        }
    }

    public static void LaunchUpdaterScript(string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    /// <summary>
    /// 展示发现新版本的交互弹窗，支持查看更新日志、一键下载校验安装或打开 GitHub 页面。
    /// </summary>
    public static void ShowUpdateDialog(IWin32Window owner, Icon icon, ReleaseInfo release, Action<string> onReadyToInstall)
    {
        using var dialog = new Form
        {
            Text = "发现新版本 - MarkIn",
            Icon = icon,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96),
            ClientSize = new Size(520, 360),
            Padding = new Padding(16)
        };

        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 46,
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
            Text = $"瞬阅 MarkIn 发现新版本 {release.TagName}\n当前版本：v{GetCurrentVersionString()}"
        };

        var notesBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            Text = string.IsNullOrWhiteSpace(release.ReleaseNotes)
                ? "此版本暂无详细更新说明。"
                : release.ReleaseNotes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine)
        };

        var statusLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 22,
            Text = string.Empty,
            Visible = false
        };

        var progressBar = new ProgressBar
        {
            Dock = DockStyle.Bottom,
            Height = 14,
            Minimum = 0,
            Maximum = 100,
            Visible = false
        };

        var btnInstall = new Button
        {
            Text = "立即更新",
            Width = 104,
            Height = 32,
            Enabled = !string.IsNullOrWhiteSpace(release.ZipDownloadUrl) && !string.IsNullOrWhiteSpace(release.ChecksumsDownloadUrl)
        };
        var btnOpenPage = new Button { Text = "前往 GitHub", Width = 108, Height = 32 };
        var btnLater = new Button { Text = "稍后提醒", Width = 92, Height = 32, DialogResult = DialogResult.Cancel };

        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 44,
            Padding = new Padding(0, 10, 0, 0)
        };
        btnPanel.Controls.Add(btnLater);
        btnPanel.Controls.Add(btnOpenPage);
        btnPanel.Controls.Add(btnInstall);

        dialog.Controls.Add(notesBox);
        dialog.Controls.Add(header);
        dialog.Controls.Add(statusLabel);
        dialog.Controls.Add(progressBar);
        dialog.Controls.Add(btnPanel);
        dialog.CancelButton = btnLater;

        CancellationTokenSource? cts = null;
        string? preparedScript = null;

        btnOpenPage.Click += (_, _) =>
        {
            if (IsAllowedGitHubUrl(release.HtmlUrl))
            {
                try { Process.Start(new ProcessStartInfo(release.HtmlUrl) { UseShellExecute = true }); } catch { }
            }
        };

        btnInstall.Click += async (_, _) =>
        {
            btnInstall.Enabled = false;
            btnOpenPage.Enabled = false;
            btnLater.Text = "取消";
            statusLabel.Visible = true;
            progressBar.Visible = true;
            cts = new CancellationTokenSource();

            var progress = new Progress<(string Message, int Percent)>(p =>
            {
                if (dialog.IsDisposed) return;
                statusLabel.Text = p.Message;
                progressBar.Value = Math.Clamp(p.Percent, 0, 100);
            });

            try
            {
                preparedScript = await DownloadAndPrepareUpdateAsync(release, progress, cts.Token);
                dialog.DialogResult = DialogResult.OK;
                dialog.Close();
            }
            catch (OperationCanceledException)
            {
                if (!dialog.IsDisposed)
                {
                    statusLabel.Text = "已取消更新下载。";
                    btnInstall.Enabled = true;
                    btnOpenPage.Enabled = true;
                    btnLater.Text = "关闭";
                }
            }
            catch (Exception ex)
            {
                if (!dialog.IsDisposed)
                {
                    statusLabel.Text = "更新失败，可点击「前往 GitHub」手动下载。";
                    btnInstall.Enabled = true;
                    btnOpenPage.Enabled = true;
                    btnLater.Text = "关闭";
                    MessageBox.Show(dialog, $"自动更新失败：\n{ex.Message}", "更新失败 - MarkIn",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                cts?.Dispose();
                cts = null;
            }
        };

        dialog.FormClosing += (_, _) => cts?.Cancel();

        if (dialog.ShowDialog(owner) == DialogResult.OK && !string.IsNullOrWhiteSpace(preparedScript))
        {
            onReadyToInstall(preparedScript);
        }
    }

    private static bool CanWriteToDirectory(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".update-write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string> DownloadTextAsync(string url, long maxBytes, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is long len && len > maxBytes)
            throw new InvalidDataException("校验文件超出大小限制。");
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new InvalidDataException("校验文件超出大小限制。");
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task DownloadFileAsync(string url, string targetPath, long maxBytes, Action<int> onPercent, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var contentLength = resp.Content.Headers.ContentLength;
        if (contentLength is long len && len > maxBytes)
            throw new InvalidDataException("安装包超出允许的最大体积限制。");

        await using var input = await resp.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long total = 0;
        int lastPct = -1;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new InvalidDataException("安装包超出允许的最大体积限制。");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            if (contentLength is > 0)
            {
                var pct = (int)Math.Clamp(total * 100 / contentLength.Value, 0, 100);
                if (pct != lastPct)
                {
                    lastPct = pct;
                    onPercent(pct);
                }
            }
        }
        await output.FlushAsync(ct);
    }

    internal static string? ParseExpectedSha256(string sumsText, string fileName)
    {
        var lines = sumsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in lines)
        {
            var m = Regex.Match(raw.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (!m.Success) continue;
            var name = m.Groups[2].Value.Trim();
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return m.Groups[1].Value.ToLowerInvariant();
            }
        }
        return null;
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        var fullDest = Path.GetFullPath(destinationDir);
        if (!fullDest.EndsWith(Path.DirectorySeparatorChar)) fullDest += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(fullDest, entry.FullName));
            if (!target.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"更新包包含不安全的路径条目：{entry.FullName}");
            }
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(target);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
        }
    }

    private static void WriteUpdaterScript(
        string scriptPath,
        int processId,
        string sourceDir,
        string targetDir,
        string restartExe,
        string workRoot)
    {
        static string Esc(string s) => s.Replace("'", "''");
        var script = $@"$ErrorActionPreference = 'Stop'
$pidToWait = {processId}
$src = '{Esc(sourceDir)}'
$dst = '{Esc(targetDir)}'
$exe = '{Esc(restartExe)}'
$work = '{Esc(workRoot)}'
$backup = Join-Path $work 'backup'

# 等待主进程完全退出（最长 30 秒）
for ($i = 0; $i -lt 150; $i++) {{
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 200
}}
Start-Sleep -Milliseconds 300

try {{
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    Get-ChildItem -LiteralPath $dst -Force | ForEach-Object {{
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $backup $_.Name) -Recurse -Force
    }}
    # 清理旧版本程序目录中的 DLL/EXE 及语言包目录，避免从自包含版升级到瘦身版时残留 hostfxr.dll
    Get-ChildItem -LiteralPath $dst -Filter '*.dll' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    Get-ChildItem -LiteralPath $dst -Filter '*.exe' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    foreach ($langDir in @('zh-Hans', 'zh-Hant')) {{
        $lp = Join-Path $dst $langDir
        if (Test-Path -LiteralPath $lp) {{ Remove-Item -LiteralPath $lp -Recurse -Force -ErrorAction SilentlyContinue }}
    }}
    Get-ChildItem -LiteralPath $src -Force | ForEach-Object {{
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $dst $_.Name) -Recurse -Force
    }}
}} catch {{
    # 替换失败时尽力从备份回滚
    if (Test-Path -LiteralPath $backup) {{
        Get-ChildItem -LiteralPath $backup -Force | ForEach-Object {{
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $dst $_.Name) -Recurse -Force -ErrorAction SilentlyContinue
        }}
    }}
}} finally {{
    if (Test-Path -LiteralPath $exe) {{
        Start-Process -FilePath $exe
    }}
    Start-Sleep -Seconds 2
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}}
";
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
