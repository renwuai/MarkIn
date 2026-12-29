using System;
using System.Drawing;

namespace MarkIn;

/// <summary>所有尺寸和坐标均以目标显示器的物理像素计算。</summary>
internal static class WindowPlacement
{
    public static Size Minimum(Rectangle area, int dpi) =>
        new(Math.Min(area.Width, 540 * dpi / 96), Math.Min(area.Height, 380 * dpi / 96));

    public static Rectangle AutoFit(Rectangle area, int dpi, Size minimum, Rectangle current, Size client, Size contentCss)
    {
        var scale = dpi / 96.0;
        var scaled = Minimum(area, dpi);
        // 窗体的实际最小尺寸优先于留白比例，但不能大于可用工作区。
        int Dimension(int content, int frame, int min, int available, int preferred, double fraction)
        {
            var max = Math.Clamp((int)Math.Round(available * fraction), Math.Min(min, available), available);
            var lower = Math.Min(max, Math.Max(min, (int)Math.Round(preferred * scale)));
            return (int)Math.Clamp(Math.Round(content * scale) + frame, lower, max);
        }

        var width = Dimension(contentCss.Width, current.Width - client.Width, Math.Max(minimum.Width, scaled.Width), area.Width, 700, 0.84);
        var height = Dimension(contentCss.Height, current.Height - client.Height, Math.Max(minimum.Height, scaled.Height), area.Height, 480, 0.86);
        return new Rectangle(current.Left + (current.Width - width) / 2, current.Top + (current.Height - height) / 2,
            width, height);
    }

    public static Rectangle Constrain(Rectangle bounds, Rectangle area, Size minimum)
    {
        var width = Math.Clamp(bounds.Width, minimum.Width, area.Width);
        var height = Math.Clamp(bounds.Height, minimum.Height, area.Height);
        return new Rectangle(Math.Clamp(bounds.Left, area.Left, area.Right - width),
            Math.Clamp(bounds.Top, area.Top, area.Bottom - height), width, height);
    }
}
