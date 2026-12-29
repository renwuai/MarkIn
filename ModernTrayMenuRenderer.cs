using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MarkIn;

/// <summary>
/// 现代 Windows 11 风格托盘右键菜单渲染器：圆角窗口、暗黑/亮色自适应、柔和悬停高亮与自绘勾选标记。
/// </summary>
internal sealed class ModernTrayMenuRenderer : ToolStripProfessionalRenderer
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static readonly Font MenuFont = new("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
    private bool _dark;

    public ModernTrayMenuRenderer(bool isDark)
    {
        _dark = isDark;
        RoundedEdges = false;
    }

    public void SetDarkMode(bool isDark)
    {
        _dark = isDark;
    }

    /// <summary>
    /// 为 ContextMenuStrip 启用 Windows 11 原生圆角与统一样式。
    /// </summary>
    public static void ApplyModernStyle(ContextMenuStrip menu, bool isDark)
    {
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = true;
        menu.Padding = new Padding(6, 6, 6, 6);
        menu.Font = MenuFont;
        menu.BackColor = isDark ? Color.FromArgb(32, 34, 40) : Color.FromArgb(255, 255, 255);
        menu.ForeColor = isDark ? Color.FromArgb(240, 244, 248) : Color.FromArgb(31, 35, 40);

        foreach (ToolStripItem item in menu.Items)
        {
            if (item is ToolStripMenuItem mi)
            {
                mi.ForeColor = menu.ForeColor;
                mi.Padding = new Padding(4, 6, 10, 6);
            }
        }

        if (menu.IsHandleCreated)
        {
            var preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(menu.Handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        var bg = _dark ? Color.FromArgb(32, 34, 40) : Color.FromArgb(255, 255, 255);
        using var brush = new SolidBrush(bg);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // 覆盖默认浅色渐变边距，消除左侧白条
        var bg = _dark ? Color.FromArgb(32, 34, 40) : Color.FromArgb(255, 255, 255);
        using var brush = new SolidBrush(bg);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        // Win11 原生 DWM 圆角自带柔和描边，此处不绘制硬直角边框
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
        {
            return;
        }

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var hover = _dark ? Color.FromArgb(52, 58, 72) : Color.FromArgb(239, 244, 252);
        var rect = new Rectangle(6, 2, e.Item.Width - 12, e.Item.Height - 4);
        using var path = CreateRoundedRect(rect, 6);
        using var brush = new SolidBrush(hover);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = _dark ? Color.FromArgb(240, 244, 248) : Color.FromArgb(31, 35, 40);
        if (!e.Item.Enabled)
        {
            e.TextColor = _dark ? Color.FromArgb(115, 122, 136) : Color.FromArgb(156, 163, 175);
        }

        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        // 严格相对整行高度垂直居中，并落在悬停高亮圆角矩形内部
        var accent = _dark ? Color.FromArgb(96, 165, 250) : Color.FromArgb(37, 99, 235);
        var itemHeight = e.Item.Height;
        var checkSize = Math.Clamp((int)Math.Round(itemHeight * 0.42), 12, 18);
        var x = 14f;
        var y = (itemHeight - checkSize) / 2f;

        using var pen = new Pen(accent, Math.Max(2f, checkSize * 0.16f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        e.Graphics.DrawLines(pen, new[]
        {
            new PointF(x + checkSize * 0.12f, y + checkSize * 0.52f),
            new PointF(x + checkSize * 0.42f, y + checkSize * 0.80f),
            new PointF(x + checkSize * 0.90f, y + checkSize * 0.22f)
        });
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var line = _dark ? Color.FromArgb(52, 56, 66) : Color.FromArgb(229, 231, 235);
        var y = e.Item.Height / 2;
        using var pen = new Pen(line, 1f);
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle rect, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
