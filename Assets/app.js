(() => {
  const post = (msg) => window.chrome?.webview?.postMessage(msg);

  const state = {
    // 每个文档保留已接受的正文、递增的草稿修订号、一个在途快照和最后一次排队保存的快照。
    tabs: [],
    activeDocId: null,
    editorBoundDocId: null,
    renderSeq: 0,
    saveSeq: 0,
    dirReqId: 0,
    dirChildReqId: 0,
    dirSearchReqId: 0,
    dirSearchTimer: null,
    pendingDirChildren: new Map(),
    lastListedRoot: '',
    lastNavigatedFromDir: '',
    pendingImageRequests: new Map(),
    preview: null,
    exit: null,
    pdf: null,
    exportSeq: 0,
    recentFiles: [],
    settings: {
      theme: 'system',
      zoomPercent: 100,
      showToc: true,
      smoothTocScroll: true,
      alwaysOnTop: false,
      showTrayIcon: true,
      minimizeToTray: true,
      autoReload: true,
      autoFitWindow: true,
      autoCheckUpdates: true,
      contentWidth: 'standard',
      readingPreset: 'github',
      autoStart: false,
      fileAssociated: false
    },
    editMode: false,
    focusMode: false,
    sidebarTab: 'toc',
    directoryTree: null,
    tocHeadings: [],
    tocLinks: [],
    visibleHeadings: null,
    activeTocIndex: -1,
    searchHits: [],
    searchIndex: -1
  };

  const els = {
    appShell: document.getElementById('app'),
    tabsBar: document.getElementById('tabs-bar'),
    tocPanel: document.getElementById('toc-panel'),
    tocList: document.getElementById('toc-list'),
    filesPane: document.getElementById('files-pane'),
    filesList: document.getElementById('files-list'),
    filesSearchResults: document.getElementById('files-search-results'),
    btnDirUp: document.getElementById('btn-dir-up'),
    btnDirLocate: document.getElementById('btn-dir-locate'),
    dirRootName: document.getElementById('dir-root-name'),
    dirSearchInput: document.getElementById('dir-search-input'),
    sideTabToc: document.getElementById('side-tab-toc'),
    sideTabFiles: document.getElementById('side-tab-files'),
    editorPane: document.getElementById('editor-pane'),
    editorTextarea: document.getElementById('editor-textarea'),
    editorDirty: document.getElementById('editor-dirty'),
    viewerPane: document.getElementById('viewer-pane'),
    welcomeView: document.getElementById('welcome-view'),
    loadingView: document.getElementById('loading-view'),
    loadingFile: document.getElementById('loading-file'),
    recentShelf: document.getElementById('recent-shelf'),
    markdownBody: document.getElementById('markdown-body'),
    statusPath: document.getElementById('status-path'),
    statusWords: document.getElementById('status-words'),
    statusReadtime: document.getElementById('status-readtime'),
    statusProgress: document.getElementById('status-progress'),
    statusUpdated: document.getElementById('status-updated'),
    statusZoom: document.getElementById('status-zoom'),
    hljsTheme: document.getElementById('hljs-theme'),
    mdThemeCss: document.getElementById('md-theme-css'),
    btnOpen: document.getElementById('btn-open'),
    btnToc: document.getElementById('btn-toc'),
    btnEdit: document.getElementById('btn-edit'),
    btnSearch: document.getElementById('btn-search'),
    btnExport: document.getElementById('btn-export'),
    exportMenu: document.getElementById('export-menu'),
    exportPdf: document.getElementById('export-pdf'),
    exportHtml: document.getElementById('export-html'),
    btnFocus: document.getElementById('btn-focus'),
    focusExitBtn: document.getElementById('focus-exit-btn'),
    btnTheme: document.getElementById('btn-theme'),
    btnPin: document.getElementById('btn-pin'),
    btnSettings: document.getElementById('btn-settings'),
    btnSave: document.getElementById('btn-save'),
    settingsOverlay: document.getElementById('settings-overlay'),
    settingsClose: document.getElementById('settings-close'),
    segTheme: document.getElementById('seg-theme'),
    segPreset: document.getElementById('seg-preset'),
    segWidth: document.getElementById('seg-width'),
    setZoom: document.getElementById('set-zoom'),
    setZoomVal: document.getElementById('set-zoom-val'),
    setShowToc: document.getElementById('set-show-toc'),
    setSmoothToc: document.getElementById('set-smooth-toc'),
    setAutoFit: document.getElementById('set-auto-fit'),
    setShowTray: document.getElementById('set-show-tray'),
    setMinimizeTray: document.getElementById('set-minimize-tray'),
    setAutoStart: document.getElementById('set-auto-start'),
    setFileAssoc: document.getElementById('set-file-assoc'),
    setAutoReload: document.getElementById('set-auto-reload'),
    setPin: document.getElementById('set-pin'),
    setRecentDesc: document.getElementById('set-recent-desc'),
    btnClearRecent: document.getElementById('btn-clear-recent'),
    setAutoUpdate: document.getElementById('set-auto-update'),
    setUpdateDesc: document.getElementById('set-update-desc'),
    btnCheckUpdate: document.getElementById('btn-check-update'),
    settingsVersion: document.getElementById('settings-version'),
    updateOverlay: document.getElementById('update-overlay'),
    updateClose: document.getElementById('update-close'),
    updateCurVer: document.getElementById('update-cur-ver'),
    updateNewVer: document.getElementById('update-new-ver'),
    updateNotes: document.getElementById('update-notes'),
    updateProgressWrap: document.getElementById('update-progress-wrap'),
    updateProgressText: document.getElementById('update-progress-text'),
    updateProgressPct: document.getElementById('update-progress-pct'),
    updateProgressBar: document.getElementById('update-progress-bar'),
    updateError: document.getElementById('update-error'),
    btnUpdateRelease: document.getElementById('btn-update-release'),
    btnUpdateLater: document.getElementById('btn-update-later'),
    btnUpdateNow: document.getElementById('btn-update-now'),
    welcomeOpen: document.getElementById('welcome-open'),
    welcomeGuide: document.getElementById('welcome-guide'),
    searchBar: document.getElementById('search-bar'),
    searchInput: document.getElementById('search-input'),
    searchCount: document.getElementById('search-count'),
    searchPrev: document.getElementById('search-prev'),
    searchNext: document.getElementById('search-next'),
    searchClose: document.getElementById('search-close'),
    toast: document.getElementById('toast')
  };

  let toastTimer = null;
  let editRenderTimer = null;
  const loadedScripts = new Map();
  const loadedCss = new Map();

  function loadScriptOnce(src) {
    if (loadedScripts.has(src)) return loadedScripts.get(src);
    const p = new Promise((resolve, reject) => {
      const s = document.createElement('script');
      s.src = src;
      s.onload = resolve;
      s.onerror = reject;
      document.head.appendChild(s);
    });
    loadedScripts.set(src, p);
    return p;
  }

  function loadCssOnce(href) {
    if (loadedCss.has(href)) return loadedCss.get(href);
    const link = document.createElement('link');
    link.rel = 'stylesheet';
    link.href = href;
    const ready = new Promise((resolve, reject) => {
      link.onload = resolve;
      link.onerror = reject;
    });
    loadedCss.set(href, ready);
    document.head.appendChild(link);
    return ready;
  }

  function showToast(message) {
    els.toast.textContent = message;
    els.toast.classList.remove('hidden');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => els.toast.classList.add('hidden'), 2400);
  }

  function getActiveTab() {
    return state.tabs.find((t) => t.docId === state.activeDocId) || null;
  }

  function dirtyNames() {
    return state.tabs.filter((t) => t.dirty || t.inFlightSave || t.queuedSave).map((t) => t.path);
  }

  function notifyDirtyStateToHost() {
    post({ type: 'dirtyStateChanged', dirtyNames: dirtyNames() });
  }

  function updateDraft(tab, content) {
    tab.revision++;
    tab.draftContent = content;
    tab.dirty = tab.saveUncertain || content !== tab.content;
    if (state.activeDocId === tab.docId) {
      invalidatePreview();
      els.editorDirty.classList.toggle('hidden', !tab.dirty);
    }
    renderTabs();
    notifyDirtyStateToHost();
  }

  function isLocked() {
    return Boolean(state.exit || state.pdf);
  }

  function refreshLock() {
    if (isLocked()) closeLightbox();
    els.appShell.inert = isLocked();
    syncEditorBinding(false);
    updateExportButtons();
  }

  function resolveDarkTheme() {
    if (state.settings.theme === 'dark') return true;
    if (state.settings.theme === 'light') return false;
    return window.matchMedia('(prefers-color-scheme: dark)').matches;
  }

  function applyTheme() {
    const isDark = resolveDarkTheme();
    document.documentElement.setAttribute('data-theme', isDark ? 'dark' : 'light');
    applyReadingPreset();
    if (state.activeDocId && els.markdownBody.querySelector('.mermaid-wrap')) {
      renderActiveDocument(true);
    }
  }

  function applyZoom() {
    const scale = state.settings.zoomPercent / 100;
    els.markdownBody.style.fontSize = `${(15.5 * scale).toFixed(2)}px`;
    els.statusZoom.textContent = `${state.settings.zoomPercent}%`;
    if (els.setZoom) {
      els.setZoom.value = String(state.settings.zoomPercent);
      els.setZoomVal.textContent = `${state.settings.zoomPercent}%`;
    }
  }

  function applyContentWidth() {
    const map = { cozy: '740px', standard: '860px', wide: '1080px', full: 'none' };
    els.markdownBody.style.maxWidth = map[state.settings.contentWidth] || '860px';
  }

  function applyReadingPreset() {
    const valid = ['github', 'juejin', 'vuepress', 'smartblue', 'channing-cyan', 'newsprint'];
    const preset = valid.includes(state.settings.readingPreset) ? state.settings.readingPreset : 'github';
    state.settings.readingPreset = preset;
    document.documentElement.setAttribute('data-preset', preset);

    const isDark = resolveDarkTheme();
    document.documentElement.setAttribute('data-light-md-theme', 'false');
    if (preset === 'github') {
      els.mdThemeCss.href = isDark ? './vendor/themes/github-dark.css' : './vendor/themes/github-light.css';
      els.hljsTheme.href = isDark ? './vendor/hljs-dark.css' : './vendor/hljs-light.css';
    } else if (preset === 'newsprint') {
      els.mdThemeCss.href = './vendor/themes/newsprint.css';
      els.hljsTheme.href = isDark ? './vendor/hljs-dark.css' : './vendor/hljs-light.css';
    } else {
      els.mdThemeCss.href = `./vendor/themes/${preset}.css`;
      // 暗黑模式下统一使用深色语法高亮；亮色模式下 VuePress 代码块为深色 #282c34 也搭配深色高亮
      els.hljsTheme.href = (isDark || preset === 'vuepress') ? './vendor/hljs-dark.css' : './vendor/hljs-light.css';
    }
  }

  function applyFocusMode() {
    els.appShell.classList.toggle('focus-mode', state.focusMode);
    els.focusExitBtn.classList.toggle('hidden', !state.focusMode);
    els.btnFocus.classList.toggle('active', state.focusMode);
  }

  function resetDirectoryView() {
    clearTimeout(state.dirSearchTimer);
    state.dirSearchTimer = null;
    state.dirReqId++;
    state.dirChildReqId++;
    state.dirSearchReqId++;
    state.pendingDirChildren.clear();
    state.directoryTree = null;
    state.lastListedRoot = '';
    els.dirRootName.textContent = '未打开文件夹';
    els.dirRootName.title = '';
    els.btnDirUp.disabled = true;
    els.btnDirLocate.disabled = !getActiveTab();
    els.dirSearchInput.value = '';
    els.filesList.innerHTML = '';
    els.filesSearchResults.innerHTML = '';
    els.filesSearchResults.classList.add('hidden');
    els.filesList.classList.remove('hidden');
  }

  function clearDirectorySearch(notifyHost = true) {
    clearTimeout(state.dirSearchTimer);
    state.dirSearchTimer = null;
    state.dirSearchReqId++;
    if (els.dirSearchInput.value) els.dirSearchInput.value = '';
    els.filesSearchResults.innerHTML = '';
    els.filesSearchResults.classList.add('hidden');
    els.filesList.classList.remove('hidden');
    if (notifyHost) post({ type: 'cancelDirectorySearch' });
  }

  function syncDirectoryActiveHighlight() {
    const active = getActiveTab();
    const activePathLower = active ? active.path.toLowerCase() : '';
    els.btnDirLocate.disabled = !active;
    els.filesList.querySelectorAll('.tree-file').forEach((el) => {
      el.classList.toggle('active', Boolean(activePathLower && el.dataset.path === activePathLower));
    });
    els.filesSearchResults.querySelectorAll('.dir-search-item').forEach((el) => {
      el.classList.toggle('active', Boolean(activePathLower && el.dataset.path === activePathLower));
    });
  }

  function requestDirectoryForActiveDoc() {
    const active = getActiveTab();
    if (!active) return;
    clearDirectorySearch(true);
    state.pendingDirChildren.clear();
    const reqId = ++state.dirReqId;
    post({ type: 'listDirectory', docId: active.docId, reqId });
  }

  function requestDirectoryRootByToken(dirToken, fromDirPath = '') {
    if (!dirToken) return;
    clearDirectorySearch(true);
    state.pendingDirChildren.clear();
    state.lastNavigatedFromDir = fromDirPath ? fromDirPath.toLowerCase() : '';
    const reqId = ++state.dirReqId;
    els.filesList.innerHTML = '<div class="tree-hint">正在读取目录…</div>';
    post({ type: 'listDirectoryByToken', dirToken, reqId, mode: 'root' });
  }

  function requestDirectoryIfNeeded(force = false) {
    if (!state.settings.showToc || state.sidebarTab !== 'files') return;
    const active = getActiveTab();
    els.btnDirLocate.disabled = !active;
    // 已有锁定根目录时不再随文档切换跳目录，仅更新高亮；仅首次打开或显式定位时才切换根目录。
    if (!force && state.directoryTree && state.directoryTree.rootToken) {
      syncDirectoryActiveHighlight();
      return;
    }
    if (!active) return;
    requestDirectoryForActiveDoc();
  }

  function switchSidebarTab(tabName) {
    state.sidebarTab = tabName;
    els.sideTabToc.classList.toggle('active', tabName === 'toc');
    els.sideTabFiles.classList.toggle('active', tabName === 'files');
    els.tocList.classList.toggle('hidden', tabName !== 'toc');
    els.filesPane.classList.toggle('hidden', tabName !== 'files');
    if (tabName === 'files') {
      requestDirectoryIfNeeded(false);
    }
  }

  function buildDirectoryEntries(nodes, container, truncated) {
    const activeTab = getActiveTab();
    const activePathLower = activeTab ? activeTab.path.toLowerCase() : '';

    if (!nodes || !nodes.length) {
      const empty = document.createElement('div');
      empty.className = 'tree-hint';
      empty.textContent = '此目录下暂无 Markdown 文件';
      container.appendChild(empty);
      return;
    }

    const fromDir = state.lastNavigatedFromDir;
    const primaryNodes = [];
    const largeUnknownDirs = [];
    for (const node of nodes) {
      if (node.type === 'dir' && node.unverifiedLarge) {
        largeUnknownDirs.push(node);
      } else {
        primaryNodes.push(node);
      }
    }

    const appendNode = (node, targetContainer) => {
      if (node.type === 'dir') {
        const wrap = document.createElement('div');
        const row = document.createElement('div');
        const nodePathLower = (node.path || '').toLowerCase();
        const isOriginDir = Boolean(fromDir && (nodePathLower === fromDir || fromDir.startsWith(nodePathLower + '\\')));
        row.className = `tree-dir-row${isOriginDir ? ' origin-dir' : ''}`;

        const label = document.createElement('div');
        label.className = 'tree-dir-label';
        label.textContent = `▸ ${node.name}`;
        label.title = node.path || node.name;

        const enterBtn = document.createElement('button');
        enterBtn.className = 'tree-dir-enter';
        enterBtn.type = 'button';
        enterBtn.textContent = '→';
        enterBtn.title = `进入「${node.name}」设为根目录`;
        enterBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          requestDirectoryRootByToken(node.dirToken);
        });

        const childrenBox = document.createElement('div');
        childrenBox.className = 'tree-children hidden';
        let loaded = false;
        let loading = false;

        label.addEventListener('click', () => {
          const willOpen = childrenBox.classList.contains('hidden');
          if (willOpen) {
            childrenBox.classList.remove('hidden');
            label.textContent = `▾ ${node.name}`;
            if (!loaded && !loading) {
              loading = true;
              childrenBox.innerHTML = '<div class="tree-hint">加载中…</div>';
              const reqId = ++state.dirChildReqId;
              state.pendingDirChildren.set(reqId, {
                dirToken: node.dirToken,
                box: childrenBox,
                onDone: () => { loaded = true; loading = false; }
              });
              post({ type: 'listDirectoryByToken', dirToken: node.dirToken, reqId, mode: 'children' });
            }
          } else {
            childrenBox.classList.add('hidden');
            label.textContent = `▸ ${node.name}`;
          }
        });

        row.appendChild(label);
        row.appendChild(enterBtn);
        wrap.appendChild(row);
        wrap.appendChild(childrenBox);
        targetContainer.appendChild(wrap);
      } else {
        const fileEl = document.createElement('div');
        const pathLower = (node.path || '').toLowerCase();
        const isActive = Boolean(activePathLower && pathLower === activePathLower);
        fileEl.className = `tree-file${isActive ? ' active' : ''}`;
        fileEl.dataset.path = pathLower;
        fileEl.textContent = node.name;
        fileEl.title = node.path;
        fileEl.addEventListener('click', () => post({ type: 'openAuthorizedToken', token: node.token }));
        targetContainer.appendChild(fileEl);
      }
    };

    if (!primaryNodes.length && largeUnknownDirs.length) {
      const tip = document.createElement('div');
      tip.className = 'tree-hint';
      tip.textContent = '当前层级未快速发现 Markdown 文件';
      container.appendChild(tip);
    }

    for (const node of primaryNodes) {
      appendNode(node, container);
    }

    if (largeUnknownDirs.length) {
      const groupWrap = document.createElement('div');
      groupWrap.className = 'tree-large-group';
      const toggle = document.createElement('div');
      toggle.className = 'tree-large-toggle';
      toggle.textContent = `▸ 未完全扫描的大型目录 (${largeUnknownDirs.length})`;
      toggle.title = '这些目录文件数量极大，未在快速扫描预算内完成检查，点开后可按需展开';
      const groupBox = document.createElement('div');
      groupBox.className = 'tree-children hidden';
      toggle.addEventListener('click', () => {
        const collapsed = groupBox.classList.toggle('hidden');
        toggle.textContent = `${collapsed ? '▸' : '▾'} 未完全扫描的大型目录 (${largeUnknownDirs.length})`;
      });
      for (const node of largeUnknownDirs) {
        appendNode(node, groupBox);
      }
      groupWrap.appendChild(toggle);
      groupWrap.appendChild(groupBox);
      container.appendChild(groupWrap);
    }

    if (truncated) {
      const tip = document.createElement('div');
      tip.className = 'tree-hint';
      tip.textContent = '当前目录项较多，已截取前 500 项，可用上方搜索快速定位';
      container.appendChild(tip);
    }
  }

  function renderDirectoryTree(tree) {
    if (tree.reqId && tree.reqId !== state.dirReqId) return;
    state.directoryTree = tree;
    state.lastListedRoot = tree.rootPath || '';
    state.pendingDirChildren.clear();

    els.dirRootName.textContent = `📁 ${tree.rootName || ''}`;
    els.dirRootName.title = tree.rootPath || '';
    els.btnDirUp.disabled = !tree.parentToken;
    els.btnDirUp.title = tree.parentName ? `上一级：${tree.parentName}` : '已在最顶层目录';
    els.btnDirLocate.disabled = !getActiveTab();

    els.filesList.innerHTML = '';
    buildDirectoryEntries(tree.nodes || [], els.filesList, Boolean(tree.truncated));
    const originEl = els.filesList.querySelector('.tree-dir-row.origin-dir');
    if (originEl) {
      originEl.scrollIntoView({ block: 'nearest' });
    }
    state.lastNavigatedFromDir = '';
  }

  function renderDirectoryChildren(msg) {
    const pending = state.pendingDirChildren.get(msg.reqId);
    if (!pending) return;
    state.pendingDirChildren.delete(msg.reqId);
    pending.onDone();
    pending.box.innerHTML = '';
    buildDirectoryEntries(msg.nodes || [], pending.box, Boolean(msg.truncated));
  }

  function scheduleDirectorySearch() {
    clearTimeout(state.dirSearchTimer);
    const query = els.dirSearchInput.value.trim();
    if (!query) {
      clearDirectorySearch(true);
      return;
    }
    if (!state.directoryTree || !state.directoryTree.rootToken) return;

    els.filesList.classList.add('hidden');
    els.filesSearchResults.classList.remove('hidden');
    els.filesSearchResults.innerHTML = '<div class="tree-hint">正在搜索…</div>';

    state.dirSearchTimer = setTimeout(() => {
      const reqId = ++state.dirSearchReqId;
      post({
        type: 'searchDirectory',
        rootToken: state.directoryTree.rootToken,
        query,
        reqId
      });
    }, 180);
  }

  function renderDirectorySearchResults(msg) {
    if (msg.reqId && msg.reqId !== state.dirSearchReqId) return;
    if (!els.dirSearchInput.value.trim()) return;

    els.filesList.classList.add('hidden');
    els.filesSearchResults.classList.remove('hidden');
    els.filesSearchResults.innerHTML = '';

    const items = msg.items || [];
    if (!items.length) {
      els.filesSearchResults.innerHTML = '<div class="tree-hint">未找到匹配的 Markdown 文件</div>';
      return;
    }

    const activeTab = getActiveTab();
    const activePathLower = activeTab ? activeTab.path.toLowerCase() : '';

    for (const item of items) {
      const row = document.createElement('div');
      const pathLower = (item.path || '').toLowerCase();
      row.className = `dir-search-item${activePathLower && pathLower === activePathLower ? ' active' : ''}`;
      row.dataset.path = pathLower;
      row.title = item.path;

      const nameEl = document.createElement('div');
      nameEl.className = 'dir-search-name';
      nameEl.textContent = item.name;
      row.appendChild(nameEl);

      if (item.relDir) {
        const relEl = document.createElement('div');
        relEl.className = 'dir-search-rel';
        relEl.textContent = item.relDir;
        row.appendChild(relEl);
      }

      row.addEventListener('click', () => post({ type: 'openAuthorizedToken', token: item.token }));
      els.filesSearchResults.appendChild(row);
    }

    if (msg.truncated && msg.reason) {
      const tip = document.createElement('div');
      tip.className = 'tree-hint';
      tip.textContent = msg.reason;
      els.filesSearchResults.appendChild(tip);
    }
  }

  function syncSettingsUI() {
    els.segTheme.querySelectorAll('button').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.value === state.settings.theme);
    });
    els.segPreset.querySelectorAll('button').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.value === state.settings.readingPreset);
    });
    els.segWidth.querySelectorAll('button').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.value === state.settings.contentWidth);
    });
    els.setZoom.value = String(state.settings.zoomPercent);
    els.setZoomVal.textContent = `${state.settings.zoomPercent}%`;
    els.setShowToc.checked = Boolean(state.settings.showToc);
    els.setSmoothToc.checked = state.settings.smoothTocScroll !== false;
    els.setAutoFit.checked = Boolean(state.settings.autoFitWindow);
    els.setShowTray.checked = state.settings.showTrayIcon !== false;
    els.setMinimizeTray.checked = Boolean(state.settings.minimizeToTray);
    els.setAutoStart.checked = Boolean(state.settings.autoStart);
    els.setFileAssoc.checked = Boolean(state.settings.fileAssociated);
    els.setAutoReload.checked = Boolean(state.settings.autoReload);
    els.setPin.checked = Boolean(state.settings.alwaysOnTop);
    els.setAutoUpdate.checked = state.settings.autoCheckUpdates !== false;
    els.setRecentDesc.textContent = `当前已保存 ${state.recentFiles.length} 条记录`;
  }

  function requestAutoFitWindow(tab) {
    if (!state.settings.autoFitWindow || !tab || tab.hasAutoFitted || state.editMode) {
      return;
    }
    tab.hasAutoFitted = true;

    requestAnimationFrame(() => {
      if (state.activeDocId !== tab.docId) return;
      let contentW = 720;
      els.markdownBody.querySelectorAll('table, pre, .mermaid-wrap, img').forEach((el) => {
        contentW = Math.max(contentW, el.scrollWidth + 24);
      });
      const widthCap = { cozy: 760, standard: 900, wide: 1120, full: 1320 }[state.settings.contentWidth] || 900;
      const bodyW = Math.min(Math.max(contentW, 660), widthCap);
      const tocW = (!els.tocPanel.classList.contains('hidden')) ? 230 : 0;
      const idealW = Math.round(tocW + bodyW + 92);
      const idealH = Math.round(els.markdownBody.scrollHeight + 150);
      post({ type: 'fitWindow', width: idealW, height: idealH });
    });
  }

  function openSettingsModal() {
    closePalette();
    closeLightbox();
    syncSettingsUI();
    els.settingsOverlay.classList.remove('hidden');
  }

  function closeSettingsModal() {
    els.settingsOverlay.classList.add('hidden');
  }

  function applyTocVisibility() {
    const hasDoc = Boolean(getActiveTab());
    const show = hasDoc && state.settings.showToc;
    els.tocPanel.classList.toggle('hidden', !show);
    els.btnToc.classList.toggle('active', state.settings.showToc);
  }

  /**
   * 同步将编辑框绑定到当前活动标签，彻底杜绝异步切换期间把 A 的内容保存到 B。
   */
  function syncEditorBinding(shouldFocus = false) {
    const tab = getActiveTab();
    const show = Boolean(tab) && state.editMode;
    els.editorPane.classList.toggle('hidden', !show);
    els.btnEdit.classList.toggle('active', show);

    if (!show || !tab) {
      state.editorBoundDocId = null;
      return;
    }

    if (state.editorBoundDocId !== tab.docId || els.editorTextarea.value !== tab.draftContent) {
      els.editorTextarea.value = tab.draftContent;
      state.editorBoundDocId = tab.docId;
    }

    els.editorTextarea.readOnly = isLocked() || !tab.canWrite;
    els.btnSave.disabled = isLocked() || !tab.canWrite;
    els.editorDirty.classList.toggle('hidden', !tab.dirty);

    if (shouldFocus && tab.canWrite) {
      els.editorTextarea.focus();
    }
  }

  function renderTabs() {
    els.tabsBar.innerHTML = '';
    for (const tab of state.tabs) {
      const item = document.createElement('div');
      item.className = `tab-item${tab.docId === state.activeDocId ? ' active' : ''}`;
      item.title = tab.path;
      item.addEventListener('click', () => switchTab(tab.docId));
      item.addEventListener('auxclick', (e) => {
        if (e.button === 1) closeTab(tab.docId);
      });

      if (tab.dirty) {
        const dot = document.createElement('span');
        dot.className = 'tab-dirty';
        item.appendChild(dot);
      }

      const nameEl = document.createElement('span');
      nameEl.className = 'tab-name';
      nameEl.textContent = tab.name;
      item.appendChild(nameEl);

      const closeBtn = document.createElement('button');
      closeBtn.className = 'tab-close';
      closeBtn.textContent = '×';
      closeBtn.title = '关闭标签 (Ctrl+W)';
      closeBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        closeTab(tab.docId);
      });
      item.appendChild(closeBtn);

      els.tabsBar.appendChild(item);
    }
  }

  function renderRecentFiles() {
    els.recentShelf.innerHTML = '';

    const addCard = document.createElement('div');
    addCard.className = 'shelf-card add-card';
    addCard.innerHTML = '<div class="shelf-add-plus">＋</div><div class="shelf-add-text">打开或拖入<br/>.md 文件</div>';
    addCard.addEventListener('click', () => post({ type: 'openFileDialog' }));
    els.recentShelf.appendChild(addCard);

    for (const item of state.recentFiles.slice(0, 5)) {
      const card = document.createElement('div');
      card.className = 'shelf-card';
      card.title = item.path;
      const parts = item.path.replace(/\//g, '\\').split('\\');
      const folder = parts.length >= 2 ? parts[parts.length - 2] : '';
      card.innerHTML = `
        <div class="shelf-lines"><i></i><i></i><i></i></div>
        <div>
          <div class="shelf-doc-title">${escapeHtml(item.name)}</div>
          <div class="shelf-doc-meta">${escapeHtml(folder || item.path)}</div>
        </div>`;
      card.addEventListener('click', () => post({ type: 'openAuthorizedToken', token: item.token }));
      els.recentShelf.appendChild(card);
    }
  }

  function escapeHtml(str) {
    return String(str).replace(/[&<>"']/g, (ch) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[ch]));
  }

  function extractFrontmatter(md) {
    const m = md.match(/^---\r?\n([\s\S]*?)\r?\n---(?:\r?\n|$)/);
    if (!m) return { body: md, entries: [] };
    const entries = [];
    for (const line of m[1].split(/\r?\n/)) {
      const kv = line.match(/^\s*([A-Za-z0-9_\-\u4e00-\u9fa5]+)\s*:\s*(.+?)\s*$/);
      if (kv) {
        entries.push({ key: kv[1], val: kv[2].replace(/^["']|["']$/g, '') });
      }
    }
    if (!entries.length) return { body: md, entries: [] };
    return { body: md.slice(m[0].length), entries };
  }

  function renderFrontmatterHtml(entries) {
    if (!entries.length) return '';
    const items = entries
      .map((e) => `<div class="fm-item"><span class="fm-key">${escapeHtml(e.key)}</span><span class="fm-val">${escapeHtml(e.val)}</span></div>`)
      .join('');
    return `<div class="frontmatter-card">${items}</div>`;
  }

  // 只把 marked 识别出的列表项绑定到原文位置。引用、代码和无法逐行对齐的片段保留只读。
  function collectTaskOffsets(body, bodyOffset, tokens) {
    const offsets = new WeakMap();
    if (!/\[[ xX]\]/.test(body)) return offsets;
    const lines = body.split('\n');
    const starts = [];
    let offset = bodyOffset;
    for (const line of lines) {
      starts.push(offset);
      offset += line.length + 1;
    }

    function visit(blocks, source, row) {
      let cursor = 0;
      for (const block of blocks) {
        // 引用定义等可能被词法分析器消费，无法验证的后续位置一律不猜测。
        if (!source.startsWith(block.raw, cursor)) break;
        if (block.type === 'list') {
          let itemRow = row;
          let itemCursor = 0;
          for (const item of block.items) {
            if (!block.raw.startsWith(item.raw, itemCursor)) break;
            const first = item.raw.split('\n', 1)[0];
            const line = lines[itemRow] || '';
            if (line.trimStart() !== first.trimStart()) break;
            if (item.task) {
              const marker = /^( *(?:[-*+]|\d{1,9}[.)])[ \t]+\[)([ xX])\][ \t]/.exec(line);
              if (marker && (marker[2] !== ' ') === Boolean(item.checked)) {
                offsets.set(item, starts[itemRow] + marker[1].length);
              }
            }
            // 子列表会去掉父级缩进，但行号必须与父项原文一致。
            if (item.tokens.some((t) => t.type === 'list') &&
                item.raw.trimEnd().split('\n').length === item.text.trimEnd().split('\n').length) {
              visit(item.tokens, item.text, itemRow);
            }
            itemCursor += item.raw.length;
            itemRow += item.raw.split('\n').length - 1;
          }
        }
        cursor += block.raw.length;
        row += block.raw.split('\n').length - 1;
      }
    }
    visit(tokens, body, 0);
    return offsets;
  }

  function toggleTaskCheckbox(tab, preview, offset, checkbox) {
    const checked = checkbox.checked;
    const source = tab.draftContent;
    if (isLocked() || !tab.canWrite || state.preview !== preview || !previewIsCurrent() ||
        source !== preview.source || !/^[ xX]$/.test(source[offset]) ||
        source[offset - 1] !== '[' || source[offset + 1] !== ']' ||
        (source[offset] !== ' ') === checked || (!state.editMode && (tab.dirty || tab.inFlightSave))) {
      checkbox.checked = !checked;
      showToast('预览或草稿已更新，请等待刷新并保存后再勾选');
      return;
    }
    const nextText = source.slice(0, offset) + (checked ? 'x' : ' ') + source.slice(offset + 1);
    updateDraft(tab, nextText);
    syncEditorBinding(false);
    if (!state.editMode) {
      // 只允许失败的自动保存撤销自己的修改，绝不撤销后来的编辑。
      const revision = tab.revision;
      dispatchSaveTab(tab, null, () => {
        if (tab.revision !== revision || tab.draftContent !== nextText) return;
        updateDraft(tab, source);
        if (getActiveTab() === tab) {
          syncEditorBinding(false);
          renderActiveDocument(true);
        }
      });
    }
    renderActiveDocument(true);
  }

  const dataImage = /^data:image\/(?:png|gif|jpeg|webp|bmp);base64,([a-z0-9+/]+)={0,2}$/i;

  function safeImageUrl(src, baseUrl) {
    if (dataImage.test(src)) return src;
    if (!src || src !== src.trimStart()) return '';
    // 放行标准 https:// / http:// 外链图片（例如 GitHub README 徽章与图床），仍阻断内部域与带凭据 URL。
    if (/^https?:\/\//i.test(src)) {
      try {
        const u = new URL(src);
        const host = u.hostname.replace(/\.+$/, '').toLowerCase();
        if (!host || u.username || u.password || host === 'markin.app' || host.endsWith('.markin.local')) return '';
        return u.href;
      } catch {
        return '';
      }
    }
    if (!baseUrl || /^[\\/]|:|[\u0000-\u001f]/.test(src)) return '';
    try {
      // URL 会吞掉根目录以上的 ..。先按原始分段检查，包括编码的点和 Windows 分隔符。
      const relative = src.replace(/\\/g, '/');
      const path = relative.split(/[?#]/, 1)[0];
      if (!path || /%(?:2f|5c)/i.test(path)) return '';
      let depth = 0;
      for (const segment of decodeURIComponent(path).split('/')) {
        if (segment === '..') {
          if (depth === 0) return '';
          depth--;
        } else if (segment && segment !== '.') depth++;
      }
      const base = new URL(baseUrl);
      const target = new URL(relative, base);
      return target.origin === base.origin ? target.href : '';
    } catch {
      return '';
    }
  }

  const calloutTypes = {
    note: { title: '备注', icon: 'M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0ZM12 11v6M12 7v.2' },
    tip: { title: '提示', icon: 'M9 17c0-3-4-3-4-8a7 7 0 0 1 14 0c0 5-4 5-4 8ZM10 21h4' },
    important: { title: '重要', icon: 'M6 3h12a3 3 0 0 1 3 3v9a3 3 0 0 1-3 3H9l-6 4V6a3 3 0 0 1 3-3ZM12 7v4M12 14v.2' },
    warning: { title: '警告', icon: 'M12 3 1.5 21h21ZM12 10v4M12 17v.2' },
    caution: { title: '注意', icon: 'M8 2h8l6 6v8l-6 6H8l-6-6V8ZM12 7v6M12 17v.2' }
  };

  // 只在净化后的卡片上添加内置图标，正文白名单无需允许 SVG 或路径属性。
  function addCalloutIcons() {
    const ns = 'http://www.w3.org/2000/svg';
    for (const title of els.markdownBody.querySelectorAll('.callout-title')) {
      const kind = Object.keys(calloutTypes).find((key) => title.parentElement.classList.contains('callout-' + key));
      if (!kind) continue;
      const svg = document.createElementNS(ns, 'svg');
      svg.setAttribute('viewBox', '0 0 24 24');
      svg.setAttribute('aria-hidden', 'true');
      const path = document.createElementNS(ns, 'path');
      path.setAttribute('d', calloutTypes[kind].icon);
      svg.appendChild(path);
      title.prepend(svg);
    }
  }

  const calloutExtension = {
    name: 'callout',
    level: 'block',
    tokenizer(text) {
      const header = /^ {0,3}>[ \t]*\[!(note|tip|important|warning|caution)\](?:[ \t]+(.*))?(?=\n|$)/i.exec(text);
      if (!header) return;
      // 留下首行的引用标记，让 marked 判定引用边界并解析嵌套块。还原 raw 以保留后续任务的原文偏移。
      const quote = this.lexer.tokenizer.blockquote('>' + text.slice(header[0].length));
      const kind = header[1].toLowerCase();
      const title = this.lexer.inline(header[2]?.trim() || calloutTypes[kind].title);
      return { type: 'callout', raw: header[0] + quote.raw.slice(1), kind, title, tokens: quote.tokens };
    },
    renderer({ kind, title, tokens }) {
      return '<div class="callout callout-' + kind + '"><div class="callout-title"><span>' +
        this.parser.parseInline(title) + '</span></div>' + this.parser.parse(tokens) + '</div>\n';
    }
  };

  const wikiLinkExtension = {
    name: 'wikiLink',
    level: 'inline',
    tokenizer(text) {
      // 行内链接、显式引用和已有定义的快捷引用均交给 marked。
      const match = /^\[\[([^\[\]|\r\n]+)(?:\|([^\[\]\r\n]*))?\]\](?!\(|\[)/.exec(text);
      if (!match) return;
      const [raw, target, alias] = match;
      const label = raw.slice(2, -2).replace(/\s+/g, ' ').toLowerCase();
      if (this.lexer.tokens.links[label]) return;
      const hash = target.indexOf('#');
      let path = (hash < 0 ? target : target.slice(0, hash)).trim().replace(/\\/g, '/');
      const heading = hash < 0 ? '' : target.slice(hash + 1).trim();
      // 双链只表示相对文档或页内标题。无效目标整段保留为文字，防止被自动识别为外部网址。
      if (this.lexer.state.inLink || (!path && !heading) || /^\/|\/$|[:*?"<>\u0000-\u001f]/.test(path)) {
        return { type: 'text', raw, text: raw };
      }
      if (path && !/\.(?:md|markdown|mdx)$/i.test(path)) path += '.md';
      const href = path.split('/').map(encodeURIComponent).join('/') + (heading ? '#' + encodeURIComponent(heading) : '');
      return { type: 'wikiLink', raw, href, label: alias?.trim() || target.trim() };
    },
    renderer({ href, label }) {
      return '<a class="wiki-link" href="' + escapeHtml(href) + '">' + escapeHtml(label) + '</a>';
    }
  };

  const highlightExtension = {
    name: 'highlight',
    level: 'inline',
    start(text) {
      // 快速定位分隔符，跳过连续三个以上的等号，具体语法由 tokenizer 判断。
      for (let i = text.indexOf('=='); i >= 0; i = text.indexOf('==', i + 2)) {
        if (text[i - 1] !== '=' && text[i + 2] !== '=') return i;
      }
      return -1;
    },
    tokenizer(text) {
      const match = /^==(?=[^\s=])((?:[^=\n`]|=(?!=))+?)(?<!\s)==(?!=)/.exec(text);
      if (match) return { type: 'highlight', raw: match[0], tokens: this.lexer.inlineTokens(match[1]) };
    },
    renderer({ tokens }) {
      return '<mark class="md-highlight">' + this.parser.parseInline(tokens) + '</mark>';
    }
  };

  // 安全过滤内联 style 属性：仅放行纯色、圆角、内边距和文本排版属性，严禁 url()/expression()/@import。
  function sanitizeInlineStyle(rawStyle) {
    if (!rawStyle || /url\s*\(|expression\s*\(|@import|javascript:/i.test(rawStyle)) return '';
    const safeColor = /^(?:#[0-9a-f]{3,8}|[a-z]{3,20}|(?:rgb|hsl)a?\(\s*[\d.\s%,/+-]+\))$/i;
    const safeBox = /^[\d.\s]+(?:px|em|rem|%)?(?:\s+[\d.]+(?:px|em|rem|%)?){0,3}$/i;
    const safeBorder = /^(?:none|0|\d+(?:\.\d+)?px\s+(?:solid|dashed|dotted)\s+(?:#[0-9a-f]{3,8}|[a-z]{3,20}|(?:rgb|hsl)a?\(\s*[\d.\s%,/+-]+\)))$/i;
    const kept = [];
    for (const part of String(rawStyle).split(';')) {
      const idx = part.indexOf(':');
      if (idx <= 0) continue;
      const prop = part.slice(0, idx).trim().toLowerCase();
      const val = part.slice(idx + 1).trim();
      if (!val) continue;
      if ((prop === 'color' || prop === 'background' || prop === 'background-color') && safeColor.test(val)) {
        kept.push(`${prop}:${val}`);
      } else if ((prop === 'padding' || prop === 'margin' || prop === 'border-radius') && safeBox.test(val)) {
        kept.push(`${prop}:${val}`);
      } else if (prop === 'border' && safeBorder.test(val)) {
        kept.push(`${prop}:${val}`);
      } else if (prop === 'font-weight' && /^(?:normal|bold|bolder|lighter|[1-9]00)$/i.test(val)) {
        kept.push(`${prop}:${val}`);
      } else if (prop === 'font-style' && /^(?:normal|italic)$/i.test(val)) {
        kept.push(`${prop}:${val}`);
      } else if (prop === 'text-align' && /^(?:left|center|right|justify)$/i.test(val)) {
        kept.push(`${prop}:${val}`);
      } else if (prop === 'text-decoration' && /^(?:none|underline|line-through)$/i.test(val)) {
        kept.push(`${prop}:${val}`);
      }
    }
    return kept.join(';');
  }

  // 在词法阶段解析扩展语法，保留代码块、行内代码和任务原文偏移。KaTeX 在净化后的专用节点中渲染。
  function renderMarkdown(body, bodyOffset, entries, baseUrl) {
    const formulas = [];
    const renderer = new window.marked.Renderer();
    // 放行标准 Markdown 内联 HTML（由 DOMPurify 过滤 script/iframe/on* 等 XSS 风险），
    // 仅屏蔽原始 <input>/<form>/<script>/<iframe> 等表单或脚本标签，防止伪造任务复选框。
    renderer.html = ({ text }) => /<\/?(?:input|form|textarea|select|button|script|iframe|object|embed)\b/i.test(text || '')
      ? escapeHtml(text) : text;
    renderer.image = ({ href, text }) => {
      const src = safeImageUrl(href, baseUrl);
      return src ? '<img src="' + escapeHtml(src) + '" alt="' + escapeHtml(text) + '">' : escapeHtml(text);
    };
    // 长文中未出现的标记无需在每个段落或行内片段上重复检查。
    const extensions = [];
    if (body.includes('[!')) extensions.push(calloutExtension);
    if (body.includes('[[')) extensions.push(wikiLinkExtension);
    if (body.includes('==')) extensions.push(highlightExtension);
    const markdown = new window.marked.Marked({
      renderer,
      extensions: [...extensions, {
        name: 'math',
        level: 'inline',
        start: (text) => text.indexOf('$'),
        tokenizer(text) {
          const m = /^(?:\$\$([\s\S]+?)\$\$|\$([^$\n]+?)\$)/.exec(text);
          if (m) return { type: 'math', raw: m[0], expr: (m[1] ?? m[2]).trim(), displayMode: m[1] !== undefined };
        },
        renderer(token) {
          const id = formulas.push(token) - 1;
          return '<span class="markin-math-' + id + '"></span>';
        }
      }]
    });
    const tokens = markdown.lexer(body);
    const offsets = collectTaskOffsets(body, bodyOffset, tokens);
    markdown.defaults.renderer.listitem = function (item) {
      const html = window.marked.Renderer.prototype.listitem.call(this, item);
      const offset = offsets.get(item);
      if (offset === undefined) return html;
      return html.replace(/^(<li>(?:<p>)?<input )/, '$1class="markin-task-' + offset + '" ');
    };
    const html = renderFrontmatterHtml(entries) + markdown.parser(tokens);
    if (!window.DOMPurify) return { html: escapeHtml(body), formulas: [] };
    const rawSanitized = window.DOMPurify.sanitize(html, {
      ALLOWED_TAGS: [
        'a', 'abbr', 'b', 'blockquote', 'br', 'caption', 'center', 'code', 'col', 'colgroup', 'dd', 'del',
        'details', 'div', 'dl', 'dt', 'em', 'figcaption', 'figure', 'font', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6',
        'hr', 'i', 'img', 'input', 'ins', 'kbd', 'li', 'mark', 'ol', 'p', 'picture', 'pre', 'q', 'rp', 'rt',
        'ruby', 's', 'samp', 'section', 'small', 'span', 'strong', 'sub', 'summary', 'sup', 'table', 'tbody',
        'td', 'tfoot', 'th', 'thead', 'tr', 'u', 'ul', 'var'
      ],
      ALLOWED_ATTR: [
        'align', 'alt', 'bgcolor', 'border', 'cellpadding', 'cellspacing', 'checked', 'class', 'color',
        'colspan', 'disabled', 'height', 'href', 'open', 'rowspan', 'size', 'src', 'start', 'style',
        'title', 'type', 'valign', 'width'
      ],
      ALLOW_DATA_ATTR: false,
      ALLOW_ARIA_ATTR: false,
      SANITIZE_NAMED_PROPS: true,
      RETURN_DOM_FRAGMENT: true
    });
    for (const img of rawSanitized.querySelectorAll('img[src]')) {
      const cur = img.getAttribute('src') || '';
      if (baseUrl && cur.startsWith(baseUrl)) continue;
      if (/^data:image\//i.test(cur)) continue;
      const safeSrc = safeImageUrl(cur, baseUrl);
      if (safeSrc) img.setAttribute('src', safeSrc);
      else img.removeAttribute('src');
    }
    for (const el of rawSanitized.querySelectorAll('[style]')) {
      const cleaned = sanitizeInlineStyle(el.getAttribute('style'));
      if (cleaned) el.setAttribute('style', cleaned);
      else el.removeAttribute('style');
    }
    const holder = document.createElement('div');
    holder.appendChild(rawSanitized);
    return {
      html: holder.innerHTML,
      formulas
    };
  }

  function invalidatePreview(clear = false) {
    closeLightbox();
    state.preview = null;
    els.markdownBody.inert = true;
    els.exportMenu.classList.add('hidden');
    if (clear) {
      els.markdownBody.innerHTML = '';
      els.tocList.innerHTML = '';
      state.tocHeadings = [];
      state.tocLinks = [];
      state.searchHits = [];
      state.searchIndex = -1;
      els.searchCount.textContent = '0/0';
      els.statusPath.textContent = getActiveTab()?.path || '未打开文件';
      els.statusWords.textContent = '';
      els.statusReadtime.textContent = '';
      els.statusProgress.textContent = '';
      els.statusUpdated.textContent = '';
    }
    updateExportButtons();
  }

  function previewIsCurrent(preview = state.preview) {
    const tab = getActiveTab();
    return Boolean(preview && state.preview === preview && preview.tab === tab &&
      preview.seq === state.renderSeq && preview.revision === tab.revision &&
      preview.source === tab.draftContent);
  }

  function updateExportButtons() {
    const disabled = isLocked() || !previewIsCurrent();
    els.btnExport.disabled = disabled;
    els.exportPdf.disabled = disabled;
    els.exportHtml.disabled = disabled;
  }

  function showLoadingView(fileName = '') {
    document.documentElement.setAttribute('data-opening', '1');
    els.welcomeView.classList.add('hidden');
    els.markdownBody.classList.add('hidden');
    els.loadingView.classList.remove('hidden');
    els.loadingFile.textContent = fileName ? `· ${fileName}` : '…';
  }

  function hideLoadingView() {
    document.documentElement.removeAttribute('data-opening');
    els.loadingView.classList.add('hidden');
    els.loadingFile.textContent = '';
  }

  let notifiedViewReady = false;
  function notifyHostViewReady() {
    if (notifiedViewReady) return;
    notifiedViewReady = true;
    post({ type: 'viewReady' });
  }

  // 只保存本机路径和数字坐标，不缓存文档内容。存储不可用时仍可在标签间续读。
  const historyKey = 'markin.readingPositions';
  let readingHistory;
  let readingTimer;
  let lastViewerTop = 0;
  let userScrollPending = false;
  function positions() {
    if (!readingHistory) {
      readingHistory = new Map();
      try {
        const rows = JSON.parse(localStorage.getItem(historyKey) || '[]');
        for (const [path, pos] of rows.slice(-100)) {
          if (typeof path === 'string' && Number.isFinite(pos?.top) && pos.top > 0) readingHistory.set(path, pos);
        }
      } catch { /* 忽略已损坏或不可读取的缓存。 */ }
    }
    return readingHistory;
  }

  function saveReadingPosition() {
    clearTimeout(readingTimer);
    const tab = getActiveTab();
    if (!tab || state.pdf) return;
    const top = els.viewerPane.scrollTop;
    if (!previewIsCurrent()) {
      // 编辑防抖期间旧正文仍可滚动，只记像素位置。切换时已清空的预览不能覆盖续读位置。
      if (els.markdownBody.hasChildNodes()) tab.position = { top };
      return;
    }
    const position = { top };
    // 用上一节标题作参照，重新打开后即使前文的折叠已解除也能回到原文附近。
    if (top > 0) {
      const index = currentHeadingIndex();
      const heading = state.tocHeadings[index];
      if (heading) {
        position.index = index;
        position.offset = heading.getBoundingClientRect().top - els.viewerPane.getBoundingClientRect().top;
      }
    }
    tab.position = position;
    if (tab.historyCleared) return;
    const history = positions();
    const key = tab.path.toLowerCase();
    if (!history.delete(key) && !top) return;
    if (top) history.set(key, position);
    if (history.size > 100) history.delete(history.keys().next().value);
    try { localStorage.setItem(historyKey, JSON.stringify([...history])); } catch { /* 保留内存中的位置。 */ }
  }

  function scheduleReadingSave() {
    clearTimeout(readingTimer);
    readingTimer = setTimeout(saveReadingPosition, 300);
  }

  let restoreObserver;
  let restoreTimer;
  function stopRestoringPosition() {
    restoreObserver?.disconnect();
    restoreObserver = null;
    clearTimeout(restoreTimer);
  }

  function restoreReadingPosition(position, fragment) {
    const target = findHeading(fragment);
    if (target) revealFoldedContent(target);
    const heading = target || (Number.isInteger(position.index) && Number.isFinite(position.offset)
      ? state.tocHeadings[position.index] : null);
    const pane = els.viewerPane;
    const align = () => {
      userScrollPending = false;
      pane.scrollTop = heading && !heading.closest('.fold-hidden')
        ? pane.scrollTop + heading.getBoundingClientRect().top - pane.getBoundingClientRect().top -
          (target ? 18 : position.offset)
        : position.top;
      lastViewerTop = pane.scrollTop;
    };
    align();
    if (!target && !position.top) return;
    // 首屏图片、图表和宿主自适应尺寸可能迟到。只在用户尚未操作时校正位置。
    restoreObserver = new ResizeObserver(align);
    restoreObserver.observe(els.markdownBody);
    restoreObserver.observe(pane);
    restoreTimer = setTimeout(stopRestoringPosition, 3000);
  }

  // 自动定位和尺寸校正也会异步触发 scroll。清空历史后，只有用户发起且实际移动才恢复写入。
  function beginReadingScroll() {
    stopRestoringPosition();
    userScrollPending = true;
  }

  window.addEventListener('pagehide', saveReadingPosition);
  window.addEventListener('pointerdown', stopRestoringPosition, true);
  window.addEventListener('keydown', (event) => {
    if (['ArrowUp', 'ArrowDown', 'PageUp', 'PageDown', 'Home', 'End', ' '].includes(event.key) &&
        !event.target.closest?.('input, button, dialog, #settings-overlay, #update-overlay')) beginReadingScroll();
    else stopRestoringPosition();
  }, true);
  for (const pane of [els.viewerPane, els.editorTextarea]) {
    pane.addEventListener('wheel', beginReadingScroll, { passive: true });
    pane.addEventListener('pointerdown', (event) => {
      // 普通点击正文不会启动滚动，触摸、中键和滚动条操作才需要跟踪。
      if (event.pointerType !== 'mouse' || event.button === 1 ||
          (event.target === pane && event.offsetX >= pane.clientWidth)) beginReadingScroll();
    });
  }

  async function renderActiveDocument(preserveScroll = false) {
    clearTimeout(editRenderTimer);
    clearTimeout(readingTimer);
    userScrollPending = false;
    stopRestoringPosition();
    const seq = ++state.renderSeq;
    const tab = getActiveTab();
    invalidatePreview(!preserveScroll);
    if (!tab) {
      hideLoadingView();
      els.welcomeView.classList.remove('hidden');
      els.markdownBody.classList.add('hidden');
      post({ type: 'setWindowTitle', title: '' });
      applyTocVisibility();
      syncEditorBinding(false);
      notifyHostViewReady();
      return;
    }

    const position = preserveScroll ? { top: els.viewerPane.scrollTop } : tab.position;
    const source = tab.draftContent;
    const preview = { seq, tab, revision: tab.revision, source };
    const stale = () => seq !== state.renderSeq || getActiveTab() !== tab || preview.revision !== tab.revision;
    const { body, entries } = extractFrontmatter(source);
    let rendered;
    try {
      rendered = renderMarkdown(body, source.length - body.length, entries, tab.baseUrl);
    } catch {
      rendered = { html: '<pre>' + escapeHtml(source) + '</pre>', formulas: [] };
      showToast('文档格式异常，已改用纯文本预览');
    }
    if (rendered.formulas.length) {
      try {
        await Promise.all([loadCssOnce('./vendor/katex.min.css'), loadScriptOnce('./vendor/katex.min.js')]);
      } catch {
        showToast('公式资源加载失败，已保留原文');
      }
      if (stale()) return;
    }

    hideLoadingView();
    els.welcomeView.classList.add('hidden');
    els.markdownBody.classList.remove('hidden');
    els.markdownBody.innerHTML = rendered.html;
    addCalloutIcons();
    els.markdownBody.querySelectorAll('span[class^="markin-math-"]').forEach((el) => {
      const formula = rendered.formulas[Number(el.className.slice('markin-math-'.length))];
      if (!formula) return;
      try {
        window.katex.render(formula.expr, el, {
          displayMode: formula.displayMode, throwOnError: false, trust: false, maxSize: 20, maxExpand: 500
        });
      } catch {
        el.textContent = formula.raw;
      }
    });

    els.markdownBody.querySelectorAll('li input[type="checkbox"]').forEach((cb) => {
      const marker = /^markin-task-(\d+)$/.exec(cb.className);
      cb.disabled = !tab.canWrite || !marker;
      cb.style.cursor = cb.disabled ? 'default' : 'pointer';
      if (marker) cb.addEventListener('change', () => toggleTaskCheckbox(tab, preview, Number(marker[1]), cb));
    });

    // 处理链接（外部 HTTP(S) 交由宿主校验，相对 .md 交由宿主按 docId 基准解析）
    els.markdownBody.querySelectorAll('a').forEach((a) => {
      const href = a.getAttribute('href') || '';
      a.addEventListener('click', (e) => {
        e.preventDefault();
        if (!e.isTrusted || isLocked() || !previewIsCurrent(preview)) return;
        if (href.startsWith('#')) {
          scrollViewerToElement(findHeading(href.slice(1)));
          return;
        }
        if (/^https?:\/\//i.test(href)) {
          post({ type: 'openExternal', url: href });
        } else if (href && !/^(mailto:|javascript:|data:)/i.test(href)) {
          post({ type: 'openRelativeFile', docId: tab.docId, href });
        }
      });
    });

    const mermaidBlocks = [];
    const codeBlocks = [];
    els.markdownBody.querySelectorAll('pre > code').forEach((codeEl) => {
      const pre = codeEl.parentElement;
      if (codeEl.classList.contains('language-mermaid')) {
        mermaidBlocks.push({ pre, code: codeEl.textContent || '' });
        return;
      }

      if ((codeEl.textContent || '').length < 60000) {
        codeBlocks.push(codeEl);
      }

      const copyBtn = document.createElement('button');
      copyBtn.className = 'copy-code-btn';
      copyBtn.textContent = '复制';
      copyBtn.addEventListener('click', async () => {
        try {
          await navigator.clipboard.writeText(codeEl.textContent || '');
          copyBtn.textContent = '已复制';
          setTimeout(() => (copyBtn.textContent = '复制'), 1200);
        } catch {
          showToast('复制失败');
        }
      });
      pre.appendChild(copyBtn);
    });

    applyTocVisibility();
    buildToc();
    restoreReadingPosition(position, tab.fragment);
    tab.fragment = '';

    if (codeBlocks.length) {
      if (!window.hljs) {
        try { await loadScriptOnce('./vendor/highlight.min.js'); } catch { /* 忽略 */ }
      }
      if (stale()) return;
      if (window.hljs) {
        codeBlocks.forEach((codeEl) => window.hljs.highlightElement(codeEl));
      }
    }

    if (mermaidBlocks.length && window.DOMPurify) await renderDiagrams(mermaidBlocks, stale);
    if (stale()) return;

    state.preview = preview;
    els.markdownBody.inert = false;
    updateExportButtons();

    els.statusPath.textContent = tab.path;
    const charCount = source.replace(/\s+/g, '').length;
    const readMins = Math.max(1, Math.ceil(charCount / 400));
    els.statusWords.textContent = `${charCount} 字`;
    els.statusReadtime.textContent = `约 ${readMins} 分钟`;
    els.statusUpdated.textContent = tab.lastWrite ? `更新于 ${tab.lastWrite}` : '';
    post({ type: 'setWindowTitle', title: tab.dirty ? `● ${tab.name}` : tab.name });

    syncEditorBinding(false);
    requestDirectoryIfNeeded(false);

    requestAnimationFrame(() => {
      notifyHostViewReady();
      if (seq !== state.renderSeq || state.activeDocId !== tab.docId) return;
      updateScrollProgressAndToc();
      requestAutoFitWindow(tab);
    });

    if (!els.searchBar.classList.contains('hidden') && els.searchInput.value) {
      runSearch(els.searchInput.value, false);
    }
  }

  const headingSelector = 'h1, h2, h3, h4, h5, h6';

  function findHeading(fragment) {
    if (!fragment) return null;
    let name;
    try { name = decodeURIComponent(fragment); } catch { return null; }
    const target = document.getElementById(name);
    if (target && els.markdownBody.contains(target)) return target;
    return Array.from(els.markdownBody.querySelectorAll(headingSelector))
      .find((h) => h.textContent.trim() === name);
  }

  function scrollViewerToElement(el, offsetTop = 18) {
    if (!el) return;
    beginReadingScroll();
    revealFoldedContent(el);
    const paneRect = els.viewerPane.getBoundingClientRect();
    const elRect = el.getBoundingClientRect();
    const target = els.viewerPane.scrollTop + (elRect.top - paneRect.top) - offsetTop;
    const behavior = state.settings.smoothTocScroll !== false ? 'smooth' : 'auto';
    els.viewerPane.scrollTo({ top: Math.max(0, target), behavior });
  }

  // 只隐藏同一容器中的后续块，保留列表、引用和各主题依赖的正文层级。
  const hiddenByHeading = new WeakMap();
  function refreshFolds(container) {
    state.visibleHeadings = null;
    let owner = null;
    for (let block of container.childNodes) {
      // 紧凑列表的正文可能直接跟在标题后面。仅为需要隐藏的文本补一层行内容器。
      if (block.nodeType === Node.TEXT_NODE && owner && block.textContent.trim()) {
        const span = document.createElement('span');
        span.className = 'fold-text';
        block.replaceWith(span);
        span.appendChild(block);
        block = span;
      }
      if (block.nodeType !== Node.ELEMENT_NODE) continue;
      const heading = /^H[1-4]$/.test(block.tagName);
      if (heading && owner && block.tagName <= owner.tagName) owner = null;
      block.classList.toggle('fold-hidden', Boolean(owner));
      if (owner) hiddenByHeading.set(block, owner);
      else if (heading && block.firstElementChild?.getAttribute('aria-expanded') === 'false') owner = block;
    }
  }

  function revealFoldedContent(el) {
    let block;
    while ((block = el.closest('.fold-hidden'))) {
      const owner = hiddenByHeading.get(block);
      if (!owner) break;
      setHeadingFold(owner, false);
      refreshFolds(owner.parentElement);
    }
  }

  function setHeadingFold(heading, folded) {
    const button = heading.firstElementChild;
    button.setAttribute('aria-expanded', String(!folded));
    button.title = folded ? '展开本节' : '折叠本节';
    button.setAttribute('aria-label', button.title);
    const folds = getActiveTab().folds;
    if (folded) folds.set(heading.id, heading.textContent);
    else folds.delete(heading.id);
  }

  function buildToc() {
    els.tocList.innerHTML = '';
    // 深层标题也可作为链接目标，独立编号以保持原有大纲锚点不变。
    const headings = [];
    let deepIndex = 0;
    for (const h of els.markdownBody.querySelectorAll(headingSelector)) {
      if (/^H[1-4]$/.test(h.tagName)) {
        h.id = 'heading-' + headings.length;
        headings.push(h);
      } else {
        h.id = 'heading-deep-' + deepIndex++;
      }
    }
    state.tocHeadings = headings;
    state.tocLinks = [];
    state.visibleHeadings = null;
    state.activeTocIndex = -1;

    if (!headings.length) {
      els.tocList.innerHTML = '<div style="padding:8px;font-size:12px;color:var(--text-muted)">暂无标题</div>';
      return;
    }

    const containers = new Set();
    const folds = getActiveTab().folds;
    headings.forEach((h, idx) => {
      const level = Number(h.tagName.substring(1));
      const link = document.createElement('a');
      link.className = `toc-link level-${level}`;
      link.textContent = h.textContent || '';
      link.title = h.textContent || '';
      link.addEventListener('click', (e) => {
        e.preventDefault();
        setActiveTocIndex(idx);
        scrollViewerToElement(h, 18);
      });
      els.tocList.appendChild(link);
      state.tocLinks.push(link);

      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'fold-toggle';
      h.prepend(button);
      const folded = folds.get(h.id) === h.textContent;
      setHeadingFold(h, folded);
      if (folded) containers.add(h.parentElement);
      button.addEventListener('click', () => {
        if (isLocked() || !previewIsCurrent()) return;
        stopRestoringPosition();
        setHeadingFold(h, button.getAttribute('aria-expanded') === 'true');
        refreshFolds(h.parentElement);
        updateScrollProgressAndToc();
        scheduleReadingSave();
      });
    });
    containers.forEach(refreshFolds);
  }

  function setActiveTocIndex(activeIdx) {
    if (activeIdx === state.activeTocIndex) return;
    state.tocLinks[state.activeTocIndex]?.classList.remove('active');
    state.tocLinks[activeIdx]?.classList.add('active');
    state.activeTocIndex = activeIdx;
  }

  function updateScrollProgressAndToc() {
    const tab = getActiveTab();
    if (!tab) return;

    const maxScroll = Math.max(0, els.viewerPane.scrollHeight - els.viewerPane.clientHeight);
    const pct = maxScroll <= 2 ? 100 : Math.min(100, Math.round((els.viewerPane.scrollTop / maxScroll) * 100));
    els.statusProgress.textContent = `阅读 ${pct}%`;

    if (state.tocHeadings.length) setActiveTocIndex(currentHeadingIndex());
  }

  function currentHeadingIndex() {
    // 只在重绘或折叠变化时更新可见标题，滚动时用二分查找减少长文布局读取。
    const visible = state.visibleHeadings ??= state.tocHeadings
      .map((_, index) => index)
      .filter((index) => !state.tocHeadings[index].closest('.fold-hidden'));
    const threshold = els.viewerPane.getBoundingClientRect().top + 60;
    let low = 0, high = visible.length;
    while (low < high) {
      const mid = (low + high) >>> 1;
      if (state.tocHeadings[visible[mid]].getBoundingClientRect().top <= threshold) low = mid + 1;
      else high = mid;
    }
    return visible[Math.max(0, low - 1)] ?? -1;
  }

  function switchTab(docId, fragment = '') {
    if (isLocked()) return;
    const next = state.tabs.find((t) => t.docId === docId);
    if (!next) return;
    closePalette();
    saveReadingPosition();
    next.fragment = fragment;
    clearTimeout(editRenderTimer);
    state.activeDocId = docId;
    // 同步绑定编辑框到新标签，避免异步渲染期间跨标签错写
    syncEditorBinding(false);
    renderTabs();
    renderActiveDocument(false);
  }

  function closeTab(docId) {
    if (isLocked()) return;
    const idx = state.tabs.findIndex((t) => t.docId === docId);
    if (idx < 0) return;

    const tab = state.tabs[idx];
    if (tab.inFlightSave || [...state.pendingImageRequests.values()].some((req) => req.docId === docId)) {
      showToast('文档正在保存，请稍后关闭');
      return;
    }
    if (tab.dirty && !confirm(`"${tab.path}" 有未保存的修改，确定放弃修改并关闭吗？`)) {
      return;
    }

    const wasActive = state.activeDocId === docId;
    if (wasActive) saveReadingPosition();
    state.tabs.splice(idx, 1);
    post({ type: 'closeFile', docId });
    if (state.tabs.length === 0) {
      resetDirectoryView();
    }

    if (wasActive) {
      const next = state.tabs[Math.min(idx, state.tabs.length - 1)] || null;
      state.activeDocId = next ? next.docId : null;
      if (!state.activeDocId) {
        state.editMode = false;
      }
      syncEditorBinding(false);
    }

    renderTabs();
    notifyDirtyStateToHost();
    if (wasActive) renderActiveDocument(false);
  }

  function dispatchSaveTab(tab, conflictHash = null, onFailure = null) {
    if (!tab?.canWrite) return;
    const snapshot = { content: tab.draftContent, revision: tab.revision, conflictHash, onFailure };
    if (tab.inFlightSave) {
      // 连按保存时保留最后一次明确请求的快照。之后继续输入的内容仍是草稿。
      tab.queuedSave = snapshot.content === tab.inFlightSave.content ? null : snapshot;
      return;
    }
    sendSave(tab, snapshot);
  }

  function sendSave(tab, snapshot) {
    const saveSeq = ++state.saveSeq;
    // 超时时磁盘可能已经写入。按序号结束这一次保存，禁止重试排队内容或回滚任务勾选。
    const timer = setTimeout(() => finishSave({
      type: 'saveFailed', docId: tab.docId, saveSeq, recoveryRequired: true,
      message: '"' + tab.path + '" 保存超时，已保留草稿。请先核对磁盘版本再手动保存。'
    }), 30000);
    tab.inFlightSave = { ...snapshot, seq: saveSeq, timer };
    notifyDirtyStateToHost();
    post({
      type: 'saveFile', docId: tab.docId, saveSeq, content: snapshot.content, diskHash: tab.diskHash,
      forceOverwrite: Boolean(snapshot.conflictHash), conflictHash: snapshot.conflictHash
    });
  }

  function saveActiveTab() {
    const tab = getActiveTab();
    if (isLocked() || !tab || (state.editMode && state.editorBoundDocId !== tab.docId)) return;
    dispatchSaveTab(tab);
  }

  function finishSave(msg) {
    const tab = state.tabs.find((t) => t.docId === msg.docId);
    const sent = tab?.inFlightSave;
    if (!sent || sent.seq !== msg.saveSeq) return;
    clearTimeout(sent.timer);
    const queued = tab.queuedSave;
    tab.inFlightSave = null;
    tab.queuedSave = null;

    if (msg.type === 'fileSaved') {
      tab.saveUncertain = false;
      tab.content = sent.content;
      tab.diskHash = msg.diskHash;
      tab.dirty = tab.draftContent !== tab.content;
      tab.lastWrite = msg.lastWrite;
      if (getActiveTab() === tab) {
        els.editorDirty.classList.toggle('hidden', !tab.dirty);
        els.statusUpdated.textContent = '更新于 ' + tab.lastWrite;
        post({ type: 'setWindowTitle', title: tab.dirty ? '● ' + tab.name : tab.name });
      }
      if (queued && tab.canWrite) sendSave(tab, queued);
      else showToast(tab.dirty ? '已保存上次提交的内容，仍有未保存的修改' : '已保存');
    } else if (msg.type === 'saveConflict') {
      const overwrite = tab.canWrite && msg.conflictHash && confirm(
        '"' + tab.path + '" 在外部已被修改。\n\n确定用当前草稿覆盖这个磁盘版本吗？取消将保留草稿。'
      );
      if (overwrite) {
        dispatchSaveTab(tab, msg.conflictHash, sent.onFailure);
      } else {
        abortExit();
        if (confirm('是否放弃当前草稿并重新加载 "' + tab.path + '" 的磁盘最新版？')) {
          post({ type: 'reloadDocument', docId: tab.docId, reloadRevision: tab.revision });
        }
      }
    } else if (msg.recoveryRequired) {
      // 即使用户已经撤回到旧基线，磁盘也可能写入了另一版本，仍要保护这份草稿。
      tab.saveUncertain = true;
      tab.dirty = true;
      abortExit();
      if (getActiveTab() === tab) els.editorDirty.classList.remove('hidden');
      alert(msg.message);
    } else {
      abortExit();
      sent.onFailure?.();
      showToast('保存失败：' + (msg.message || '未知错误'));
    }
    renderTabs();
    notifyDirtyStateToHost();
    checkExitProgress();
  }

  function beginExit(exitId, phase) {
    closePalette();
    saveReadingPosition();
    state.exit = {
      id: exitId,
      phase,
      revisions: new Map(state.tabs.map((tab) => [tab, tab.revision]))
    };
    refreshLock();
  }

  function unlockExit() {
    state.exit = null;
    refreshLock();
  }

  function abortExit() {
    const exit = state.exit;
    if (!exit) return;
    unlockExit();
    if (exit.phase === 'waiting') {
      post({ type: 'exitPrepared', exitId: exit.id, busy: true, dirtyNames: dirtyNames() });
    } else {
      post({ type: 'saveAllDone', exitId: exit.id, allSaved: false, dirtyNames: dirtyNames() });
    }
  }

  function checkExitProgress() {
    const exit = state.exit;
    if (!exit) return;
    if (state.pdf || state.pendingImageRequests.size || state.tabs.length !== exit.revisions.size ||
        state.tabs.some((t) => exit.revisions.get(t) !== t.revision)) {
      abortExit();
      showToast('文档发生变化或有操作尚未完成，已取消退出');
      return;
    }
    if (state.tabs.some((t) => t.inFlightSave || t.queuedSave)) return;
    if (exit.phase === 'waiting') {
      exit.phase = 'ready';
      post({ type: 'exitPrepared', exitId: exit.id, busy: false, dirtyNames: dirtyNames() });
    } else if (exit.phase === 'saving') {
      if (dirtyNames().length) {
        abortExit();
        return;
      }
      // 宿主收到成功并关闭窗口前继续禁止任何输入，避免最终回执与关闭之间再产生修改。
      exit.phase = 'done';
      post({ type: 'saveAllDone', exitId: exit.id, allSaved: true, dirtyNames: [] });
    }
  }

  function saveAllForExit(exitId) {
    // 已取消或超时的旧批次不得重新发起写入，也不能替后来的退出请求发回成功。
    if (!state.exit || state.exit.id !== exitId || state.exit.phase !== 'ready') return;
    const dirty = state.tabs.filter((t) => t.dirty);
    if (dirty.some((t) => !t.canWrite)) {
      abortExit();
      showToast('存在只读文档的未保存草稿，已取消退出，请先复制保留修改');
      return;
    }
    state.exit.phase = 'saving';
    for (const tab of dirty) dispatchSaveTab(tab);
    checkExitProgress();
  }

  function clearSearchHighlights() {
    els.markdownBody.querySelectorAll('mark.search-hit').forEach((mark) => {
      mark.replaceWith(document.createTextNode(mark.textContent || ''));
    });
    els.markdownBody.normalize();
    state.searchHits = [];
    state.searchIndex = -1;
    els.searchCount.textContent = '0/0';
  }

  function runSearch(query, jump = true) {
    clearSearchHighlights();
    if (!query) return;

    const lower = query.toLowerCase();
    const walker = document.createTreeWalker(els.markdownBody, NodeFilter.SHOW_TEXT);
    const nodes = [];
    let node;
    while ((node = walker.nextNode())) {
      if (node.parentElement && !node.parentElement.closest('script, style, svg, .katex, .copy-code-btn')) {
        if (node.nodeValue && node.nodeValue.toLowerCase().includes(lower)) {
          nodes.push(node);
        }
      }
    }

    for (const textNode of nodes) {
      const text = textNode.nodeValue || '';
      const frag = document.createDocumentFragment();
      let start = 0;
      let idx;
      const textLower = text.toLowerCase();
      while ((idx = textLower.indexOf(lower, start)) !== -1) {
        if (idx > start) {
          frag.appendChild(document.createTextNode(text.slice(start, idx)));
        }
        const mark = document.createElement('mark');
        mark.className = 'search-hit';
        mark.textContent = text.slice(idx, idx + query.length);
        frag.appendChild(mark);
        state.searchHits.push(mark);
        start = idx + query.length;
        if (state.searchHits.length >= 500) break;
      }
      if (start < text.length) {
        frag.appendChild(document.createTextNode(text.slice(start)));
      }
      textNode.replaceWith(frag);
      if (state.searchHits.length >= 500) break;
    }

    if (state.searchHits.length) {
      if (jump) jumpSearch(1);
      else els.searchCount.textContent = '0/' + state.searchHits.length;
    }
  }

  function jumpSearch(direction) {
    const count = state.searchHits.length;
    if (!count) return;
    state.searchHits[state.searchIndex]?.classList.remove('current');
    state.searchIndex = state.searchIndex < 0
      ? (direction < 0 ? count - 1 : 0)
      : (state.searchIndex + direction + count) % count;
    const hit = state.searchHits[state.searchIndex];
    hit.classList.add('current');
    scrollViewerToElement(hit, Math.floor(els.viewerPane.clientHeight * 0.35));
    els.searchCount.textContent = `${state.searchIndex + 1}/${state.searchHits.length}`;
  }

  function openSearchBar() {
    if (!getActiveTab()) return;
    els.searchBar.classList.remove('hidden');
    els.searchInput.focus();
    els.searchInput.select();
  }

  function closeSearchBar() {
    els.searchBar.classList.add('hidden');
    clearSearchHighlights();
  }

  const palette = document.getElementById('command-palette');
  const paletteInput = document.getElementById('palette-input');
  const paletteResults = document.getElementById('palette-results');
  const paletteStatus = document.getElementById('palette-status');
  let paletteRequest = 0;
  let paletteFiles = [];
  let paletteMatches = [];
  let paletteIndex = 0;
  let paletteUserSelected = false;

  function toggleSidebarView(view) {
    if (state.focusMode) els.focusExitBtn.click();
    if (state.settings.showToc && state.sidebarTab === view) {
      els.btnToc.click();
    } else {
      switchSidebarTab(view);
      if (!state.settings.showToc) els.btnToc.click();
    }
  }

  function paletteCommands() {
    const active = getActiveTab();
    const commands = [
      ['打开文件', 'Ctrl+O', els.btnOpen],
      ['切换暗黑 / 亮色主题', '', () => els.segTheme.querySelector(resolveDarkTheme()
        ? '[data-value="light"]' : '[data-value="dark"]').click()],
      ['切换轻量编辑', 'Ctrl+E', els.btnEdit, !active],
      ['切换目录大纲', '', () => toggleSidebarView('toc'), !active],
      ['切换文件夹', '', () => toggleSidebarView('files'), !active],
      ['切换侧边栏', 'Ctrl+B', els.btnToc, !active],
      ['页内搜索', 'Ctrl+F', els.btnSearch, !active],
      ['专注全屏阅读', 'F11', els.btnFocus],
      ['导出 PDF', '', els.exportPdf, !previewIsCurrent()],
      ['导出 HTML', '', els.exportHtml, !previewIsCurrent()],
      ['打开设置', 'Ctrl+,', els.btnSettings],
      ['检查更新', '', els.btnCheckUpdate, els.btnCheckUpdate.disabled],
      ['使用指南', '', els.welcomeGuide]
    ];
    return commands.filter(([, , , disabled]) => !disabled).map(([name, shortcut, action]) => ({
      name, shortcut, kind: '命令', run: typeof action === 'function' ? action : () => action.click()
    }));
  }

  // 完整匹配、前缀、连续子串优先，其次按顺序匹配不连续的字符。
  function paletteScore(value, query) {
    if (!query) return 0;
    const text = value.toLowerCase().replace(/\s+/g, '');
    if (text === query) return 0;
    if (text.startsWith(query)) return 1;
    if (text.includes(query)) return 2;
    let index = -1;
    for (const ch of query) {
      index = text.indexOf(ch, index + 1);
      if (index < 0) return Infinity;
    }
    return 3;
  }

  function selectPaletteItem(index, scroll = true) {
    const rows = paletteResults.children;
    if (!rows.length) return;
    rows[paletteIndex]?.setAttribute('aria-selected', 'false');
    paletteIndex = (index + rows.length) % rows.length;
    const row = rows[paletteIndex];
    row.setAttribute('aria-selected', 'true');
    paletteInput.setAttribute('aria-activedescendant', row.id);
    if (scroll) row.scrollIntoView({ block: 'nearest' });
  }

  function renderPalette(keepSelection = false) {
    // 打开面板或更改查询时重新按得分选择。异步回执只保留用户主动选过的条目。
    if (!keepSelection) paletteUserSelected = false;
    const previous = paletteUserSelected && paletteMatches[paletteIndex];
    const query = paletteInput.value.toLowerCase().replace(/\s+/g, '');
    const paths = new Set(state.tabs.map((t) => t.path.toLowerCase()));
    const choices = [
      ...state.tabs.map((t) => ({ kind: '标签', name: t.name, path: t.path, run: () => switchTab(t.docId) })),
      ...paletteCommands(),
      ...paletteFiles.filter((f) => !paths.has(f.path.toLowerCase())).map((f) => ({
        kind: '文件', name: f.name, path: f.path, run: () => post({ type: 'openAuthorizedToken', token: f.token })
      }))
    ];
    for (const item of choices) {
      item.score = paletteScore(item.name, query);
      if (item.score === Infinity && item.path) item.score = 4 + paletteScore(item.path, query);
    }
    paletteMatches = choices.filter((item) => Number.isFinite(item.score)).sort((a, b) => a.score - b.score);
    const list = document.createDocumentFragment();
    paletteMatches.forEach((item, index) => {
      const row = document.createElement('div');
      row.className = 'palette-result';
      row.id = 'palette-item-' + index;
      row.setAttribute('role', 'option');
      row.setAttribute('aria-selected', 'false');
      row.textContent = item.kind;
      const name = document.createElement('span');
      name.className = 'palette-name';
      name.textContent = item.name;
      row.appendChild(name);
      if (item.path) {
        const path = document.createElement('span');
        path.className = 'palette-path';
        path.textContent = row.title = item.path;
        row.appendChild(path);
      } else if (item.shortcut) {
        const key = document.createElement('kbd');
        key.textContent = item.shortcut;
        row.appendChild(key);
      }
      row.addEventListener('mousemove', () => {
        paletteUserSelected = true;
        selectPaletteItem(index, false);
      });
      row.addEventListener('click', () => runPaletteItem(index));
      list.appendChild(row);
    });
    paletteInput.removeAttribute('aria-activedescendant');
    paletteResults.replaceChildren(list);
    if (!paletteMatches.length) {
      const hint = document.createElement('div');
      hint.className = 'tree-hint';
      hint.textContent = '没有匹配的文件或命令';
      paletteResults.appendChild(hint);
    } else {
      const index = previous ? paletteMatches.findIndex((item) => item.kind === previous.kind &&
        item.name === previous.name && item.path === previous.path) : 0;
      selectPaletteItem(Math.max(0, index));
    }
  }

  function runPaletteItem(index) {
    const item = paletteMatches[index];
    if (!item || isLocked()) return;
    closePalette();
    item.run();
  }

  function closePalette() {
    if (!palette.open) return;
    palette.close();
    paletteResults.replaceChildren();
    paletteMatches = [];
    paletteFiles = [];
  }

  function openPalette() {
    if (isLocked() || lightbox.open || !els.updateOverlay.classList.contains('hidden')) return;
    closeSettingsModal();
    els.exportMenu.classList.add('hidden');
    paletteInput.value = '';
    palette.showModal();
    renderPalette();
    const tab = getActiveTab();
    paletteStatus.textContent = tab ? '正在读取文件夹…' : '';
    if (tab) {
      const request = { type: 'listPaletteFiles', reqId: ++paletteRequest, docId: tab.docId };
      if (state.directoryTree?.rootToken) request.rootToken = state.directoryTree.rootToken;
      post(request);
    }
  }

  document.getElementById('btn-palette').addEventListener('click', openPalette);
  paletteInput.addEventListener('input', () => renderPalette());
  palette.addEventListener('keydown', (event) => {
    event.stopPropagation();
    if (event.isComposing) return;
    if (event.key === 'Escape') closePalette();
    else if (event.key === 'Enter') runPaletteItem(paletteIndex);
    else if (event.key === 'ArrowUp' || event.key === 'ArrowDown') {
      if (paletteMatches.length) {
        paletteUserSelected = true;
        selectPaletteItem(paletteIndex + (event.key === 'ArrowUp' ? -1 : 1));
      }
    } else if (event.ctrlKey && ['p', 'k'].includes(event.key.toLowerCase())) paletteInput.select();
    else return;
    event.preventDefault();
  });
  palette.addEventListener('cancel', (event) => {
    event.preventDefault();
    closePalette();
  });
  palette.addEventListener('click', (event) => {
    if (event.target === palette) closePalette();
  });

  // 事件绑定
  els.btnOpen.addEventListener('click', () => post({ type: 'openFileDialog' }));
  els.welcomeOpen.addEventListener('click', () => post({ type: 'openFileDialog' }));
  els.welcomeGuide.addEventListener('click', () => post({ type: 'openGuide' }));

  els.sideTabToc.addEventListener('click', () => switchSidebarTab('toc'));
  els.sideTabFiles.addEventListener('click', () => switchSidebarTab('files'));
  els.btnDirUp.addEventListener('click', () => {
    if (state.directoryTree && state.directoryTree.parentToken) {
      requestDirectoryRootByToken(state.directoryTree.parentToken, state.directoryTree.rootPath || '');
    }
  });
  els.btnDirLocate.addEventListener('click', () => {
    requestDirectoryForActiveDoc();
  });
  els.dirSearchInput.addEventListener('input', () => {
    scheduleDirectorySearch();
  });
  els.dirSearchInput.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      e.stopPropagation();
      if (els.dirSearchInput.value) {
        clearDirectorySearch(true);
      } else {
        els.dirSearchInput.blur();
      }
    }
  });

  els.btnExport.addEventListener('click', (e) => {
    e.stopPropagation();
    if (isLocked() || !previewIsCurrent()) return;
    els.exportMenu.classList.toggle('hidden');
  });
  document.addEventListener('click', () => els.exportMenu.classList.add('hidden'));

  // Mermaid 在无同源权限的独立框架中运行。原始 SVG 不进入主文档，禁用脚本、动画、外链和样式。
  async function renderDiagrams(blocks, stale) {
    const frame = document.createElement('iframe');
    frame.className = 'mermaid-frame';
    frame.sandbox = 'allow-scripts';
    frame.src = './mermaid-frame.html';
    const channel = new MessageChannel();
    let timer;
    try {
      const result = new Promise((resolve, reject) => {
        timer = setTimeout(() => reject(new Error('图表渲染超时')), 15000);
        channel.port1.onmessage = (event) => resolve(event.data);
        frame.onload = () => {
          if (stale()) return resolve([]);
          frame.contentWindow.postMessage({
            diagrams: blocks.map((b) => b.code),
            theme: resolveDarkTheme() ? 'dark' : 'default'
          }, '*', [channel.port2]);
        };
        frame.onerror = reject;
      });
      document.body.appendChild(frame);
      const diagrams = await result;
      if (stale() || !Array.isArray(diagrams)) return;
      blocks.forEach(({ pre }, i) => {
        const svg = diagrams[i];
        if (!svg || typeof svg !== 'string' || svg.length > 4 * 1024 * 1024) return;
        const fragment = window.DOMPurify.sanitize(svg, {
          USE_PROFILES: { svg: true, svgFilters: true, html: true },
          ADD_TAGS: ['foreignObject', 'style'],
          HTML_INTEGRATION_POINTS: { foreignobject: true },
          FORBID_TAGS: ['script', 'iframe', 'object', 'embed', 'a', 'audio', 'video', 'form', 'input', 'textarea', 'button'],
          FORBID_ATTR: ['href', 'xlink:href', 'src', 'action', 'formaction'],
          ALLOW_DATA_ATTR: false,
          RETURN_DOM_FRAGMENT: true
        });
        const root = fragment.querySelector('svg');
        if (!root) return;
        // 隔离每张图表的 ID 与内部样式作用域，并阻断样式中的外部 url()/@import。
        const prefix = 'diagram-' + state.renderSeq + '-' + i + '-';
        const origRootId = root.id || ('mmd-' + i);
        const scopedRootId = prefix + origRootId;
        root.id = scopedRootId;
        for (const styleEl of fragment.querySelectorAll('style')) {
          const css = (styleEl.textContent || '')
            .replace(/@import[^;]*;?/gi, '')
            .replace(/url\(\s*['"]?\s*(?!#)[^)]*\)/gi, 'none')
            .replaceAll('#' + origRootId, '#' + scopedRootId);
          styleEl.textContent = css;
        }
        for (const el of fragment.querySelectorAll('*')) {
          if (el !== root && el.id) el.id = prefix + el.id;
          for (const attr of Array.from(el.attributes)) {
            if (/^marker-(start|mid|end)$|^clip-path$|^mask$|^filter$/i.test(attr.name) && /url\(#/.test(attr.value)) {
              attr.value = attr.value.replace(/url\(#([^)]+)\)/g, (_, id) => `url(#${id === origRootId ? scopedRootId : prefix + id})`);
            } else if (/^(?:fill|stroke|marker-start|marker-mid|marker-end|clip-path|mask|filter|style)$/i.test(attr.name) &&
              /url\(\s*['"]?\s*(?!#)|https?:\/\/|javascript:|@import|expression\s*\(/i.test(attr.value)) {
              el.removeAttribute(attr.name);
            }
          }
        }
        const wrap = document.createElement('div');
        wrap.className = 'mermaid-wrap';
        wrap.appendChild(root);
        pre.replaceWith(wrap);
        if (pre.classList.contains('fold-hidden')) {
          wrap.classList.add('fold-hidden');
          hiddenByHeading.set(wrap, hiddenByHeading.get(pre));
        }
      });
    } catch {
      // 不支持的图表、超时或净化失败时保留 Markdown 原始代码块。
    } finally {
      clearTimeout(timer);
      channel.port1.close();
      frame.remove();
    }
  }

  const lightbox = document.getElementById('lightbox');
  const lightboxMedia = document.getElementById('lightbox-media');
  const lightboxReset = document.getElementById('lightbox-reset');
  const lightboxMinus = document.getElementById('lightbox-minus');
  const lightboxPlus = document.getElementById('lightbox-plus');
  let mediaZoom = 100, mediaX = 0, mediaY = 0;
  let mediaDrag = null;

  function closeLightbox() {
    if (!lightbox.open) return;
    lightbox.close();
    mediaDrag = null;
    lightboxMedia.replaceChildren();
  }

  function positionMedia() {
    lightboxMedia.style.transform = `translate(${mediaX}px, ${mediaY}px) scale(${mediaZoom / 100})`;
  }

  function zoomMedia(step, x = 0, y = 0) {
    const next = Math.max(50, Math.min(400, mediaZoom + step));
    // 以鼠标所在位置为缩放中心，放大后仍能看见原先指向的细节。
    mediaX = x + (mediaX - x) * next / mediaZoom;
    mediaY = y + (mediaY - y) * next / mediaZoom;
    mediaZoom = next;
    lightboxReset.textContent = mediaZoom + '%';
    lightboxMinus.disabled = mediaZoom === 50;
    lightboxPlus.disabled = mediaZoom === 400;
    positionMedia();
  }

  function resetMedia() {
    mediaX = mediaY = 0;
    zoomMedia(100 - mediaZoom);
  }

  // 在链接处理器之前截获图片点击，避免放大带链接的图片时同时跳转。
  els.markdownBody.addEventListener('click', (event) => {
    if (isLocked() || !previewIsCurrent() || event.target.closest('button, .mermaid-error')) return;
    const image = event.target.closest('img');
    const source = image || event.target.closest('.mermaid-wrap')?.querySelector(':scope > svg');
    if (!source || (image && !image.naturalWidth)) return;
    event.preventDefault();
    event.stopPropagation();
    const copy = source.cloneNode(true);
    let ratio;
    if (image) {
      ratio = image.naturalWidth / image.naturalHeight;
    } else {
      // 仅复制主页面已净化的静态 SVG。根节点、样式作用域和子节点的内部引用都指向灯箱副本。
      const sourceRootId = copy.id;
      for (const el of [copy, ...copy.querySelectorAll('*')]) {
        if (el.id) el.id = 'lightbox-' + el.id;
        for (const attr of el.attributes) {
          if (/^(?:marker-(?:start|mid|end)|clip-path|mask|fill|stroke|filter)$/.test(attr.name)) {
            attr.value = attr.value.replace(/(\burl\(\s*['"]?)#/gi, '$1#lightbox-');
          } else if ((attr.name === 'href' || attr.name === 'xlink:href') && attr.value.startsWith('#')) {
            attr.value = '#lightbox-' + attr.value.slice(1);
          }
        }
      }
      if (sourceRootId) {
        for (const st of copy.querySelectorAll('style')) {
          st.textContent = (st.textContent || '').replaceAll('#' + sourceRootId, '#lightbox-' + sourceRootId);
        }
      }
      let box = source.viewBox.baseVal;
      if (!(box.width > 0 && box.height > 0)) {
        // 缺少有效视口时，按正文中实际显示的尺寸缩放副本。
        box = source.getBoundingClientRect();
        if (box.width > 0 && box.height > 0) copy.setAttribute('viewBox', '0 0 ' + box.width + ' ' + box.height);
      }
      ratio = box.width / box.height;
    }
    lightboxMedia.style.setProperty('--media-ratio', Number.isFinite(ratio) && ratio > 0 ? ratio : 1);
    lightboxMedia.classList.toggle('mermaid-wrap', !image);
    lightboxMedia.replaceChildren(copy);
    resetMedia();
    lightbox.showModal();
  }, true);

  lightbox.addEventListener('wheel', (event) => {
    event.preventDefault();
    zoomMedia(-Math.sign(event.deltaY) * 10, event.clientX - innerWidth / 2, event.clientY - innerHeight / 2);
  }, { passive: false });
  lightboxMedia.addEventListener('pointerdown', (event) => {
    if (!event.isPrimary || event.button !== 0) return;
    lightboxMedia.setPointerCapture(event.pointerId);
    mediaDrag = { id: event.pointerId, x: event.clientX, y: event.clientY };
  });
  lightboxMedia.addEventListener('pointermove', (event) => {
    if (mediaDrag?.id !== event.pointerId) return;
    mediaX += event.clientX - mediaDrag.x;
    mediaY += event.clientY - mediaDrag.y;
    mediaDrag.x = event.clientX;
    mediaDrag.y = event.clientY;
    positionMedia();
  });
  lightboxMedia.addEventListener('lostpointercapture', () => { mediaDrag = null; });
  lightboxMedia.addEventListener('dblclick', resetMedia);
  lightboxMinus.addEventListener('click', () => zoomMedia(-10));
  lightboxPlus.addEventListener('click', () => zoomMedia(10));
  lightboxReset.addEventListener('click', resetMedia);
  document.getElementById('lightbox-close').addEventListener('click', closeLightbox);
  lightbox.addEventListener('click', (event) => {
    if (event.target === lightbox) closeLightbox();
  });
  lightbox.addEventListener('keydown', (event) => {
    event.stopPropagation();
    if (event.ctrlKey || event.key === 'F11') event.preventDefault();
    if (event.key === 'Escape') closeLightbox();
  });
  lightbox.addEventListener('cancel', (event) => {
    event.preventDefault();
    closeLightbox();
  });

  async function resourceResponse(url) {
    const result = await fetch(url, { credentials: 'omit', redirect: 'error', signal: AbortSignal.timeout(15000) });
    if (!result.ok) throw new Error('无法读取资源：' + new URL(url, location.href).pathname);
    return result;
  }

  function toDataUrl(blob) {
    return new Promise((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve(reader.result);
      reader.onerror = () => reject(reader.error);
      reader.readAsDataURL(blob);
    });
  }

  async function inlineMathCss() {
    let css = await (await resourceResponse('./vendor/katex.min.css')).text();
    const files = new Set([...css.matchAll(/url\((fonts\/[\w-]+\.woff2)\)/g)].map(([_, file]) => file));
    await Promise.all(Array.from(files, async (file) => {
      const font = await (await resourceResponse('./vendor/' + file)).blob();
      const data = await toDataUrl(font.slice(0, font.size, 'font/woff2'));
      css = css.replaceAll('url(' + file + ')', 'url("' + data + '")');
    }));
    return css;
  }

  function cleanExportLinks(clone) {
    const links = clone.querySelectorAll('a');
    if (!links.length) return;
    // 独立页面没有宿主拦截导航。只保留实际存在的锚点，标题文字转换成生成的标题 ID。
    const targets = new Set(Array.from(clone.querySelectorAll('[id]'), (el) => el.id));
    const headings = new Map();
    for (const heading of clone.querySelectorAll(headingSelector)) {
      const text = heading.textContent.trim();
      if (text && !headings.has(text)) headings.set(text, heading.id);
    }
    for (const link of links) {
      const href = link.getAttribute('href') || '';
      link.removeAttribute('href');
      try {
        if (href.startsWith('#')) {
          const name = decodeURIComponent(href.slice(1));
          const id = targets.has(name) ? name : headings.get(name);
          if (id) link.setAttribute('href', '#' + encodeURIComponent(id));
          continue;
        }
        // 在 URL 自动补正斜线等语法之前，拒绝空主机、用户信息和异常分隔符。
        const authority = /^https?:\/\/([^/?#]+)/i.exec(href)?.[1];
        if (!authority || authority.includes('@') || /[\\\s\u0000-\u001f\u007f]|%(?![\da-f]{2})/i.test(href)) continue;
        const url = new URL(href);
        const host = url.hostname.replace(/\.+$/, '');
        if (!host || host === 'markin.app' || host === 'markin.local' || host.endsWith('.markin.local')) continue;
        link.setAttribute('href', url.href);
      } catch {
        // 非法 URL 或锚点只保留链接文案。
      }
    }
  }

  async function buildStandaloneHtml(preview) {
    // 克隆与主题、文件名一起取样，异步内联完成后再核对活动文档和修订号。
    const clone = els.markdownBody.cloneNode(true);
    const root = document.documentElement;
    const attrs = ['data-theme', 'data-preset', 'data-light-md-theme'].map((name) =>
      name + '="' + escapeHtml(root.getAttribute(name)) + '"').join(' ');
    const styleUrls = [els.hljsTheme.href, './app.css', els.mdThemeCss.href];
    clone.querySelectorAll('.copy-code-btn, .fold-toggle').forEach((el) => el.remove());
    clone.querySelectorAll('.fold-hidden').forEach((el) => el.classList.remove('fold-hidden'));
    clone.querySelectorAll('.fold-text').forEach((el) => el.replaceWith(...el.childNodes));
    clone.querySelectorAll('mark.search-hit').forEach((m) => m.replaceWith(document.createTextNode(m.textContent || '')));
    clone.querySelectorAll('input[type="checkbox"]').forEach((cb) => {
      cb.toggleAttribute('checked', cb.checked);
      cb.disabled = true;
    });
    cleanExportLinks(clone);
    const styles = await Promise.all(styleUrls.map(async (url) => (await resourceResponse(url)).text()));
    if (clone.querySelector('.katex')) styles.push(await inlineMathCss());

    let imageBytes = 0;
    const images = new Map();
    for (const img of clone.querySelectorAll('img')) {
      const src = img.src;
      if (!images.has(src)) {
        const inline = dataImage.exec(src);
        if (inline) {
          // 不含末尾填充的 Base64 每个字符提供 6 位数据。
          images.set(src, { url: src, size: Math.floor(inline[1].length * 3 / 4) });
        } else {
          if (!preview.tab.baseUrl || new URL(src).origin !== new URL(preview.tab.baseUrl).origin) {
            throw new Error('发现未授权的图片地址');
          }
          const blob = await (await resourceResponse(src)).blob();
          if (!/^image\/(?:png|gif|jpeg|bmp|webp)$/i.test(blob.type)) throw new Error('图片格式不受支持');
          images.set(src, { url: await toDataUrl(blob), size: blob.size });
        }
      }
      // 缓存只省去重复读取，HTML 序列化时每个节点都会写一遍。
      const image = images.get(src);
      imageBytes += image.size;
      if (imageBytes > 12 * 1024 * 1024) throw new Error('内联图片总计超过 12 MB，请缩小图片后再试');
      img.src = image.url;
    }

    styles.push('html,body{height:auto;overflow:visible}body{padding:32px 24px}.markdown-body{margin:0 auto}');
    const header = '<!DOCTYPE html>\n<html lang="zh-CN" ' + attrs + '><head><meta charset="UTF-8">' +
      '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; style-src \'unsafe-inline\'; ' +
      'img-src data:; font-src data:; base-uri \'none\'; form-action \'none\'">' +
      '<meta name="viewport" content="width=device-width,initial-scale=1"><title>' +
      escapeHtml(preview.tab.name) + '</title><style>' + styles.join('\n').replace(/<\/style/gi, '<\\/style') +
      '</style></head><body>';
    const parts = [header, clone.outerHTML, '</body></html>'];
    if (new Blob(parts).size > 32 * 1024 * 1024) throw new Error('独立 HTML 超过 32 MB，请拆分文档后再试');
    return parts.join('');
  }

  async function waitForPrintResources() {
    const styles = Array.from(document.querySelectorAll('link[rel="stylesheet"]'), (link) =>
      link.sheet ? Promise.resolve() : new Promise((resolve, reject) => {
        link.addEventListener('load', resolve, { once: true });
        link.addEventListener('error', () => reject(new Error('样式加载失败')), { once: true });
      })
    );
    await Promise.all([...styles, ...Array.from(els.markdownBody.querySelectorAll('img'), (img) => img.decode())]);
    await new Promise((resolve) => requestAnimationFrame(resolve));
    await document.fonts.ready;
    await new Promise((resolve) => requestAnimationFrame(resolve));
  }

  function finishPdf(exportId) {
    if (!state.pdf || state.pdf.id !== exportId) return;
    const deferred = state.pdf.deferred;
    state.pdf = null;
    refreshLock();
    for (const msg of deferred) handleHostMessage(msg);
    if (state.settings.theme === 'system' &&
        document.documentElement.getAttribute('data-theme') !== (resolveDarkTheme() ? 'dark' : 'light')) applyTheme();
    if (!deferred.length && !state.preview && getActiveTab()) renderActiveDocument(true);
  }

  els.exportPdf.addEventListener('click', async () => {
    const preview = state.preview;
    if (isLocked() || !previewIsCurrent(preview)) return;
    const exportId = 'pdf-' + (++state.exportSeq);
    state.pdf = { id: exportId, deferred: [] };
    els.exportMenu.classList.add('hidden');
    refreshLock();
    let timer;
    try {
      await Promise.race([waitForPrintResources(), new Promise((_, reject) => {
        timer = setTimeout(() => reject(new Error('等待图片和字体超时')), 15000);
      })]);
      if (!previewIsCurrent(preview)) throw new Error('预览已变化，请重试');
      post({ type: 'exportPdf', docId: preview.tab.docId, exportId, title: preview.tab.name });
    } catch (error) {
      finishPdf(exportId);
      showToast('PDF 导出失败：' + error.message);
    } finally {
      clearTimeout(timer);
    }
  });

  els.exportHtml.addEventListener('click', async () => {
    const preview = state.preview;
    if (isLocked() || !previewIsCurrent(preview)) return;
    els.exportMenu.classList.add('hidden');
    try {
      const html = await buildStandaloneHtml(preview);
      if (isLocked() || !previewIsCurrent(preview)) throw new Error('预览已变化，请重试');
      post({ type: 'exportHtml', docId: preview.tab.docId, title: preview.tab.name, html });
    } catch (error) {
      showToast('HTML 导出失败：' + error.message);
    }
  });

  els.btnFocus.addEventListener('click', () => {
    state.focusMode = !state.focusMode;
    applyFocusMode();
  });
  els.focusExitBtn.addEventListener('click', () => {
    state.focusMode = false;
    applyFocusMode();
  });

  let scrollRaf = null;
  let syncingFromEditor = false;
  let syncingFromViewer = false;

  els.viewerPane.addEventListener('scroll', () => {
    // Edge 的被动 wheel 回调可能晚于滚动位置变更，以上一次实际位置作比较。
    const top = els.viewerPane.scrollTop;
    if (userScrollPending && top !== lastViewerTop) {
      const tab = getActiveTab();
      if (tab) tab.historyCleared = false;
      userScrollPending = false;
    }
    lastViewerTop = top;
    if (previewIsCurrent()) scheduleReadingSave();
    if (!scrollRaf) {
      scrollRaf = requestAnimationFrame(() => {
        scrollRaf = null;
        updateScrollProgressAndToc();
      });
    }
    if (state.editMode && !syncingFromEditor) {
      const maxV = els.viewerPane.scrollHeight - els.viewerPane.clientHeight;
      const maxE = els.editorTextarea.scrollHeight - els.editorTextarea.clientHeight;
      if (maxV > 0 && maxE > 0) {
        syncingFromViewer = true;
        els.editorTextarea.scrollTop = (els.viewerPane.scrollTop / maxV) * maxE;
        requestAnimationFrame(() => (syncingFromViewer = false));
      }
    }
  });

  els.editorTextarea.addEventListener('scroll', () => {
    if (!state.editMode || syncingFromViewer) return;
    const maxE = els.editorTextarea.scrollHeight - els.editorTextarea.clientHeight;
    const maxV = els.viewerPane.scrollHeight - els.viewerPane.clientHeight;
    if (maxE > 0 && maxV > 0) {
      syncingFromEditor = true;
      els.viewerPane.scrollTop = (els.editorTextarea.scrollTop / maxE) * maxV;
      requestAnimationFrame(() => (syncingFromEditor = false));
    }
  });

  function replaceEditorSelection(text) {
    const editor = els.editorTextarea;
    // WebView2 的原生插入会派发 input 并保留撤销记录；不支持时显式同步草稿。
    if (document.activeElement === editor && document.execCommand('insertText', false, text)) return;
    editor.setRangeText(text, editor.selectionStart, editor.selectionEnd, 'end');
    editor.dispatchEvent(new Event('input'));
  }

  els.editorTextarea.addEventListener('paste', (e) => {
    const tab = getActiveTab();
    if (isLocked() || !tab || !tab.canWrite || state.editorBoundDocId !== tab.docId || !e.clipboardData?.items) return;
    const el = els.editorTextarea;
    if (el.selectionStart !== el.selectionEnd) {
      const url = e.clipboardData.getData('text/plain').trim();
      if (/^https?:\/\/[^/\\\s?#][^\s\\<>]*$/i.test(url) && URL.canParse(url)) {
        e.preventDefault();
        const label = el.value.slice(el.selectionStart, el.selectionEnd).replace(/[\\[\]]/g, '\\$&');
        const href = url.replace(/\(/g, '%28').replace(/\)/g, '%29');
        replaceEditorSelection('[' + label + '](' + href + ')');
        return;
      }
    }
    for (const item of e.clipboardData.items) {
      if (item.type && item.type.startsWith('image/')) {
        e.preventDefault();
        const blob = item.getAsFile();
        if (!blob) return;
        const requestId = `img-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
        state.pendingImageRequests.set(requestId, {
          docId: tab.docId,
          revision: tab.revision,
          start: els.editorTextarea.selectionStart,
          end: els.editorTextarea.selectionEnd
        });
        const ext = (item.type.split('/')[1] || 'png').replace('jpeg', 'jpg');
        const reader = new FileReader();
        reader.onerror = reader.onabort = () => {
          state.pendingImageRequests.delete(requestId);
          showToast('读取剪贴板图片失败');
        };
        reader.onload = () => {
          const dataUrl = String(reader.result || '');
          const base64 = dataUrl.includes(',') ? dataUrl.split(',')[1] : dataUrl;
          post({ type: 'savePastedImage', docId: tab.docId, requestId, base64, ext });
        };
        reader.readAsDataURL(blob);
        return;
      }
    }
  });

  els.btnToc.addEventListener('click', () => {
    state.settings.showToc = !state.settings.showToc;
    applyTocVisibility();
    if (state.settings.showToc && state.sidebarTab === 'files') {
      requestDirectoryIfNeeded(false);
    }
    post({ type: 'updateSettings', showToc: state.settings.showToc });
  });

  els.btnEdit.addEventListener('click', () => {
    const tab = getActiveTab();
    if (!tab) return;
    state.editMode = !state.editMode;
    syncEditorBinding(state.editMode);
    renderActiveDocument(true);
  });

  els.btnSave.addEventListener('click', saveActiveTab);

  els.btnSearch.addEventListener('click', openSearchBar);
  els.searchClose.addEventListener('click', closeSearchBar);
  els.searchInput.addEventListener('input', () => runSearch(els.searchInput.value));
  els.searchNext.addEventListener('click', () => jumpSearch(1));
  els.searchPrev.addEventListener('click', () => jumpSearch(-1));
  els.searchInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      jumpSearch(e.shiftKey ? -1 : 1);
    } else if (e.key === 'Escape') {
      closeSearchBar();
    }
  });

  els.btnTheme.addEventListener('click', () => {
    const order = ['system', 'light', 'dark'];
    const labels = { system: '主题：跟随系统', light: '主题：亮色', dark: '主题：暗黑' };
    const next = order[(order.indexOf(state.settings.theme) + 1) % order.length];
    state.settings.theme = next;
    applyTheme();
    post({ type: 'updateSettings', theme: next });
    showToast(labels[next]);
  });

  els.btnPin.addEventListener('click', () => post({ type: 'togglePin' }));
  els.btnSettings.addEventListener('click', openSettingsModal);
  els.settingsClose.addEventListener('click', closeSettingsModal);
  els.settingsOverlay.addEventListener('click', (e) => {
    if (e.target === els.settingsOverlay) closeSettingsModal();
  });

  els.segTheme.addEventListener('click', (e) => {
    const btn = e.target.closest('button[data-value]');
    if (!btn) return;
    state.settings.theme = btn.dataset.value;
    applyTheme();
    syncSettingsUI();
    post({ type: 'updateSettings', theme: state.settings.theme });
  });

  els.segPreset.addEventListener('click', (e) => {
    const btn = e.target.closest('button[data-value]');
    if (!btn) return;
    state.settings.readingPreset = btn.dataset.value;
    applyReadingPreset();
    syncSettingsUI();
    post({ type: 'updateSettings', readingPreset: state.settings.readingPreset });
  });

  els.segWidth.addEventListener('click', (e) => {
    const btn = e.target.closest('button[data-value]');
    if (!btn) return;
    state.settings.contentWidth = btn.dataset.value;
    applyContentWidth();
    syncSettingsUI();
    post({ type: 'updateSettings', contentWidth: state.settings.contentWidth });
  });

  els.setZoom.addEventListener('input', () => {
    state.settings.zoomPercent = Number(els.setZoom.value);
    applyZoom();
    post({ type: 'updateSettings', zoomPercent: state.settings.zoomPercent });
  });

  els.setShowToc.addEventListener('change', () => {
    state.settings.showToc = els.setShowToc.checked;
    applyTocVisibility();
    post({ type: 'updateSettings', showToc: state.settings.showToc });
  });

  els.setSmoothToc.addEventListener('change', () => {
    state.settings.smoothTocScroll = els.setSmoothToc.checked;
    post({ type: 'updateSettings', smoothTocScroll: state.settings.smoothTocScroll });
  });

  els.setAutoFit.addEventListener('change', () => {
    state.settings.autoFitWindow = els.setAutoFit.checked;
    post({ type: 'updateSettings', autoFitWindow: state.settings.autoFitWindow });
  });

  els.setShowTray.addEventListener('change', () => {
    state.settings.showTrayIcon = els.setShowTray.checked;
    post({ type: 'updateSettings', showTrayIcon: state.settings.showTrayIcon });
  });

  els.setMinimizeTray.addEventListener('change', () => {
    state.settings.minimizeToTray = els.setMinimizeTray.checked;
    post({ type: 'updateSettings', minimizeToTray: state.settings.minimizeToTray });
  });

  els.setAutoStart.addEventListener('change', () => {
    els.setAutoStart.disabled = true;
    post({ type: 'updateSettings', autoStart: els.setAutoStart.checked });
  });

  els.setFileAssoc.addEventListener('change', () => {
    els.setFileAssoc.disabled = true;
    post({ type: 'updateSettings', fileAssociated: els.setFileAssoc.checked });
  });

  els.setAutoReload.addEventListener('change', () => {
    state.settings.autoReload = els.setAutoReload.checked;
    post({ type: 'updateSettings', autoReload: state.settings.autoReload });
  });

  els.setPin.addEventListener('change', () => {
    state.settings.alwaysOnTop = els.setPin.checked;
    els.btnPin.classList.toggle('active', state.settings.alwaysOnTop);
    post({ type: 'updateSettings', alwaysOnTop: state.settings.alwaysOnTop });
  });

  els.btnClearRecent.addEventListener('click', () => {
    clearTimeout(readingTimer);
    userScrollPending = false;
    lastViewerTop = els.viewerPane.scrollTop;
    positions().clear();
    for (const tab of state.tabs) tab.historyCleared = true;
    try { localStorage.removeItem(historyKey); } catch { /* 存储可能已禁用。 */ }
    post({ type: 'clearRecentFiles' });
    showToast('已清空最近打开记录');
  });

  els.setAutoUpdate.addEventListener('change', () => {
    state.settings.autoCheckUpdates = els.setAutoUpdate.checked;
    post({ type: 'updateSettings', autoCheckUpdates: state.settings.autoCheckUpdates });
  });

  let updateInstalling = false;

  function openUpdateModal(msg) {
    closePalette();
    closeLightbox();
    closeSettingsModal();
    updateInstalling = false;
    els.updateCurVer.textContent = `v${msg.currentVersion || ''}`;
    els.updateNewVer.textContent = msg.tagName || '新版本';

    const rawNotes = (msg.releaseNotes || '').trim() || '此版本暂无详细更新说明。';
    try {
      if (window.marked && window.DOMPurify) {
        els.updateNotes.innerHTML = window.DOMPurify.sanitize(window.marked.parse(rawNotes), {
          ALLOWED_TAGS: ['h1', 'h2', 'h3', 'h4', 'p', 'ul', 'ol', 'li', 'strong', 'em', 'code', 'pre', 'blockquote', 'br', 'hr']
        });
      } else {
        els.updateNotes.textContent = rawNotes;
      }
    } catch {
      els.updateNotes.textContent = rawNotes;
    }

    els.updateProgressWrap.classList.add('hidden');
    els.updateProgressBar.style.width = '0%';
    els.updateProgressPct.textContent = '0%';
    els.updateProgressText.textContent = '正在准备下载…';
    els.updateError.classList.add('hidden');
    els.updateError.textContent = '';

    els.btnUpdateNow.disabled = !msg.canDirectUpdate;
    els.btnUpdateNow.textContent = msg.canDirectUpdate ? '立即更新' : '请前往发布页下载';
    els.btnUpdateLater.textContent = '暂不更新';
    els.updateOverlay.classList.remove('hidden');
  }

  function closeUpdateModal() {
    if (updateInstalling) {
      post({ type: 'cancelUpdateInstall' });
      return;
    }
    els.updateOverlay.classList.add('hidden');
  }

  els.updateClose.addEventListener('click', closeUpdateModal);
  els.updateOverlay.addEventListener('click', (e) => {
    if (e.target === els.updateOverlay && !updateInstalling) closeUpdateModal();
  });
  els.btnUpdateRelease.addEventListener('click', () => post({ type: 'openReleasePage' }));
  els.btnUpdateLater.addEventListener('click', () => {
    if (updateInstalling) {
      els.btnUpdateLater.disabled = true;
      els.btnUpdateLater.textContent = '正在取消…';
      post({ type: 'cancelUpdateInstall' });
    } else {
      closeUpdateModal();
    }
  });
  els.btnUpdateNow.addEventListener('click', () => {
    if (updateInstalling) return;
    updateInstalling = true;
    els.btnUpdateNow.disabled = true;
    els.btnUpdateNow.textContent = '更新中…';
    els.btnUpdateLater.disabled = false;
    els.btnUpdateLater.textContent = '取消下载';
    els.updateError.classList.add('hidden');
    els.updateProgressWrap.classList.remove('hidden');
    els.updateProgressText.textContent = '正在连接 GitHub 获取校验清单…';
    els.updateProgressPct.textContent = '0%';
    els.updateProgressBar.style.width = '0%';
    post({ type: 'startUpdateInstall' });
  });

  els.btnCheckUpdate.addEventListener('click', () => {
    els.btnCheckUpdate.disabled = true;
    els.btnCheckUpdate.textContent = '检查中…';
    els.setUpdateDesc.textContent = '正在连接 GitHub 检查最新版本…';
    post({ type: 'checkUpdates' });
  });

  els.statusPath.addEventListener('click', () => {
    const tab = getActiveTab();
    if (tab) post({ type: 'revealInExplorer', docId: tab.docId });
  });

  els.statusZoom.addEventListener('click', () => {
    state.settings.zoomPercent = 100;
    applyZoom();
    post({ type: 'updateSettings', zoomPercent: 100 });
  });

  // 接管 Ctrl+滚轮与触控板双指捏合：阻止浏览器整页缩放，仅平滑缩放右侧正文区字号（左侧栏与工具栏保持不变）。
  let wheelZoomAccum = 0;
  let wheelZoomResetTimer = null;
  let wheelZoomSaveTimer = null;
  window.addEventListener('wheel', (e) => {
    if (!e.ctrlKey || lightbox.open) return;
    e.preventDefault();
    if (!e.deltaY) return;
    // 鼠标滚轮单格通常 |deltaY| >= 50，触控板双指捏合为连续小值（几像素到十几像素），用累积阈值兼顾两者手感。
    wheelZoomAccum += e.deltaY;
    clearTimeout(wheelZoomResetTimer);
    wheelZoomResetTimer = setTimeout(() => { wheelZoomAccum = 0; }, 220);

    const threshold = Math.abs(e.deltaY) >= 40 ? 40 : 18;
    if (Math.abs(wheelZoomAccum) < threshold) return;
    const step = wheelZoomAccum < 0 ? 10 : -10;
    wheelZoomAccum = 0;

    const next = Math.max(60, Math.min(200, state.settings.zoomPercent + step));
    if (next === state.settings.zoomPercent) return;
    state.settings.zoomPercent = next;
    applyZoom();
    clearTimeout(wheelZoomSaveTimer);
    wheelZoomSaveTimer = setTimeout(() => {
      post({ type: 'updateSettings', zoomPercent: state.settings.zoomPercent });
    }, 180);
  }, { passive: false, capture: true });

  els.editorTextarea.addEventListener('input', () => {
    const tab = getActiveTab();
    if (!tab || state.editorBoundDocId !== tab.docId || !tab.canWrite) return;
    updateDraft(tab, els.editorTextarea.value);
    checkExitProgress();
    if (state.pdf) return;

    clearTimeout(editRenderTimer);
    editRenderTimer = setTimeout(() => renderActiveDocument(true), 120);
  });

  els.editorTextarea.addEventListener('keydown', (e) => {
    const el = els.editorTextarea;
    if (e.ctrlKey && !e.altKey && !e.shiftKey && !e.isComposing) {
      const key = e.key.toLowerCase();
      let marker = key === 'b' ? '**' : key === 'i' ? '*' : key === '`' || e.code === 'Backquote' ? '`' : '';
      if (marker) {
        e.preventDefault();
        e.stopPropagation();
        let start = el.selectionStart;
        let end = el.selectionEnd;
        const direction = el.selectionDirection;
        if (el.readOnly || start === end || isLocked() || state.editorBoundDocId !== state.activeDocId) return;
        let selection = el.value.slice(start, end);
        if (marker === '`') {
          for (const part of selection.matchAll(/`+/g)) {
            if (part[0].length >= marker.length) marker = part[0] + '`';
          }
        } else {
          // 强调标记必须紧贴正文。只替换核心选区，保留两端的空格、制表符与换行。
          const core = selection.trim();
          if (!core) return;
          start += selection.indexOf(core);
          end = start + core.length;
          el.setSelectionRange(start, end, direction);
          selection = core;
        }
        const pad = marker.startsWith('`') && /^`|`$/.test(selection) ? ' ' : '';
        replaceEditorSelection(marker + pad + selection + pad + marker);
        const offset = marker.length + pad.length;
        el.setSelectionRange(start + offset, end + offset, direction);
        return;
      }
    }
    if (e.key === 'Tab' && !els.editorTextarea.readOnly) {
      e.preventDefault();
      replaceEditorSelection('  ');
    }
  });

  window.addEventListener('keydown', (e) => {
    if (isLocked()) {
      e.preventDefault();
      return;
    }
    if (e.ctrlKey && !e.altKey) {
      const k = e.key.toLowerCase();
      if (k === 'k' || k === 'p') {
        e.preventDefault();
        openPalette();
      } else if (k === 'o') {
        e.preventDefault();
        post({ type: 'openFileDialog' });
      } else if (k === 'b' && e.target !== els.editorTextarea) {
        e.preventDefault();
        els.btnToc.click();
      } else if (k === 'e') {
        e.preventDefault();
        els.btnEdit.click();
      } else if (k === 'f') {
        e.preventDefault();
        openSearchBar();
      } else if (k === 's') {
        if (state.editMode && getActiveTab()) {
          e.preventDefault();
          saveActiveTab();
        }
      } else if (k === 'w') {
        if (state.activeDocId) {
          e.preventDefault();
          closeTab(state.activeDocId);
        }
      } else if (k === '=' || k === '+') {
        e.preventDefault();
        state.settings.zoomPercent = Math.min(200, state.settings.zoomPercent + 10);
        applyZoom();
        post({ type: 'updateSettings', zoomPercent: state.settings.zoomPercent });
      } else if (k === '-') {
        e.preventDefault();
        state.settings.zoomPercent = Math.max(60, state.settings.zoomPercent - 10);
        applyZoom();
        post({ type: 'updateSettings', zoomPercent: state.settings.zoomPercent });
      } else if (k === ',') {
        e.preventDefault();
        openSettingsModal();
      } else if (k === '0') {
        e.preventDefault();
        state.settings.zoomPercent = 100;
        applyZoom();
        post({ type: 'updateSettings', zoomPercent: 100 });
      }
    } else if (e.key === 'F11') {
      e.preventDefault();
      state.focusMode = !state.focusMode;
      applyFocusMode();
    } else if (e.key === 'Escape') {
      if (!els.settingsOverlay.classList.contains('hidden')) {
        closeSettingsModal();
      } else if (!els.searchBar.classList.contains('hidden')) {
        closeSearchBar();
      } else if (state.focusMode) {
        state.focusMode = false;
        applyFocusMode();
      }
    }
  });

  window.addEventListener('dragover', (e) => e.preventDefault());
  window.addEventListener('drop', (e) => {
    e.preventDefault();
    if (isLocked()) return;
    const files = e.dataTransfer?.files;
    if (files && files.length && window.chrome?.webview?.postMessageWithAdditionalObjects) {
      window.chrome.webview.postMessageWithAdditionalObjects({ type: 'dropFiles' }, Array.from(files));
    }
  });

  window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => {
    if (!isLocked() && state.settings.theme === 'system') applyTheme();
  });

  function handleHostMessage(msg) {
    if (!msg?.type) return;
    if (state.pdf && ['fileOpened', 'activateDocument', 'fileReloaded', 'fileUnavailable', 'pastedImageSaved', 'openSettings'].includes(msg.type)) {
      state.pdf.deferred.push(msg);
      return;
    }
    if (state.exit && ['fileOpened', 'activateDocument', 'pastedImageSaved'].includes(msg.type)) abortExit();

    switch (msg.type) {
      case 'init':
        Object.assign(state.settings, msg.settings || {});
        state.recentFiles = msg.recentFiles || [];
        if (msg.version) {
          els.settingsVersion.textContent = `瞬阅 MarkIn v${msg.version} · MITNC-1.0`;
        }
        els.btnPin.classList.toggle('active', Boolean(state.settings.alwaysOnTop));
        applyTheme();
        applyZoom();
        applyContentWidth();
        applyReadingPreset();
        syncSettingsUI();
        renderRecentFiles();
        if (msg.hasInitialFiles) {
          showLoadingView();
        } else {
          hideLoadingView();
          renderActiveDocument(false);
        }
        break;

      case 'openingFile':
        if (!state.tabs.length) {
          showLoadingView(msg.name || '');
        }
        break;

      case 'showWelcome':
        hideLoadingView();
        if (!state.tabs.length) {
          renderActiveDocument(false);
        }
        break;

      case 'openSettings':
        openSettingsModal();
        break;

      case 'systemFlags':
        els.setAutoStart.disabled = false;
        els.setFileAssoc.disabled = false;
        if (typeof msg.autoStart === 'boolean') state.settings.autoStart = msg.autoStart;
        if (typeof msg.fileAssociated === 'boolean') state.settings.fileAssociated = msg.fileAssociated;
        syncSettingsUI();
        break;

      case 'recentFilesUpdated':
        state.recentFiles = msg.recentFiles || [];
        renderRecentFiles();
        syncSettingsUI();
        break;

      case 'directoryTree':
        renderDirectoryTree(msg);
        break;

      case 'paletteFiles':
        if (!palette.open || msg.reqId !== paletteRequest) break;
        paletteFiles = msg.items || [];
        paletteStatus.textContent = msg.error || (msg.truncated ? '仅列出部分文件' : '当前目录 · ' + paletteFiles.length + ' 个文件');
        renderPalette(true);
        break;

      case 'directoryChildren':
        renderDirectoryChildren(msg);
        break;

      case 'directorySearchResults':
        renderDirectorySearchResults(msg);
        break;

      case 'pastedImageFailed':
        state.pendingImageRequests.delete(msg.requestId);
        showToast(msg.message || '保存图片失败');
        break;

      case 'pastedImageSaved': {
        const req = state.pendingImageRequests.get(msg.requestId);
        state.pendingImageRequests.delete(msg.requestId);
        const targetTab = state.tabs.find((t) => t.docId === msg.docId);
        if (!targetTab || !req || req.docId !== targetTab.docId) return;
        if (!targetTab.canWrite || targetTab.revision !== req.revision) {
          showToast('粘贴后草稿已有变化，未插入链接。图片已保存到 ' + msg.relativePath);
          return;
        }

        const mdImg = `![](${msg.relativePath})`;
        const cur = targetTab.draftContent;
        const safeStart = Math.min(Math.max(0, req.start), cur.length);
        const safeEnd = Math.min(Math.max(safeStart, req.end), cur.length);
        updateDraft(targetTab, cur.substring(0, safeStart) + mdImg + cur.substring(safeEnd));

        if (state.activeDocId === targetTab.docId && state.editMode && state.editorBoundDocId === targetTab.docId) {
          els.editorTextarea.value = targetTab.draftContent;
          els.editorTextarea.selectionStart = els.editorTextarea.selectionEnd = safeStart + mdImg.length;
          els.editorDirty.classList.toggle('hidden', !targetTab.dirty);
        }
        if (getActiveTab() === targetTab) renderActiveDocument(true);
        showToast(`已保存图片：${msg.relativePath}`);
        break;
      }

      case 'selectPreview':
        if (state.preview && previewIsCurrent(state.preview)) {
          window.getSelection()?.selectAllChildren(els.markdownBody);
        }
        break;

      case 'activateDocument':
        switchTab(msg.docId, msg.fragment);
        break;

      case 'fileOpened': {
        state.recentFiles = msg.recentFiles || state.recentFiles;
        renderRecentFiles();
        let tab = state.tabs.find((t) => t.docId === msg.docId);
        if (!tab) {
          tab = {
            docId: msg.docId,
            path: msg.path,
            name: msg.name,
            canWrite: Boolean(msg.canWrite),
            content: msg.content,
            diskHash: msg.diskHash,
            draftContent: msg.content,
            baseUrl: msg.baseUrl,
            lastWrite: msg.lastWrite,
            dirty: false,
            saveUncertain: false,
            revision: 0,
            folds: new Map(),
            position: positions().get(msg.path.toLowerCase()) || { top: 0 },
            hasAutoFitted: false,
            inFlightSave: null,
            queuedSave: null
          };
          state.tabs.push(tab);
        }
        switchTab(tab.docId, msg.fragment);
        break;
      }

      case 'fileUnavailable': {
        const tab = state.tabs.find((t) => t.docId === msg.docId);
        if (tab) {
          tab.canWrite = false;
          if (getActiveTab() === tab) {
            syncEditorBinding(false);
            renderActiveDocument(true);
          }
          if (tab.dirty) abortExit();
          showToast(msg.message || '文件暂时不可用，已保留当前内容');
        }
        break;
      }

      case 'fileReloaded': {
        const tab = state.tabs.find((t) => t.docId === msg.docId);
        if (!tab) return;
        tab.canWrite = Boolean(msg.canWrite);
        const accept = !tab.inFlightSave && !tab.queuedSave &&
          (msg.forceAccept ? msg.reloadRevision === tab.revision : !tab.dirty);
        if (accept) {
          tab.saveUncertain = false;
          tab.content = msg.content;
          tab.diskHash = msg.diskHash;
          tab.lastWrite = msg.lastWrite;
          updateDraft(tab, msg.content);
          post({ type: 'acceptDiskVersion', docId: tab.docId, diskHash: msg.diskHash });
          if (getActiveTab() === tab) showToast(msg.forceAccept ? '已重新加载磁盘最新版本' : '检测到外部更新，已自动刷新');
        } else {
          showToast('"' + tab.path + '" 在外部被修改，已保留你的草稿，保存时将检查冲突');
        }
        if (getActiveTab() === tab) {
          syncEditorBinding(false);
          renderActiveDocument(true);
        }
        checkExitProgress();
        break;
      }

      case 'fileSaved':
      case 'saveConflict':
      case 'saveFailed':
        finishSave(msg);
        break;

      case 'prepareExit':
        if (state.exit) return;
        beginExit(msg.exitId, 'waiting');
        checkExitProgress();
        break;

      case 'saveAllForExit':
        saveAllForExit(msg.exitId);
        break;

      case 'cancelExit':
        if (state.exit?.id === msg.exitId) unlockExit();
        break;

      case 'exportPdfDone':
        finishPdf(msg.exportId);
        break;

      case 'pinState':
        state.settings.alwaysOnTop = Boolean(msg.alwaysOnTop);
        els.btnPin.classList.toggle('active', state.settings.alwaysOnTop);
        showToast(state.settings.alwaysOnTop ? '已置顶窗口' : '已取消置顶');
        break;

      case 'updateStatus':
        els.btnCheckUpdate.disabled = Boolean(msg.checking);
        els.btnCheckUpdate.textContent = msg.checking ? '检查中…' : '检查更新';
        if (msg.message) els.setUpdateDesc.textContent = msg.message;
        break;

      case 'updateAvailable':
        openUpdateModal(msg);
        break;

      case 'updateDownloadProgress':
        els.updateProgressWrap.classList.remove('hidden');
        if (msg.message) els.updateProgressText.textContent = msg.message;
        if (typeof msg.percent === 'number') {
          const pct = Math.max(0, Math.min(100, Math.round(msg.percent)));
          els.updateProgressPct.textContent = `${pct}%`;
          els.updateProgressBar.style.width = `${pct}%`;
        }
        break;

      case 'updateDownloadFailed':
        updateInstalling = false;
        els.btnUpdateNow.disabled = false;
        els.btnUpdateNow.textContent = '重试更新';
        els.btnUpdateLater.disabled = false;
        els.btnUpdateLater.textContent = '暂不更新';
        if (msg.cancelled) {
          els.updateProgressWrap.classList.add('hidden');
          showToast('已取消更新下载');
        } else {
          els.updateError.textContent = msg.message || '下载更新失败，请稍后重试或前往发布页手动下载。';
          els.updateError.classList.remove('hidden');
        }
        break;

      case 'toast':
        showToast(msg.message || '');
        break;
    }
  }
  window.chrome?.webview?.addEventListener('message', (event) => handleHostMessage(event.data));
  post({ type: 'ready' });
})();

