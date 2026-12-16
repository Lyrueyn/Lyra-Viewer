/* ============================================================================
 * 璃鸢镜 · 全功能 EPUB 编辑工坊 (epub-editor.js)
 * 支持：可视化富文本排版 / XHTML 源码 / 分屏实时预览 / CSS 样式表编辑 /
 *       章节增删复制排序拆分合并 / 元数据编辑 / 封面替换与星璃封面生成 /
 *       图片导入嵌入 / 一键中文排版 / 跨全书查找替换 / EPUB 规范体检 /
 *       一键原子写回原 .epub (host.workspace.save) + 导出 EPUB/TXT/HTML。
 * ============================================================================ */
(function () {
  "use strict";

  const $ = (id) => document.getElementById(id);
  const queryParams = new URLSearchParams(location.search);
  const CAN_SAVE_HOST = queryParams.get("canSave") === "1" || !!queryParams.get("book");
  const START_EDIT = queryParams.get("startEdit") === "1";
  const EXTENSIONS_ORIGIN = queryParams.get("extensionsOrigin") || "";
  const HAS_EXTERNAL_EDITOR = !!EXTENSIONS_ORIGIN && queryParams.get("epubEditor") !== "0";

  /* ---------------- 独立全功能 epub-editor 插件桥接（优先启动） ---------------- */
  const extEd = {
    open: false,
    ready: false,
    loadedAck: false,
    loadToken: "",
    loadTries: 0,
    loadTimer: 0,
    fallbackTimer: 0,
    autoBytes: null,
    autoName: "",
  };

  function sendExternalEditorLoad() {
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    const book = st && st.book;
    const frame = $("epubEditorFrame");
    if (!book || !book.rawBytes || !frame || !frame.contentWindow) return;
    const raw = book.rawBytes;
    const buffer = raw instanceof ArrayBuffer
      ? raw
      : raw instanceof Uint8Array
        ? raw.buffer.slice(raw.byteOffset, raw.byteOffset + raw.byteLength)
        : new Uint8Array(raw).buffer;
    extEd.loadToken = "load-" + Date.now().toString(36) + "-" + Math.random().toString(36).slice(2, 7);
    frame.contentWindow.postMessage({
      type: "epub-editor-load",
      token: extEd.loadToken,
      name: book.fileName || st.fileName || "book.epub",
      data: buffer,
    }, "*");
    extEd.loadTries = (extEd.loadTries || 0) + 1;
    const ls = $("epubEditorOverlayStatus");
    if (ls) ls.textContent = "正在载入书籍到专业 EPUB 编辑器…";
    clearTimeout(extEd.loadTimer);
    extEd.loadTimer = setTimeout(() => {
      if (!extEd.loadedAck && extEd.loadTries < 3 && extEd.open) sendExternalEditorLoad();
    }, 2200);
  }

  function openExternalEpubEditor() {
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    if (!st || !st.book || !st.book.rawBytes) return false;
    const overlay = $("epubEditorOverlay");
    const frame = $("epubEditorFrame");
    const loading = $("epubEditorLoading");
    if (!overlay || !frame) return false;

    extEd.open = true;
    extEd.ready = false;
    extEd.loadedAck = false;
    extEd.loadTries = 0;
    extEd.autoBytes = null;
    extEd.autoName = "";
    document.body.classList.remove("zen-mode");
    document.body.classList.add("editor-open");
    overlay.hidden = false;
    if (loading) loading.hidden = false;
    if ($("epubEditorOverlayStatus")) $("epubEditorOverlayStatus").textContent = "正在启动专业 EPUB 编辑器…";

    const rp = st.prefs || {};
    const q = "&readerTheme=" + encodeURIComponent(rp.theme || "celestial")
      + "&readerFont=" + encodeURIComponent(String(rp.fontSize || 20))
      + "&readerLine=" + encodeURIComponent(String(rp.lineHeight || 1.95))
      + "&readerWidth=" + encodeURIComponent(String(rp.contentWidth || 880))
      + "&readerBg=" + encodeURIComponent(rp.bg || "")
      + "&readerFg=" + encodeURIComponent(rp.fg || "");
    frame.src = EXTENSIONS_ORIGIN + "/epub-editor/index.html?embedded=1&v=" + encodeURIComponent("2.0.0-" + Date.now().toString(36)) + "&extensionsOrigin=" + encodeURIComponent(EXTENSIONS_ORIGIN) + q;

    clearTimeout(extEd.fallbackTimer);
    extEd.fallbackTimer = setTimeout(() => {
      if (extEd.ready || !extEd.open) return;
      // 编辑器已移出主程序：绝不回退到内置编辑器
      closeExternalEpubEditor(false);
      toast("未检测到 EPUB 编辑器扩展，请到扩展中心安装", 3200);
    }, 3600);
    return true;
  }

  function closeExternalEpubEditor(reloadAuto = true) {
    clearTimeout(extEd.fallbackTimer);
    clearTimeout(extEd.loadTimer);
    extEd.open = false;
    extEd.ready = false;
    const overlay = $("epubEditorOverlay");
    const frame = $("epubEditorFrame");
    if (overlay) overlay.hidden = true;
    if (frame) frame.src = "about:blank";
    document.body.classList.remove("editor-open");
    document.body.classList.add("mode-reader");
    const auto = extEd.autoBytes;
    const autoName = extEd.autoName;
    extEd.autoBytes = null;
    extEd.autoName = "";
    if (reloadAuto && auto && window.LyraEpubBridge) {
      const st = window.LyraEpubBridge.getState();
      window.LyraEpubBridge.reloadFromBuffer(auto.buffer, autoName || st.fileName || "book.epub", st.spineIndex)
        .then(() => toast("已载入最新保存的 EPUB 内容"))
        .catch(() => { });
    } else {
      const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
      if (st && st.paginator && st.ready) setTimeout(() => st.paginator.requestLayout({ keepAnchor: true }), 60);
    }
  }

  function base64ToUint8(b64) {
    const bin = atob(String(b64 || ""));
    const out = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
    return out;
  }

  function bindExternalEditorBridge() {
    const frame = $("epubEditorFrame");
    if (!frame) return;
    window.addEventListener("message", async (event) => {
      if (!frame.contentWindow || event.source !== frame.contentWindow) return;
      const d = event.data || {};
      if (d.type === "epub-editor-ready") {
        extEd.ready = true;
        clearTimeout(extEd.fallbackTimer);
        extEd.loadedAck = false;
        extEd.loadTries = 0;
        sendExternalEditorLoad();
        return;
      }
      if (d.type === "epub-editor-loaded") {
        if (d.token && d.token !== extEd.loadToken) return;
        extEd.loadedAck = !!d.ok;
        clearTimeout(extEd.loadTimer);
        if ($("epubEditorLoading")) $("epubEditorLoading").hidden = true;
        if (!d.ok) toast("EPUB 编辑器载入失败：" + (d.error || ""), 3500);
        return;
      }
      if (d.type === "epub-editor-need-data") {
        if (extEd.open) sendExternalEditorLoad();
        return;
      }
      if (d.type === "epub-editor-close") {
        closeExternalEpubEditor(true);
        return;
      }
      if (d.type === "epub-editor-backup") {
        try { if (d.path && d.data) await postHostRequest("host.file.save", { path: d.path, data: d.data }); } catch { }
        return;
      }
      if (d.type === "epub-editor-saveAs") {
        const reqId = d.saveAsId || "";
        try {
          const res = await postHostRequest("host.file.saveAs", {
            suggestedName: d.suggestedName || "exported",
            ext: d.ext || ".epub",
            label: d.label || "EPUB 电子书",
            data: d.data || "",
          }, 60000);
          frame.contentWindow.postMessage({ type: "epub-editor-saveAs-result", saveAsId: reqId, ...(res || {}) }, "*");
        } catch (e) {
          frame.contentWindow.postMessage({ type: "epub-editor-saveAs-result", saveAsId: reqId, ok: false, error: e.message || String(e) }, "*");
        }
        return;
      }
      if (d.type === "epub-editor-save") {
        const saveId = d.saveId || "";
        const ack = (ok, error) => {
          try { frame.contentWindow.postMessage({ type: "epub-editor-saved", saveId, ok, error: error || "" }, "*"); } catch { }
        };
        try {
          const rawSave = d.data;
          const bytes = rawSave instanceof ArrayBuffer ? new Uint8Array(rawSave) : rawSave instanceof Uint8Array ? rawSave : base64ToUint8(rawSave);
          const res = await postHostRequest("host.workspace.save", { data: uint8ToBase64(bytes) });
          if (res && res.ok === false) throw new Error(res.error || "保存失败");
          if (d.silent) {
            extEd.autoBytes = bytes;
            extEd.autoName = d.name || "book.epub";
            ack(true);
            return;
          }
          extEd.autoBytes = bytes;
          extEd.autoName = d.name || "book.epub";
          ack(true);
          if (window.LyraEpubBridge) {
            const st = window.LyraEpubBridge.getState();
            window.LyraEpubBridge.setStatus("EPUB 已保存并同步书库", false);
            if (!d.stayOpen) {
              closeExternalEpubEditor(false);
              await window.LyraEpubBridge.reloadFromBuffer(bytes.buffer, d.name || st.fileName || "book.epub", st.spineIndex);
              toast("✓ EPUB 已原子保存并重新载入阅读视图");
            }
          }
        } catch (e) {
          ack(false, e && e.message ? e.message : String(e));
        }
        return;
      }
    });
  }

  const CSS_PRESETS = {
    classic: `body {\n  font-family: "Noto Serif SC", "Source Han Serif SC", "Songti SC", "SimSun", Georgia, serif;\n  line-height: 1.95;\n  margin: 1.6em;\n}\nh1, h2, h3 { font-weight: 700; line-height: 1.38; margin: 1.2em 0 0.7em; }\nh1 { font-size: 1.6em; border-bottom: 1px solid rgba(130, 150, 180, 0.3); padding-bottom: 0.35em; }\np { margin: 0 0 1em; text-indent: 2em; text-align: justify; }\nblockquote { margin: 0.9em 0; padding: 0.6em 1.1em; border-left: 3px solid #66ccff; }\nimg { max-width: 100%; height: auto; display: block; margin: 1em auto; }\n`,
    modern: `body {\n  font-family: "Microsoft YaHei UI", "PingFang SC", "Segoe UI", sans-serif;\n  line-height: 1.85;\n  margin: 1.4em;\n}\nh1 { font-size: 1.55em; text-align: center; margin: 0.8em 0 1.2em; letter-spacing: 0.06em; }\nh2 { font-size: 1.28em; margin: 1em 0 0.6em; }\np { margin: 0 0 0.95em; text-indent: 2em; }\nhr { border: 0; height: 1px; width: 50%; margin: 1.6em auto; background: rgba(140, 170, 210, 0.45); }\nimg { max-width: 100%; height: auto; border-radius: 6px; display: block; margin: 1em auto; }\n`,
    essay: `body {\n  font-family: "LXGW WenKai", "Kaiti SC", "KaiTi", serif;\n  line-height: 2.1;\n  letter-spacing: 0.03em;\n  margin: 1.8em;\n}\nh1 { font-size: 1.65em; margin: 0 0 1em; font-weight: 600; }\np { margin: 0 0 1.2em; text-indent: 2em; }\nblockquote { font-style: italic; padding-left: 1em; border-left: 2px solid #d4a853; opacity: 0.92; }\n`,
  };

  let ed = {
    open: false,
    loadedBookId: "",
    dirty: false,
    viewMode: "visual", // visual | split | code | css
    opfPath: "OEBPS/package.opf",
    opfDir: "OEBPS",
    navPath: "OEBPS/nav.xhtml",
    ncxPath: "",
    meta: {
      identifier: "",
      title: "未命名书籍",
      author: "本地作者",
      publisher: "",
      language: "zh-CN",
      subjects: "",
      description: "",
    },
    chapters: [],     // [{ id, path, title, bodyHtml, cssHrefs }]
    cssFiles: new Map(),   // path -> cssText
    assets: new Map(),     // path -> { bytes: Uint8Array, mime: string, url: string }
    otherFiles: new Map(), // path -> Uint8Array (non-chapter/css/asset extras preserved)
    coverPath: "",
    activeChapterIdx: 0,
    activeCssPath: "",
    hostPending: new Map(),
    startEditHandled: false,
  };

  let previewTimer = 0;

  function toast(msg, ms = 2400) {
    if (window.LyraToast) window.LyraToast(msg, ms);
    else if (window.LyraEpubBridge) window.LyraEpubBridge.setStatus(msg, false);
  }
  function escapeXml(s) {
    return String(s || "").replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&apos;");
  }
  function dirOf(p) {
    const i = String(p || "").lastIndexOf("/");
    return i >= 0 ? String(p).slice(0, i) : "";
  }
  function joinPath(dir, rel) {
    const base = String(dir || "").split("/").filter(Boolean);
    for (const seg of String(rel || "").replace(/\\/g, "/").split("/")) {
      if (!seg || seg === ".") continue;
      if (seg === "..") base.pop();
      else base.push(seg);
    }
    return base.join("/");
  }
  function relPath(fromFile, toFile) {
    const a = dirOf(fromFile).split("/").filter(Boolean);
    const b = String(toFile || "").split("/").filter(Boolean);
    let i = 0;
    while (i < a.length && i < b.length && a[i] === b[i]) i++;
    const up = new Array(a.length - i).fill("..");
    return up.concat(b.slice(i)).join("/");
  }
  function mimeFor(path) {
    const ext = (String(path).split(".").pop() || "").toLowerCase();
    return ({
      png: "image/png", jpg: "image/jpeg", jpeg: "image/jpeg", webp: "image/webp",
      gif: "image/gif", svg: "image/svg+xml", css: "text/css",
      xhtml: "application/xhtml+xml", html: "application/xhtml+xml",
      ttf: "font/ttf", otf: "font/otf", woff: "font/woff", woff2: "font/woff2",
    })[ext] || "application/octet-stream";
  }
  function uint8ToBase64(bytes) {
    const CHUNK = 0x8000;
    let bin = "";
    for (let i = 0; i < bytes.length; i += CHUNK) {
      bin += String.fromCharCode.apply(null, bytes.subarray(i, i + CHUNK));
    }
    return btoa(bin);
  }

  /* ---------------- 宿主桥接请求 (save / saveAs) ---------------- */
  function postHostRequest(type, payload, timeout = 30000) {
    return new Promise((resolve, reject) => {
      if (!window.chrome || !window.chrome.webview || !window.chrome.webview.postMessage) {
        reject(new Error("NO_HOST"));
        return;
      }
      const requestId = "ed-" + Date.now().toString(36) + "-" + Math.random().toString(36).slice(2, 8);
      const timer = setTimeout(() => {
        ed.hostPending.delete(requestId);
        reject(new Error("宿主响应超时"));
      }, timeout);
      ed.hostPending.set(requestId, { resolve, reject, timer });
      window.chrome.webview.postMessage({ type, requestId, ...payload });
    });
  }
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", (ev) => {
      let msg = ev && ev.data;
      if (typeof msg === "string") { try { msg = JSON.parse(msg); } catch { return; } }
      if (!msg || typeof msg !== "object" || !msg.requestId) return;
      const p = ed.hostPending.get(msg.requestId);
      if (!p) return;
      ed.hostPending.delete(msg.requestId);
      clearTimeout(p.timer);
      p.resolve(msg);
    });
  }

  /* ---------------- 脏状态 ---------------- */
  function setDirty(flag) {
    ed.dirty = !!flag;
    const dot = $("editorDirtyDot");
    if (dot) dot.hidden = !ed.dirty;
    const saveBtn = $("edSaveBtn");
    if (saveBtn) {
      saveBtn.textContent = CAN_SAVE_HOST
        ? (ed.dirty ? "💾 保存回原书 ●" : "💾 保存回原书")
        : (ed.dirty ? "⤓ 导出 EPUB ●" : "⤓ 导出 EPUB");
    }
  }

  function revokeAssets() {
    for (const rec of ed.assets.values()) {
      if (rec && rec.url) try { URL.revokeObjectURL(rec.url); } catch { }
    }
  }

  /* ---------------- 新建空白 EPUB 3 ---------------- */
  async function createFreshWorkspace(title = "新建星璃书籍", author = "本地作者", desc = "") {
    revokeAssets();
    ed.loadedBookId = "fresh-" + Date.now();
    ed.opfPath = "OEBPS/package.opf";
    ed.opfDir = "OEBPS";
    ed.navPath = "OEBPS/nav.xhtml";
    ed.ncxPath = "";
    ed.meta = {
      identifier: "urn:uuid:" + (crypto.randomUUID ? crypto.randomUUID() : Date.now().toString(36)),
      title, author, publisher: "璃鸢镜星璃工坊", language: "zh-CN", subjects: "", description: desc,
    };
    ed.cssFiles = new Map([["OEBPS/styles/style.css", CSS_PRESETS.classic]]);
    ed.assets = new Map();
    ed.otherFiles = new Map();
    ed.coverPath = "";
    ed.chapters = [{
      id: "chapter1",
      path: "OEBPS/text/chapter1.xhtml",
      title: "第一章 序章",
      bodyHtml: "<h1>第一章 序章</h1>\n<p>在这里开始书写你的作品。支持可视化富文本排版、插图、注音与 XHTML 源码分屏编辑。</p>",
      cssHrefs: ["../styles/style.css"],
    }];
    ed.activeChapterIdx = 0;
    ed.activeCssPath = "OEBPS/styles/style.css";
    setDirty(true);
    const buf = await buildEpubArrayBuffer();
    if (window.LyraEpubBridge) {
      await window.LyraEpubBridge.reloadFromBuffer(buf, title + ".epub", 0);
      const st = window.LyraEpubBridge.getState();
      ed.loadedBookId = st.bookId || ed.loadedBookId;
    }
    openEditorMode(true);
    renderAllEditorUI();
    toast("已新建空白 EPUB 3 工程");
  }

  /* ---------------- 从当前打开的 EpubBook 加载进编辑工坊 ---------------- */
  async function loadFromCurrentBook(force = false) {
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    const book = st && st.book;
    if (!book || !book.zip) return false;
    if (!force && ed.loadedBookId === book.bookId && ed.chapters.length > 0) return true;

    revokeAssets();
    ed.loadedBookId = book.bookId;
    ed.opfPath = book.opfPath || "OEBPS/package.opf";
    ed.opfDir = book.opfDir || dirOf(ed.opfPath);
    ed.navPath = "";
    ed.ncxPath = "";
    ed.chapters = [];
    ed.cssFiles = new Map();
    ed.assets = new Map();
    ed.otherFiles = new Map();
    ed.coverPath = "";

    // 1. 解析 OPF 元数据与封面
    const opfText = await book.readText(ed.opfPath, true);
    const opfDoc = opfText ? new DOMParser().parseFromString(opfText, "application/xml") : null;
    const firstVal = (local) => {
      if (!opfDoc) return "";
      const el = Array.from(opfDoc.getElementsByTagName("*")).find((e) => e.localName === local);
      return el ? (el.textContent || "").trim() : "";
    };
    const allVals = (local) => {
      if (!opfDoc) return [];
      return Array.from(opfDoc.getElementsByTagName("*")).filter((e) => e.localName === local).map((e) => (e.textContent || "").trim()).filter(Boolean);
    };
    ed.meta = {
      identifier: firstVal("identifier") || ("urn:uuid:" + (crypto.randomUUID ? crypto.randomUUID() : Date.now())),
      title: firstVal("title") || book.title || "未命名书籍",
      author: firstVal("creator") || book.author || "",
      publisher: firstVal("publisher") || "",
      language: firstVal("language") || book.language || "zh-CN",
      subjects: allVals("subject").join(", "),
      description: firstVal("description") || "",
    };

    // 找封面 / nav / ncx
    let coverId = "";
    if (opfDoc) {
      const metaCover = Array.from(opfDoc.getElementsByTagName("*")).find((e) => e.localName === "meta" && (e.getAttribute("name") || "").toLowerCase() === "cover");
      if (metaCover) coverId = metaCover.getAttribute("content") || "";
    }
    for (const rec of book.manifest.values()) {
      if (/(^|\s)nav(\s|$)/.test(rec.properties || "")) ed.navPath = rec.path;
      if (/ncx/i.test(rec.mediaType || "")) ed.ncxPath = rec.path;
      if (/(^|\s)cover-image(\s|$)/.test(rec.properties || "") || (coverId && rec.id === coverId)) {
        if ((rec.mediaType || "").startsWith("image/")) ed.coverPath = rec.path;
      }
    }
    if (!ed.navPath) ed.navPath = joinPath(ed.opfDir, "nav.xhtml");

    // 2. 载入章节（按 spine 顺序；优先严格 XHTML 解析，保证 <img>/<br>/<hr> 自闭合不报错）
    const spineSet = new Set();
    for (let i = 0; i < book.spine.length; i++) {
      const sp = book.spine[i];
      spineSet.add(sp.path);
      const raw = (await book.readText(sp.path, true)) || "";
      const parsedHtml = new DOMParser().parseFromString(raw, "text/html");
      const cssHrefs = Array.from(parsedHtml.querySelectorAll('link[rel="stylesheet"]'))
        .map((l) => l.getAttribute("href")).filter(Boolean);
      let bodyHtml = "";
      const parsedXml = new DOMParser().parseFromString(raw, "application/xhtml+xml");
      if (!parsedXml.querySelector("parsererror")) {
        const xmlBody = Array.from(parsedXml.getElementsByTagName("*")).find((e) => e.localName === "body");
        if (xmlBody) {
          bodyHtml = new XMLSerializer().serializeToString(xmlBody)
            .replace(/^<body[^>]*>/i, "").replace(/<\/body>$/i, "")
            .replace(/ xmlns="http:\/\/www\.w3\.org\/1999\/xhtml"/g, "").trim();
        }
      }
      if (!bodyHtml) {
        bodyHtml = parsedHtml.body ? serializeBodyAsXhtml(parsedHtml.body) : "";
      }
      const title = (await book.sectionTitle(i).catch(() => "")) || (`第 ${i + 1} 章`);
      ed.chapters.push({
        id: sp.idref || ("chapter" + (i + 1)),
        path: sp.path,
        title,
        bodyHtml: bodyHtml || `<h1>${escapeXml(title)}</h1>\n<p></p>`,
        cssHrefs,
      });
    }

    // 3. 载入 CSS 与资源文件
    for (const [path, entry] of book.entries.entries()) {
      if (path === "mimetype" || path === "META-INF/container.xml" || path === ed.opfPath || path === ed.navPath || path === ed.ncxPath || spineSet.has(path)) {
        continue;
      }
      const lower = path.toLowerCase();
      if (lower.endsWith(".css")) {
        const cssText = await entry.async("string");
        ed.cssFiles.set(path, cssText);
      } else if (/\.(png|jpe?g|webp|gif|svg|bmp|avif)$/i.test(lower)) {
        const bytes = await entry.async("uint8array");
        const mime = mimeFor(path);
        const url = URL.createObjectURL(new Blob([bytes], { type: mime }));
        ed.assets.set(path, { bytes, mime, url });
      } else {
        const bytes = await entry.async("uint8array");
        ed.otherFiles.set(path, bytes);
      }
    }
    if (!ed.cssFiles.size) {
      const defCss = joinPath(ed.opfDir, "styles/style.css");
      ed.cssFiles.set(defCss, CSS_PRESETS.classic);
    }
    ed.activeCssPath = Array.from(ed.cssFiles.keys())[0];
    ed.activeChapterIdx = Math.max(0, Math.min(st.spineIndex || 0, ed.chapters.length - 1));
    setDirty(false);
    return true;
  }

  /* ---------------- 章节 HTML <-> XHTML / 可视化转换 ---------------- */
  function resolveImagesForEditor(html, chapterPath) {
    const tmp = document.createElement("div");
    tmp.innerHTML = html || "";
    for (const img of Array.from(tmp.querySelectorAll("img[src]"))) {
      const src = img.getAttribute("src") || "";
      if (/^data:|^blob:|^https?:/i.test(src)) continue;
      const abs = joinPath(dirOf(chapterPath), decodeURIComponent(src));
      const rec = ed.assets.get(abs);
      if (rec && rec.url) {
        img.setAttribute("data-epub-src", src);
        img.setAttribute("src", rec.url);
      }
    }
    return tmp.innerHTML;
  }

  function restoreImagesFromEditor(html) {
    const tmp = document.createElement("div");
    tmp.innerHTML = html || "";
    for (const img of Array.from(tmp.querySelectorAll("img"))) {
      const orig = img.getAttribute("data-epub-src");
      if (orig) {
        img.setAttribute("src", orig);
        img.removeAttribute("data-epub-src");
      }
    }
    // 清理空 style 与编辑器遗留属性
    for (const el of Array.from(tmp.querySelectorAll("[data-lyra-target],[contenteditable]"))) {
      el.removeAttribute("data-lyra-target");
      el.removeAttribute("contenteditable");
    }
    return serializeBodyAsXhtml(tmp);
  }

  function serializeBodyAsXhtml(container) {
    try {
      const doc = document.implementation.createDocument("http://www.w3.org/1999/xhtml", "div", null);
      const clone = doc.importNode(container, true);
      const xml = new XMLSerializer().serializeToString(clone);
      // 剥离最外层 <div xmlns="...">...</div>
      const inner = xml.replace(/^<div[^>]*>/, "").replace(/<\/div>$/, "");
      return inner.replace(/ xmlns="http:\/\/www\.w3\.org\/1999\/xhtml"/g, "").trim();
    } catch {
      return (container.innerHTML || "")
        .replace(/<br\s*>/gi, "<br/>")
        .replace(/<hr\s*>/gi, "<hr/>")
        .replace(/<img([^>]*[^/])>/gi, "<img$1/>");
    }
  }

  function wrapChapterXhtml(chap) {
    const cssLinks = (chap.cssHrefs && chap.cssHrefs.length
      ? chap.cssHrefs
      : Array.from(ed.cssFiles.keys()).slice(0, 1).map((p) => relPath(chap.path, p))
    ).map((href) => `  <link rel="stylesheet" type="text/css" href="${escapeXml(href)}"/>`).join("\n");
    return `<?xml version="1.0" encoding="UTF-8"?>\n<!DOCTYPE html>\n<html xmlns="http://www.w3.org/1999/xhtml" xml:lang="${escapeXml(ed.meta.language || "zh-CN")}" lang="${escapeXml(ed.meta.language || "zh-CN")}">\n<head>\n  <meta charset="UTF-8"/>\n  <title>${escapeXml(chap.title || "章节")}</title>\n${cssLinks ? cssLinks + "\n" : ""}</head>\n<body>\n${chap.bodyHtml || ""}\n</body>\n</html>\n`;
  }

  function extractBodyFromXhtml(fullXhtml) {
    const m = /<body[^>]*>([\s\S]*?)<\/body>/i.exec(fullXhtml || "");
    if (m) return m[1].trim();
    return String(fullXhtml || "").trim();
  }

  function checkXmlValidity(xhtmlStr) {
    const doc = new DOMParser().parseFromString(xhtmlStr, "application/xhtml+xml");
    const err = doc.querySelector("parsererror");
    if (!err) return { ok: true, message: "✓ XML 语法正常", detail: "" };
    const raw = (err.textContent || "XML 解析错误").replace(/\s+/g, " ").trim();
    const loc = /line\s+(\d+)\s+at\s+column\s+(\d+)\s*:\s*(.+?)(?:Below is a rendering|$)/i.exec(raw);
    if (loc) {
      return {
        ok: false,
        message: `⚠ 第 ${loc[1]} 行第 ${loc[2]} 列：${loc[3].trim()}`,
        detail: raw,
      };
    }
    const clean = raw.replace(/^This page contains the following errors:\s*/i, "").replace(/Below is a rendering[\s\S]*$/i, "").trim();
    return { ok: false, message: "⚠ " + (clean || "XML 语法错误"), detail: raw };
  }

  function autoFixSelfClosingXhtml(xmlStr) {
    const bodyRaw = extractBodyFromXhtml(xmlStr);
    const tmp = document.createElement("div");
    tmp.innerHTML = bodyRaw;
    const chap = ed.chapters[ed.activeChapterIdx];
    if (!chap) return xmlStr;
    chap.bodyHtml = serializeBodyAsXhtml(tmp);
    return prettyFormatXml(wrapChapterXhtml(chap));
  }

  function prettyFormatXml(xml) {
    const reg = /(>)(<)(\/*)/g;
    let formatted = "";
    let pad = 0;
    const lines = String(xml || "").replace(/\r\n?/g, "\n").replace(reg, "$1\n$2$3").split("\n");
    for (let raw of lines) {
      const line = raw.trim();
      if (!line) continue;
      if (/^<\/\w/.test(line)) pad = Math.max(0, pad - 1);
      formatted += "  ".repeat(pad) + line + "\n";
      if (/^<\w[^>]*[^/]>.*$/.test(line) && !/<\/\w+>/.test(line) && !/^<(meta|link|br|hr|img|input)\b/i.test(line)) {
        pad++;
      }
    }
    return formatted.trim() + "\n";
  }

  /* ---------------- 同步当前编辑画布 -> ed.chapters ---------------- */
  function commitActiveEditorToModel() {
    const chap = ed.chapters[ed.activeChapterIdx];
    if (!chap) return;
    if (ed.viewMode === "visual") {
      chap.bodyHtml = restoreImagesFromEditor($("edVisualArea").innerHTML);
    } else if (ed.viewMode === "code" || ed.viewMode === "split") {
      chap.bodyHtml = extractBodyFromXhtml($("edCodeArea").value);
    } else if (ed.viewMode === "css") {
      if (ed.activeCssPath) ed.cssFiles.set(ed.activeCssPath, $("edCssArea").value);
    }
  }

  /* ---------------- 渲染编辑工坊全部 UI ---------------- */
  function renderAllEditorUI() {
    renderChapterList();
    renderMetaForm();
    renderAssetsPanel();
    loadActiveChapterIntoEditor();
    updateWordStats();
  }

  function renderChapterList() {
    const list = $("edChapterList");
    if (!list) return;
    list.innerHTML = "";
    ed.chapters.forEach((ch, idx) => {
      const chars = (ch.bodyHtml || "").replace(/<[^>]+>/g, "").replace(/\s+/g, "").length;
      const item = document.createElement("div");
      item.className = "ed-chap-item" + (idx === ed.activeChapterIdx ? " active" : "");
      item.innerHTML = `
        <span class="ed-chap-num">${idx + 1}</span>
        <div class="ed-chap-info">
          <div class="ed-chap-name">${escapeXml(ch.title || ("第 " + (idx + 1) + " 章"))}</div>
          <div class="ed-chap-meta">${chars.toLocaleString()} 字 · ${escapeXml(ch.path.split("/").pop())}</div>
        </div>
        <div class="ed-chap-ops">
          <button class="ed-op-btn" data-op="up" title="上移">↑</button>
          <button class="ed-op-btn" data-op="down" title="下移">↓</button>
          <button class="ed-op-btn" data-op="merge" title="与下一章合并">⤓</button>
          <button class="ed-op-btn danger" data-op="del" title="删除章节">×</button>
        </div>`;
      item.addEventListener("click", (ev) => {
        const opBtn = ev.target.closest(".ed-op-btn");
        if (opBtn) {
          ev.stopPropagation();
          handleChapterOp(idx, opBtn.dataset.op);
          return;
        }
        if (idx === ed.activeChapterIdx && ed.viewMode !== "css") return;
        commitActiveEditorToModel();
        ed.activeChapterIdx = idx;
        if (ed.viewMode === "css") setEditorViewMode("visual");
        else loadActiveChapterIntoEditor();
        renderChapterList();
      });
      list.appendChild(item);
    });
    $("edChapterCount").textContent = `共 ${ed.chapters.length} 章`;
  }

  function handleChapterOp(idx, op) {
    commitActiveEditorToModel();
    if (op === "up" && idx > 0) {
      const t = ed.chapters[idx];
      ed.chapters[idx] = ed.chapters[idx - 1];
      ed.chapters[idx - 1] = t;
      ed.activeChapterIdx = idx - 1;
      setDirty(true);
    } else if (op === "down" && idx < ed.chapters.length - 1) {
      const t = ed.chapters[idx];
      ed.chapters[idx] = ed.chapters[idx + 1];
      ed.chapters[idx + 1] = t;
      ed.activeChapterIdx = idx + 1;
      setDirty(true);
    } else if (op === "merge" && idx < ed.chapters.length - 1) {
      const cur = ed.chapters[idx];
      const next = ed.chapters[idx + 1];
      cur.bodyHtml = (cur.bodyHtml || "") + "\n<hr/>\n" + (next.bodyHtml || "");
      ed.chapters.splice(idx + 1, 1);
      ed.activeChapterIdx = idx;
      setDirty(true);
      toast(`已将「${next.title}」合并到「${cur.title}」`);
    } else if (op === "del") {
      if (ed.chapters.length <= 1) { toast("至少保留一个章节"); return; }
      const removed = ed.chapters.splice(idx, 1)[0];
      ed.activeChapterIdx = Math.max(0, Math.min(ed.activeChapterIdx, ed.chapters.length - 1));
      setDirty(true);
      toast(`已删除章节：${removed.title}`);
    } else return;
    renderChapterList();
    loadActiveChapterIntoEditor();
    updateWordStats();
  }

  function renderMetaForm() {
    $("edMetaTitle").value = ed.meta.title || "";
    $("edMetaAuthor").value = ed.meta.author || "";
    $("edMetaPublisher").value = ed.meta.publisher || "";
    $("edMetaLang").value = ed.meta.language || "zh-CN";
    $("edMetaSubject").value = ed.meta.subjects || "";
    $("edMetaDesc").value = ed.meta.description || "";
    const img = $("edCoverImg");
    const ph = $("edCoverPlaceholder");
    const rec = ed.coverPath && ed.assets.get(ed.coverPath);
    if (rec && rec.url) {
      img.src = rec.url;
      img.hidden = false;
      ph.hidden = true;
    } else {
      img.hidden = true;
      ph.hidden = false;
    }
  }

  function renderAssetsPanel() {
    const cssBox = $("edCssList");
    cssBox.innerHTML = "";
    for (const cssPath of ed.cssFiles.keys()) {
      const row = document.createElement("div");
      row.className = "ed-asset-item";
      row.innerHTML = `<span class="ed-asset-thumb">🎨</span><span class="ed-asset-name" title="${escapeXml(cssPath)}">${escapeXml(cssPath.split("/").pop())}</span><button class="mini-pill-btn">编辑</button>`;
      row.querySelector("button").addEventListener("click", () => {
        commitActiveEditorToModel();
        ed.activeCssPath = cssPath;
        setEditorViewMode("css");
      });
      cssBox.appendChild(row);
    }

    const assetBox = $("edAssetList");
    assetBox.innerHTML = "";
    if (!ed.assets.size) {
      assetBox.innerHTML = `<div style="font-size:11.5px;color:#7892b8;padding:10px;text-align:center;">暂无内嵌图片资源，点上方「＋ 导入图片」添加。</div>`;
      return;
    }
    for (const [path, rec] of ed.assets.entries()) {
      const isCover = path === ed.coverPath;
      const row = document.createElement("div");
      row.className = "ed-asset-item";
      row.innerHTML = `
        <img class="ed-asset-thumb" src="${rec.url}" alt=""/>
        <span class="ed-asset-name" title="${escapeXml(path)}">${isCover ? "★ " : ""}${escapeXml(path.split("/").pop())}</span>
        <button class="ed-op-btn" data-act="ins" title="插入到当前章节">＋</button>
        <button class="ed-op-btn" data-act="cov" title="设为封面">★</button>
        <button class="ed-op-btn danger" data-act="del" title="删除资源">×</button>`;
      row.querySelector('[data-act="ins"]').addEventListener("click", () => insertExistingImageIntoChapter(path));
      row.querySelector('[data-act="cov"]').addEventListener("click", () => {
        ed.coverPath = path;
        setDirty(true);
        renderMetaForm();
        renderAssetsPanel();
        toast("已设为书籍封面");
      });
      row.querySelector('[data-act="del"]').addEventListener("click", () => {
        try { URL.revokeObjectURL(rec.url); } catch { }
        ed.assets.delete(path);
        if (ed.coverPath === path) ed.coverPath = "";
        setDirty(true);
        renderMetaForm();
        renderAssetsPanel();
        toast("已移除资源：" + path.split("/").pop());
      });
      assetBox.appendChild(row);
    }
  }

  function loadActiveChapterIntoEditor() {
    const chap = ed.chapters[ed.activeChapterIdx];
    if (!chap) return;
    $("edCurrentFileBadge").textContent = chap.path.split("/").pop();
    $("edChapterTitleInput").value = chap.title || "";
    $("edVisualArea").innerHTML = resolveImagesForEditor(chap.bodyHtml, chap.path);
    const fullXml = wrapChapterXhtml(chap);
    $("edCodeArea").value = fullXml;
    updateXmlStatus(fullXml);
    schedulePreviewUpdate();
  }

  function updateXmlStatus(xmlStr) {
    const res = checkXmlValidity(xmlStr);
    const el = $("edXmlStatus");
    if (el) {
      el.textContent = res.message;
      el.title = res.detail || res.message;
      el.className = res.ok ? "xml-ok" : "xml-err";
    }
    const fixBtn = $("edAutoFixXmlBtn");
    if (fixBtn) fixBtn.hidden = res.ok;
  }

  function schedulePreviewUpdate() {
    clearTimeout(previewTimer);
    previewTimer = setTimeout(renderSplitPreview, 120);
  }

  const PREVIEW_THEMES = {
    parchment: { bg: "#f6efe2", fg: "#2c2419", heading: "#1c150c", dark: false },
    celestial: { bg: "#0f172a", fg: "#e2ecff", heading: "#ffffff", dark: true },
    paper: { bg: "#fcfbf9", fg: "#1e2329", heading: "#11161c", dark: false },
    sage: { bg: "#e7f1e8", fg: "#1e3726", heading: "#13291b", dark: false },
  };
  let previewMode = "paged";
  let previewPage = 0;
  let previewTotal = 1;

  function applyPreviewPagination() {
    const frame = $("edPreviewFrame");
    const doc = frame && frame.contentDocument;
    if (!doc || !doc.body) return;
    const content = doc.getElementById("ed-pv-content");
    if (!content) return;
    const w = Math.max(200, Math.floor(frame.clientWidth || 480));
    const h = Math.max(200, Math.floor(frame.clientHeight || 580));
    if (previewMode === "flow") {
      content.style.columnWidth = "auto";
      content.style.height = "auto";
      content.style.overflow = "visible";
      doc.documentElement.style.overflowY = "auto";
      doc.body.style.overflowY = "auto";
      previewPage = 0; previewTotal = 1;
      $("edPreviewPageNav").hidden = true;
      return;
    }
    const padX = 32, padY = 28, gap = 48;
    const innerW = Math.max(160, w - padX * 2);
    const innerH = Math.max(160, h - padY * 2);
    doc.documentElement.style.overflow = "hidden";
    doc.body.style.overflow = "hidden";
    content.style.boxSizing = "border-box";
    content.style.width = innerW + "px";
    content.style.height = innerH + "px";
    content.style.columnWidth = innerW + "px";
    content.style.columnGap = gap + "px";
    content.style.columnFill = "auto";
    content.style.overflow = "hidden";
    void content.offsetWidth;
    const totalW = Math.max(innerW, content.scrollWidth || innerW);
    previewTotal = Math.max(1, Math.ceil((totalW + gap) / (innerW + gap)));
    previewPage = Math.max(0, Math.min(previewPage, previewTotal - 1));
    content.scrollLeft = previewPage * (innerW + gap);
    $("edPreviewPageNav").hidden = false;
    $("edPreviewPageLabel").textContent = `${previewPage + 1} / ${previewTotal}`;
    $("edPrevPageBtn").disabled = previewPage <= 0;
    $("edNextPageBtn").disabled = previewPage >= previewTotal - 1;
  }

  function renderSplitPreview() {
    if (ed.viewMode !== "split") return;
    const chap = ed.chapters[ed.activeChapterIdx];
    if (!chap) return;
    const themeKey = ($("edPreviewTheme") && $("edPreviewTheme").value) || "parchment";
    const th = PREVIEW_THEMES[themeKey] || PREVIEW_THEMES.parchment;
    const bookBox = $("edPreviewBook");
    if (bookBox) {
      bookBox.classList.toggle("flow-mode", previewMode === "flow");
      bookBox.style.background = th.bg;
    }
    const bodyHtml = extractBodyFromXhtml($("edCodeArea").value);
    const resolved = resolveImagesForEditor(bodyHtml, chap.path);
    const allCss = Array.from(ed.cssFiles.values()).join("\n");
    const darkOverride = th.dark
      ? `html,body,#ed-pv-content{background:${th.bg} !important;color:${th.fg} !important;}
         #ed-pv-content h1,#ed-pv-content h2,#ed-pv-content h3,#ed-pv-content h4{color:${th.heading} !important;}
         #ed-pv-content p,#ed-pv-content li,#ed-pv-content div,#ed-pv-content span,#ed-pv-content blockquote{color:${th.fg} !important;background-color:transparent !important;}
         #ed-pv-content a{color:#7af8ff !important;}`
      : `html,body,#ed-pv-content{background:${th.bg} !important;color:${th.fg} !important;}
         #ed-pv-content h1,#ed-pv-content h2,#ed-pv-content h3{color:${th.heading} !important;}`;
    const docHtml = `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"/><style>
      ${allCss}
      *{box-sizing:border-box;}
      html,body{margin:0;padding:0;width:100%;height:100%;font-family:"Noto Serif SC","Source Han Serif SC","Microsoft YaHei UI",serif;font-size:17px;line-height:1.9;}
      body{padding:28px 32px;}
      #ed-pv-content p{margin:0 0 0.95em;text-indent:2em;text-align:justify;}
      #ed-pv-content h1{font-size:1.55em;margin:0 0 0.75em;line-height:1.35;}
      #ed-pv-content img{max-width:100%;max-height:76vh;height:auto;border-radius:6px;display:block;margin:0.8em auto;}
      ${darkOverride}
    </style></head><body><div id="ed-pv-content">${resolved}</div></body></html>`;
    const frame = $("edPreviewFrame");
    frame.onload = () => setTimeout(applyPreviewPagination, 30);
    frame.srcdoc = docHtml;
  }

  function updateWordStats() {
    const chap = ed.chapters[ed.activeChapterIdx];
    const chapChars = chap ? (chap.bodyHtml || "").replace(/<[^>]+>/g, "").replace(/\s+/g, "").length : 0;
    let total = 0;
    for (const c of ed.chapters) total += (c.bodyHtml || "").replace(/<[^>]+>/g, "").replace(/\s+/g, "").length;
    $("edWordCount").textContent = `本章 ${chapChars.toLocaleString()} 字 · 全书约 ${total.toLocaleString()} 字`;
  }

  /* ---------------- 切换编辑器内部子视图 ---------------- */
  function setEditorViewMode(mode) {
    commitActiveEditorToModel();
    ed.viewMode = mode;
    document.querySelectorAll("#edViewModeGroup button").forEach((b) => b.classList.toggle("active", b.dataset.edview === mode));
    $("edVisualPane").hidden = mode !== "visual";
    $("edCodePane").hidden = !(mode === "code" || mode === "split");
    $("edPreviewPane").hidden = mode !== "split";
    $("edCssPane").hidden = mode !== "css";
    $("edFormatRibbon").style.display = mode === "css" ? "none" : "flex";

    if (mode === "css") {
      const p = ed.activeCssPath || Array.from(ed.cssFiles.keys())[0];
      ed.activeCssPath = p;
      $("edCssFileTitle").textContent = p || "OEBPS/styles/style.css";
      $("edCssArea").value = ed.cssFiles.get(p) || "";
    } else {
      loadActiveChapterIntoEditor();
      if (mode === "split") renderSplitPreview();
    }
  }

  /* ---------------- 章节操作（新增 / 复制 / 拆分） ---------------- */
  function addNewChapter(afterIdx, title, bodyHtml) {
    commitActiveEditorToModel();
    const num = ed.chapters.length + 1;
    const baseDir = ed.chapters.length ? dirOf(ed.chapters[0].path) : joinPath(ed.opfDir, "text");
    let fname = `chapter${num}.xhtml`;
    let n = num;
    while (ed.chapters.some((c) => c.path.endsWith("/" + fname) || c.path === fname)) {
      fname = `chapter${++n}.xhtml`;
    }
    const newPath = joinPath(baseDir, fname);
    const chapTitle = title || `第 ${num} 章`;
    const newChap = {
      id: "chap_" + Date.now().toString(36) + "_" + n,
      path: newPath,
      title: chapTitle,
      bodyHtml: bodyHtml || `<h1>${escapeXml(chapTitle)}</h1>\n<p>在这里开始书写新章节内容……</p>`,
      cssHrefs: Array.from(ed.cssFiles.keys()).slice(0, 1).map((p) => relPath(newPath, p)),
    };
    const insertAt = Math.min(ed.chapters.length, Math.max(0, (afterIdx ?? ed.activeChapterIdx) + 1));
    ed.chapters.splice(insertAt, 0, newChap);
    ed.activeChapterIdx = insertAt;
    setDirty(true);
    renderChapterList();
    loadActiveChapterIntoEditor();
    updateWordStats();
    toast(`已新增章节：${chapTitle}`);
  }

  function splitChapterAtCursor() {
    if (ed.viewMode !== "visual") {
      toast("请先切换到「可视化排版」并将光标置于要拆分的位置");
      return;
    }
    const area = $("edVisualArea");
    const sel = window.getSelection();
    if (!sel || !sel.rangeCount || !area.contains(sel.anchorNode)) {
      toast("请先在正文中点击光标位置再拆分");
      return;
    }
    const range = sel.getRangeAt(0);
    const afterRange = document.createRange();
    afterRange.setStart(range.endContainer, range.endOffset);
    afterRange.setEnd(area, area.childNodes.length);
    const frag = afterRange.extractContents();
    const holder = document.createElement("div");
    holder.appendChild(frag);
    const secondHtml = restoreImagesFromEditor(holder.innerHTML);
    if (!secondHtml.replace(/<[^>]+>/g, "").trim()) {
      toast("光标之后没有正文可拆分");
      return;
    }
    commitActiveEditorToModel();
    const curTitle = ed.chapters[ed.activeChapterIdx].title || "章节";
    addNewChapter(ed.activeChapterIdx, curTitle + "（续）", `<h1>${escapeXml(curTitle)}（续）</h1>\n` + secondHtml);
  }

  /* ---------------- 插入图片 / 一键中文排版 / 星璃封面生成器 ---------------- */
  async function embedImageFile(file, preferredName) {
    const buf = await file.arrayBuffer();
    const bytes = new Uint8Array(buf);
    const ext = (file.name.split(".").pop() || "png").toLowerCase().replace(/[^a-z0-9]/g, "") || "png";
    const safeName = preferredName || ("img-" + Date.now().toString(36) + "-" + Math.random().toString(36).slice(2, 5) + "." + ext);
    const path = joinPath(ed.opfDir, "images/" + safeName);
    const mime = file.type || mimeFor(path);
    const old = ed.assets.get(path);
    if (old && old.url) try { URL.revokeObjectURL(old.url); } catch { }
    const url = URL.createObjectURL(new Blob([bytes], { type: mime }));
    ed.assets.set(path, { bytes, mime, url });
    setDirty(true);
    return { path, url };
  }

  function insertExistingImageIntoChapter(assetPath) {
    const chap = ed.chapters[ed.activeChapterIdx];
    const rec = ed.assets.get(assetPath);
    if (!chap || !rec) return;
    const rel = relPath(chap.path, assetPath);
    if (ed.viewMode === "visual") {
      $("edVisualArea").focus();
      document.execCommand("insertHTML", false, `<p style="text-indent:0;text-align:center;"><img src="${rec.url}" data-epub-src="${escapeXml(rel)}" alt="${escapeXml(assetPath.split("/").pop())}"/></p><p></p>`);
      commitActiveEditorToModel();
    } else {
      const ta = $("edCodeArea");
      const snippet = `\n  <p><img src="${escapeXml(rel)}" alt="${escapeXml(assetPath.split("/").pop())}"/></p>\n`;
      const pos = ta.selectionStart || ta.value.length;
      ta.value = ta.value.slice(0, pos) + snippet + ta.value.slice(pos);
      commitActiveEditorToModel();
      schedulePreviewUpdate();
    }
    setDirty(true);
    toast("已插入图片到当前章节");
  }

  function autoFormatChineseChapter() {
    commitActiveEditorToModel();
    const chap = ed.chapters[ed.activeChapterIdx];
    if (!chap) return;
    const box = document.createElement("div");
    box.innerHTML = chap.bodyHtml || "";
    const out = [];
    const pushParagraphsFromText = (rawText) => {
      for (const line of String(rawText || "").split(/\r?\n/)) {
        const clean = line.replace(/^[\s\u3000]+|[\s\u3000]+$/g, "");
        if (clean) out.push(`<p>${escapeXml(clean)}</p>`);
      }
    };
    for (const node of Array.from(box.childNodes)) {
      if (node.nodeType === 3) { pushParagraphsFromText(node.data); continue; }
      if (node.nodeType !== 1) continue;
      const tag = node.tagName.toLowerCase();
      if (/^h[1-6]$/.test(tag)) {
        const t = (node.textContent || "").trim();
        if (t) out.push(`<${tag}>${escapeXml(t)}</${tag}>`);
      } else if (tag === "hr") {
        out.push("<hr/>");
      } else if (tag === "blockquote" || tag === "ul" || tag === "ol" || tag === "table" || tag === "figure") {
        node.removeAttribute("style");
        out.push(serializeBodyAsXhtml(node.outerHTML ? (() => { const d = document.createElement("div"); d.appendChild(node.cloneNode(true)); return d; })() : node));
      } else if (node.querySelector && node.querySelector("img")) {
        const imgs = Array.from(node.querySelectorAll("img"));
        for (const im of imgs) {
          im.removeAttribute("style");
          out.push(`<p><img src="${escapeXml(im.getAttribute("src") || "")}" alt="${escapeXml(im.getAttribute("alt") || "")}"/></p>`);
        }
        const rem = (node.textContent || "").replace(/^[\s\u3000]+|[\s\u3000]+$/g, "");
        if (rem) out.push(`<p>${escapeXml(rem)}</p>`);
      } else {
        // 保留段落内 <b>/<i>/<em>/<strong>/<ruby> 等行内格式，去掉杂乱 style 与全角空格缩进
        const html = (node.innerHTML || "").replace(/<br\s*\/?>/gi, "\n");
        if (/<(strong|b|em|i|u|ruby|a|sup|sub|span)\b/i.test(html)) {
          const clone = node.cloneNode(true);
          clone.removeAttribute("style");
          clone.querySelectorAll("*").forEach((el) => el.removeAttribute("style"));
          const cleaned = serializeBodyAsXhtml(clone).replace(/^[\s\u3000]+/, "");
          if (cleaned) out.push(`<p>${cleaned}</p>`);
        } else {
          pushParagraphsFromText(node.textContent || "");
        }
      }
    }
    if (!out.length) { toast("本章没有需要排版的正文"); return; }
    chap.bodyHtml = out.join("\n");
    setDirty(true);
    loadActiveChapterIntoEditor();
    updateWordStats();
    toast(`✨ 已完成一键中文排版优化（${out.length} 个语义段落）`);
  }

  async function generateLuminaCover() {
    const title = ($("edMetaTitle").value || ed.meta.title || "未命名书籍").trim();
    const author = ($("edMetaAuthor").value || ed.meta.author || "本地作者").trim();
    const c = document.createElement("canvas");
    c.width = 800;
    c.height = 1140;
    const ctx = c.getContext("2d");

    // 3D 深空星璃渐变底色
    const bg = ctx.createLinearGradient(0, 0, 800, 1140);
    bg.addColorStop(0, "#0b193d");
    bg.addColorStop(0.45, "#192258");
    bg.addColorStop(0.82, "#2c1756");
    bg.addColorStop(1, "#0d1330");
    ctx.fillStyle = bg;
    ctx.fillRect(0, 0, 800, 1140);

    // 柔光体积晶簇光晕
    const g1 = ctx.createRadialGradient(180, 220, 20, 180, 220, 420);
    g1.addColorStop(0, "rgba(114, 248, 255, 0.34)");
    g1.addColorStop(1, "rgba(114, 248, 255, 0)");
    ctx.fillStyle = g1;
    ctx.fillRect(0, 0, 800, 1140);

    const g2 = ctx.createRadialGradient(660, 860, 20, 660, 860, 460);
    g2.addColorStop(0, "rgba(218, 128, 255, 0.30)");
    g2.addColorStop(1, "rgba(218, 128, 255, 0)");
    ctx.fillStyle = g2;
    ctx.fillRect(0, 0, 800, 1140);

    // 左侧精装书脊光带
    ctx.fillStyle = "rgba(255,255,255,0.16)";
    ctx.fillRect(0, 0, 24, 1140);
    ctx.fillStyle = "rgba(255,224,148,0.55)";
    ctx.fillRect(24, 0, 4, 1140);

    // 精装双线鎏金画框
    ctx.strokeStyle = "rgba(148, 236, 255, 0.45)";
    ctx.lineWidth = 2.5;
    ctx.strokeRect(56, 52, 694, 1036);
    ctx.strokeStyle = "rgba(255, 224, 148, 0.25)";
    ctx.lineWidth = 1.2;
    ctx.strokeRect(70, 66, 666, 1008);

    // 顶部星芒徽标
    ctx.fillStyle = "#a8f6ff";
    ctx.font = "bold 20px 'Segoe UI', sans-serif";
    ctx.fillText("✦  LUMINA COLLECTOR EDITION", 104, 134);

    // 书名自动换行排版
    ctx.fillStyle = "#ffffff";
    ctx.font = "bold 62px 'Noto Serif SC', 'Microsoft YaHei UI', serif";
    const lines = [];
    let cur = "";
    for (const ch of title) {
      if (ctx.measureText(cur + ch).width > 590) { lines.push(cur); cur = ch; }
      else cur += ch;
    }
    if (cur) lines.push(cur);
    lines.slice(0, 4).forEach((ln, i) => ctx.fillText(ln, 104, 280 + i * 86));

    // 棱镜渐变分割条
    const bar = ctx.createLinearGradient(104, 0, 460, 0);
    bar.addColorStop(0, "#72f4ff");
    bar.addColorStop(0.55, "#c596ff");
    bar.addColorStop(1, "#ffe094");
    ctx.fillStyle = bar;
    const barY = 280 + Math.min(lines.length, 4) * 86 + 24;
    ctx.fillRect(104, barY, 260, 6);

    // 几何星璃菱晶装饰
    ctx.save();
    ctx.translate(580, 760);
    ctx.strokeStyle = "rgba(130, 240, 255, 0.35)";
    ctx.lineWidth = 2;
    for (let k = 0; k < 3; k++) {
      ctx.rotate(Math.PI / 6);
      ctx.strokeRect(-72 + k * 14, -72 + k * 14, 144 - k * 28, 144 - k * 28);
    }
    ctx.restore();

    // 作者与落款
    ctx.fillStyle = "#d4e8ff";
    ctx.font = "600 32px 'Microsoft YaHei UI', sans-serif";
    ctx.fillText(author + "  著", 104, 930);
    ctx.fillStyle = "rgba(176, 208, 244, 0.72)";
    ctx.font = "500 18px 'Segoe UI', 'Microsoft YaHei UI', sans-serif";
    ctx.fillText("璃鸢镜 · 星璃典藏 EPUB 工坊精制", 104, 1020);

    const blob = await new Promise((r) => c.toBlob(r, "image/png"));
    const bytes = new Uint8Array(await blob.arrayBuffer());
    const path = joinPath(ed.opfDir, "images/cover.png");
    const old = ed.assets.get(path);
    if (old && old.url) try { URL.revokeObjectURL(old.url); } catch { }
    const url = URL.createObjectURL(blob);
    ed.assets.set(path, { bytes, mime: "image/png", url });
    ed.coverPath = path;
    setDirty(true);
    renderMetaForm();
    renderAssetsPanel();
    toast("✦ 已生成星璃典藏封面并设为书籍封面");
  }

  /* ---------------- 查找与替换 ---------------- */
  function runFindReplace(allChapters) {
    const findStr = $("edFindInput").value;
    const repStr = $("edReplaceInput").value;
    if (!findStr) { $("edFindStat").textContent = "请输入查找关键词"; return; }
    commitActiveEditorToModel();
    const useRegex = $("edFindRegex").checked;
    let re;
    try {
      re = useRegex ? new RegExp(findStr, "g") : new RegExp(findStr.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"), "g");
    } catch (e) {
      $("edFindStat").textContent = "正则语法错误：" + e.message;
      return;
    }
    const targets = allChapters ? ed.chapters : [ed.chapters[ed.activeChapterIdx]].filter(Boolean);
    let count = 0;
    for (const ch of targets) {
      // 只替换文本节点内容，避免破坏 HTML 标签属性
      const div = document.createElement("div");
      div.innerHTML = ch.bodyHtml || "";
      const walker = document.createTreeWalker(div, NodeFilter.SHOW_TEXT);
      let node;
      while ((node = walker.nextNode())) {
        const before = node.data;
        const after = before.replace(re, (...args) => { count++; return typeof repStr === "string" ? repStr : args[0]; });
        if (after !== before) node.data = after;
      }
      if (count > 0) ch.bodyHtml = serializeBodyAsXhtml(div);
    }
    if (count > 0) {
      setDirty(true);
      loadActiveChapterIntoEditor();
      updateWordStats();
      $("edFindStat").textContent = `已替换 ${count} 处`;
      toast(`已替换 ${count} 处匹配`);
    } else {
      $("edFindStat").textContent = "未找到匹配项";
    }
  }

  /* ---------------- EPUB 3 规范体检 ---------------- */
  function runEpubValidator() {
    commitActiveEditorToModel();
    const rows = [];
    rows.push({ kind: "ok", text: "mimetype 将按 EPUB 3 规范置于 ZIP 首位且无压缩 (STORE)。" });
    if ((ed.meta.title || "").trim()) rows.push({ kind: "ok", text: `书名元数据有效：《${ed.meta.title}》` });
    else rows.push({ kind: "err", text: "缺少书名 (dc:title)，请在「信息/封面」填写。" });
    if ((ed.meta.language || "").trim()) rows.push({ kind: "ok", text: `语言标识有效：${ed.meta.language}` });
    else rows.push({ kind: "warn", text: "缺少语言代码 (dc:language)，保存时将默认补齐 zh-CN。" });
    if (ed.coverPath && ed.assets.has(ed.coverPath)) rows.push({ kind: "ok", text: `封面图已就绪：${ed.coverPath}` });
    else rows.push({ kind: "warn", text: "未设置封面图片（建议点「生成星璃封面」或上传封面）。" });

    let xmlErrors = 0;
    let missingImgs = 0;
    for (const ch of ed.chapters) {
      const xml = wrapChapterXhtml(ch);
      const v = checkXmlValidity(xml);
      if (!v.ok) {
        xmlErrors++;
        rows.push({ kind: "err", text: `章节「${ch.title}」XML 语法错误：${v.message}` });
      }
      const tmp = document.createElement("div");
      tmp.innerHTML = ch.bodyHtml || "";
      for (const img of Array.from(tmp.querySelectorAll("img[src]"))) {
        const src = img.getAttribute("src") || "";
        if (/^data:|^https?:/i.test(src)) continue;
        const abs = joinPath(dirOf(ch.path), decodeURIComponent(src));
        if (!ed.assets.has(abs)) {
          missingImgs++;
          rows.push({ kind: "warn", text: `章节「${ch.title}」引用了不存在的图片：${src}` });
        }
      }
    }
    if (xmlErrors === 0) rows.push({ kind: "ok", text: `全部 ${ed.chapters.length} 个章节 XHTML 语法校验通过。` });
    if (missingImgs === 0) rows.push({ kind: "ok", text: "所有图片资源引用均完整有效。" });

    const html = rows.map((r) => `<div class="val-row ${r.kind}"><span>${r.kind === "ok" ? "✓" : r.kind === "warn" ? "⚠" : "✕"}</span><span>${escapeXml(r.text)}</span></div>`).join("");
    window.LyraModal && window.LyraModal.open("✓ EPUB 3 规范体检报告", html);
  }

  /* ---------------- EPUB 3 打包序列化器 ---------------- */
  async function buildEpubArrayBuffer() {
    commitActiveEditorToModel();
    const zip = new JSZip();
    // 规范要求：mimetype 必须是第一条且不压缩
    zip.file("mimetype", "application/epub+zip", { compression: "STORE" });
    zip.file("META-INF/container.xml",
      `<?xml version="1.0" encoding="UTF-8"?>\n<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">\n  <rootfiles><rootfile full-path="${escapeXml(ed.opfPath)}" media-type="application/oebps-package+xml"/></rootfiles>\n</container>\n`);

    const manifestItems = [];
    const spineItems = [];
    const usedIds = new Set();
    const uniqueId = (base) => {
      let id = String(base || "item").replace(/[^a-zA-Z0-9_-]/g, "_");
      if (!/^[a-zA-Z_]/.test(id)) id = "i_" + id;
      let c = id, n = 2;
      while (usedIds.has(c)) c = id + "_" + (n++);
      usedIds.add(c);
      return c;
    };

    // nav.xhtml
    const navId = uniqueId("nav");
    const navHref = relPath(ed.opfPath, ed.navPath);
    manifestItems.push(`    <item id="${navId}" href="${escapeXml(navHref)}" media-type="application/xhtml+xml" properties="nav"/>`);

    // 兼容 EPUB 2 toc.ncx（如原书有）
    let ncxId = "";
    if (ed.ncxPath) {
      ncxId = uniqueId("ncx");
      manifestItems.push(`    <item id="${ncxId}" href="${escapeXml(relPath(ed.opfPath, ed.ncxPath))}" media-type="application/x-dtbncx+xml"/>`);
    }

    // 章节
    const navLis = [];
    const ncxPoints = [];
    ed.chapters.forEach((ch, idx) => {
      const cid = uniqueId(ch.id || ("chapter" + (idx + 1)));
      ch.id = cid;
      const href = relPath(ed.opfPath, ch.path);
      manifestItems.push(`    <item id="${cid}" href="${escapeXml(href)}" media-type="application/xhtml+xml"/>`);
      spineItems.push(`    <itemref idref="${cid}"/>`);
      zip.file(ch.path, wrapChapterXhtml(ch));
      navLis.push(`      <li><a href="${escapeXml(relPath(ed.navPath, ch.path))}">${escapeXml(ch.title || ("第 " + (idx + 1) + " 章"))}</a></li>`);
      if (ed.ncxPath) {
        ncxPoints.push(`    <navPoint id="np-${idx + 1}" playOrder="${idx + 1}"><navLabel><text>${escapeXml(ch.title || ("第 " + (idx + 1) + " 章"))}</text></navLabel><content src="${escapeXml(relPath(ed.ncxPath, ch.path))}"/></navPoint>`);
      }
    });

    // CSS
    for (const [path, text] of ed.cssFiles.entries()) {
      const id = uniqueId("css_" + path.split("/").pop());
      manifestItems.push(`    <item id="${id}" href="${escapeXml(relPath(ed.opfPath, path))}" media-type="text/css"/>`);
      zip.file(path, text || "");
    }

    // 图片资源与封面
    let coverManifestId = "";
    for (const [path, rec] of ed.assets.entries()) {
      const isCover = path === ed.coverPath;
      const id = uniqueId(isCover ? "cover-image" : ("img_" + path.split("/").pop()));
      if (isCover) coverManifestId = id;
      manifestItems.push(`    <item id="${id}" href="${escapeXml(relPath(ed.opfPath, path))}" media-type="${escapeXml(rec.mime || mimeFor(path))}"${isCover ? ' properties="cover-image"' : ""}/>`);
      zip.file(path, rec.bytes);
    }

    // 保留其他非冲突文件（如嵌入字体）
    for (const [path, bytes] of ed.otherFiles.entries()) {
      if (zip.file(path)) continue;
      zip.file(path, bytes);
      if (path.startsWith(ed.opfDir ? ed.opfDir + "/" : "")) {
        const id = uniqueId("res_" + path.split("/").pop());
        manifestItems.push(`    <item id="${id}" href="${escapeXml(relPath(ed.opfPath, path))}" media-type="${escapeXml(mimeFor(path))}"/>`);
      }
    }

    // 生成 nav.xhtml
    const firstCssForNav = Array.from(ed.cssFiles.keys())[0];
    const navCssLink = firstCssForNav ? `<link rel="stylesheet" type="text/css" href="${escapeXml(relPath(ed.navPath, firstCssForNav))}"/>` : "";
    zip.file(ed.navPath,
      `<?xml version="1.0" encoding="UTF-8"?>\n<!DOCTYPE html>\n<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="${escapeXml(ed.meta.language || "zh-CN")}">\n<head>\n  <meta charset="UTF-8"/>\n  <title>目录</title>\n  ${navCssLink}\n</head>\n<body>\n  <nav epub:type="toc" id="toc">\n    <h1>目录</h1>\n    <ol>\n${navLis.join("\n")}\n    </ol>\n  </nav>\n</body>\n</html>\n`);

    if (ed.ncxPath) {
      zip.file(ed.ncxPath,
        `<?xml version="1.0" encoding="UTF-8"?>\n<ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">\n  <head><meta name="dtb:uid" content="${escapeXml(ed.meta.identifier)}"/></head>\n  <docTitle><text>${escapeXml(ed.meta.title)}</text></docTitle>\n  <navMap>\n${ncxPoints.join("\n")}\n  </navMap>\n</ncx>\n`);
    }

    // 生成 package.opf
    const modified = new Date().toISOString().replace(/\.\d+Z$/, "Z");
    const subjectsXml = String(ed.meta.subjects || "").split(/[,，]/).map((s) => s.trim()).filter(Boolean)
      .map((s) => `    <dc:subject>${escapeXml(s)}</dc:subject>`).join("\n");
    const opfXml = `<?xml version="1.0" encoding="UTF-8"?>\n<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="bookid" xml:lang="${escapeXml(ed.meta.language || "zh-CN")}">\n  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">\n    <dc:identifier id="bookid">${escapeXml(ed.meta.identifier || "urn:uuid:lyra")}</dc:identifier>\n    <dc:title>${escapeXml(ed.meta.title || "未命名书籍")}</dc:title>\n    <dc:creator>${escapeXml(ed.meta.author || "本地作者")}</dc:creator>\n${ed.meta.publisher ? `    <dc:publisher>${escapeXml(ed.meta.publisher)}</dc:publisher>\n` : ""}${ed.meta.description ? `    <dc:description>${escapeXml(ed.meta.description)}</dc:description>\n` : ""}${subjectsXml ? subjectsXml + "\n" : ""}    <dc:language>${escapeXml(ed.meta.language || "zh-CN")}</dc:language>\n    <meta property="dcterms:modified">${modified}</meta>\n${coverManifestId ? `    <meta name="cover" content="${coverManifestId}"/>\n` : ""}  </metadata>\n  <manifest>\n${manifestItems.join("\n")}\n  </manifest>\n  <spine${ncxId ? ` toc="${ncxId}"` : ""}>\n${spineItems.join("\n")}\n  </spine>\n</package>\n`;
    zip.file(ed.opfPath, opfXml);

    return await zip.generateAsync({ type: "arraybuffer", compression: "DEFLATE", compressionOptions: { level: 6 } });
  }

  /* ---------------- 保存回原书 & 导出 EPUB / TXT / HTML ---------------- */
  async function saveBackToBook() {
    if (!ed.chapters.length) { toast("当前没有可保存的书籍"); return; }
    // 先把元数据输入框同步
    ed.meta.title = ($("edMetaTitle").value || ed.meta.title || "未命名书籍").trim();
    ed.meta.author = ($("edMetaAuthor").value || ed.meta.author || "").trim();
    ed.meta.publisher = ($("edMetaPublisher").value || "").trim();
    ed.meta.language = ($("edMetaLang").value || "zh-CN").trim();
    ed.meta.subjects = ($("edMetaSubject").value || "").trim();
    ed.meta.description = ($("edMetaDesc").value || "").trim();

    try {
      toast("正在打包并保存 EPUB…", 4000);
      const buf = await buildEpubArrayBuffer();
      const bytes = new Uint8Array(buf);
      if (CAN_SAVE_HOST && window.chrome && window.chrome.webview) {
        const b64 = uint8ToBase64(bytes);
        const res = await postHostRequest("host.workspace.save", { data: b64 });
        if (!res || !res.ok) throw new Error((res && res.error) || "写回文件失败");
        setDirty(false);
        if (window.LyraEpubBridge) {
          const st = window.LyraEpubBridge.getState();
          await window.LyraEpubBridge.reloadFromBuffer(buf, st.fileName || (ed.meta.title + ".epub"), ed.activeChapterIdx);
          ed.loadedBookId = window.LyraEpubBridge.getState().bookId || ed.loadedBookId;
        }
        toast("✓ 已原子保存回原 EPUB（已自动备份并同步书库）", 3200);
      } else {
        await exportAsEpub(buf);
        setDirty(false);
      }
    } catch (e) {
      toast("保存失败：" + (e.message || e), 4000);
    }
  }

  async function saveFileWithHostOrBrowser(bytes, suggestedName, ext, label, mime) {
    if (window.chrome && window.chrome.webview) {
      try {
        const res = await postHostRequest("host.file.saveAs", {
          suggestedName, ext, label, data: uint8ToBase64(bytes),
        }, 60000);
        if (res && res.cancelled) return false;
        if (res && res.ok) { toast("✓ 已导出到：" + res.path, 3200); return true; }
      } catch { }
    }
    const blob = new Blob([bytes], { type: mime });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = suggestedName + ext;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
    toast("已开始下载：" + suggestedName + ext);
    return true;
  }

  async function exportAsEpub(prebuiltBuf) {
    const buf = prebuiltBuf || await buildEpubArrayBuffer();
    const safe = (ed.meta.title || "exported").replace(/[\\/:*?"<>|]/g, "_");
    await saveFileWithHostOrBrowser(new Uint8Array(buf), safe, ".epub", "EPUB 电子书", "application/epub+zip");
  }

  async function exportAsTxt() {
    commitActiveEditorToModel();
    const lines = [`《${ed.meta.title}》`, ed.meta.author ? `作者：${ed.meta.author}` : "", ""];
    for (const ch of ed.chapters) {
      lines.push("========================================");
      lines.push(ch.title || "章节");
      lines.push("========================================", "");
      const tmp = document.createElement("div");
      tmp.innerHTML = ch.bodyHtml || "";
      tmp.querySelectorAll("p,h1,h2,h3,h4,li,blockquote,br,div").forEach((el) => el.insertAdjacentText("afterend", "\n"));
      lines.push((tmp.textContent || "").replace(/\n{3,}/g, "\n\n").trim(), "");
    }
    const bytes = new TextEncoder().encode(lines.join("\n"));
    const safe = (ed.meta.title || "book").replace(/[\\/:*?"<>|]/g, "_");
    await saveFileWithHostOrBrowser(bytes, safe, ".txt", "纯文本 TXT", "text/plain;charset=utf-8");
  }

  async function exportAsSingleHtml() {
    commitActiveEditorToModel();
    const css = Array.from(ed.cssFiles.values()).join("\n");
    const sections = ed.chapters.map((ch) => `<section class="chapter">${ch.bodyHtml || ""}</section>`).join("\n<hr/>\n");
    const html = `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"/><title>${escapeXml(ed.meta.title)}</title><style>body{max-width:860px;margin:0 auto;padding:36px 24px;background:#0f172a;color:#e6f0ff;font-family:"Noto Serif SC","Microsoft YaHei UI",serif;line-height:1.95;}section.chapter{margin-bottom:3em;}${css}</style></head><body><header><h1>${escapeXml(ed.meta.title)}</h1><p>${escapeXml(ed.meta.author)}</p></header>${sections}</body></html>`;
    const bytes = new TextEncoder().encode(html);
    const safe = (ed.meta.title || "book").replace(/[\\/:*?"<>|]/g, "_");
    await saveFileWithHostOrBrowser(bytes, safe, ".html", "单页网页 HTML", "text/html;charset=utf-8");
  }

  /* ---------------- 阅读模式 <-> 编辑工坊 切换 ---------------- */
  async function openEditorMode(skipLoad = false) {
    // 编辑器已移出主程序：只允许独立 epub-editor 扩展启动，不存在内置编辑器回退
    if (!HAS_EXTERNAL_EDITOR) {
      toast("未安装 EPUB 编辑器扩展，请到扩展中心安装", 3200);
      return;
    }
    if (!skipLoad) {
      const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
      if (st && st.book && st.book.rawBytes) {
        if (openExternalEpubEditor()) return;
      }
    }
    toast("EPUB 编辑器扩展尚未就绪，请重新打开阅读器", 2800);
  }

  async function openBuiltinEditorMode(skipLoad = false) {
    if (!skipLoad) {
      const ok = await loadFromCurrentBook(false);
      if (!ok) {
        await createFreshWorkspace();
        return;
      }
    }
    ed.open = true;
    document.body.classList.remove("zen-mode", "mode-reader");
    document.body.classList.add("editor-open");
    $("zenTopBar").hidden = true;
    $("readerTools").hidden = true;
    $("editorTools").hidden = false;
    $("modeReadBtn").classList.remove("active");
    $("modeEditBtn").classList.add("active");
    $("modeReadBtn").setAttribute("aria-selected", "false");
    $("modeEditBtn").setAttribute("aria-selected", "true");
    $("edSaveHint").textContent = CAN_SAVE_HOST ? "Ctrl+S 直接写回原书（自动备份并同步书库）" : "Ctrl+S 导出为新的 .epub 文件";
    setDirty(ed.dirty);
    renderAllEditorUI();
  }

  async function openReaderMode() {
    if (extEd.open) {
      closeExternalEpubEditor(true);
      return;
    }
    if (ed.open && ed.dirty) {
      commitActiveEditorToModel();
      try {
        const buf = await buildEpubArrayBuffer();
        if (window.LyraEpubBridge) {
          const st = window.LyraEpubBridge.getState();
          await window.LyraEpubBridge.reloadFromBuffer(buf, st.fileName || (ed.meta.title + ".epub"), ed.activeChapterIdx);
          ed.loadedBookId = window.LyraEpubBridge.getState().bookId || ed.loadedBookId;
        }
        toast("已同步最新编辑内容到阅读视图（记得保存回磁盘）");
      } catch { }
    }
    ed.open = false;
    document.body.classList.remove("editor-open");
    document.body.classList.add("mode-reader");
    $("readerTools").hidden = false;
    $("editorTools").hidden = true;
    $("edExportMenu").hidden = true;
    $("modeReadBtn").classList.add("active");
    $("modeEditBtn").classList.remove("active");
    $("modeReadBtn").setAttribute("aria-selected", "true");
    $("modeEditBtn").setAttribute("aria-selected", "false");
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    if (st && st.paginator && st.ready) setTimeout(() => st.paginator.requestLayout({ keepAnchor: true }), 60);
  }

  /* ---------------- 绑定所有编辑工坊事件 ---------------- */
  function bindEvents() {
    bindExternalEditorBridge();
    $("modeReadBtn").addEventListener("click", () => { if (ed.open || extEd.open) openReaderMode(); });
    $("modeEditBtn").addEventListener("click", () => { if (!ed.open && !extEd.open) openEditorMode(false); });
    $("newBookBtn").addEventListener("click", () => createFreshWorkspace());
    $("emptyNewBtn").addEventListener("click", () => createFreshWorkspace());
    $("edNewBookBtn").addEventListener("click", () => createFreshWorkspace());

    // 左侧三个 Tab
    document.querySelectorAll(".ed-side-tabs button").forEach((btn) => {
      btn.addEventListener("click", () => {
        const tab = btn.dataset.edtab;
        document.querySelectorAll(".ed-side-tabs button").forEach((b) => b.classList.toggle("active", b.dataset.edtab === tab));
        $("edTabChapters").classList.toggle("active", tab === "chapters");
        $("edTabMeta").classList.toggle("active", tab === "meta");
        $("edTabAssets").classList.toggle("active", tab === "assets");
      });
    });

    // 视图切换
    document.querySelectorAll("#edViewModeGroup button").forEach((btn) => {
      btn.addEventListener("click", () => setEditorViewMode(btn.dataset.edview));
    });

    // 章节管理按钮
    $("edAddChapterBtn").addEventListener("click", () => addNewChapter(ed.activeChapterIdx));
    $("edDupChapterBtn").addEventListener("click", () => {
      commitActiveEditorToModel();
      const cur = ed.chapters[ed.activeChapterIdx];
      if (cur) addNewChapter(ed.activeChapterIdx, cur.title + "（副本）", cur.bodyHtml);
    });
    $("edSplitChapterBtn").addEventListener("click", splitChapterAtCursor);

    // 章节标题输入同步
    $("edChapterTitleInput").addEventListener("input", () => {
      const chap = ed.chapters[ed.activeChapterIdx];
      if (!chap) return;
      chap.title = $("edChapterTitleInput").value;
      setDirty(true);
      renderChapterList();
    });

    // 富文本格式化按钮
    document.querySelectorAll("#edFormatRibbon button[data-cmd]").forEach((btn) => {
      btn.addEventListener("mousedown", (ev) => ev.preventDefault());
      btn.addEventListener("click", () => {
        if (ed.viewMode !== "visual") setEditorViewMode("visual");
        $("edVisualArea").focus();
        document.execCommand(btn.dataset.cmd, false, btn.dataset.val || null);
        commitActiveEditorToModel();
        setDirty(true);
        updateWordStats();
      });
    });

    $("edInsertHrBtn").addEventListener("click", () => {
      if (ed.viewMode === "visual") {
        $("edVisualArea").focus();
        document.execCommand("insertHTML", false, "<hr/><p></p>");
        commitActiveEditorToModel();
      } else {
        const ta = $("edCodeArea");
        const p = ta.selectionStart || ta.value.length;
        ta.value = ta.value.slice(0, p) + "\n<hr/>\n" + ta.value.slice(p);
        commitActiveEditorToModel();
        schedulePreviewUpdate();
      }
      setDirty(true);
    });

    $("edInsertRubyBtn").addEventListener("click", () => {
      window.LyraModal && window.LyraModal.open("插入注音 / 振假名 (<ruby>)", `
        <label style="display:block;font-size:12px;">基准文字：<input id="gmRubyBase" type="text" placeholder="例如：璃鸢镜"/></label>
        <label style="display:block;font-size:12px;margin-top:10px;">上方注音：<input id="gmRubyRt" type="text" placeholder="例如：lí yuān jìng"/></label>
      `, [
        { label: "取消" },
        {
          label: "插入注音",
          primary: true,
          onClick: () => {
            const base = ($("gmRubyBase").value || "").trim();
            const rt = ($("gmRubyRt").value || "").trim();
            if (!base || !rt) return;
            const snippet = `<ruby>${escapeXml(base)}<rt>${escapeXml(rt)}</rt></ruby>`;
            if (ed.viewMode === "visual") {
              $("edVisualArea").focus();
              document.execCommand("insertHTML", false, snippet);
              commitActiveEditorToModel();
            } else {
              const ta = $("edCodeArea");
              const p = ta.selectionStart || ta.value.length;
              ta.value = ta.value.slice(0, p) + snippet + ta.value.slice(p);
              commitActiveEditorToModel();
              schedulePreviewUpdate();
            }
            setDirty(true);
          },
        },
      ]);
    });

    $("edInsertImgBtn").addEventListener("click", () => { $("edInlineImgInput").value = ""; $("edInlineImgInput").click(); });
    $("edInlineImgInput").addEventListener("change", async (ev) => {
      const f = ev.target.files && ev.target.files[0];
      if (!f) return;
      const rec = await embedImageFile(f);
      renderAssetsPanel();
      insertExistingImageIntoChapter(rec.path);
    });

    $("edAutoFormatBtn").addEventListener("click", autoFormatChineseChapter);
    if ($("edAutoFixXmlBtn")) {
      $("edAutoFixXmlBtn").addEventListener("click", () => {
        const fixed = autoFixSelfClosingXhtml($("edCodeArea").value);
        $("edCodeArea").value = fixed;
        updateXmlStatus(fixed);
        setDirty(true);
        schedulePreviewUpdate();
        toast("🔧 已自动补全 XHTML 自闭合标签");
      });
    }
    document.querySelectorAll("#edPreviewModeSeg button").forEach((b) => {
      b.addEventListener("click", () => {
        previewMode = b.dataset.pmode || "paged";
        previewPage = 0;
        document.querySelectorAll("#edPreviewModeSeg button").forEach((x) => x.classList.toggle("active", x.dataset.pmode === previewMode));
        renderSplitPreview();
      });
    });
    if ($("edPreviewTheme")) $("edPreviewTheme").addEventListener("change", () => renderSplitPreview());
    if ($("edPrevPageBtn")) $("edPrevPageBtn").addEventListener("click", () => { previewPage = Math.max(0, previewPage - 1); applyPreviewPagination(); });
    if ($("edNextPageBtn")) $("edNextPageBtn").addEventListener("click", () => { previewPage = Math.min(previewTotal - 1, previewPage + 1); applyPreviewPagination(); });
    $("edFormatXmlBtn").addEventListener("click", () => {
      commitActiveEditorToModel();
      const chap = ed.chapters[ed.activeChapterIdx];
      if (!chap) return;
      const pretty = prettyFormatXml(wrapChapterXhtml(chap));
      $("edCodeArea").value = pretty;
      updateXmlStatus(pretty);
      if (ed.viewMode === "visual") setEditorViewMode("split");
      else schedulePreviewUpdate();
      toast("已完成 XHTML 源码格式化与语法校验");
    });

    // 正文输入监听
    $("edVisualArea").addEventListener("input", () => {
      const chap = ed.chapters[ed.activeChapterIdx];
      if (chap) chap.bodyHtml = restoreImagesFromEditor($("edVisualArea").innerHTML);
      setDirty(true);
      updateWordStats();
    });
    $("edCodeArea").addEventListener("input", () => {
      const val = $("edCodeArea").value;
      updateXmlStatus(val);
      const chap = ed.chapters[ed.activeChapterIdx];
      if (chap) chap.bodyHtml = extractBodyFromXhtml(val);
      setDirty(true);
      schedulePreviewUpdate();
      updateWordStats();
    });
    $("edCssArea").addEventListener("input", () => {
      if (ed.activeCssPath) ed.cssFiles.set(ed.activeCssPath, $("edCssArea").value);
      setDirty(true);
    });

    // CSS 预设
    document.querySelectorAll(".ed-css-presets button").forEach((btn) => {
      btn.addEventListener("click", () => {
        const preset = CSS_PRESETS[btn.dataset.csspreset];
        if (!preset || !ed.activeCssPath) return;
        $("edCssArea").value = preset;
        ed.cssFiles.set(ed.activeCssPath, preset);
        setDirty(true);
        toast("已应用排版样式预设");
      });
    });

    // 元数据与封面
    $("edApplyMetaBtn").addEventListener("click", () => {
      ed.meta.title = ($("edMetaTitle").value || "未命名书籍").trim();
      ed.meta.author = ($("edMetaAuthor").value || "").trim();
      ed.meta.publisher = ($("edMetaPublisher").value || "").trim();
      ed.meta.language = ($("edMetaLang").value || "zh-CN").trim();
      ed.meta.subjects = ($("edMetaSubject").value || "").trim();
      ed.meta.description = ($("edMetaDesc").value || "").trim();
      $("bookTitle").textContent = ed.meta.title;
      setDirty(true);
      toast("已更新书籍元数据（按 Ctrl+S 保存生效）");
    });
    $("edPickCoverBtn").addEventListener("click", () => { $("edCoverFileInput").value = ""; $("edCoverFileInput").click(); });
    $("edCoverFileInput").addEventListener("change", async (ev) => {
      const f = ev.target.files && ev.target.files[0];
      if (!f) return;
      const ext = (f.name.split(".").pop() || "png").toLowerCase();
      const rec = await embedImageFile(f, "cover." + ext);
      ed.coverPath = rec.path;
      renderMetaForm();
      renderAssetsPanel();
      toast("已更换封面图片");
    });
    $("edGenCoverBtn").addEventListener("click", generateLuminaCover);

    // 资源面板
    $("edUploadAssetBtn").addEventListener("click", () => { $("edAssetFileInput").value = ""; $("edAssetFileInput").click(); });
    $("edAssetFileInput").addEventListener("change", async (ev) => {
      const files = Array.from(ev.target.files || []);
      for (const f of files) await embedImageFile(f);
      renderAssetsPanel();
      if (files.length) toast(`已导入 ${files.length} 个图片资源`);
    });
    $("edNewCssBtn").addEventListener("click", () => {
      const path = joinPath(ed.opfDir, `styles/custom-${ed.cssFiles.size + 1}.css`);
      ed.cssFiles.set(path, "/* 自定义样式表 */\n");
      ed.activeCssPath = path;
      setDirty(true);
      renderAssetsPanel();
      setEditorViewMode("css");
    });

    // 查找替换
    $("edFindReplaceBtn").addEventListener("click", () => {
      const bar = $("edFindBar");
      bar.hidden = !bar.hidden;
      if (!bar.hidden) $("edFindInput").focus();
    });
    $("edFindCloseBtn").addEventListener("click", () => { $("edFindBar").hidden = true; });
    $("edReplaceOneBtn").addEventListener("click", () => runFindReplace(false));
    $("edReplaceAllBtn").addEventListener("click", () => runFindReplace($("edFindAllChaps").checked));

    // 校验 / 保存 / 导出菜单
    $("edValidateBtn").addEventListener("click", runEpubValidator);
    $("edSaveBtn").addEventListener("click", saveBackToBook);
    $("edExportMenuBtn").addEventListener("click", (ev) => {
      ev.stopPropagation();
      $("edExportMenu").hidden = !$("edExportMenu").hidden;
    });
    document.addEventListener("click", () => { $("edExportMenu").hidden = true; });
    $("edExportEpubBtn").addEventListener("click", () => { $("edExportMenu").hidden = true; exportAsEpub(); });
    $("edExportTxtBtn").addEventListener("click", () => { $("edExportMenu").hidden = true; exportAsTxt(); });
    $("edExportHtmlBtn").addEventListener("click", () => { $("edExportMenu").hidden = true; exportAsSingleHtml(); });

    // 编辑工坊全局快捷键
    document.addEventListener("keydown", (ev) => {
      if (!ed.open) return;
      if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === "s") {
        ev.preventDefault();
        saveBackToBook();
      } else if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === "h") {
        ev.preventDefault();
        $("edFindBar").hidden = false;
        $("edFindInput").focus();
      }
    });

    if (!HAS_EXTERNAL_EDITOR) {
      for (const id of ["modeEditBtn", "newBookBtn", "emptyNewBtn"]) {
        const el = $(id);
        if (el) el.style.display = "none";
      }
    }

    // 监听阅读器载书完成：若带 ?startEdit=1 则自动进入编辑工坊
    if (window.LyraEpubBridge) {
      window.LyraEpubBridge.on("bookLoaded", () => {
        if (START_EDIT && !ed.startEditHandled) {
          ed.startEditHandled = true;
          openEditorMode(false);
        }
      });
    }
  }

  window.LyraEpubEditor = {
    open: () => openEditorMode(false),
    close: () => openReaderMode(),
    toggleMode: () => ((ed.open || extEd.open) ? openReaderMode() : openEditorMode(false)),
    createNew: () => { if (HAS_EXTERNAL_EDITOR) return createFreshWorkspace(); toast("未安装 EPUB 编辑器扩展，请到扩展中心安装", 3200); },
    save: saveBackToBook,
    isOpen: () => ed.open || extEd.open,
  };

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", bindEvents);
  else bindEvents();
})();
