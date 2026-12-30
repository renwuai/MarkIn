using System.Diagnostics;
using System.Text;
using MarkIn;

// 全部读写只发生在本次创建的 .temp/tests 子目录中。
var temp = new DirectoryInfo(AppContext.BaseDirectory);
while (temp != null && temp.Name != ".temp") temp = temp.Parent;
if (temp?.Parent == null || !File.Exists(Path.Join(temp.Parent.FullName, "MarkIn.csproj")))
    throw new InvalidOperationException("未能确认测试目录。");

var root = Path.Join(temp.FullName, "tests", Guid.NewGuid().ToString("N"));
var directory = Directory.CreateDirectory(Path.Join(root, "docs")).FullName;
var path = Path.Join(directory, "draft.md");
var outside = Path.Join(root, "outside.md");
var junction = Path.Join(directory, "junction");
var total = 0;

void Check(bool success, string name)
{
    if (!success) throw new InvalidOperationException("失败：" + name);
    total++;
}

void Denied(Action action, string name)
{
    try { action(); }
    catch (UnauthorizedAccessException) { total++; return; }
    throw new InvalidOperationException("未拒绝：" + name);
}

DocumentSession Open(bool guide = false)
{
    var doc = new DocumentSession(path, "draft.md", guide);
    doc.Accept(DocumentSession.ReadSafely(path));
    return doc;
}

