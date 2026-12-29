// 在首屏样式解析前同步写入初始主题与加载态，彻底消除冷启动白闪及启动页闪现，并兼容严格 CSP
(function () {
  var params = new URLSearchParams(location.search);
  var t = params.get('theme');
  if (t === 'dark' || t === 'light') {
    document.documentElement.setAttribute('data-theme', t);
  }
  if (params.get('opening') === '1') {
    document.documentElement.setAttribute('data-opening', '1');
  }
})();
