// 双引擎沙箱渲染：
// 1) 优先使用 beautiful-mermaid（内置 ELK 分层复合布局与极简现代主题）渲染 flowchart/graph/sequence/state/class/er/xychart；
// 2) 不支持的图表类型（如 mindmap/gantt/pie/gitGraph/timeline 等）或解析异常时，自动回退给官方 Mermaid 11 (strict)。

const BM_SUPPORTED_RE = /^\s*(?:flowchart|graph|sequenceDiagram|stateDiagram(?:-v2)?|classDiagram|erDiagram|xychart-beta)\b/i;

function preprocessForFallbackMermaid(code) {
  if (typeof code !== 'string' || !code.trim() || code.length > 50000) return null;
  // 转义节点文案中的泛型（如 List<string>），避免被 Mermaid htmlLabels 当作未知 HTML 标签剥离。
  const labels = /"[^"\r\n]*"|\[[^\[\];\r\n]*\]|\([^();\r\n]*\)|\{[^{};\r\n]*\}|\|[^|;\r\n]*\|/g;
  return code.replace(labels, (text) => text.replace(/(\w)<([a-z_]\w*)>/gi, '$1&lt;$2&gt;'));
}

function getBeautifulMermaidOptions(isDark) {
  const font = '-apple-system, BlinkMacSystemFont, "Segoe UI", "Microsoft YaHei UI", "PingFang SC", sans-serif';
  if (isDark) {
    return {
      bg: '#181b20',
      fg: '#e6edf3',
      line: '#6b7280',
      accent: '#9ca3af',
      muted: '#9ca3af',
      surface: '#22262e',
      border: '#3a414d',
      font,
      padding: 28,
      transparent: true
    };
  }
  return {
    bg: '#ffffff',
    fg: '#1f2328',
    line: '#64748b',
    accent: '#475569',
    muted: '#64748b',
    surface: '#f8fafc',
    border: '#cbd5e1',
    font,
    padding: 28,
    transparent: true
  };
}

// 沙箱内处理父页面传入的一批图表。每批使用独立消息端口，完成后销毁沙箱框架。
window.addEventListener('message', async (event) => {
  if (event.source !== window.parent || event.origin !== 'https://markin.app' || !event.ports[0]) return;
  const { diagrams, theme } = event.data;
  const isDark = theme === 'dark';
  const bm = window.beautifulMermaid;
  const bmOpts = getBeautifulMermaidOptions(isDark);
  let fallbackInitialized = false;
  const result = [];

  try {
    for (const code of diagrams) {
      let svg = null;
      if (typeof code === 'string' && code.trim() && code.length <= 50000) {
        // 1. 优先尝试 beautiful-mermaid（ELK 复合横排 + 极简分层主题）
        if (bm && typeof bm.renderMermaidSVGAsync === 'function' && BM_SUPPORTED_RE.test(code)) {
          try {
            svg = await bm.renderMermaidSVGAsync(code, bmOpts);
          } catch {
            svg = null;
          }
        }

        // 2. 自动回退官方 Mermaid 11（兼容 mindmap/gantt/pie/gitGraph/timeline 等全部图表）
        if (!svg && window.mermaid) {
          if (!fallbackInitialized) {
            window.mermaid.initialize({
              startOnLoad: false,
              theme: isDark ? 'dark' : 'default',
              fontFamily: bmOpts.font,
              securityLevel: 'strict',
              htmlLabels: true,
              flowchart: { htmlLabels: true, useMaxWidth: true },
              suppressErrorRendering: true,
              maxTextSize: 50000,
              maxEdges: 500,
              secure: ['secure', 'securityLevel', 'startOnLoad', 'theme', 'maxTextSize', 'maxEdges', 'suppressErrorRendering']
            });
            fallbackInitialized = true;
          }
          const source = preprocessForFallbackMermaid(code);
          if (source) {
            try {
              svg = (await window.mermaid.render('mmd-' + result.length, source)).svg;
            } catch {
              svg = null;
            }
          }
        }
      }
      result.push(svg);
    }
  } finally {
    event.ports[0].postMessage(result);
    event.ports[0].close();
  }
}, { once: true });