try
{
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    var gb = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, gb })
    {
        const string original = "第一行\r\n第二行\n第三行\r末行";
        File.WriteAllText(path, original, encoding);
        var before = File.ReadAllBytes(path);
        var read = DocumentSession.ReadSafely(path);
        var doc = Open();
        Check(doc.CanWrite && read.Content == "第一行\n第二行\n第三行\n末行", encoding.WebName + " 严格读取");
        var saved = doc.AtomicSave(read.Content);
        Check(saved.Success && File.ReadAllBytes(path).SequenceEqual(before), encoding.WebName + " 无改动逐字节往返 " + saved.Error);
        Check(doc.AtomicSave("第一行\n新增\n第二行\n第三行\n末行").Success &&
            File.ReadAllText(path, encoding) == "第一行\r\n新增\r\n第二行\n第三行\r末行", "插入后保留混合换行");
        Check(doc.AtomicSave("第二行\n第三行\n末行").Success &&
            File.ReadAllText(path, encoding) == "第二行\n第三行\r末行", "删除后保留混合换行");
    }

    foreach (var invalid in new byte[][] { [0x81], [0xff, 0xfe, 0xff], [0xef, 0xbb, 0xbf, 0x81], [0, 1] })
    {
        File.WriteAllBytes(path, invalid);
        var doc = Open();
        Check(!doc.CanWrite && !doc.AtomicSave("不可写").Success && File.ReadAllBytes(path).SequenceEqual(invalid),
            "拒绝非法 GB18030、损坏 BOM 文件和二进制内容");
    }

    File.WriteAllText(path, "第一行\r\n第二行", gb);
    var originalEncoding = Open();
    Check(originalEncoding.AtomicSave("ASCII").Success && originalEncoding.AtomicSave("甲\n乙").Success &&
        File.ReadAllBytes(path).SequenceEqual(gb.GetBytes("甲\r\n乙")), "单行 ASCII 中间稿不会丢失 GB18030 和 CRLF");
    File.WriteAllBytes(path, [0x81]);
    var changedEncoding = originalEncoding.AtomicSave("草稿");
    Check(changedEncoding.Conflict && !originalEncoding.AtomicSave("草稿", changedEncoding.ConflictHash).Success &&
        File.ReadAllBytes(path).SequenceEqual(new byte[] { 0x81 }), "不能强制覆盖无法解码的外部版本");

    File.WriteAllText(path, "初始");
    var session = Open();
    var baselineHash = session.DiskHash;
    var mismatch = session.AtomicSave("基于另一版本的草稿", expectedHash: new string('0', 64));
    Check(mismatch.Conflict && mismatch.ConflictHash == baselineHash && File.ReadAllText(path) == "初始",
        "客户端与宿主基线不一致时拒绝静默覆盖");
    Check(session.AtomicSave("初始", expectedHash: baselineHash).Success, "一致的保存基线允许写回");
    Check(session.AtomicSave("过期覆盖", mismatch.ConflictHash).Conflict && File.ReadAllText(path) == "初始",
        "旧的覆盖确认不能重用");
    File.WriteAllText(path, "外部一");
    var first = DocumentSession.ReadSafely(path);
    session.Observe(first);
    Check(session.DiskHash == baselineHash && session.ObservedHash == first.Hash, "监听不会推进保存基线");
    var conflict = session.AtomicSave("草稿");
    Check(conflict.Conflict && conflict.ConflictHash == first.Hash && File.ReadAllText(path) == "外部一", "脏稿禁止覆盖外部修改");

    File.WriteAllText(path, "外部二");
    var second = DocumentSession.ReadSafely(path);
    session.Observe(second);
    Check(!session.AcceptObserved(first.Hash) && session.DiskHash == baselineHash, "拒绝过时重载回执");
    conflict = session.AtomicSave("草稿", conflict.ConflictHash);
    Check(conflict.Conflict && conflict.ConflictHash == second.Hash && File.ReadAllText(path) == "外部二", "冲突确认后再次变更");
    var confirmed = session.AtomicSave("草稿", conflict.ConflictHash);
    Check(confirmed.Success && confirmed.NewHash == session.DiskHash && session.ObservedHash == session.DiskHash &&
        File.ReadAllText(path) == "草稿" && !session.AcceptObserved(second.Hash), "显式覆盖且旧回执失效");

    File.WriteAllText(path, "外部三");
    var latest = DocumentSession.ReadSafely(path);
    session.Observe(latest);
    Check(session.AcceptObserved(latest.Hash) && session.DiskHash == latest.Hash && session.AtomicSave("确认后").Success,
        "前端采用后更新基线");
    var saves = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => Task.Run(() => session.AtomicSave($"并发{i}"))));
    Check(saves.All(s => s.Success) && DocumentSession.ReadSafely(path).Hash == session.DiskHash, "并发保存状态与磁盘一致");
    Check(!Directory.EnumerateFiles(directory, ".markin-recovery-*.bak").Any(), "正常保存不留恢复文件");
    // 在最后一次检查和原子替换之间模拟另一个编辑器覆盖路径，原句柄仍指向旧文件。
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
    {
        var replacement = Path.Combine(directory, "replacement.tmp");
        File.WriteAllText(replacement, "并发外部版本");
        File.Replace(replacement, path, null);
        using var staged = new AtomicFile(path, "本次草稿"u8);
        using var current = DocumentAccess.OpenRead(path, FileShare.Read | FileShare.Delete);
        var warning = DocumentSession.ReplaceVerified(staged, current, session.DiskHash);
        var backup = Directory.EnumerateFiles(directory, ".markin-recovery-*.bak").Single();
        Check(warning != null && warning.Contains(backup) && File.ReadAllText(path) == "本次草稿" &&
            File.ReadAllText(backup) == "并发外部版本", "外部原子替换竞态保留两份内容并提示");
        File.Delete(backup);
    }
    session = Open();
    var last = File.ReadAllText(path);
    Check(!session.AtomicSave("\ud800").Success && File.ReadAllText(path) == last, "无效代理字符拒绝写回");
    Check(!Open(true).AtomicSave("修改指南").Success && File.ReadAllText(path) == last, "只读指南");

    Task<DocumentSession.Snapshot> retry;
    using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        Check(!session.AtomicSave("锁定中").Success, "哈希读取失败不能保存");
        retry = DocumentSession.ReadWithRetryAsync(path);
        await Task.Delay(130);
    }
    Check((await retry).Content == last && File.ReadAllText(path) == last, "短暂锁定有限重试");
    File.Delete(path);
    Check(!session.AtomicSave("文件已删").Success && !File.Exists(path), "删除后不可静默重建");
    Check(!Directory.EnumerateFiles(directory, ".markin-tmp-*").Any(), "失败后清理临时文件");
    retry = DocumentSession.ReadWithRetryAsync(path);
    await Task.Delay(130);
    File.WriteAllText(path, "恢复");
    Check((await retry).Content == "恢复", "原文件被短暂移走后重试");
    File.SetAttributes(path, FileAttributes.ReadOnly);
    try
    {
        Check(!Open().CanWrite && !session.AtomicSave("只读").Success && File.ReadAllText(path) == "恢复", "文件变为只读");
    }
    finally { File.SetAttributes(path, FileAttributes.Normal); }
    using (var large = File.Open(path, FileMode.Create, FileAccess.Write))
        large.SetLength(DocumentSession.MaxTextFileBytes + 1);
    try
    {
        DocumentSession.ReadSafely(path);
        throw new Exception("超限文件不应加载");
    }
    catch (InvalidOperationException) { total++; }

    File.WriteAllText(path, "文档");
    File.WriteAllText(outside, "外部");
    Check(DocumentAccess.ResolveRelative(directory, "./draft.md") == path, "允许同目录文件");
    foreach (var link in new[] { "../outside.md", "%2e%2e%5coutside.md", outside, "//server/file.md", "draft.md:stream" })
        Denied(() => DocumentAccess.ResolveRelative(directory, link), link);

    Check(DocumentAccess.ResolveMarkdownLink(directory, "./draft.md") == (path, false),
        "同目录 Markdown 不要求追加授权");
    Check(DocumentAccess.ResolveMarkdownLink(directory, "../outside.md") == (outside, true) &&
        DocumentAccess.ResolveMarkdownLink(directory, "%2e%2e%5coutside.md") == (outside, true),
        "普通和编码父级路径均返回须确认的完整目标");
    foreach (var link in new[] { "../outside.txt", "../outside.md:secret.md", outside, "//server/file.md",
        "%2f%2fserver/file.md", "../outside.md%20", "../outside.md." })
        Denied(() => DocumentAccess.ResolveMarkdownLink(directory, link), "拒绝 Markdown 链接 " + link);

    Check(DocumentAccess.ResolveMarkdownHref(directory, "draft.md") == (path, false, (string?)null) &&
        DocumentAccess.ResolveMarkdownHref(directory, "draft.md?x=1#%E7%AB%A0%20A") == (path, false, "%E7%AB%A0%20A"),
        "相对链接分离查询参数，保留原始锚点供前端仅解码一次");
    Check(DocumentAccess.ResolveMarkdownHref(directory, "%2e%2e%5coutside.md#标题") == (outside, true, "标题"),
        "带标题的双链跳到上一级仍须确认");
    Denied(() => DocumentAccess.ResolveMarkdownHref(directory, "%2f%2fserver/file.md#标题"), "带锚点的绝对路径");
    Denied(() => DocumentAccess.ResolveMarkdownHref(directory, "draft.txt#标题.md"), "锚点不能充当文件后缀");

    var roots = new Dictionary<string, string> { ["当前"] = directory, ["上级"] = root };
    Check(DocumentAccess.ResolveBrowseRoot("当前", roots, directory) == directory &&
        DocumentAccess.ResolveBrowseRoot("上级", roots, directory) == null &&
        DocumentAccess.ResolveBrowseRoot("伪造", roots, directory) == null &&
        DocumentAccess.ResolveBrowseRoot("当前", roots, null) == null,
        "命令面板和侧栏搜索仅接受当前根令牌");

    var paletteDoc = Path.Join(directory, "标题#一.MD");
    var markdown = Path.Join(directory, "guide.MarkDown");
    var mdx = Path.Join(directory, "note.mdx");
    var skipped = Path.Join(directory, "other.md.txt");
    var subdir = Directory.CreateDirectory(Path.Join(directory, "sub.md")).FullName;
    var nested = Path.Join(subdir, "nested.md");
    try
    {
        File.WriteAllText(paletteDoc, "一级");
        File.WriteAllText(markdown, "长扩展名");
        File.WriteAllText(mdx, "MDX");
        File.WriteAllText(skipped, "其他格式");
        File.WriteAllText(nested, "二级");
        Check(DocumentAccess.ResolveMarkdownHref(directory, "标题%23一.MD#子标题") == (paletteDoc, false, "子标题"),
            "文件名中的编码井号不影响标题解析");
        var (files, truncated) = DocumentAccess.ListPaletteFiles(directory, 4, 50, 5000, default);
        Check(!truncated && files.SequenceEqual([path, markdown, mdx, paletteDoc]),
            "面板列出本层 .md、.markdown 和 .mdx 文件，忽略目录和其他格式");
        var limited = DocumentAccess.ListPaletteFiles(directory, 1, 50, 5000, default);
        Check(limited.Truncated && limited.Paths.Count == 1 &&
            DocumentAccess.ListPaletteFiles(directory, 10, 1, 5000, default).Truncated,
            "命令面板限制结果数和扫描数量");
    }
    finally
    {
        File.Delete(paletteDoc);
        File.Delete(markdown);
        File.Delete(mdx);
        File.Delete(skipped);
        File.Delete(nested);
        Directory.Delete(subdir);
    }

    using (var authorized = DocumentAccess.OpenRead(path))
    {
        DocumentAccess.VerifyFinalPath(authorized.SafeFileHandle, @"\\?\" + path);
        Check(authorized.Length == File.ReadAllBytes(path).Length, "长路径前缀与普通路径核验一致");
        Denied(() => DocumentAccess.VerifyFinalPath(authorized.SafeFileHandle, outside), "拒绝句柄与授权目标不一致");
        Denied(() => DocumentAccess.VerifyFinalPath(authorized.SafeFileHandle, Path.Join(directory, "other.md")),
            "同目录也必须匹配具体授权文件");
    }

    var atomic = Path.Join(directory, "atomic.html");
    try
    {
        var moved = Path.Join(root, "moved");
        using (var pinned = DocumentAccess.PinDirectory(directory))
        {
            try { Directory.Move(directory, moved); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var swapped = Directory.Exists(moved);
        if (swapped) Directory.Move(moved, directory);
        Check(!swapped, "写入时目录不能被改名换走");
        using (var staged = new AtomicFile(atomic, "临时内容"u8))
        {
            var source = Directory.EnumerateFiles(directory, ".markin-tmp-*").Single();
            try { File.Delete(source); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Check(File.Exists(source), "核对原件期间临时文件不可替换");
        }
        Check(!File.Exists(atomic) && !Directory.EnumerateFiles(directory, ".markin-tmp-*").Any(),
            "中止提交不创建目标且清理临时文件");
        AtomicFile.WriteAllText(atomic, "第一版");
        Check(File.ReadAllBytes(atomic).SequenceEqual(Encoding.UTF8.GetBytes("第一版")), "原子创建无 BOM UTF-8 文件");
        AtomicFile.WriteAllText(atomic, "第二版");
        Check(File.ReadAllText(atomic) == "第二版", "原子替换现有文件");
        using (File.Open(atomic, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { AtomicFile.WriteAllText(atomic, "不能替换"); throw new Exception("未拦截锁定文件替换"); }
            catch (IOException) { }
        }
        Check(File.ReadAllText(atomic) == "第二版" && !Directory.EnumerateFiles(directory, ".markin-tmp-*").Any(),
            "刷盘后替换失败时原件完整且临时文件已清理");
        try { AtomicFile.WriteAllText(atomic, "\ud800"); throw new Exception("未拦截编码错误"); }
        catch (EncoderFallbackException) { }
        Check(File.ReadAllText(atomic) == "第二版", "编码失败不损坏原件");
    }
    finally { File.Delete(atomic); }

    // 使用普通用户可创建的 NTFS 联接，目标为测试目录上一级。
    using (var makeJunction = Process.Start(new ProcessStartInfo("cmd.exe")
    {
        ArgumentList = { "/d", "/c", "mklink", "/J", "junction", ".." },
        WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true
    })!)
    {
        await makeJunction.WaitForExitAsync();
        Check(makeJunction.ExitCode == 0, "创建测试联接");
    }
    Denied(() => DocumentAccess.ResolveRelative(directory, "junction/outside.md"), "拒绝通过联接越界");
    Denied(() => DocumentSession.ReadSafely(Path.Join(junction, "outside.md")), "拒绝读取联接路径");
    Denied(() => DocumentAccess.ResolveMarkdownLink(directory, "../docs/junction/outside.md"),
        "父级链接不能通过联接取得授权");
    Denied(() => DocumentAccess.ResolveMarkdownHref(directory, "junction/outside.md#标题"), "双链不能穿透联接");
    Denied(() => DocumentAccess.ListPaletteFiles(junction, 10, 50, 5000, default), "面板拒绝通过联接扫描根目录");
    Check(DocumentAccess.ListPaletteFiles(directory, 10, 50, 5000, default).Paths.SequenceEqual([path]),
        "面板跳过目录内的联接");
    Denied(() => DocumentAccess.PinDirectory(junction).Dispose(), "拒绝固定联接目录");
    Denied(() => DocumentAccess.CreateNew(Path.Join(junction, "paste.png")).Dispose(), "禁止向联接写入粘贴图片");
    Denied(() => AtomicFile.WriteAllText(Path.Join(junction, "outside.md"), "禁止"), "禁止通过联接原子覆盖");
    Check(File.ReadAllText(outside) == "外部" && !File.Exists(Path.Join(root, "paste.png")),
        "越界目标保持原状");
    // 绕过打开前检查，模拟属性检查后才被替换成联接的路径。句柄校验必须独立拦截。
    var redirected = Path.Join(junction, "outside.md");
    using (var actual = File.OpenRead(redirected))
        Denied(() => DocumentAccess.VerifyFinalPath(actual.SafeFileHandle, redirected), "拒绝实际经由联接打开的句柄");

    var tokens = new OpenTokens();
    var history = tokens.Issue(path);
    var tree = tokens.Issue(outside, "关闭的文档");
    var remaining = tokens.Issue(outside);
    Check(tree == tokens.Issue(outside, "关闭的文档") && tree != remaining,
        "重复列出同一文件时只复用同一授权来源的令牌");
    tokens.Revoke("关闭的文档", path);
    Check(!tokens.TryResolve(history, out _) && !tokens.TryResolve(tree, out _) && tokens.TryResolve(remaining, out _),
        "关闭文档撤销来源和目标令牌");
    var renewed = tokens.Issue(outside, "关闭的文档");
    tokens.RetainHistory([]);
    Check(renewed != tree && tokens.TryResolve(renewed, out _) && !tokens.TryResolve(remaining, out _) &&
        tokens.Issue(outside) != remaining, "移除历史和撤销目录授权后不再复用旧令牌");
    tokens.Clear();
    Check(!tokens.TryResolve(renewed, out _) && renewed != tokens.Issue(outside, "关闭的文档"), "清空历史撤销令牌");

    Check(DocumentAccess.IsEntryPage("https://markin.app/index.html?theme=dark"), "允许应用入口");
    foreach (var url in new[] { "https://markin.app.evil/index.html", "http://markin.app/index.html",
        "https://markin.app/index.html.evil", "https://markin.app/%69ndex.html", "https://evil@markin.app/index.html",
        "https://markin.app:444/index.html", "https://markin.app/index.html?theme=dark&extra=1" })
        Check(!DocumentAccess.IsEntryPage(url), "拒绝伪入口 " + url);
    Console.WriteLine($"通过 {total} 项磁盘和授权检查。");
}
finally
{
    if (Directory.Exists(junction)) Directory.Delete(junction);
    File.Delete(path);
    File.Delete(outside);
    Directory.Delete(directory);
    Directory.Delete(root);
}
