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
  const open = (docId, content, filePath = 'D:\\' + docId + '.md') => send('fileOpened', {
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
  assert.equal(await page.locator('.mermaid-wrap svg :is(style, script, foreignObject, a, use, animate)').count(), 0);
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
  assert.deepEqual(await color('.markdown-body thead th'), ['rgb(255, 255, 255)', 'rgb(23, 104, 73)']);
  await edit();
  const editorBox = await input.boundingBox();
  const viewerBox = await page.locator('#viewer-pane').boundingBox();
  assert.ok(viewerBox.width > 300 && viewerBox.y > editorBox.y);
  console.log('通过：切换隔离、公式、沙箱图表、HTML 内联、PDF 就绪与锁定、打印和主题对比度、窄屏');

  await reset();
  const labels = 'flowchart TB\nA[校验 url] --> B[加载 image] --> C(调用 call) --> D{x < 10} --> E[List<string>] --> F["点击 link"]';
  const blocked = [
    'flowchart LR\nA --> B; click B "https://example.com"',
    'flowchart LR\nA[ok] --> B\nclick B call run()',
    'flowchart LR\nA --> B; style A fill:red',
    'flowchart LR\nA --> B\n%%{init: {"securityLevel": "loose"}}%%',
    'flowchart LR\nA@{ img: "https://example.com/a.png" }',
    'flowchart LR\nA["<img src=x>"]',
    'flowchart LR\nA["<b>HTML</b>"]',
    'flowchart LR\nA["&lt;script&gt;"]',
    'flowchart LR\nA["url(https://example.com)"]',
    'sequenceDiagram\nparticipant Alice\nlink Alice: Test @ https://example.com'
  ];
  await open('diagrams', [labels, ...blocked].map((code) => '~~~mermaid\n' + code + '\n~~~').join('\n\n'));
  await untilReady();
  const chart = page.locator('.mermaid-wrap svg');
  assert.equal(await chart.count(), 1);
  const chartText = (await chart.textContent()).replace(/\s/g, '');
  for (const label of ['校验url', '加载image', '调用call', 'x<10', 'List<string>', '点击link']) {
    assert.ok(chartText.includes(label), '图表遗漏节点文字 ' + label);
  }
  assert.deepEqual((await page.locator('pre code.language-mermaid').allTextContents()).map((s) => s.trim()), blocked);
  console.log('通过：Mermaid 节点文案、比较符和泛型，拦截交互指令、配置和外部资源');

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
