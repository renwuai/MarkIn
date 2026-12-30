// 运行方式：安装 Playwright 或通过 NODE_PATH 提供模块，执行 node scripts/test-frontend.cjs。
// 用本机 Edge 加载项目真实静态资源，模拟 WebView2 的双向消息，不读写任何用户文档。
// 仅统计执行并通过的断言，异步等待、初始化与日志不计入。
let passed = 0;
const assert = new Proxy(require('node:assert').strict, {
  get: (methods, key) => (...args) => {
    methods[key](...args);
    passed++;
  }
});
const path = require('node:path');
const fs = require('node:fs');
const root = path.resolve(__dirname, '..');
const assets = path.join(root, 'Assets');
const temp = path.join(root, '.temp');
fs.mkdirSync(temp, { recursive: true });
process.env.TEMP = process.env.TMP = temp;
const { chromium } = require('playwright');

async function run(browser) {
  const page = await browser.newPage({ viewport: { width: 690, height: 720 } });
  page.setDefaultTimeout(5000);
  const errors = [];
  page.on('pageerror', (error) => errors.push(error.message));
  page.on('console', (msg) => {
    if (msg.type() === 'error') console.error(msg.text());
  });
  let releaseMath;
  const mathGate = new Promise((resolve) => { releaseMath = resolve; });
  await page.route('**/*', async (route) => {
    const url = new URL(route.request().url());
    if (url.origin === 'https://doc-b.markin.local' && url.pathname === '/image.png') {
      return route.fulfill({ path: path.join(assets, 'markin-icon.png'), headers: { 'Access-Control-Allow-Origin': 'https://markin.app' } });
    }
    if (url.origin !== 'https://markin.app') return route.abort();
    if (url.pathname.endsWith('katex.min.js')) await mathGate;
    const file = path.resolve(assets, '.' + url.pathname);
    if (!file.startsWith(assets + path.sep) || !fs.existsSync(file)) return route.abort();
    return route.fulfill({ path: file });
  });
  await page.addInitScript(() => {
    if (window !== window.top) return;
    window.outbox = [];
    window.chrome.webview = {
      postMessage: (msg) => window.outbox.push(msg),
      addEventListener: (_, fn) => { window.send = (msg) => fn({ data: msg }); }
    };
  });

  const send = (type, fields = {}) => page.evaluate((msg) => window.send(msg), { type, ...fields });
  const messages = (type) => page.evaluate((type) => window.outbox.filter((msg) => msg.type === type), type);
  const latest = async (type) => (await messages(type)).at(-1);
  const waitFor = (type, count = 1) => page.waitForFunction(
    ([type, count]) => window.outbox.filter((msg) => msg.type === type).length >= count, [type, count]
  );
  const reset = async () => {
    await page.goto('https://markin.app/index.html');
    await send('init', { settings: { theme: 'dark', showToc: true } });
  };
  const open = (docId, content, filePath = 'D:\\' + docId + '.md', fragment) => send('fileOpened', {
    fragment,
    docId, content, diskHash: 'original', name: path.win32.basename(filePath), path: filePath,
    canWrite: true, baseUrl: 'https://doc-' + docId + '.markin.local/'
  });
  const saveResult = (request, type = 'fileSaved', extra = {}) => send(type, {
    docId: request.docId, saveSeq: request.saveSeq, diskHash: 'saved-' + request.saveSeq, ...extra
  });
  const edit = () => page.locator('#btn-edit').click();
  const input = page.locator('#editor-textarea');
  const save = () => input.press('Control+s');
  const untilReady = () => page.waitForFunction(() => !document.querySelector('#btn-export').disabled);
  const clickExport = (kind) => page.evaluate((kind) => document.querySelector('#export-' + kind).click(), kind);
  const toggle = async () => {
    await untilReady();
    await page.locator('#markdown-body input:enabled').first().check();
  };

  await reset();
  const source = '---\nkey: 1\n---\n    - [ ] code\n\n> - [ ] quoted\n\n~~~\n- [ ] fenced\n~~~\n\n- [ ] true\n  - [x] child\n\n<input type="checkbox" onclick="alert(1)">';
  await open('a', source);
  await untilReady();
  const checkboxes = page.locator('#markdown-body input');
  assert.equal(await checkboxes.count(), 3);
  assert.equal(await checkboxes.first().isDisabled(), true);
  await toggle();
  const taskSave = await latest('saveFile');
  assert.equal(taskSave.diskHash, 'original');
  assert.equal(taskSave.content, source.replace('[ ] true', '[x] true'));
  await edit();
  await input.fill('较新的草稿');
  await saveResult(taskSave, 'saveFailed');
  assert.equal(await input.inputValue(), '较新的草稿');
  await save();
  const first = await latest('saveFile');
  await input.fill('第二次');
  await save();
  await input.fill('仍在输入');
  assert.equal((await messages('saveFile')).length, 2);
  await saveResult(first);
  const second = await latest('saveFile');
  assert.equal(second.diskHash, 'saved-' + first.saveSeq);
  assert.equal(second.content, '第二次');
  await saveResult(first);
  await saveResult(second);
  assert.deepEqual((await latest('dirtyStateChanged')).dirtyNames, ['D:\\a.md']);
  await send('fileReloaded', { docId: 'a', content: '外部版本', canWrite: true, diskHash: 'external' });
  assert.equal((await messages('acceptDiskVersion')).length, 0);
  assert.equal(await input.inputValue(), '仍在输入');
  await save();
  const conflict = await latest('saveFile');
  assert.equal(conflict.diskHash, 'saved-' + second.saveSeq);
  page.once('dialog', (dialog) => dialog.accept());
  await saveResult(conflict, 'saveConflict', { conflictHash: 'external' });
  const forced = await latest('saveFile');
  assert.equal(forced.conflictHash, 'external');
  assert.equal(forced.forceOverwrite, true);
  await saveResult(forced);
  await send('fileReloaded', { docId: 'a', content: '检测到的新内容', canWrite: true, diskHash: 'accepted' });
  assert.equal((await latest('acceptDiskVersion')).diskHash, 'accepted');
  await input.evaluate((el) => {
    el.select();
    const data = new DataTransfer();
    data.items.add(new File(['png'], 'image.png', { type: 'image/png' }));
    el.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data }));
  });
  await waitFor('savePastedImage');
  const { requestId } = await latest('savePastedImage');
  await input.fill('不要覆盖这段文字');
  await send('pastedImageSaved', { docId: 'a', requestId, relativePath: 'a.png' });
  assert.equal(await input.inputValue(), '不要覆盖这段文字');
  await save();
  assert.equal((await latest('saveFile')).diskHash, 'accepted');
  console.log('通过：任务定位、失败回滚、保存串行化、磁盘版本确认、图片修订号');

  await reset();
  await open('recovery', '- [ ] keep');
  await toggle();
  let warning = '';
  page.once('dialog', async (dialog) => {
    warning = dialog.message();
    await dialog.accept();
  });
  await saveResult(await latest('saveFile'), 'saveFailed', { recoveryRequired: true, message: '请检查 recovery.bak' });
  assert.match(warning, /recovery\.bak/);
  assert.deepEqual((await latest('dirtyStateChanged')).dirtyNames, ['D:\\recovery.md']);

  await reset();
  const leftPath = 'D:\\项目甲\\README.md';
  const rightPath = 'D:\\项目乙\\README.md';
  await open('left', 'left', leftPath);
  await edit();
  await input.fill('甲的草稿');
  await open('right', 'right', rightPath);
  await input.fill('乙的草稿');
  await send('prepareExit', { exitId: 7 });
  assert.deepEqual((await latest('exitPrepared')).dirtyNames, [leftPath, rightPath]);
  await send('saveAllForExit', { exitId: 7 });
  const [leftSave, rightSave] = await messages('saveFile');
  const questions = [];
  const decide = (dialog) => {
    questions.push(dialog.message());
    return questions.length === 1 ? dialog.accept() : dialog.dismiss();
  };
  page.on('dialog', decide);
  // 逆序返回同名文档的冲突。只确认先到的乙，拒绝甲的覆盖、放弃及关闭。
  await saveResult(rightSave, 'saveConflict', { conflictHash: 'disk-right' });
  await saveResult(leftSave, 'saveConflict', { conflictHash: 'disk-left' });
  const retry = await latest('saveFile');
  assert.equal(retry.docId, 'right');
  assert.equal(retry.content, '乙的草稿');
  assert.equal(retry.conflictHash, 'disk-right');
  assert.equal((await latest('saveAllDone')).allSaved, false);
  await saveResult(retry);
  await page.locator('.tab-close').first().click();
  page.off('dialog', decide);
  assert.deepEqual(questions.map((text) => text.match(/"([^"]+)"/)?.[1]), [rightPath, leftPath, leftPath, leftPath]);
  assert.deepEqual((await latest('dirtyStateChanged')).dirtyNames, [leftPath]);
  assert.equal((await messages('reloadDocument')).length, 0);
  assert.equal((await messages('closeFile')).length, 0);
  console.log('通过：同名文档逆序冲突、覆盖授权、放弃草稿、关闭及退出列表完整路径');

  await reset();
  await open('b', [
    '# 标题', '',
    '[上级](../README.md) [相对](image.md) [锚点](#heading-0) [中文](#标题) [无效](#missing)',
    '[外链](https://example.org/x?a=1&b=2) [外链二](http://example.org/)',
    '[协议相对](//example.org/) [空主机](https:///example.org) [登录](https://user@example.org/)',
    '[非法端口](https://example.org:70000/) [邮件](mailto:x@example.org) [文件](file:///D:/a.md)',
    '[内部](https://markin.app./index.html) [图片域](https://doc-b.markin.local./private.png)',
    '', '![正常](image.png) ![回到根](dir/../image.png) ![越界](../image.png)',
    '![混合](dir/../../image.png) ![反斜线](..\\image.png) ![编码](%2e%2E/image.png)',
    '![编码分隔符](..%2Fimage.png) ![编码反斜线](..%5cimage.png)'
  ].join('\n'));
  await untilReady();
  assert.deepEqual(await page.locator('#markdown-body img').evaluateAll((imgs) => imgs.map((img) => img.alt)), ['正常', '回到根']);
  const parentLink = page.getByRole('link', { name: '上级' });
  await parentLink.evaluate((el) => el.click());
  assert.equal((await messages('openRelativeFile')).length, 0);
  await parentLink.click();
  assert.deepEqual(await latest('openRelativeFile'), { type: 'openRelativeFile', docId: 'b', href: '../README.md' });
  await clickExport('html');
  await waitFor('exportHtml');
  const hrefs = await page.evaluate(() => {
    const html = window.outbox.find((msg) => msg.type === 'exportHtml').html;
    const doc = new DOMParser().parseFromString(html, 'text/html');
    return Array.from(doc.querySelectorAll('a[href]'), (a) => a.getAttribute('href'));
  });
  assert.deepEqual(hrefs, ['#heading-0', '#heading-0', 'https://example.org/x?a=1&b=2', 'http://example.org/']);

  // 本地图片只读一次，实际内联两次已达 12 MiB，原文中的数据图片也要计入限额。
  await reset();
  const png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=';
  await open('b', '![1](image.png) ![2](image.png) ![3](data:image/png;base64,' + png + ')');
  await untilReady();
  await page.evaluate(() => {
    const fetch = window.fetch;
    window.imageReads = 0;
    window.fetch = (url, ...args) => {
      if (!url.endsWith('/image.png')) return fetch(url, ...args);
      window.imageReads++;
      return Promise.resolve(new Response(new Uint8Array(6 * 1024 * 1024), { headers: { 'Content-Type': 'image/png' } }));
    };
  });
  await clickExport('html');
  await page.waitForFunction(() => document.querySelector('#toast').textContent.includes('12 MB'));
  assert.equal(await page.evaluate(() => window.imageReads), 1);
  assert.equal((await messages('exportHtml')).length, 0);
  await reset();
  await open('b', '测试 HTML 总字节上限');
  await untilReady();
  await page.evaluate(() => {
    // 通过样式模拟超大 UTF-8 内容，避免把数百万个字符直接渲染到页面。
    const fetch = window.fetch;
    window.fetch = (url, ...args) => url.endsWith('/app.css')
      ? Promise.resolve(new Response('字'.repeat(11 * 1024 * 1024)))
      : fetch(url, ...args);
  });
  await clickExport('html');
  await page.waitForFunction(() => document.querySelector('#toast').textContent.includes('32 MB'));
  assert.equal((await messages('exportHtml')).length, 0);
  console.log('通过：父目录真实点击、图片路径校验、导出链接清洗、图片缓存逐节点计量及 HTML 字节上限');

  await reset();
  const syntax = [
    '# 本页', '',
    '> [!NOTE]', '> 正文含==高亮文字==和[[目标文档]]。', '',
    '> [!tIp] 自定义标题', '> - **列表项**', '',
    '> [!IMPORTANT]', '> [[子目录/项目 计划#第二节|前往计划]]', '',
    '> [!warning]', '> [[已存在.MD]] 和 [[#本页]]', '',
    '> [!CAUTION] <svg onload="alert(1)">', '> [[示例|<img src=x onerror=alert(1)>]]', '',
    '> [!其他] 普通引用', '',
    '[[https://example.org]] [[javascript:alert(1)]] [[//server/file]]', '',
    '`==行内== [[原样]]`', '', '~~~', '> [!NOTE]', '==代码== [[原样]]', '~~~', '',
    '- [ ] 卡片后的任务'
  ].join('\n');
  await open('syntax', syntax);
  await untilReady();
  const article = page.locator('#markdown-body');
  assert.equal(await article.locator('.callout-title > svg > path').count(), 5);
  assert.equal(await article.locator('.callout-tip .callout-title').textContent(), '自定义标题');
  assert.equal(await article.locator('.callout-tip li strong').textContent(), '列表项');
  assert.match(await article.locator('blockquote').textContent(), /普通引用/);
  assert.deepEqual(await article.locator('mark.md-highlight').allTextContents(), ['高亮文字']);
  assert.deepEqual(await article.locator('code').allTextContents(), ['==行内== [[原样]]', '> [!NOTE]\n==代码== [[原样]]\n']);
  assert.equal(await article.locator('img, script, [onload], [onerror]').count(), 0);
  assert.deepEqual(await article.locator('a').evaluateAll((links) =>
    links.map((link) => decodeURIComponent(link.getAttribute('href')))),
    ['目标文档.md', '子目录/项目 计划.md#第二节', '已存在.MD', '#本页', '示例.md']);
  const wikiLink = article.getByRole('link', { name: '前往计划' });
  await wikiLink.evaluate((link) => link.click());
  assert.equal((await messages('openRelativeFile')).length, 0);
  await wikiLink.click();
  assert.deepEqual(await latest('openRelativeFile'), {
    type: 'openRelativeFile', docId: 'syntax', href: encodeURI('子目录/项目 计划.md#第二节')
  });
  assert.equal((await messages('openExternal')).length, 0);

  for (const theme of ['light', 'dark']) {
    for (const preset of ['github', 'juejin', 'vuepress', 'smartblue', 'channing-cyan', 'newsprint']) {
      await page.evaluate(([theme, preset]) => {
        document.querySelector('#seg-theme [data-value="' + theme + '"]').click();
        document.querySelector('#seg-preset [data-value="' + preset + '"]').click();
      }, [theme, preset]);
      await page.waitForFunction(() => {
        const link = document.querySelector('#md-theme-css');
        return link.sheet?.href === link.href;
      });
      const styles = await article.evaluate((root) => {
        const cards = Array.from(root.querySelectorAll('.callout'), (el) => getComputedStyle(el));
        const mark = getComputedStyle(root.querySelector('mark.md-highlight'));
        const button = root.querySelector('.fold-toggle');
        const box = button.getBoundingClientRect();
        return {
          clickable: document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2) === button,
          listColor: getComputedStyle(root.querySelector('.callout-tip ul')).color,
          distinct: new Set(cards.map((card) => card.borderLeftColor)).size,
          tinted: cards.every((card) => card.borderLeftWidth === '4px' && card.backgroundColor !== 'rgba(0, 0, 0, 0)'),
          highlight: [mark.color, mark.backgroundColor]
        };
      });
      assert.equal(styles.distinct, 5, theme + ' ' + preset);
      assert.equal(styles.clickable, true, '折叠按钮被裁切 ' + theme + ' ' + preset);
      if (theme === 'dark') assert.notEqual(styles.listColor, 'rgb(89, 89, 89)', '卡片列表使用了亮色模式的文字颜色');
      assert.equal(styles.tinted, true, theme + ' ' + preset);
      assert.deepEqual(styles.highlight, theme === 'dark'
        ? ['rgb(255, 247, 207)', 'rgb(102, 81, 17)'] : ['rgb(57, 44, 4)', 'rgb(255, 237, 148)']);
    }
  }
  await toggle();
  const afterCards = await latest('saveFile');
  assert.equal(afterCards.content, syntax.replace('[ ] 卡片后的任务', '[x] 卡片后的任务'));
  await saveResult(afterCards);

  // 记录实际启用的扩展，避免用受机器负载影响的渲染时长作为断言。
  await page.evaluate(() => {
    window.syntaxExtensions = [];
    window.marked.Marked = class extends window.marked.Marked {
      constructor(options) {
        super(options);
        window.syntaxExtensions.push(options.extensions.map((ext) => ext.name).filter((name) => name !== 'math'));
      }
    };
  });
  await open('plain-long', '普通段落和 **强调** 内容。\n\n'.repeat(1000));
  assert.equal(await article.locator('strong').count(), 1000);
  await open('only-callout', '> [!TIP]\n> 提示');
  assert.equal(await article.locator('.callout-tip').count(), 1);
  await open('only-highlight', 'a===b==c\n\n正文==强调==，==第二处==。');
  assert.deepEqual(await article.locator('mark.md-highlight').allTextContents(), ['强调', '第二处']);
  await open('references', [
    '[[label]][ref] 和 [[LABEL  two]] 以及 [[普通双链]]',
    '[[内联]](https://example.org/inline)',
    '', '[ref]: https://example.org', '[label two]: https://example.org/two'
  ].join('\n'));
  assert.deepEqual(await article.locator('a').evaluateAll((links) => links.map((a) =>
    [a.textContent, decodeURIComponent(a.getAttribute('href')), a.classList.contains('wiki-link')])), [
    ['[label]', 'https://example.org', false], ['LABEL  two', 'https://example.org/two', false],
    ['普通双链', '普通双链.md', true], ['[内联]', 'https://example.org/inline', false]
  ]);
  assert.deepEqual(await page.evaluate(() => window.syntaxExtensions), [[], ['callout'], ['highlight'], ['wikiLink']]);

  // 净化器不可用时，正文和版本说明都必须退回纯文本。
  await page.evaluate(() => { window.DOMPurify = undefined; });
  const unsafe = '> [!TIP] <img src=x onerror=alert(1)>\n> ==文字== [[文档]]';
  await open('plain', unsafe);
  await untilReady();
  assert.equal(await article.textContent(), unsafe);
  await send('updateAvailable', { releaseNotes: unsafe });
  assert.equal(await page.locator('#update-notes').textContent(), unsafe);
  assert.equal(await page.locator('#update-notes *, #markdown-body *').count(), 0);
  console.log('通过：提示卡片、双链授权、高亮与代码隔离、六套主题亮暗配色、任务偏移及净化失败降级');

  await reset();
  await open('a', '- [ ] A document');
  await untilReady();
  await page.evaluate(() => { window.oldTask = document.querySelector('#markdown-body input'); });
  const rich = '---\nkey: title\n---\n# B document\n\n$E=mc^2$\n\n![test](image.png)\n\n~~~diff\n+plus\n-minus\n~~~\n\n|head|\n|---|\n|cell|\n\n~~~mermaid\nflowchart LR\nA[test] --> B[done]\n~~~';
  await open('b', rich);
  assert.equal(await page.locator('#markdown-body').innerText(), '');
  await page.evaluate(() => { window.oldTask.checked = true; window.oldTask.dispatchEvent(new Event('change')); });
  await clickExport('html');
  await clickExport('pdf');
  assert.equal((await messages('saveFile')).length, 0);
  assert.equal((await messages('exportHtml')).length, 0);
  assert.equal((await messages('exportPdf')).length, 0);
  releaseMath();
  await untilReady();
  assert.equal(await page.locator('.mermaid-wrap svg').count(), 1);
  assert.match(await page.locator('.mermaid-wrap svg').textContent(), /test/);
  assert.equal(await page.locator('.mermaid-wrap svg :is(script, iframe, object, embed, a)').count(), 0);
  assert.equal(await page.locator('.katex').count(), 1);
  await clickExport('html');
  await waitFor('exportHtml');
  const html = await latest('exportHtml');
  assert.equal(html.docId, 'b');
  assert.match(html.html, /B document/);
  assert.doesNotMatch(html.html, /markin\.local|A document|<script\b/);
  assert.match(html.html, /data:image\/png;base64/);
  assert.match(html.html, /data:font\/woff2;base64/);
  assert.match(html.html, /hljs-addition/);
  const standalone = await browser.newPage();
  await standalone.route('**/*', (route) => route.abort());
  await standalone.setContent(html.html);
  assert.equal(await standalone.locator('html').getAttribute('data-theme'), 'dark');
  assert.equal(await standalone.locator('img').evaluate((img) => img.naturalWidth > 0), true);
  assert.equal(await standalone.locator('.katex').count(), 1);
  assert.equal(await standalone.locator('.mermaid-wrap svg').count(), 1);
  await standalone.close();
  await clickExport('pdf');
  await waitFor('exportPdf');
  const pdf = await latest('exportPdf');
  assert.equal(pdf.docId, 'b');
  assert.equal(typeof pdf.exportId, 'string');
  await send('activateDocument', { docId: 'a' });
  assert.equal(await page.locator('#markdown-body h1').innerText(), 'B document');
  await page.emulateMedia({ media: 'print' });
  const color = (selector) => page.locator(selector).first().evaluate((el) => {
    const s = getComputedStyle(el);
    return [s.color, s.backgroundColor];
  });
  assert.equal((await color('.fm-val'))[0], 'rgb(31, 35, 40)');
  assert.deepEqual(await color('.hljs-addition'), ['rgb(5, 78, 38)', 'rgb(218, 251, 225)']);
  assert.deepEqual(await color('.hljs-deletion'), ['rgb(130, 7, 30)', 'rgb(255, 235, 233)']);
  // 由本机 Edge 实际生成 PDF，确认打印样式能输出多种内容。
  const output = await page.pdf({ printBackground: true, format: 'A4' });
  assert.ok(output.length > 10000 && output.subarray(0, 5).toString() === '%PDF-');
  await page.emulateMedia({ media: 'screen' });
  await send('exportPdfDone', { exportId: pdf.exportId });
  await untilReady();
  assert.match(await page.locator('#markdown-body').innerText(), /A document/);
  await send('activateDocument', { docId: 'b' });
  await untilReady();
  await page.evaluate(() => document.querySelector('#seg-preset [data-value="vuepress"]').click());
  assert.deepEqual(await color('.markdown-body thead th'), ['rgb(236, 253, 245)', 'rgb(21, 83, 59)']);
  await page.evaluate(() => document.querySelector('#seg-theme [data-value="light"]').click());
  await untilReady();
  assert.deepEqual(await color('.markdown-body thead th'), ['rgb(255, 255, 255)', 'rgb(23, 104, 73)']);
  await edit();
  const editorBox = await input.boundingBox();
  const viewerBox = await page.locator('#viewer-pane').boundingBox();
  assert.ok(viewerBox.width > 300 && viewerBox.y > editorBox.y);
  console.log('通过：切换隔离、公式、沙箱图表、HTML 内联、PDF 就绪与锁定、打印和主题对比度、窄屏');

  await reset();
  const labels = 'flowchart TB\nA[校验 url] --> B[加载 image] --> C(调用 call) --> D{x < 10} --> E[List<string>] --> F["点击 link; 换行<br/>第二行"]';
  const multiSubgraph = [
    'flowchart TB',
    '    subgraph UI["一、用户交互层（以林草 App「态势研判」为例）"]',
    '        direction LR',
    '        U1["提问前引导<br/>本地零 Token 推荐 / 换一批 / 四大资源库"]',
    '        U2["提问中防误触<br/>统一预填不盲发 / 快捷补充标签"]',
    '    end',
    '    subgraph MODEL["五、模型服务与数据源"]',
    '        direction LR',
    '        M1["大模型推理网关<br/>云端模型 / 本地私有部署"]',
    '        M2["本地业务台账与知识库<br/>离线重开 / 调参"]',
    '    end',
    '    UI --> MODEL',
    '    U1 <-->|"新需求创作时调用"| M1',
    '    U2 <-->|"日常复用 0 模型请求"| M2',
    '    classDef accent fill:#dbeafe,stroke:#2563eb',
    '    class U1 accent',
    '    style M1 fill:#dcfce7,stroke:#16a34a'
  ].join('\n');
  const mindmapChart = 'mindmap\n  root((MarkIn))\n    阅读体验\n      Callout\n      灯箱\n    架构\n      WebView2';
  const dangerous = [
    'flowchart LR\nA --> B\nclick B "https://example.com"',
    'flowchart LR\nA[ok] --> B\nclick B call run()',
    'flowchart LR\nA --> B\n%%{init: {"securityLevel": "loose"}}%%',
    'flowchart LR\nA["<img src=x onerror=alert(1)>"] --> B["<script>alert(1)</script>"]',
    'flowchart LR\nA["url(https://example.com)"] --> B\nstyle A fill:url(https://example.com/a.png)'
  ];
  await open('diagrams', [labels, multiSubgraph, mindmapChart, ...dangerous].map((code) => '~~~mermaid\n' + code + '\n~~~').join('\n\n'));
  await untilReady();
  const chart = page.locator('.mermaid-wrap svg');
  assert.ok((await chart.count()) >= 3, '常规图、多层架构图和思维导图应全部渲染');
  const chartText = (await chart.nth(0).textContent()).replace(/\s/g, '');
  for (const label of ['校验url', '加载image', '调用call', 'x<10', 'List<string>', '点击link;换行', '第二行']) {
    assert.ok(chartText.includes(label), '图表遗漏节点文字 ' + label);
  }
  const archText = (await chart.nth(1).textContent()).replace(/\s/g, '');
  for (const label of ['一、用户交互层', '提问前引导', '本地零Token推荐', '大模型推理网关', '新需求创作时调用', '日常复用0模型请求']) {
    assert.ok(archText.includes(label), '多层架构图遗漏文字 ' + label);
  }
  const mindText = (await chart.nth(2).textContent()).replace(/\s/g, '');
  assert.ok(mindText.includes('MarkIn') && mindText.includes('WebView2'), '思维导图应正常渲染');
  // 无论输入何种恶意 Mermaid 载荷，主文档 SVG 内均不得出现脚本、外链、clickable 链接或外部 url()
  assert.equal(await page.locator('.mermaid-wrap svg :is(script, iframe, object, embed, a)').count(), 0);
  const badUrls = await page.locator('.mermaid-wrap svg *').evaluateAll((els) =>
    els.flatMap((el) => Array.from(el.attributes))
      .filter((a) => a.name !== 'xmlns' && !a.name.startsWith('xmlns:') && /https?:\/\/|javascript:|url\(\s*['"]?https?:/i.test(a.value)).length);
  assert.equal(badUrls, 0, '净化后的 SVG 绝不能包含任何外部 URL 或脚本协议');
  console.log('通过：Mermaid 全部常规/多层架构/配色/思维导图渲染，且输出端 100% 隔离脚本与外链');

  await reset();
  const invalidDiagram = 'notARealDiagramType\n@@@ invalid syntax @@@';
  await open('b', [
    '[![正文图片](image.png)](other.md)',
    '~~~mermaid\nflowchart LR\nA[开始] --> B[结束]\n~~~',
    '~~~mermaid\n' + invalidDiagram + '\n~~~'
  ].join('\n\n'));
  await untilReady();
  const lightbox = page.locator('#lightbox');
  const media = page.locator('#lightbox-media');
  const picture = page.locator('#markdown-body img');
  const diagram = page.locator('#markdown-body .mermaid-wrap');
  await page.locator('#markdown-body code.language-mermaid').click();
  assert.equal(await lightbox.isVisible(), false);
  await picture.evaluate((img) => img.decode());
  await picture.click();
  assert.equal((await messages('openRelativeFile')).length, 0);
  assert.equal(await media.locator('img').getAttribute('alt'), '正文图片');
  await media.hover();
  await page.mouse.wheel(0, -120);
  await page.waitForFunction(() => document.querySelector('#lightbox-reset').textContent === '110%');
  const beforeDrag = await media.boundingBox();
  await page.mouse.down();
  await page.mouse.move(beforeDrag.x + beforeDrag.width / 2 + 40, beforeDrag.y + beforeDrag.height / 2 + 20);
  await page.mouse.up();
  assert.ok((await media.boundingBox()).x > beforeDrag.x + 35);
  await media.dblclick();
  assert.equal(await page.locator('#lightbox-reset').innerText(), '100%');
  assert.equal(await media.evaluate((el) => getComputedStyle(el).transform), 'matrix(1, 0, 0, 1, 0, 0)');
  await page.keyboard.press('Escape');
  assert.equal(await lightbox.isVisible(), false);

  await diagram.click();
  assert.equal(await media.locator('svg').count(), 1);
  assert.equal(await media.locator('script, iframe, object, embed, a').count(), 0);
  assert.equal(await media.evaluate((el) => [...el.querySelectorAll('[id]')].every((node) =>
    node.id.startsWith('lightbox-') && document.getElementById(node.id) === node)), true);
  await page.locator('#lightbox-plus').click();
  assert.equal(await page.locator('#lightbox-reset').innerText(), '110%');
  await page.locator('#lightbox-reset').click();
  assert.equal(await page.locator('#lightbox-reset').innerText(), '100%');
  // 灯箱尚未关闭时也必须保留正文原件，副本和遮罩都不能进入输出。
  await clickExport('html');
  await waitFor('exportHtml');
  assert.deepEqual(await page.evaluate(() => {
    const html = window.outbox.find((msg) => msg.type === 'exportHtml').html;
    const doc = new DOMParser().parseFromString(html, 'text/html');
    return ['img', '.mermaid-wrap svg', 'code.language-mermaid', '#lightbox', '[id^="lightbox-"]']
      .map((selector) => doc.querySelectorAll(selector).length);
  }), [1, 1, 1, 0, 0]);
  await page.emulateMedia({ media: 'print' });
  assert.equal(await lightbox.isVisible(), false);
  assert.equal(await picture.isVisible(), true);
  assert.equal(await diagram.isVisible(), true);
  await page.emulateMedia({ media: 'screen' });
  assert.equal(await lightbox.isVisible(), true);
  await page.mouse.click(3, 3);
  assert.equal(await lightbox.isVisible(), false);
  assert.equal(await media.locator('svg').count(), 0);

  // 在净化后的 DOM 中构造引用样例，单独验证灯箱的复制逻辑，不改变图表输入白名单。
  const svgRefs = {
    'marker-start': 'url(#diagram-point)', 'marker-mid': 'url(#diagram-point)', 'marker-end': 'url(#diagram-point)',
    'clip-path': 'url("#diagram-point")', mask: "url('#diagram-point')",
    fill: 'url(#diagram-point) #123456', stroke: 'url( #diagram-point )',
    filter: 'url(#diagram-point) url(#diagram-point)', href: '#diagram-point'
  };
  const sourceSvg = diagram.locator('svg');
  const sourceRatio = await sourceSvg.evaluate((svg, refs) => {
    svg.removeAttribute('viewBox');
    svg.setAttribute('width', '480');
    svg.setAttribute('height', '160');
    const target = document.createElementNS(svg.namespaceURI, 'g');
    target.id = 'diagram-point';
    target.setAttribute('href', 'https://example.org/#diagram-point');
    const probe = document.createElementNS(svg.namespaceURI, 'g');
    probe.id = 'diagram-probe';
    for (const [name, value] of Object.entries(refs)) probe.setAttribute(name, value);
    probe.setAttributeNS('http://www.w3.org/1999/xlink', 'xlink:href', '#diagram-point');
    svg.append(target, probe);
    const rect = svg.getBoundingClientRect();
    return rect.width / rect.height;
  }, svgRefs);
  await diagram.click();
  const probe = media.locator('#lightbox-diagram-probe');
  for (const [name, value] of Object.entries(svgRefs)) {
    assert.equal(await probe.getAttribute(name), value.replaceAll('#diagram-point', '#lightbox-diagram-point'));
  }
  assert.equal(await probe.evaluate((el) => el.getAttributeNS('http://www.w3.org/1999/xlink', 'href')),
    '#lightbox-diagram-point');
  assert.equal(await media.locator('#lightbox-diagram-point').getAttribute('href'), 'https://example.org/#diagram-point');
  assert.equal(await sourceSvg.locator('#diagram-probe').getAttribute('fill'), svgRefs.fill);
  assert.equal(await sourceSvg.getAttribute('viewBox'), null);
  assert.ok(sourceRatio > 1.5);
  assert.equal(await media.evaluate((el) => Number(el.style.getPropertyValue('--media-ratio'))), sourceRatio);
  const copyBox = await media.locator('svg').boundingBox();
  assert.ok(Math.abs(copyBox.width / copyBox.height - sourceRatio) < 0.01);
  await page.keyboard.press('Escape');
  console.log('通过：带链接图片和沙箱图表放大、错误回退、缩放拖拽与复位、关闭灯箱、打印及独立 HTML 保留原件');

  await reset();
  await open('contrast', '[查询文档](https://example.com)');
  await untilReady();
  await send('selectPreview');
  assert.equal(await page.evaluate(() => window.getSelection().toString()), '查询文档');
  await edit();
  assert.deepEqual(await color('#btn-save'), ['rgb(20, 22, 26)', 'rgb(96, 165, 250)']);
  await page.emulateMedia({ media: 'print' });
  assert.equal((await color('.markdown-body a'))[0], 'rgb(9, 105, 218)');
  await page.emulateMedia({ media: 'screen' });
  await page.evaluate(() => document.querySelector('#seg-theme [data-value="light"]').click());
  await page.locator('#btn-search').click();
  await page.locator('#search-input').fill('查询');
  assert.deepEqual(await color('mark.search-hit.current'), ['rgb(20, 22, 26)', 'rgb(251, 146, 60)']);
  console.log('通过：暗色保存按钮、白底打印链接和亮色搜索当前命中配色');

  await reset();
  await open('red', '# 红色', 'D:\\项目甲\\阅读资料.md');
  await open('blue', '# 蓝色', 'D:\\项目乙\\摘要.md');
  const panel = page.locator('#command-palette');
  const query = page.locator('#palette-input');
  const pick = async (text) => {
    await page.keyboard.press('Control+k');
    await query.fill(text);
    await query.press('Enter');
    assert.equal(await panel.isVisible(), false);
  };
  await page.keyboard.press('Control+p');
  assert.equal(await query.evaluate((el) => el === document.activeElement), true);
  const request = await latest('listPaletteFiles');
  assert.equal(request.docId, 'blue');
  assert.equal(request.rootToken, undefined);
  await query.press('ArrowDown');
  await send('paletteFiles', { reqId: request.reqId, items: [] });
  assert.equal(await page.locator('.palette-result[aria-selected=true] .palette-name').textContent(), '摘要.md');
  await query.press('ArrowUp');
  await query.press('Enter');
  assert.equal(await article.locator('h1').textContent(), '红色');
  await pick('摘');
  assert.equal(await article.locator('h1').textContent(), '蓝色');

  const betterMatch = { name: '要点.mdx', path: 'D:\\项目乙\\要点.mdx', token: '要点令牌' };
  const selectedName = page.locator('.palette-result[aria-selected=true] .palette-name');
  for (const choice of ['鼠标', '默认', '键盘']) {
    await page.mouse.move(0, 0);
    await page.keyboard.press('Control+k');
    await query.fill('要');
    assert.equal(await selectedName.textContent(), '摘要.md');
    if (choice === '鼠标') await selectedName.hover();
    if (choice === '键盘') await query.press('ArrowDown');
    await send('paletteFiles', { reqId: (await latest('listPaletteFiles')).reqId, items: [betterMatch] });
    assert.equal(await selectedName.textContent(), choice === '默认' ? '要点.mdx' : '摘要.md');
    if (choice === '默认') {
      await query.press('Enter');
      assert.equal((await latest('openAuthorizedToken')).token, betterMatch.token);
    } else {
      assert.equal(await panel.evaluate((el) => el.dispatchEvent(new Event('cancel', { cancelable: true }))), false);
      assert.equal(await panel.isVisible(), false);
      assert.equal(await page.locator('.palette-result').count(), 0);
    }
  }
  await pick('文件夹');
  const treeRequest = await latest('listDirectory');
  await send('directoryTree', { reqId: treeRequest.reqId, rootToken: 'root', rootName: '当前根', nodes: [] });
  await page.locator('#btn-palette').click();
  const rootRequest = await latest('listPaletteFiles');
  assert.equal(rootRequest.rootToken, 'root');
  const file = { name: '应用手册.md', path: 'D:\\当前根\\应用手册.md', token: '手册令牌' };
  await query.fill('应册');
  await send('paletteFiles', { reqId: request.reqId, items: [file] });
  assert.equal(await page.locator('.palette-result').count(), 0);
  await send('paletteFiles', { reqId: rootRequest.reqId, items: [file, {
    name: '摘要.md', path: 'D:\\项目乙\\摘要.md', token: '重复文件'
  }] });
  assert.equal(await page.locator('.palette-result').count(), 1);
  await query.press('Enter');
  assert.deepEqual(await latest('openAuthorizedToken'), { type: 'openAuthorizedToken', token: '手册令牌' });
  await pick('目纲');
  assert.equal(await page.locator('#toc-list').isVisible(), true);
  await pick('暗色');
  assert.equal(await page.locator('html').getAttribute('data-theme'), 'light');
  await pick('全屏');
  assert.equal(await page.locator('.topbar').isVisible(), false);
  await page.keyboard.press('Control+k');
  await query.press('Escape');
  assert.equal(await panel.isVisible(), false);
  assert.equal(await page.locator('.topbar').isVisible(), false);
  await page.keyboard.press('Escape');
  await pick('设置');
  assert.equal(await page.locator('#settings-overlay').isVisible(), true);
  await page.keyboard.press('Escape');
  await pick('检查更新');
  assert.equal((await messages('checkUpdates')).length, 1);
  await pick('html');
  await waitFor('exportHtml');
  await pick('pdf');
  await waitFor('exportPdf');
  await send('exportPdfDone', { exportId: (await latest('exportPdf')).exportId });
  console.log('通过：命令面板快捷键、选项导航、标签与根目录模糊检索、迟到回执、授权打开与常用命令');

  await pick('编辑');
  const selectText = () => input.press('Control+a');
  for (const [key, marker] of [['b', '**'], ['i', '*']]) {
    const padded = '前 \t文字 内容　\n后';
    await input.fill(padded);
    await input.evaluate((el) => el.setSelectionRange(1, el.value.length - 1, 'backward'));
    await input.press('Control+' + key);
    assert.equal(await input.inputValue(), padded.replace('文字 内容', marker + '文字 内容' + marker));
    assert.deepEqual(await input.evaluate((el) =>
      [el.value.slice(el.selectionStart, el.selectionEnd), el.selectionDirection]), ['文字 内容', 'backward']);
    await input.press('Control+z');
    assert.equal(await input.inputValue(), padded);
    await input.fill(' \t\n　');
    await selectText();
    await input.press('Control+' + key);
    assert.equal(await input.inputValue(), ' \t\n　');
    assert.deepEqual(await input.evaluate((el) => [el.selectionStart, el.selectionEnd]), [0, 4]);
  }
  for (const [key, expected] of [['b', '**文字**'], ['i', '*文字*'], ['Backquote', '`文字`']]) {
    await input.fill('文字');
    await selectText();
    await input.press('Control+' + key);
    assert.equal(await input.inputValue(), expected);
    assert.equal(await page.locator('#toc-panel').isVisible(), true);
    await input.press('Control+z');
    assert.equal(await input.inputValue(), '文字');
  }
  const pasteText = (url) => input.evaluate((el, value) => {
    const clipboardData = new DataTransfer();
    clipboardData.setData('text/plain', value);
    return el.dispatchEvent(new ClipboardEvent('paste', { clipboardData, cancelable: true }));
  }, url);
  await selectText();
  assert.equal(await pasteText('https://example.org/a b'), true);
  assert.equal(await pasteText('file:///C:/hello'), true);
  assert.equal(await pasteText('https://example.org/page'), false);
  assert.equal(await input.inputValue(), '[文字](https://example.org/page)');
  await untilReady();
  assert.equal(await article.locator('a').getAttribute('href'), 'https://example.org/page');
  await save();
  assert.equal((await latest('saveFile')).content, '[文字](https://example.org/page)');
  await saveResult(await latest('saveFile'));
  await article.click({ position: { x: 2, y: 2 } });
  await page.keyboard.press('Control+b');
  assert.equal(await page.locator('#toc-panel').isVisible(), false);
  await send('fileUnavailable', {docId: 'blue'});
  await selectText();
  await input.press('Control+b');
  assert.equal(await input.inputValue(), '[文字](https://example.org/page)');
  console.log('通过：编辑快捷键、原生撤销、粘贴网址、草稿保存、只读限制和侧栏焦点');

  await reset();
  await open('tight', [
    '- ## 列表标题', '  正文一 **正文二** 正文三', '- 下一项', '',
    '[[#五级]] 和 [[#六级]]', '', '##### 五级', '', '###### 六级', '', '## 结束'
  ].join('\n'));
  await untilReady();
  const tightItem = article.locator('li').first();
  assert.equal(await tightItem.locator('p').count(), 0);
  assert.equal(await page.locator('.toc-link').count(), 2);
  assert.equal(await article.locator('h5 .fold-toggle, h6 .fold-toggle').count(), 0);
  const deepIds = () => article.locator('h5, h6').evaluateAll((headings) => headings.map((h) => h.id));
  const anchors = await deepIds();
  assert.ok(anchors.every(Boolean) && new Set(anchors).size === 2);
  assert.equal(await article.locator('h2').last().getAttribute('id'), 'heading-1');
  await tightItem.locator('.fold-toggle').click();
  assert.doesNotMatch(await tightItem.innerText(), /正文/);
  assert.equal(await article.locator('li').last().innerText(), '下一项');
  await page.emulateMedia({ media: 'print' });
  assert.match(await tightItem.innerText(), /正文一 正文二 正文三/);
  await page.emulateMedia({ media: 'screen' });
  assert.doesNotMatch(await tightItem.innerText(), /正文/);
  await clickExport('html');
  await waitFor('exportHtml');
  assert.deepEqual(await page.evaluate(() => {
    const html = window.outbox.find((msg) => msg.type === 'exportHtml').html;
    const doc = new DOMParser().parseFromString(html, 'text/html');
    return [
      doc.querySelector('li').textContent.replace(/\s+/g, ''),
      doc.querySelectorAll('.fold-text, .fold-hidden').length,
      ...Array.from(doc.querySelectorAll('.wiki-link'), (a) => doc.getElementById(a.hash.slice(1))?.tagName)
    ];
  }), ['列表标题正文一正文二正文三', 0, 'H5', 'H6']);
  await page.keyboard.press('Control+f');
  const search = page.locator('#search-input');
  await search.fill('正文');
  assert.match(await tightItem.innerText(), /正文一 正文二 正文三/);
  for (const previous of [() => search.press('Shift+Enter'), () => page.locator('#search-prev').click()]) {
    await send('activateDocument', { docId: 'tight' });
    assert.equal(await page.locator('#search-count').textContent(), '0/3');
    await previous();
    assert.equal(await page.locator('#search-count').textContent(), '3/3');
    assert.equal(await article.locator('mark.search-hit').last().evaluate((m) => m.classList.contains('current')), true);
    await search.press('Enter');
    assert.equal(await page.locator('#search-count').textContent(), '1/3');
  }
  assert.deepEqual(await deepIds(), anchors);
  console.log('通过：紧凑列表折叠、打印与导出还原正文、深层标题锚点、重绘后首次反向搜索');

  await reset();
  const longText = ['# 概览', '[[#目标]]', '## 章节', '段落一', '### 子节', '段落二', '#### 小节',
    '不会丢失的正文', '## 同级', '更多内容。\n\n'.repeat(45), '### 目标', '末段。\n\n'.repeat(35)].join('\n\n');
  const viewer = page.locator('#viewer-pane');
  const scrollTop = () => viewer.evaluate((el) => el.scrollTop);
  const fold = (id) => article.locator('#heading-' + id + ' .fold-toggle');
  const contents = article.getByText('不会丢失的正文');
  await open('long', longText);
  await untilReady();
  await fold(3).click();
  assert.equal(await contents.isVisible(), false);
  await fold(1).click();
  assert.equal(await fold(3).isVisible(), false);
  assert.equal(await fold(4).isVisible(), true);
  await fold(1).click();
  assert.equal(await contents.isVisible(), false);
  await fold(0).click();
  assert.equal(await fold(4).isVisible(), false);
  await clickExport('html');
  await waitFor('exportHtml');
  const exportedArticle = (await latest('exportHtml')).html.split('</head>')[1];
  assert.match(exportedArticle, /不会丢失的正文/);
  assert.doesNotMatch(exportedArticle, /fold-toggle|fold-hidden|aria-expanded/);
  await page.emulateMedia({ media: 'print' });
  assert.equal(await contents.isVisible(), true);
  assert.equal(await fold(0).isVisible(), false);
  assert.equal((await color('body'))[1], 'rgb(255, 255, 255)');
  assert.equal((await color('#heading-3'))[0], 'rgb(31, 35, 40)');
  await page.emulateMedia({ media: 'screen' });
  await page.locator('.toc-link').nth(3).click();
  assert.equal(await fold(3).isVisible(), true);
  assert.equal(await contents.isVisible(), false);
  await page.keyboard.press('Control+f');
  await page.locator('#search-input').fill('不会丢失');
  assert.equal(await article.locator('mark.search-hit').isVisible(), true);
  await page.keyboard.press('Escape');
  await fold(4).click();
  await article.locator('a.wiki-link').click();
  const atHeading = () => page.waitForFunction(() => {
    const heading = document.querySelector('#heading-5');
    return Math.abs(heading.getBoundingClientRect().top - document.querySelector('#viewer-pane').getBoundingClientRect().top - 18) < 2;
  });
  await atHeading();
  assert.equal(await fold(4).getAttribute('aria-expanded'), 'true');
  await viewer.hover();
  await page.mouse.wheel(0, 150);
  await page.waitForFunction(() => document.querySelector('#heading-5').getBoundingClientRect().top < 0);
  const remembered = await scrollTop();
  await page.keyboard.press('Control+w');
  await reset();
  await open('reopened', longText, 'D:\\long.md');
  await untilReady();
  assert.ok(Math.abs(await scrollTop() - remembered) < 2);
  await open('other', '其他内容');
  await send('activateDocument', { docId: 'reopened', fragment: encodeURIComponent('目标') });
  await atHeading();
  await page.keyboard.press('Control+w');
  await open('target', longText, 'D:\\long.md', encodeURIComponent('章节'));
  await untilReady();
  assert.ok(await scrollTop() < 300);
  await fold(1).click();
  await page.locator('.toc-link').nth(5).click();
  await atHeading();
  await page.keyboard.press('Control+w');
  await open('expanded', longText, 'D:\\long.md');
  await atHeading();
  await page.keyboard.press('Control+,');
  await page.locator('#btn-clear-recent').click();
  await page.keyboard.press('Escape');
  const afterScroll = () => page.evaluate(() => new Promise((resolve) =>
    requestAnimationFrame(() => requestAnimationFrame(resolve))));
  // 切回长文时恢复非零位置，等自动 scroll 送达后再切出，触发一次同步保存。
  await send('activateDocument', { docId: 'other' });
  await send('activateDocument', { docId: 'expanded' });
  await atHeading();
  await afterScroll();
  await send('activateDocument', { docId: 'other' });
  assert.equal(await page.evaluate(() => localStorage.getItem('markin.readingPositions')), null);
  await send('activateDocument', { docId: 'expanded' });
  await atHeading();
  const restoredTop = await scrollTop();
  await viewer.hover();
  await page.mouse.wheel(0, 150);
  await page.waitForFunction((top) => {
    const history = JSON.parse(localStorage.getItem('markin.readingPositions') || '[]');
    return history.some(([path, pos]) => path === 'd:\\long.md' && pos.top > top);
  }, restoredTop);
  await page.keyboard.press('Control+,');
  await page.locator('#btn-clear-recent').click();
  await page.keyboard.press('Escape');
  await page.keyboard.press('Control+w');
  assert.equal(await page.evaluate(() => localStorage.getItem('markin.readingPositions')), null);

  await open('debounce', longText);
  await edit();
  await untilReady();
  // 在同一事件循环内修改、滚动并切换，确保未跨过 120 毫秒的预览防抖窗口。
  const pendingPosition = await page.evaluate(() => {
    const editor = document.querySelector('#editor-textarea');
    editor.value += '\n\n追加内容';
    editor.dispatchEvent(new Event('input'));
    const pane = document.querySelector('#viewer-pane');
    pane.scrollTop = 350;
    const snapshot = [document.querySelector('#btn-export').disabled, pane.scrollTop];
    window.send({ type: 'activateDocument', docId: 'other' });
    return snapshot;
  });
  assert.deepEqual(pendingPosition, [true, 350]);
  await send('activateDocument', { docId: 'debounce' });
  await untilReady();
  await afterScroll();
  assert.ok(Math.abs(await scrollTop() - pendingPosition[1]) < 2);
  assert.match(await article.innerText(), /追加内容/);

  // 模拟已存满的历史，在长文中滚动一次，检查防抖保存、容量上限和最早条目淘汰。
  await reset();
  await page.evaluate(() => localStorage.setItem('markin.readingPositions',
    JSON.stringify(Array.from({ length: 100 }, (_, i) => ['doc' + i, { top: i + 1 }]))));
  const chapters = Array.from({length: 1000}, (_, i) => '## 第' + i + '章\n\n内容').join('\n\n');
  await open('many', chapters);
  await untilReady();
  await page.locator('.toc-link').last().click();
  await page.waitForFunction(() => JSON.parse(localStorage.getItem('markin.readingPositions')).at(-1)?.[1].index > 980);
  const stored = await page.evaluate(() => JSON.parse(localStorage.getItem('markin.readingPositions')));
  assert.equal(stored.length, 100);
  assert.equal(stored[0][0], 'doc1');
  assert.equal(stored.at(-1)[0], 'd:\\many.md');
  console.log('通过：嵌套折叠、同级边界、搜索与大纲展开、打印及 HTML 全文、重开续读与锚点优先');

  await reset();
  await open('a', 'original');
  await edit();
  await input.fill('changed');
  await send('fileReloaded', { docId: 'a', content: 'external', canWrite: false, diskHash: 'new' });
  await send('prepareExit', { exitId: 1 });
  await send('saveAllForExit', { exitId: 1 });
  assert.equal((await latest('saveAllDone')).allSaved, false);
  await send('saveAllForExit', { exitId: 1 });
  assert.equal((await messages('saveAllDone')).length, 1);
  await send('fileReloaded', { docId: 'a', content: 'external', canWrite: true, diskHash: 'new' });
  await open('b', 'other');
  await input.fill('changed again');
  await send('prepareExit', { exitId: 2 });
  await send('saveAllForExit', { exitId: 2 });
  const [a, b] = await messages('saveFile');
  const dismiss = (dialog) => dialog.dismiss();
  page.on('dialog', dismiss);
  await saveResult(a, 'saveConflict', { conflictHash: 'new' });
  await saveResult(b);
  assert.equal((await latest('saveAllDone')).allSaved, false);
  await send('prepareExit', { exitId: 3 });
  await send('saveAllForExit', { exitId: 3 });
  await input.evaluate((el) => {
    el.value = '退出期间仍有修改';
    el.dispatchEvent(new Event('input'));
  });
  await saveResult(await latest('saveFile'));
  assert.equal((await latest('saveAllDone')).allSaved, false);
  await save();
  const pending = await latest('saveFile');
  await send('prepareExit', { exitId: 4 });
  assert.notEqual((await latest('exitPrepared')).exitId, 4);
  await saveResult(pending);
  assert.deepEqual(await latest('exitPrepared'), { type: 'exitPrepared', exitId: 4, busy: false, dirtyNames: [] });
  await send('saveAllForExit', { exitId: 4 });
  assert.equal((await latest('saveAllDone')).allSaved, true);
  page.off('dialog', dismiss);
  console.log('通过：只读脏稿、冲突取消、退出期间追加修改、等待在途保存');

  // 使用浏览器虚拟时钟触发真正的超时回调，避免等待半分钟。
  await page.clock.install();
  await reset();
  await open('slow', '- [ ] task');
  await toggle();
  const lost = await latest('saveFile');
  await send('prepareExit', { exitId: 8 });
  page.once('dialog', (dialog) => {
    warning = dialog.message();
    return dialog.accept();
  });
  await page.clock.fastForward(31000);
  assert.match(warning, /D:\\slow\.md.*超时.*核对磁盘版本/);
  assert.equal((await latest('exitPrepared')).busy, true);
  await edit();
  assert.equal(await input.inputValue(), '- [x] task');
  await save();
  const manual = await latest('saveFile');
  assert.notEqual(manual.saveSeq, lost.saveSeq);
  assert.equal(manual.forceOverwrite, false);
  await saveResult(lost);
  assert.deepEqual((await latest('dirtyStateChanged')).dirtyNames, ['D:\\slow.md']);
  await input.fill('排队的修改');
  await save();
  await input.fill('- [ ] task');
  await send('prepareExit', { exitId: 9 });
  page.once('dialog', (dialog) => dialog.accept());
  await page.clock.fastForward(31000);
  assert.deepEqual(await latest('exitPrepared'), { type: 'exitPrepared', exitId: 9, busy: true, dirtyNames: ['D:\\slow.md'] });
  await saveResult(manual);
  await send('fileReloaded', { docId: 'slow', content: '磁盘上的旧请求', canWrite: true, diskHash: 'late' });
  assert.equal((await messages('saveFile')).length, 2);
  assert.equal((await messages('acceptDiskVersion')).length, 0);
  assert.equal(await input.inputValue(), '- [ ] task');
  assert.deepEqual((await latest('dirtyStateChanged')).dirtyNames, ['D:\\slow.md']);
  await save();
  const resumed = await latest('saveFile');
  assert.equal(resumed.diskHash, 'original');
  assert.equal(resumed.forceOverwrite, false);
  await saveResult(resumed);
  assert.deepEqual((await latest('dirtyStateChanged')).dirtyNames, []);
  assert.deepEqual(errors, []);
  console.log('通过：保存超时、迟到回执、保留任务勾选、撤回到旧基线、禁止自动重试与手动恢复');
  console.log('前端回归断言通过 ' + passed + ' 项');
}

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    await run(browser);
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
