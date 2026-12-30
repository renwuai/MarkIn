using MarkIn;
using System.Drawing;
using System.Text.Json;

var total = 0;
void Check(bool pass, string scenario)
{
    if (!pass) throw new InvalidOperationException(scenario);
    total++;
}

// JSON 语法正确也可能无法解码正文。解析层须能返回错误，供宿主回传同序号的 saveFailed。
BrowserPolicy.SavePayload? Parse(string json)
{
    using var doc = JsonDocument.Parse(json);
    var payload = BrowserPolicy.ReadSavePayload(doc.RootElement, out var error);
    if (payload == null && string.IsNullOrWhiteSpace(error)) throw new InvalidOperationException("缺少保存失败原因");
    return payload;
}
foreach (var json in new[]
{
    """{"diskHash":"v1","content":"\uD800"}""",
    """{"diskHash":"v1","content":"\uDC00"}""",
    """{"diskHash":"v1","content":false}""",
    """{"diskHash":"v1"}""",
    """{"diskHash":42,"content":"正文"}""",
    """{"content":"正文"}""",
    """{"diskHash":"v1","content":"正文","forceOverwrite":true}""",
    """{"diskHash":"v1","content":"正文","forceOverwrite":true,"conflictHash":"\uDFFF"}"""
})
    Check(Parse(json) == null, "应拒绝无效的保存请求 " + json);
Check(Parse("""{"diskHash":"v1","content":""}""") == new BrowserPolicy.SavePayload("", "v1", null), "允许保存空文档");
Check(Parse("""{"diskHash":"v1","content":"\uD83D\uDE00","forceOverwrite":true,"conflictHash":"v2"}""") ==
    new BrowserPolicy.SavePayload("😀", "v1", "v2"), "有效代理对和已确认的版本完整传递");

BrowserPolicy.PaletteRequest? ParsePalette(string json)
{
    using var doc = JsonDocument.Parse(json);
    return BrowserPolicy.ReadPaletteRequest(doc.RootElement);
}
foreach (var json in new[]
{
    """{"reqId":1}""", """{"docId":"a"}""", """{"docId":1,"reqId":1}""",
    """{"docId":"a","reqId":"1"}""", """{"docId":"a","reqId":1.5}"""
})
    Check(ParsePalette(json) == null, "忽略字段缺失或类型错误的面板请求 " + json);
Check(ParsePalette("""{"docId":"a","reqId":1}""") == new BrowserPolicy.PaletteRequest("a", null, 1),
    "未指定令牌时使用文档目录");
Check(ParsePalette("""{"docId":"a","reqId":2,"rootToken":"root"}""") == new BrowserPolicy.PaletteRequest("a", "root", 2),
    "传递目录令牌和请求序号");
Check(ParsePalette("""{"docId":"a","reqId":3,"rootToken":null}""") is { RootToken: "" },
    "显式无效的令牌不能回退到文档目录");

Check(BrowserPolicy.FitsHtmlLimit(new string('a', BrowserPolicy.MaxHtmlBytes)), "恰好 32 MiB 可以导出");
Check(!BrowserPolicy.FitsHtmlLimit(new string('文', BrowserPolicy.MaxHtmlBytes / 3 + 1)), "UTF-8 字节超限，即使字符数未超限也拒绝");

var commands = new[] { "cut", "copy", "paste", "selectAll", "copyLink", "pasteAsPlainText", "refresh",
    "reload", "back", "forward", "print", "inspectElement", "viewSource", "saveAs", "extension", "custom", "" };
Check(commands.Where(name => BrowserPolicy.AllowContextCommand(name, false)).SequenceEqual(["copy", "selectAll"]),
    "阅读区只允许复制和全选");
Check(commands.Where(name => BrowserPolicy.AllowContextCommand(name, true)).SequenceEqual(["cut", "copy", "paste", "selectAll"]),
    "编辑区仅额外允许剪切和粘贴");

// 覆盖 250% 缩放下高度 960 的工作区、负坐标副屏及小于逻辑最小尺寸的工作区。
foreach (var (area, dpi) in new[]
{
    (new Rectangle(0, 0, 1920, 960), 240),
    (new Rectangle(-1920, -200, 1920, 1080), 144),
    (new Rectangle(1200, 48, 800, 550), 288),
    (new Rectangle(0, 0, 1920, 1040), 96)
})
{
    var min = WindowPlacement.Minimum(area, dpi);
    foreach (var content in new[] { Size.Empty, new Size(750, 500), new Size(int.MaxValue, int.MaxValue) })
    {
        var bounds = WindowPlacement.AutoFit(area, dpi, min, new Rectangle(0, 0, 1120, 760), new Size(1104, 720), content);
        var result = WindowPlacement.Constrain(bounds, area, min);
        Check(area.Contains(result) && result.Size == bounds.Size && result.Width >= min.Width && result.Height >= min.Height,
            $"窗口自适应越界 {area} @ {dpi} DPI，内容 {content}");
    }
}
Console.WriteLine($"通过 {total} 项宿主请求、菜单和窗口检查。");
