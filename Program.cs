using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MarkIn;

/// <summary>
/// MarkIn 程序入口：优先执行零依赖的单实例检测与管道转发，实现双击 .md 极速热唤起。
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var startInBackground = false;
        var initialFiles = new List<string>();

        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (raw.Equals("--background", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("--tray", StringComparison.OrdinalIgnoreCase))
            {
                startInBackground = true;
                continue;
            }

            try
            {
                var fullPath = Path.GetFullPath(raw.Trim('"'));
                initialFiles.Add(fullPath);
            }
            catch
            {
                // 忽略无效路径参数
            }
        }

        // 在加载任何 WinForms/GDI+ 程序集之前先检查单实例：已有常驻实例时直接管道转发并秒退
        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceBridge.MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            if (!SingleInstanceBridge.SendToRunningInstance(initialFiles))
                MessageBox.Show("未收到运行中实例的接收确认，请稍后重试。", "MarkIn", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            MessageBox.Show(
                $"程序发生未处理的异常：\n{e.Exception.Message}",
                "MarkIn",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        using var mainForm = new MainForm(initialFiles, startInBackground && initialFiles.Count == 0);
        Application.Run(mainForm);
    }
}
