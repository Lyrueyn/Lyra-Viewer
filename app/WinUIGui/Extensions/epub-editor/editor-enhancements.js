/* ============================================================================
 * 璃鸢镜 · EPUB 编辑器 v2.0.0 增量强化模块 (editor-enhancements.js)
 * 零删减原版功能，纯增量提供：
 *   1) 文档模式扩展排版（下划线/删除线/对齐/分割线/注音<ruby>/✨一键中文排版）
 *   2) 资源库内「✦ 一键生成星璃典藏封面」并自动嵌入设为封面
 *   3) 顶部「⤓ 导出 ▾」菜单（导出 .epub 副本 / 纯文本 .txt / 单页 .html）
 * ============================================================================ */
(function () {
  "use strict";
  const $ = (id) => document.getElementById(id);

  function api() { return window.__LyraEpubEditorApi || null; }
  function escapeXml(s) {
    return String(s || "").replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&apos;");
  }

  /* ---------------- 宿主/浏览器通用另存为 ---------------- */
  const saveAsPending = new Map();
  window.addEventListener("message", (ev) => {
    const d = ev && ev.data;
    if (!d || d.type !== "epub-editor-saveAs-result" || !d.saveAsId) return;
    const p = saveAsPending.get(d.saveAsId);
    if (!p) return;
    saveAsPending.delete(d.saveAsId);
    p.resolve(d);
  });

  function uint8ToBase64(bytes) {
    let bin = "";
    const chunk = 0x8000;
    for (let i = 0; i < bytes.length; i += chunk) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + chunk));
    return btoa(bin);
  }

  async function saveExportedBytes(bytes, suggestedName, ext, label, mime) {
    const a = api();
    const b64 = uint8ToBase64(bytes);
    if (window.parent && window.parent !== window) {
      try {
        const saveAsId = "exp-" + Date.now().toString(36) + "-" + Math.random().toString(36).slice(2, 6);
        const res = await new Promise((resolve) => {
          const timer = setTimeout(() => { saveAsPending.delete(saveAsId); resolve(null); }, 60000);
          saveAsPending.set(saveAsId, { resolve: (r) => { clearTimeout(timer); resolve(r); } });
          window.parent.postMessage({ type: "epub-editor-saveAs", saveAsId, suggestedName, ext, label, data: b64 }, "*");
        });
        if (res && res.cancelled) return;
        if (res && res.ok) { a && a.status("✓ 已导出到：" + (res.path || suggestedName + ext)); return; }
      } catch { }
    }
    if (window.chrome && window.chrome.webview && a && a.callHost) {
      try {
        const res = await a.callHost("host.file.saveAs", { suggestedName, ext, label, data: b64 });
        if (res && res.cancelled) return;
        if (res && res.ok) { a.status("✓ 已导出到：" + (res.path || suggestedName + ext)); return; }
      } catch { }
    }
    const blob = new Blob([bytes], { type: mime });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = suggestedName + ext;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
    a && a.status("已导出：" + suggestedName + ext);
  }

  async function buildCurrentEpubBytes() {
    const a = api();
    if (!a || !a.state || !a.state.zip) throw new Error("尚未加载 EPUB");
    const st = a.state;
    const out = new JSZip();
    out.file("mimetype", "application/epub+zip", { compression: "STORE" });
    for (const name of Object.keys(st.zip.files)) {
      if (name === "mimetype" || st.deletions.has(name)) continue;
      const entry = st.zip.files[name];
      if (entry.dir) continue;
      if (st.edits.has(name)) out.file(name, st.edits.get(name), { compression: "DEFLATE" });
      else out.file(name, await entry.async("uint8array"), { compression: "DEFLATE" });
    }
    return await out.generateAsync({ type: "uint8array", mimeType: "application/epub+zip", compression: "DEFLATE" });
  }

  async function collectOrderedHtmlEntries() {
    const a = api();
    if (!a || !a.state || !a.state.zip) return [];
    const st = a.state;
    const htmls = Object.keys(st.zip.files)
      .filter((k) => !st.zip.files[k].dir && !st.deletions.has(k) && /\.(x?html?|htm)$/i.test(k) && !/nav\.xhtml$/i.test(k))
      .sort((x, y) => x.localeCompare(y, "zh-Hans-CN"));
    const items = [];
    for (const rel of htmls) {
      const text = st.edits.has(rel) ? st.edits.get(rel) : await st.zip.file(rel).async("string");
      items.push({ rel, text });
    }
    return items;
  }

  /* ---------------- 导出菜单 ---------------- */
  function bindExportMenu() {
    const btn = $("exportMenuBtn");
    const menu = $("exportMenu");
    if (!btn || !menu) return;
    btn.addEventListener("click", (ev) => {
      ev.stopPropagation();
      const r = btn.getBoundingClientRect();
      menu.style.left = Math.max(8, Math.min(window.innerWidth - 224, r.left)) + "px";
      menu.style.top = (r.bottom + 6) + "px";
      menu.hidden = !menu.hidden;
    });
    document.addEventListener("click", () => { menu.hidden = true; });

    $("exportEpubBtn").addEventListener("click", async () => {
      menu.hidden = true;
      const a = api();
      try {
        a && a.status("正在打包导出 EPUB…");
        const bytes = await buildCurrentEpubBytes();
        const base = ((a && a.state && a.state.name) || "book").replace(/\.epub$/i, "");
        await saveExportedBytes(bytes, base + "-导出", ".epub", "EPUB 电子书", "application/epub+zip");
      } catch (e) { a && a.status("导出失败：" + e.message, true); }
    });

    $("exportTxtBtn").addEventListener("click", async () => {
      menu.hidden = true;
      const a = api();
      try {
        const items = await collectOrderedHtmlEntries();
        const lines = [];
        for (const it of items) {
          const doc = new DOMParser().parseFromString(it.text, "text/html");
          const body = doc.body || doc.documentElement;
          body.querySelectorAll("p,h1,h2,h3,h4,li,blockquote,br,div").forEach((el) => el.insertAdjacentText("afterend", "\n"));
          const t = (body.textContent || "").replace(/\n{3,}/g, "\n\n").trim();
          if (t) lines.push(t, "\n----------------------------------------\n");
        }
        const bytes = new TextEncoder().encode(lines.join("\n"));
        const base = ((a && a.state && a.state.name) || "book").replace(/\.epub$/i, "");
        await saveExportedBytes(bytes, base, ".txt", "纯文本 TXT", "text/plain;charset=utf-8");
      } catch (e) { a && a.status("导出 TXT 失败：" + e.message, true); }
    });

    $("exportHtmlBtn").addEventListener("click", async () => {
      menu.hidden = true;
      const a = api();
      try {
        const items = await collectOrderedHtmlEntries();
        const sections = items.map((it) => {
          const doc = new DOMParser().parseFromString(it.text, "text/html");
          return `<section class="chapter">${doc.body ? doc.body.innerHTML : ""}</section>`;
        }).join("\n<hr/>\n");
        const base = ((a && a.state && a.state.name) || "book").replace(/\.epub$/i, "");
        const html = `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"/><title>${escapeXml(base)}</title><style>body{max-width:860px;margin:0 auto;padding:36px 24px;background:#f6efe2;color:#2c2419;font-family:"Noto Serif SC","Microsoft YaHei UI",serif;line-height:1.95;}p{text-indent:2em;margin:0 0 1em;}hr{border:0;height:1px;background:#d6cbb8;margin:2em 0;}</style></head><body>${sections}</body></html>`;
        const bytes = new TextEncoder().encode(html);
        await saveExportedBytes(bytes, base, ".html", "单页网页 HTML", "text/html;charset=utf-8");
      } catch (e) { a && a.status("导出 HTML 失败：" + e.message, true); }
    });
  }

  /* ---------------- 文档模式扩展工具（注音 / 分割线 / 一键中文排版） ---------------- */
  function bindDocEnhancements() {
    const hrBtn = $("docInsertHrBtn");
    if (hrBtn) {
      hrBtn.addEventListener("click", () => {
        $("docEditor").focus();
        document.execCommand("insertHTML", false, "<hr/><p></p>");
        const a = api();
        if (a) { a.flushDocEditor(false); a.updateDocWordCount(); }
      });
    }
    const rubyBtn = $("docInsertRubyBtn");
    if (rubyBtn) {
      rubyBtn.addEventListener("click", () => {
        const base = prompt("输入需要注音的基准文字（例如：璃鸢镜）：", "");
        if (!base || !base.trim()) return;
        const rt = prompt(`输入「${base.trim()}」的上方注音（例如：lí yuān jìng）：`, "");
        if (!rt || !rt.trim()) return;
        $("docEditor").focus();
        document.execCommand("insertHTML", false, `<ruby>${escapeXml(base.trim())}<rt>${escapeXml(rt.trim())}</rt></ruby>`);
        const a = api();
        if (a) { a.flushDocEditor(false); a.updateDocWordCount(); }
      });
    }
    const fmtBtn = $("docAutoFormatBtn");
    if (fmtBtn) {
      fmtBtn.addEventListener("click", () => {
        const edEl = $("docEditor");
        if (!edEl) return;
        const out = [];
        const pushLines = (txt) => {
          for (const line of String(txt || "").split(/\r?\n/)) {
            const clean = line.replace(/^[\s\u3000]+|[\s\u3000]+$/g, "");
            if (clean) out.push(`<p>${escapeXml(clean)}</p>`);
          }
        };
        for (const node of Array.from(edEl.childNodes)) {
          if (node.nodeType === 3) { pushLines(node.data); continue; }
          if (node.nodeType !== 1) continue;
          const tag = node.tagName.toLowerCase();
          if (/^h[1-6]$/.test(tag)) {
            const t = (node.textContent || "").trim();
            if (t) out.push(`<${tag}>${escapeXml(t)}</${tag}>`);
          } else if (tag === "hr") {
            out.push("<hr/>");
          } else if (tag === "blockquote" || tag === "ul" || tag === "ol" || tag === "table" || node.querySelector("img")) {
            const clone = node.cloneNode(true);
            clone.removeAttribute("style");
            out.push(clone.outerHTML);
          } else {
            pushLines(node.textContent || "");
          }
        }
        if (!out.length) return;
        edEl.innerHTML = out.join("\n");
        const a = api();
        if (a) {
          a.flushDocEditor(false);
          a.updateDocWordCount();
          a.status(`✨ 已一键规整 ${out.length} 个中文语义段落`);
        }
      });
    }
  }

  /* ---------------- 资源库内「✦ 一键生成星璃典藏封面」 ---------------- */
  async function generateLuminaCoverAsset() {
    const a = api();
    if (!a || !a.state || !a.state.zip) return;
    let title = (a.state.name || "未命名书籍").replace(/\.epub$/i, "");
    let author = "本地作者";
    try {
      const opfPath = Object.keys(a.state.zip.files).find((k) => /\.opf$/i.test(k));
      if (opfPath) {
        const txt = a.state.edits.has(opfPath) ? a.state.edits.get(opfPath) : await a.state.zip.file(opfPath).async("string");
        const doc = new DOMParser().parseFromString(txt, "application/xml");
        const tEl = Array.from(doc.getElementsByTagName("*")).find((e) => e.localName === "title");
        const cEl = Array.from(doc.getElementsByTagName("*")).find((e) => e.localName === "creator");
        if (tEl && tEl.textContent.trim()) title = tEl.textContent.trim();
        if (cEl && cEl.textContent.trim()) author = cEl.textContent.trim();
      }
    } catch { }

    const c = document.createElement("canvas");
    c.width = 800; c.height = 1140;
    const ctx = c.getContext("2d");
    const bg = ctx.createLinearGradient(0, 0, 800, 1140);
    bg.addColorStop(0, "#0b193d");
    bg.addColorStop(0.45, "#192258");
    bg.addColorStop(0.82, "#2c1756");
    bg.addColorStop(1, "#0d1330");
    ctx.fillStyle = bg;
    ctx.fillRect(0, 0, 800, 1140);

    const g1 = ctx.createRadialGradient(180, 220, 20, 180, 220, 420);
    g1.addColorStop(0, "rgba(114, 248, 255, 0.34)");
    g1.addColorStop(1, "rgba(114, 248, 255, 0)");
    ctx.fillStyle = g1; ctx.fillRect(0, 0, 800, 1140);

    const g2 = ctx.createRadialGradient(660, 860, 20, 660, 860, 460);
    g2.addColorStop(0, "rgba(218, 128, 255, 0.30)");
    g2.addColorStop(1, "rgba(218, 128, 255, 0)");
    ctx.fillStyle = g2; ctx.fillRect(0, 0, 800, 1140);

    ctx.fillStyle = "rgba(255,255,255,0.16)"; ctx.fillRect(0, 0, 24, 1140);
    ctx.fillStyle = "rgba(255,224,148,0.55)"; ctx.fillRect(24, 0, 4, 1140);
    ctx.strokeStyle = "rgba(148, 236, 255, 0.45)"; ctx.lineWidth = 2.5; ctx.strokeRect(56, 52, 694, 1036);
    ctx.strokeStyle = "rgba(255, 224, 148, 0.25)"; ctx.lineWidth = 1.2; ctx.strokeRect(70, 66, 666, 1008);

    ctx.fillStyle = "#a8f6ff";
    ctx.font = "bold 20px 'Segoe UI', sans-serif";
    ctx.fillText("✦  LUMINA COLLECTOR EDITION", 104, 134);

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

    const bar = ctx.createLinearGradient(104, 0, 460, 0);
    bar.addColorStop(0, "#72f4ff"); bar.addColorStop(0.55, "#c596ff"); bar.addColorStop(1, "#ffe094");
    ctx.fillStyle = bar;
    ctx.fillRect(104, 280 + Math.min(lines.length, 4) * 86 + 24, 260, 6);

    ctx.fillStyle = "#d4e8ff";
    ctx.font = "600 32px 'Microsoft YaHei UI', sans-serif";
    ctx.fillText(author + "  著", 104, 930);
    ctx.fillStyle = "rgba(176, 208, 244, 0.72)";
    ctx.font = "500 18px 'Segoe UI', 'Microsoft YaHei UI', sans-serif";
    ctx.fillText("璃鸢镜 · 星璃典藏 EPUB 工坊精制", 104, 1020);

    const blob = await new Promise((r) => c.toBlob(r, "image/png"));
    const file = new File([blob], "lumina-cover.png", { type: "image/png" });
    if (a.importAssetFiles) {
      await a.importAssetFiles([file]);
      a.status("✦ 已生成星璃典藏封面，选中后点「设为封面」即可应用");
    }
  }

  function init() {
    bindExportMenu();
    bindDocEnhancements();
    const genBtn = $("assetGenCoverBtn");
    if (genBtn) genBtn.addEventListener("click", () => generateLuminaCoverAsset().catch((e) => { const a = api(); a && a.status("生成封面失败：" + e.message, true); }));
  }

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", init);
  else init();
})();
