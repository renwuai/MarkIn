using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace MarkIn;

/// <summary>
/// 应用设置持久化，以及开机静默自启、用户态 .md 文件关联管理。
/// </summary>
internal sealed class AppSettings
{
    private static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "MarkIn");

    private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");

    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "MarkIn";
    private const string ProgId = "MarkIn.MarkdownFile";
    private const int ShcneAssocChanged = 0x08000000;

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    public string Theme { get; set; } = "system"; // system | light | dark
    public int ZoomPercent { get; set; } = 100;
    public bool ShowToc { get; set; } = true;
    public bool SmoothTocScroll { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = false;
    public bool ShowTrayIcon { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoReload { get; set; } = true;
    public bool AutoFitWindow { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public string? LastUpdateCheckUtc { get; set; }
    public string ContentWidth { get; set; } = "standard"; // cozy | standard | wide | full
    public string ReadingPreset { get; set; } = "github"; // github | juejin | vuepress | smartblue | channing-cyan
    public string? WindowMonitor { get; set; }
    public int WindowOffsetX { get; set; }
    public int WindowOffsetY { get; set; }
    public int WindowWidth { get; set; } = 1120;
    public int WindowHeight { get; set; } = 760;
    public bool WindowMaximized { get; set; } = false;
    public List<string> RecentFiles { get; set; } = new();

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded is not null)
                {
                    loaded.ZoomPercent = Math.Clamp(loaded.ZoomPercent, 60, 200);
                    loaded.RecentFiles = loaded.RecentFiles
                        .Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p) && !p.Contains('\0'))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(15)
                        .ToList();
                    return loaded;
                }
            }
        }
        catch
        {
            // 配置文件损坏时回退默认值
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            AtomicFile.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // 忽略磁盘写入异常
        }
    }

    public void AddRecentFile(string filePath)
    {
        RecentFiles.RemoveAll(p => p.Equals(filePath, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, filePath);
        if (RecentFiles.Count > 15)
        {
            RecentFiles.RemoveRange(15, RecentFiles.Count - 15);
        }

        Save();
    }

    /// <summary>
    /// 检查是否已开启开机静默自启。
    /// </summary>
    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            var value = key?.GetValue(RunValueName) as string;
            return Environment.ProcessPath is string path &&
                string.Equals(value, $"\"{path}\" --background", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 设置开机自启（以 --background 参数启动，静默驻留托盘）。
    /// </summary>
    public static void SetAutoStart(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath);

        if (enabled)
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                key.SetValue(RunValueName, $"\"{exePath}\" --background");
            }
        }
        else
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// 检查当前用户态是否已将 .md 注册到 MarkIn。
    /// </summary>
    public static bool IsMarkdownAssociated()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath)) return false;
            using var command = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command");
            if (!string.Equals(command?.GetValue(null) as string, $"\"{exePath}\" \"%1\"", StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (var ext in new[] { ".md", ".markdown" })
            {
                using var openWith = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids");
                if (openWith?.GetValueNames().Contains(ProgId, StringComparer.OrdinalIgnoreCase) != true) return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 在当前用户态（无需管理员权限）注册或取消 .md / .markdown 的打开方式，保留用户的默认程序。
    /// </summary>
    public static void SetMarkdownAssociation(bool enabled)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return;
        }

        if (enabled)
        {
            using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
            {
                progKey.SetValue(null, "Markdown 文档 (MarkIn)");
            }

            using (var iconKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}\DefaultIcon"))
            {
                iconKey.SetValue(null, $"\"{exePath}\",0");
            }

            using (var cmdKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}\shell\open\command"))
            {
                cmdKey.SetValue(null, $"\"{exePath}\" \"%1\"");
            }

            foreach (var ext in new[] { ".md", ".markdown" })
            {
                using var openWithKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids");
                openWithKey.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            }
        }
        else
        {
            foreach (var ext in new[] { ".md", ".markdown" })
            {
                using var extKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}", writable: true);
                if (extKey is not null && string.Equals(extKey.GetValue(null) as string, ProgId, StringComparison.OrdinalIgnoreCase))
                {
                    extKey.DeleteValue(string.Empty, throwOnMissingValue: false);
                }

                using var openWithKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", writable: true);
                openWithKey?.DeleteValue(ProgId, throwOnMissingValue: false);
            }

            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProgId}", throwOnMissingSubKey: false);
        }

        // 注册和取消注册都要让资源管理器重新读取图标和打开方式。
        SHChangeNotify(ShcneAssocChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }
}
