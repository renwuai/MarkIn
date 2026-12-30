using System;
using System.Text;
using System.Text.Json;

namespace MarkIn;

/// <summary>宿主只接受明确允许的浏览器命令和可完整解析的文档数据。</summary>
internal static class BrowserPolicy
{
    public const int MaxHtmlBytes = 32 * 1024 * 1024;

    public static bool AllowContextCommand(string name, bool editable) =>
        name is "copy" or "selectAll" || (editable && name is "cut" or "paste");

    // 与前端 TextEncoder 一致，按 UTF-8 字节数限制整个报文中的 HTML 字段。
    public static bool FitsHtmlLimit(string html) =>
        html.Length <= MaxHtmlBytes && Encoding.UTF8.GetByteCount(html) <= MaxHtmlBytes;

    internal sealed record PaletteRequest(string DocId, string? RootToken, int ReqId);

    public static PaletteRequest? ReadPaletteRequest(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("docId", out var doc) || doc.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("reqId", out var req) || req.ValueKind != JsonValueKind.Number ||
            !req.TryGetInt32(out var reqId)) return null;

        // 只有省略令牌时才使用当前文档目录，显式传入的无效令牌不能回退。
        string? rootToken = null;
        if (root.TryGetProperty("rootToken", out var token))
            rootToken = token.ValueKind == JsonValueKind.String ? token.GetString() : string.Empty;
        return new PaletteRequest(doc.GetString()!, rootToken, reqId);
    }

    internal sealed record SavePayload(string Content, string DiskHash, string? ConflictHash);

    public static SavePayload? ReadSavePayload(JsonElement root, out string error)
    {
        error = "文档内容或磁盘版本无效，请核对草稿和磁盘版本。";
        try
        {
            if (!root.TryGetProperty("content", out var contentProp) ||
                contentProp.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("diskHash", out var disk) || disk.GetString() is not { Length: > 0 } diskHash)
                return null;

            string? conflictHash = null;
            if (root.TryGetProperty("forceOverwrite", out var force) && force.ValueKind != JsonValueKind.False)
            {
                if (force.ValueKind != JsonValueKind.True || !root.TryGetProperty("conflictHash", out var hash) ||
                    string.IsNullOrEmpty(conflictHash = hash.GetString())) return null;
            }

            // JSON 结构合法也可能带有孤立的 UTF-16 代理字符，直到 GetString 才会失败。
            return new SavePayload(contentProp.GetString()!, diskHash, conflictHash);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            error = "保存请求包含无效的文本或版本信息，请检查是否有不完整的 Unicode 字符。";
            return null;
        }
    }
}
