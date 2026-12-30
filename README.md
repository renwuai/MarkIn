# 瞬阅 MarkIn · 轻量级常驻后台 Windows Markdown 查看器

专为 Windows 打造的轻量、常驻后台 Markdown 查看器。复用系统自带 WebView2（无 Electron 冗余内核），支持系统托盘常驻、单实例命名管道唤起与按需切换的轻量编辑模式。

> **许可说明**：本项目源码公开，采用自定义限制性许可 **`MITNC-1.0`（MIT + NO CLAUDE）**（非 OSI 标准开源协议；除排除条款指定的 Anthropic/Claude 及其关联主体外，对其他所有人授予标准 MIT 权限）。内置的第三方前端与 SDK 组件均保留其各自原有开源许可，详见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。

## 特性

- **常驻托盘，快速唤起**：关闭窗口自动隐藏到系统托盘，双击 `.md` 通过单实例命名管道直接唤起并置前。
- **离线渲染与安全隔离**：内置 DOMPurify 净化、严格 CSP 与 Mermaid 严格模式；按需懒加载 `highlight.js`、KaTeX（含本地 WOFF2 字体）与 Mermaid。
- **6 套主流排版主题**：内置 GitHub 官方（亮/暗双模式）、掘金经典、VuePress、SmartBlue、Channing Cyan 与 Newsprint 印刷风格。
- **多标签 + 大纲与文件夹树**：支持多文档切换、滚动同步高亮大纲、目录树浏览（`Ctrl+B`）及内置《使用指南》。
- **长文阅读**　点击一至四级标题左侧的三角可折叠章节。大纲和搜索会展开目标所在的章节，打印和导出始终保留全文。最近 100 篇文档的阅读位置保存在本机，清空最近记录时一并清除。
- **提示卡片与高亮**　支持 `> [!NOTE]`、`TIP`、`IMPORTANT`、`WARNING`、`CAUTION` 和 `==高亮文字==`。点击图片或 Mermaid 图表可放大，滚轮缩放，拖动平移，双击复位，按 `Esc` 关闭。
- **双链跳转**　用 `[[文档]]`、`[[文档|别名]]`、`[[文档#标题]]` 打开相对路径的文档，省略扩展名时自动补上 `.md`。用 `[[#标题]]` 在当前文档内跳转。
- **文件热重载与无损保存**：自动识别 UTF-8 / UTF-16 / GB18030 编码与原始换行符，同目录临时文件原子落盘，外部修改冲突检测与退出前未保存提醒。
- **按需轻量编辑（`Ctrl+E`）**：默认纯查看零负担，需要改几个字或贴图时按 `Ctrl+E` 切出分屏编辑，`Ctrl+S` 原子保存。
- **一键导出**：支持 WebView2 原生导出白底 PDF 与净化后的单文件 HTML。
- **GitHub 自动更新**：每 24 小时静默检查 GitHub Releases，设置与托盘支持随时手动检查，下载便携包并强制校验 `SHA256SUMS.txt` 后自动安全替换重启。

## 文档读写与导出

- 检测到无法无损解码的内容时，文档以只读模式打开。遇到外部修改时保留当前草稿，覆盖确认只适用于确认时的磁盘版本。保存失败或仍有未保存的修改时会中断保存退出。
- 点击指向当前目录之外的相对 Markdown 链接时，先核对完整路径，确认后仅打开该文件。文档和本地资源路径不经过符号链接、目录联接等重解析点。
- 本地图片限当前文档目录及其子目录，支持 PNG、JPEG、GIF、WebP，单张最大 10 MiB。独立 HTML 内联图片、主题、高亮和公式字体。每次引用图片都计入 12 MiB 合计限额，发送到宿主的 HTML 最多 32 MiB，仅保留 HTTP(S) 外链和有效页内锚点。
- 保存超过 30 秒仍未收到结果时会保留草稿并停止排队保存。请先核对磁盘版本，再决定是否手动重试。
- Markdown 中的原始 HTML 按文本显示。Mermaid 在隔离框架中渲染，禁止文档配置、交互脚本与外部资源。受限图表显示源代码。

## 快捷键

| 快捷键 | 功能 |
| :--- | :--- |
| `Ctrl+O` | 打开 Markdown 文件 |
| `Ctrl+E` | 切换轻量编辑 / 分屏预览 |
| `Ctrl+S` | 保存修改（编辑模式下） |
| `Ctrl+K` / `Ctrl+P` | 搜索标签页、当前根目录的 `.md` 文件和命令。用上下键选择，回车执行 |
| `Ctrl+B` | 源码区内加粗选中文字，其他区域显示或隐藏侧栏 |
| `Ctrl+I` / `` Ctrl+` `` | 将源码选区设为斜体或行内代码 |
| `Ctrl+V` | 在源码区选中文字后粘贴 HTTP 或 HTTPS 地址，自动生成链接 |
| `Ctrl+F` | 页内高亮搜索 |
| `Ctrl+W` | 关闭当前标签页 |
| `Ctrl+,` | 打开设置界面 |
| `F11` | 专注全屏阅读 |
| `Ctrl + +/-/0` | 放大 / 缩小 / 重置字号 |

## 安装与使用

- **系统要求**：Windows 10 / 11 (x64)，需 [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) 与 Microsoft Edge WebView2 Runtime（Win11 及多数 Win10 已内置）
- **推荐普通用户**：前往 [Releases](https://github.com/renwuai/MarkIn/releases) 下载 `MarkIn-Setup-x.y.z.exe` 安装程序（约 3.7 MB），安装时会自动检测 `.NET 8` 运行环境，若缺失将直接中文引导前往微软官网下载。
- **便携版用户**：完整解压 `MarkIn-x.y.z-win-x64.zip`（约 2.4 MB）后运行 `MarkIn.exe`（若缺少 `.NET 8` 环境，启动时系统会自动弹窗引导下载）；若移动了便携目录，请在设置中重新开关「开机自启」或「注册 `.md` 打开方式」以更新路径。

## 本地开发与打包

需要 .NET 8 SDK（生成安装包需额外安装 Inno Setup 6）：

```powershell
dotnet build -c Release
# 仅打包便携版 ZIP 与 SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File scripts/publish-portable.ps1
# 一键打包便携版 ZIP + Windows 安装程序 Setup.exe + SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File scripts/publish-installer.ps1
```

打包脚本会核对 `licenses/` 与第三方声明，并比对本机 NuGet 包中的许可原文。请先构建项目以还原依赖。

回归测试可分别运行以下命令。前端测试需要本机 Edge，以及 Node.js 可加载的 Playwright 模块。

```powershell
dotnet run --project tests/DocumentSession.Tests.csproj -c Release
dotnet run --project tests/SingleInstance.Tests.csproj -c Release
dotnet run --project tests/Host.Tests.csproj -c Release
node scripts/test-frontend.cjs
```

## 许可协议

MIT + NO CLAUDE License (`LicenseRef-MITNC-1.0`)，详见 [LICENSE](LICENSE) 与 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。
