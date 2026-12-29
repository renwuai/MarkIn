using System.Drawing;
using System.Reflection;

namespace MarkIn;

/// <summary>
/// 加载内嵌的多分辨率 MarkIn.ico 品牌图标，统一用于窗口、任务栏与系统托盘。
/// </summary>
internal static class AppIconFactory
{
    public static Icon CreateAppIcon(int size = 64)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("MarkIn.MarkIn.ico");
        if (stream is not null)
        {
            using var raw = new Icon(stream, size, size);
            return (Icon)raw.Clone();
        }

        return (Icon)SystemIcons.Application.Clone();
    }
}
