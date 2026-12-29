using System;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MarkIn;

internal sealed partial class MainForm
{
    private static string[]? ReadDirtyNames(JsonElement root)
    {
        if (!root.TryGetProperty("dirtyNames", out var names) || names.ValueKind != JsonValueKind.Array)
            return null;
        return names.EnumerateArray().Select(x => x.GetString() ?? "未命名文档").ToArray();
    }

    private void RequestExitApplication()
    {
        if (_isExiting || _exitId != null || IsDisposed) return;
        if (!_isWebReady)
        {
            if (_sessions.Count == 0 && _dirtyDocNames.Length == 0 && _pendingSaves == 0) ForceExitNow();
            return;
        }

        // 最后一次输入通知可能尚未到达。每次都等待页面冻结编辑并核对当前草稿。
        var id = _exitId = Guid.NewGuid().ToString("N");
        PostMessage(new { type = "prepareExit", exitId = id });
        _ = WatchExitTimeoutAsync(id);
    }

    private async Task WatchExitTimeoutAsync(string id)
    {
        await Task.Delay(TimeSpan.FromMinutes(2));
        if (!_isExiting && _exitId == id)
        {
            CancelExit();
            PostMessage(new { type = "toast", message = "等待保存确认超时，已取消退出。" });
        }
    }

    private void CancelExit()
    {
        var id = _exitId;
        _exitId = null;
        _isSavingBeforeExit = false;
        _pendingUpdateScript = null;
        PostMessage(new { type = "cancelExit", exitId = id });
        DrainPendingFiles();
    }

    private void HandleExitReply(JsonElement root, bool saved)
    {
        if (_exitId is not { } id || !root.TryGetProperty("exitId", out var reply) || reply.GetString() != id) return;
        var names = ReadDirtyNames(root);
        var ok = saved
            ? _isSavingBeforeExit && root.TryGetProperty("allSaved", out var success) && success.ValueKind == JsonValueKind.True
            : !_isSavingBeforeExit && root.TryGetProperty("busy", out var busy) && busy.ValueKind == JsonValueKind.False;

        if (!ok || names == null || _pendingSaves != 0 || _pdfBusy || (saved && (names.Length > 0 || _dirtyDocNames.Length > 0)))
        {
            CancelExit();
            return;
        }

        _dirtyDocNames = names;
        // 离开 WebMessageReceived 后再弹窗或关闭 WebView2。
        BeginInvoke(() =>
        {
            if (_exitId != id || _isExiting) return;
            if (_pendingSaves != 0 || !_dirtyDocNames.SequenceEqual(names))
            {
                CancelExit();
                return;
            }
            if (names.Length == 0)
            {
                ForceExitNow();
                return;
            }
            ShowAndActivate();
            var answer = ConfirmExit(names);
            if (_exitId != id) return;
            if (answer == DialogResult.Cancel || _pendingSaves != 0 || !_dirtyDocNames.SequenceEqual(names))
            {
                CancelExit();
                return;
            }
            if (answer == DialogResult.No)
            {
                ForceExitNow();
                return;
            }
            _isSavingBeforeExit = true;
            PostMessage(new { type = "saveAllForExit", exitId = id });
        });
    }

    private DialogResult ConfirmExit(string[] paths)
    {
        // 保留所有路径，长路径和超过一屏的文档都可滚动核对。默认焦点放在取消上。
        using var dialog = new Form
        {
            Text = "未保存的修改 - MarkIn", StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false,
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96),
            ClientSize = new Size(580, 260), MinimumSize = new Size(400, 190), Padding = new Padding(12)
        };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
            Padding = new Padding(0, 8, 0, 0)
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(new Button { Text = "放弃修改并退出", DialogResult = DialogResult.No, AutoSize = true });
        buttons.Controls.Add(new Button { Text = "全部保存并退出", DialogResult = DialogResult.Yes, AutoSize = true });
        dialog.Controls.Add(new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false,
            ScrollBars = ScrollBars.Both, Lines = paths
        });
        dialog.Controls.Add(new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 8),
            Text = $"有 {paths.Length} 份文档尚未保存。退出前请核对文件路径。"
        });
        dialog.Controls.Add(buttons);
        dialog.CancelButton = cancel;
        dialog.ActiveControl = cancel;
        return dialog.ShowDialog(this);
    }
}
