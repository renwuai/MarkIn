using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MarkIn;

/// <summary>
/// 冷启动带文件打开时的原生首帧加载遮罩：在 WebView2 初始化及首篇文档渲染完成前
/// 立即展示与深浅色主题一致的加载视图，消除纯色空窗与启动页闪现。
/// </summary>
internal sealed class NativeLoadingOverlay : Panel
{
    private readonly Bitmap _iconBitmap;
    private readonly System.Windows.Forms.Timer _animTimer;
    private bool _darkMode;
    private string _fileName = string.Empty;
    private float _phase;

    public NativeLoadingOverlay(Icon appIcon, bool darkMode, string? fileName)
    {
        DoubleBuffered = true;
        Dock = DockStyle.Fill;
        _darkMode = darkMode;
        _fileName = fileName ?? string.Empty;
        _iconBitmap = appIcon.ToBitmap();
        BackColor = darkMode ? Color.FromArgb(20, 22, 26) : Color.White;

        _animTimer = new System.Windows.Forms.Timer { Interval = 24 };
        _animTimer.Tick += (_, _) =>
        {
            _phase = (_phase + 0.045f) % (float)(Math.PI * 2);
            Invalidate();
        };
        _animTimer.Start();
    }

    public void UpdateTheme(bool darkMode)
    {
        _darkMode = darkMode;
        BackColor = darkMode ? Color.FromArgb(20, 22, 26) : Color.White;
        Invalidate();
    }

    public void SetFileName(string? fileName)
    {
        _fileName = fileName ?? string.Empty;
        Invalidate();
    }

    public void Dismiss()
    {
        _animTimer.Stop();
        Visible = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var scale = DeviceDpi / 96f;
        float S(float v) => v * scale;

        var bg = _darkMode ? Color.FromArgb(20, 22, 26) : Color.White;
        var textPrimary = _darkMode ? Color.FromArgb(230, 237, 243) : Color.FromArgb(31, 35, 40);
        var textMuted = _darkMode ? Color.FromArgb(139, 148, 158) : Color.FromArgb(101, 109, 118);
        var trackColor = _darkMode ? Color.FromArgb(38, 43, 52) : Color.FromArgb(232, 236, 242);
        var accent = _darkMode ? Color.FromArgb(96, 165, 250) : Color.FromArgb(79, 70, 229);
        var skelBase = _darkMode ? Color.FromArgb(28, 32, 39) : Color.FromArgb(241, 244, 248);

        g.Clear(bg);

        var cx = Width / 2f;
        var cy = Height / 2f - S(26);

        // 1. 柔和呼吸光晕 + MarkIn 图标
        var pulse = (float)(0.5 + 0.5 * Math.Sin(_phase));
        var haloSize = S(68 + pulse * 6);
        using (var haloBrush = new SolidBrush(Color.FromArgb(_darkMode ? 24 : 18, accent)))
        {
            g.FillEllipse(haloBrush, cx - haloSize / 2f, cy - S(72) - haloSize / 2f, haloSize, haloSize);
        }

        var iconSize = S(44);
        g.DrawImage(_iconBitmap, cx - iconSize / 2f, cy - S(72) - iconSize / 2f, iconSize, iconSize);

        // 2. 标题与文件名
        var title = string.IsNullOrWhiteSpace(_fileName) ? "正在打开文档…" : $"正在打开 {_fileName}";
        using (var titleFont = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold, GraphicsUnit.Point))
        using (var subFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point))
        using (var titleBrush = new SolidBrush(textPrimary))
        using (var subBrush = new SolidBrush(textMuted))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            var maxW = Math.Max(S(240), Width - S(80));
            g.DrawString(title, titleFont, titleBrush, new RectangleF(cx - maxW / 2f, cy - S(26), maxW, S(24)), sf);
            g.DrawString("瞬阅 MarkIn · 正在准备阅读排版", subFont, subBrush, new RectangleF(cx - maxW / 2f, cy + S(2), maxW, S(20)), sf);
        }

        // 3. 精致圆角流动进度条
        var barW = S(180);
        var barH = S(4);
        var barX = cx - barW / 2f;
        var barY = cy + S(32);
        FillRoundedRect(g, trackColor, barX, barY, barW, barH, barH / 2f);

        var thumbW = barW * 0.36f;
        var progress = (float)(0.5 - 0.5 * Math.Cos(_phase));
        var thumbX = barX + (barW - thumbW) * progress;
        FillRoundedRect(g, accent, thumbX, barY, thumbW, barH, barH / 2f);

        // 4. 下方极简文档骨架轮廓，与前端骨架屏自然呼应
        var skelW = Math.Min(S(360), Width - S(96));
        if (skelW > S(140))
        {
            var sx = cx - skelW / 2f;
            var sy = barY + S(32);
            var alpha = (int)(160 + pulse * 65);
            var skelColor = Color.FromArgb(alpha, skelBase.R, skelBase.G, skelBase.B);
            FillRoundedRect(g, skelColor, sx, sy, skelW * 0.48f, S(12), S(6));
            FillRoundedRect(g, skelColor, sx, sy + S(24), skelW, S(8), S(4));
            FillRoundedRect(g, skelColor, sx, sy + S(40), skelW * 0.86f, S(8), S(4));
            FillRoundedRect(g, skelColor, sx, sy + S(56), skelW * 0.64f, S(8), S(4));
        }
    }

    private static void FillRoundedRect(Graphics g, Color color, float x, float y, float w, float h, float r)
    {
        var d = Math.Min(r * 2f, Math.Min(w, h));
        using var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer.Stop();
            _animTimer.Dispose();
            _iconBitmap.Dispose();
        }
        base.Dispose(disposing);
    }
}
