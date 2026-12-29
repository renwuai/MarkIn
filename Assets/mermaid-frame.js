// 只允许内置静态图表。配置、实体编码和外部资源语法在节点文案内也不放行。
function staticDiagramSource(code) {
  if (code.length > 30000 ||
      !/^\s*(?:flowchart|graph|sequenceDiagram|classDiagram|stateDiagram(?:-v2)?|erDiagram|gantt|pie|gitGraph|journey|timeline|quadrantChart)\b/i.test(code) ||
      /%%\s*\{|@\s*\{|#\w+;|&\w+;|\burl\s*\(|\b(?:href|src)\s*=|\]\s*\(/i.test(code)) return null;

  // 只略过同一语句内成对的文本分隔符，保留换行、分号后的指令和图表内部的交互语法。
  const labels = /"[^";\r\n]*"|\[[^\[\];\r\n]*\]|\([^();\r\n]*\)|\{[^{};\r\n]*\}|\|[^|;\r\n]*\|/g;
  const syntax = code.replace(labels, ' ');
  if (/\b(?:click|href|links?|callback|call|classDef|style|linkStyle|icon|image|url)\b/i.test(syntax)) return null;

  // Mermaid 会把 List<string> 的类型实参当作标签剥离。只转义文案中的泛型和比较符，仍拒绝原始 HTML。
  const source = code.replace(labels, (text) => text
    .replace(/(\w)<([a-z_]\w*)>/gi, '$1&lt;$2&gt;')
    .replace(/<(?![!?/]|[a-z][\w.:-]*(?=[\s/>]))/gi, '&lt;'));
  return source.length > 30000 || /<[^-]/.test(source) ? null : source;
}

// 沙箱内只处理父页面提供的一批静态图表。每批使用独立的消息端口，处理后销毁整个框架。
window.addEventListener('message', async (event) => {
  if (event.source !== window.parent || event.origin !== 'https://markin.app' || !event.ports[0]) return;
  const { diagrams, theme } = event.data;
  const result = [];
  try {
    window.mermaid.initialize({
      startOnLoad: false,
      theme: theme === 'dark' ? 'dark' : 'default',
      securityLevel: 'strict',
      htmlLabels: false,
      flowchart: { htmlLabels: false },
      suppressErrorRendering: true,
      maxTextSize: 30000,
      maxEdges: 300,
      secure: ['secure', 'securityLevel', 'startOnLoad', 'htmlLabels', 'flowchart',
        'theme', 'themeCSS', 'themeVariables', 'maxTextSize', 'maxEdges', 'suppressErrorRendering']
    });
    for (const code of diagrams) {
      let svg = null;
      const source = staticDiagramSource(code);
      if (source) {
        try {
          svg = (await window.mermaid.render('mmd-' + result.length, source)).svg;
        } catch {
          // 无法渲染时保留原文。
        }
      }
      result.push(svg);
    }
  } finally {
    event.ports[0].postMessage(result);
    event.ports[0].close();
  }
}, { once: true });
