/* ============================================================================
 * 璃鸢镜 · EPUB 阅读器增强模块 (reader-enhancements.js)
 * 负责：排版工坊(字体/段距/首行缩进/双栏与滚动模式)、TOC 筛选、
 *       多色高亮与批注(导出 MD)、语音听书 TTS、自动滚屏、图片灯箱、
 *       沉浸专注模式、章节进度条、快捷键面板。
 * ============================================================================ */
(function () {
  "use strict";

  const $ = (id) => document.getElementById(id);
  const EXTRA_PREFS_KEY = "lyra_epub_extra_prefs_v2";
  const NOTES_KEY_PREFIX = "lyra_epub_notes_v2_";

  const FONT_FAMILIES = {
    default: '"Microsoft YaHei UI","Microsoft YaHei","Segoe UI",sans-serif',
    serif: '"Noto Serif SC","Source Han Serif SC","Songti SC","SimSun",Georgia,serif',
    kai: '"LXGW WenKai","Kaiti SC","KaiTi","STKaiti",serif',
    hei: '"PingFang SC","Microsoft YaHei","SimHei",sans-serif',
    fangsong: '"FangSong","STFangsong","SimSun",serif',
    mono: '"Cascadia Code","JetBrains Mono",Consolas,"Microsoft YaHei",monospace',
  };

  const LIGHT_THEMES = new Set(["parchment", "sage", "paper", "sepia", "green"]);

  let extra = {
    layoutMode: "single",
    fontFamily: "default",
    paraGap: 1.0,
    indent: true,
  };

  let notes = []; // [{ id, spineIndex, chapterTitle, quote, note, color, createdAt }]
  let toastTimer = 0;
  let ttsState = { active: false, paused: false, paragraphs: [], index: 0, rate: 1.0, voiceURI: "" };
  let autoScroll = { active: false, raf: 0, lastTime: 0, speed: 45 };
  let lbState = { scale: 1, x: 0, y: 0, dragging: false, sx: 0, sy: 0 };

  function showToast(msg, duration = 2400) {
    const el = $("toast");
    if (!el) return;
    el.textContent = msg;
    el.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { el.hidden = true; }, duration);
  }
  window.LyraToast = showToast;

  function openModal(title, bodyHtml, buttons = []) {
    $("gmTitle").textContent = title;
    $("gmBody").innerHTML = bodyHtml;
    const foot = $("gmFoot");
    foot.innerHTML = "";
    for (const b of buttons) {
      const btn = document.createElement("button");
      btn.className = b.primary ? "primary-btn sm" : "soft-btn sm";
      btn.textContent = b.label;
      btn.addEventListener("click", () => {
        const keep = b.onClick && b.onClick();
        if (keep !== false) closeModal();
      });
      foot.appendChild(btn);
    }
    if (!buttons.length) {
      const ok = document.createElement("button");
      ok.className = "primary-btn sm";
      ok.textContent = "确定";
      ok.addEventListener("click", closeModal);
      foot.appendChild(ok);
    }
    $("glassModal").hidden = false;
  }
  function closeModal() { $("glassModal").hidden = true; }
  window.LyraModal = { open: openModal, close: closeModal };

  function loadExtraPrefs() {
    try {
      const raw = localStorage.getItem(EXTRA_PREFS_KEY);
      if (raw) extra = { ...extra, ...JSON.parse(raw) };
    } catch { }
  }
  function saveExtraPrefs() {
    try { localStorage.setItem(EXTRA_PREFS_KEY, JSON.stringify(extra)); } catch { }
  }

  function applyExtraToPaginator() {
    const bridge = window.LyraEpubBridge;
    if (!bridge) return;
    const st = bridge.getState();
    const pag = st.paginator;
    if (pag) {
      pag.setExtraStyle({
        fontFamily: FONT_FAMILIES[extra.fontFamily] || FONT_FAMILIES.default,
        paraGap: Number(extra.paraGap) || 1.0,
        indent: !!extra.indent,
      });
      pag.setLayoutMode(extra.layoutMode || "single");
    }
    const pf = $("pageFrame");
    if (pf) {
      pf.classList.toggle("spread-mode", extra.layoutMode === "double");
      pf.classList.toggle("light-theme", LIGHT_THEMES.has(st.prefs.theme));
    }
    // 同步 UI 控件
    const sel = $("fontFamilySelect");
    if (sel) sel.value = extra.fontFamily || "default";
    const pr = $("paraGapRange");
    if (pr) pr.value = String(extra.paraGap);
    const pv = $("paraGapValue");
    if (pv) pv.textContent = Number(extra.paraGap).toFixed(1);
    const ind = $("indentToggle");
    if (ind) ind.checked = !!extra.indent;
    document.querySelectorAll("#layoutModeGroup button").forEach((b) => {
      b.classList.toggle("active", b.dataset.layout === extra.layoutMode);
    });
  }

  /* ---------------- 目录实时筛选 ---------------- */
  function bindTocFilter() {
    const input = $("tocFilterInput");
    if (!input) return;
    input.addEventListener("input", () => {
      const q = input.value.trim().toLowerCase();
      const items = document.querySelectorAll("#tocList .toc-item");
      for (const item of items) {
        const text = (item.textContent || "").toLowerCase();
        item.style.display = (!q || text.includes(q)) ? "" : "none";
      }
      if (q) {
        document.querySelectorAll("#tocList .toc-children").forEach((c) => { c.style.display = "block"; });
      }
    });
  }

  /* ---------------- 侧栏三标签（目录 / 书签 / 批注） ---------------- */
  function bindSidebarTabs() {
    const tabs = document.querySelectorAll(".side-tabs button");
    tabs.forEach((btn) => {
      btn.addEventListener("click", () => {
        const tab = btn.dataset.tab;
        tabs.forEach((b) => b.classList.toggle("active", b.dataset.tab === tab));
        $("tocList").classList.toggle("hidden", tab !== "toc");
        $("bookmarkList").classList.toggle("hidden", tab !== "bookmarks");
        $("notesList").classList.toggle("hidden", tab !== "notes");
        $("tocFilterWrap").hidden = tab !== "toc";
        $("notesToolbar").hidden = tab !== "notes";
        if (tab === "notes") {
          $("sideEmpty").style.display = notes.length ? "none" : "block";
          if (!notes.length) $("sideEmpty").textContent = "还没有高亮或批注。\n开启「允许划词选择」后，在正文中拖动选中文字即可添加多色高亮与批注。";
        }
      });
    });
  }

  /* ---------------- 多色高亮与批注 ---------------- */
  function notesStorageKey() {
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    return NOTES_KEY_PREFIX + ((st && st.bookId) || "default");
  }
  function loadNotes() {
    notes = [];
    try {
      const raw = localStorage.getItem(notesStorageKey());
      if (raw) {
        const parsed = JSON.parse(raw);
        if (Array.isArray(parsed)) notes = parsed;
      }
    } catch { }
    renderNotesList();
  }
  function saveNotes() {
    try { localStorage.setItem(notesStorageKey(), JSON.stringify(notes)); } catch { }
    renderNotesList();
  }
  function escapeHtml(s) {
    return String(s || "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  }

  function renderNotesList() {
    const box = $("notesList");
    const countLabel = $("notesCountLabel");
    if (countLabel) countLabel.textContent = `${notes.length} 条高亮/批注`;
    if (!box) return;
    box.innerHTML = "";
    for (const item of notes) {
      const card = document.createElement("div");
      card.className = "note-card c-" + (item.color || "cyan");
      card.innerHTML = `
        <div class="nc-chap">${escapeHtml(item.chapterTitle || "章节")}</div>
        <div class="nc-quote">“${escapeHtml(item.quote)}”</div>
        ${item.note ? `<div class="nc-note">${escapeHtml(item.note)}</div>` : ""}
        <div class="nc-foot">
          <span>${new Date(item.createdAt || Date.now()).toLocaleDateString()}</span>
          <button class="nc-del" title="删除此条批注">删除</button>
        </div>`;
      card.addEventListener("click", (ev) => {
        if (ev.target.closest(".nc-del")) return;
        window.LyraEpubBridge && window.LyraEpubBridge.navigateToSpine(item.spineIndex, {
          anchor: { quote: item.quote },
          save: true,
          reason: "note",
        });
      });
      card.querySelector(".nc-del").addEventListener("click", (ev) => {
        ev.stopPropagation();
        notes = notes.filter((n) => n.id !== item.id);
        saveNotes();
        reapplyChapterHighlights();
        showToast("已删除批注");
      });
      box.appendChild(card);
    }
    const activeTab = document.querySelector(".side-tabs button.active");
    if (activeTab && activeTab.dataset.tab === "notes") {
      $("sideEmpty").style.display = notes.length ? "none" : "block";
    }
  }

  function applyHighlightInDoc(doc, item) {
    if (!doc || !item || !item.quote) return;
    const root = doc.getElementById("lyra-content");
    if (!root) return;
    const target = item.quote.trim();
    if (target.length < 2) return;
    const walker = doc.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    let node;
    while ((node = walker.nextNode())) {
      if (node.parentElement && node.parentElement.closest("mark.lyra-user-hl")) continue;
      const idx = node.data.indexOf(target);
      if (idx >= 0) {
        try {
          const r = doc.createRange();
          r.setStart(node, idx);
          r.setEnd(node, idx + target.length);
          const mark = doc.createElement("mark");
          mark.className = "lyra-user-hl lyra-hl-" + (item.color || "cyan");
          mark.dataset.noteId = item.id;
          if (item.note) mark.title = "批注：" + item.note;
          r.surroundContents(mark);
          return;
        } catch { }
      }
    }
  }

  function reapplyChapterHighlights() {
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    if (!st || !st.paginator || !st.paginator.doc) return;
    const doc = st.paginator.doc;
    for (const m of Array.from(doc.querySelectorAll("mark.lyra-user-hl"))) {
      try { m.replaceWith(...m.childNodes); } catch { }
    }
    const chapNotes = notes.filter((n) => n.spineIndex === st.spineIndex);
    for (const item of chapNotes) applyHighlightInDoc(doc, item);
  }

  let currentSelectionText = "";
  function hideHlPopover() { const p = $("hlPopover"); if (p) p.hidden = true; }

  function bindChapterEnhancements(doc) {
    if (!doc) return;
    reapplyChapterHighlights();
    doc.addEventListener("mouseup", () => {
      setTimeout(() => {
        try {
          const sel = doc.getSelection ? doc.getSelection() : null;
          const text = sel && !sel.isCollapsed ? sel.toString().trim() : "";
          if (!text || text.length < 2) { hideHlPopover(); return; }
          currentSelectionText = text.slice(0, 260);
          const range = sel.getRangeAt(0);
          const rect = range.getBoundingClientRect();
          const pf = $("pageFrame");
          const frameRect = $("chapterFrame").getBoundingClientRect();
          const pfRect = pf.getBoundingClientRect();
          const pop = $("hlPopover");
          const left = Math.max(130, Math.min(pfRect.width - 130, (frameRect.left - pfRect.left) + rect.left + rect.width / 2));
          const top = Math.max(10, (frameRect.top - pfRect.top) + rect.top - 44);
          pop.style.left = left + "px";
          pop.style.top = top + "px";
          pop.hidden = false;
        } catch { hideHlPopover(); }
      }, 20);
    });
    doc.addEventListener("mousedown", () => hideHlPopover());
  }

  function addHighlight(color, noteText = "") {
    if (!currentSelectionText) return;
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    if (!st || !st.book) return;
    const item = {
      id: "hl-" + Date.now().toString(36) + "-" + Math.random().toString(36).slice(2, 6),
      spineIndex: st.spineIndex,
      chapterTitle: st.book.sectionTitleSync(st.spineIndex) || ("第 " + (st.spineIndex + 1) + " 章"),
      quote: currentSelectionText,
      note: noteText,
      color: color || "cyan",
      createdAt: Date.now(),
    };
    notes.unshift(item);
    saveNotes();
    reapplyChapterHighlights();
    hideHlPopover();
    try { st.paginator && st.paginator.clearSelection(); } catch { }
    showToast(noteText ? "已添加高亮与批注" : "已添加高亮划线");
  }

  function bindHighlightPopover() {
    document.querySelectorAll("#hlPopover .hl-swatch").forEach((btn) => {
      btn.addEventListener("click", () => addHighlight(btn.dataset.color, ""));
    });
    $("hlNoteBtn").addEventListener("click", () => {
      const q = currentSelectionText;
      hideHlPopover();
      openModal("✎ 添加批注笔记", `
        <div style="font-size:12px;color:#9eb6da;margin-bottom:8px;padding:8px 10px;border-left:2px solid #72f4ff;background:rgba(114,244,255,.08);border-radius:6px;">“${escapeHtml(q)}”</div>
        <label style="font-size:12px;color:#dbe9ff;">批注内容：<textarea id="gmNoteInput" rows="4" placeholder="写下你的思考或摘录感想…"></textarea></label>
      `, [
        { label: "取消" },
        {
          label: "保存批注",
          primary: true,
          onClick: () => {
            const val = ($("gmNoteInput").value || "").trim();
            addHighlight("gold", val);
          },
        },
      ]);
      setTimeout(() => { const ta = $("gmNoteInput"); if (ta) ta.focus(); }, 40);
    });
    $("hlCopyBtn").addEventListener("click", async () => {
      try { await navigator.clipboard.writeText(currentSelectionText); showToast("已复制选中文本"); }
      catch { showToast("复制失败"); }
      hideHlPopover();
    });
    $("hlSpeakBtn").addEventListener("click", () => {
      if (currentSelectionText) speakSingleText(currentSelectionText);
      hideHlPopover();
    });
    $("exportNotesBtn").addEventListener("click", exportNotesAsMarkdown);
  }

  function exportNotesAsMarkdown() {
    if (!notes.length) { showToast("当前书籍还没有批注"); return; }
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    const title = (st && st.book && st.book.title) || "EPUB 读书笔记";
    const lines = [`# 《${title}》读书高亮与批注`, "", `> 导出时间：${new Date().toLocaleString()} · 共 ${notes.length} 条`, ""];
    for (const n of notes) {
      lines.push(`## ${n.chapterTitle || "章节"}`);
      lines.push(`> ${n.quote}`);
      if (n.note) lines.push("", `**批注**：${n.note}`);
      lines.push("");
    }
    const blob = new Blob([lines.join("\n")], { type: "text/markdown;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = `${title.replace(/[\\/:*?"<>|]/g, "_")}-笔记.md`;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    showToast("已导出 Markdown 读书笔记");
  }

  /* ---------------- 语音听书 TTS & 自动滚屏 ---------------- */
  function populateVoices() {
    const sel = $("ttsVoiceSelect");
    if (!sel || !window.speechSynthesis) return;
    const voices = speechSynthesis.getVoices() || [];
    const zh = voices.filter((v) => /zh|cmn|yue/i.test(v.lang));
    const ordered = zh.concat(voices.filter((v) => !zh.includes(v))).slice(0, 24);
    sel.innerHTML = "";
    for (const v of ordered) {
      const opt = document.createElement("option");
      opt.value = v.voiceURI;
      opt.textContent = v.name.replace(/Microsoft |Online \(Natural\) - /g, "");
      sel.appendChild(opt);
    }
    if (ttsState.voiceURI) sel.value = ttsState.voiceURI;
  }

  function speakSingleText(text) {
    if (!window.speechSynthesis) { showToast("当前环境不支持语音朗读"); return; }
    speechSynthesis.cancel();
    const u = new SpeechSynthesisUtterance(text);
    u.rate = ttsState.rate;
    const voices = speechSynthesis.getVoices() || [];
    const v = voices.find((x) => x.voiceURI === ($("ttsVoiceSelect").value || ttsState.voiceURI));
    if (v) u.voice = v;
    speechSynthesis.speak(u);
    showToast("正在朗读选中内容…");
  }

  function clearTtsHighlight() {
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    const doc = st && st.paginator && st.paginator.doc;
    if (!doc) return;
    doc.querySelectorAll(".lyra-tts-active").forEach((el) => el.classList.remove("lyra-tts-active"));
  }

  function stopTts() {
    ttsState.active = false;
    ttsState.paused = false;
    if (window.speechSynthesis) try { speechSynthesis.cancel(); } catch { }
    clearTtsHighlight();
    if ($("ttsPlayPauseBtn")) $("ttsPlayPauseBtn").textContent = "▶ 朗读";
  }

  function speakCurrentParagraph() {
    if (!ttsState.active) return;
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    if (!st || !st.paginator || !st.paginator.doc) { stopTts(); return; }
    if (ttsState.index >= ttsState.paragraphs.length) {
      // 自动跳下一章续读
      if (st.book && st.spineIndex + 1 < st.book.spine.length) {
        window.LyraEpubBridge.navigateToSpine(st.spineIndex + 1, { save: true, reason: "tts" }).then(() => {
          setTimeout(() => { if (ttsState.active) startChapterTts(true); }, 350);
        });
      } else {
        stopTts();
        showToast("全书朗读完毕");
      }
      return;
    }
    clearTtsHighlight();
    const el = ttsState.paragraphs[ttsState.index];
    const text = (el.textContent || "").trim();
    if (!text) { ttsState.index++; speakCurrentParagraph(); return; }
    el.classList.add("lyra-tts-active");
    try {
      if (st.paginator._layoutMode === "scroll") el.scrollIntoView({ behavior: "smooth", block: "center" });
      else {
        const p = st.paginator.elementPage(el);
        if (Number.isFinite(p) && p !== st.paginator.pageIndex) st.paginator.goToPage(p, { animate: true });
      }
    } catch { }
    const u = new SpeechSynthesisUtterance(text);
    u.rate = ttsState.rate;
    const voices = speechSynthesis.getVoices() || [];
    const chosen = voices.find((x) => x.voiceURI === ($("ttsVoiceSelect").value || ttsState.voiceURI));
    if (chosen) u.voice = chosen;
    u.onend = () => {
      if (!ttsState.active) return;
      ttsState.index++;
      speakCurrentParagraph();
    };
    u.onerror = () => { if (ttsState.active) stopTts(); };
    speechSynthesis.speak(u);
  }

  function startChapterTts(fromTop = false) {
    if (!window.speechSynthesis) { showToast("当前环境不支持语音合成"); return; }
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    if (!st || !st.paginator || !st.paginator.content) { showToast("请先打开一本书"); return; }
    speechSynthesis.cancel();
    const nodes = Array.from(st.paginator.content.querySelectorAll("h1,h2,h3,p,li,blockquote"))
      .filter((el) => (el.textContent || "").trim().length > 0);
    if (!nodes.length) { showToast("本章没有可朗读的文字"); return; }
    ttsState.paragraphs = nodes;
    ttsState.index = 0;
    if (!fromTop && st.paginator._layoutMode !== "scroll") {
      const curPage = st.paginator.pageIndex;
      const idx = nodes.findIndex((el) => st.paginator.elementPage(el) >= curPage);
      if (idx >= 0) ttsState.index = idx;
    }
    ttsState.active = true;
    ttsState.paused = false;
    $("ttsPlayPauseBtn").textContent = "⏸ 暂停";
    speakCurrentParagraph();
  }

  function stopAutoScroll() {
    autoScroll.active = false;
    if (autoScroll.raf) cancelAnimationFrame(autoScroll.raf);
    autoScroll.raf = 0;
    if ($("autoScrollBtn")) $("autoScrollBtn").textContent = "↓ 自动滚屏";
  }

  function toggleAutoScroll() {
    if (autoScroll.active) { stopAutoScroll(); return; }
    if (extra.layoutMode !== "scroll") {
      extra.layoutMode = "scroll";
      saveExtraPrefs();
      applyExtraToPaginator();
      showToast("已自动切换为连续滚动模式");
    }
    autoScroll.active = true;
    autoScroll.lastTime = performance.now();
    $("autoScrollBtn").textContent = "⏸ 停止滚屏";
    const step = (now) => {
      if (!autoScroll.active) return;
      const dt = Math.min(0.1, (now - autoScroll.lastTime) / 1000);
      autoScroll.lastTime = now;
      const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
      const el = st && st.paginator && st.paginator.content;
      if (el) el.scrollTop += autoScroll.speed * dt;
      autoScroll.raf = requestAnimationFrame(step);
    };
    autoScroll.raf = requestAnimationFrame(step);
  }

  function bindTtsUi() {
    if (window.speechSynthesis) {
      populateVoices();
      speechSynthesis.onvoiceschanged = populateVoices;
    }
    $("ttsToggleBtn").addEventListener("click", () => {
      const dock = $("ttsDock");
      dock.hidden = !dock.hidden;
      if (!dock.hidden) populateVoices();
    });
    $("ttsCloseBtn").addEventListener("click", () => {
      stopTts();
      stopAutoScroll();
      $("ttsDock").hidden = true;
    });
    $("ttsPlayPauseBtn").addEventListener("click", () => {
      if (!ttsState.active) { startChapterTts(false); return; }
      if (ttsState.paused) {
        ttsState.paused = false;
        try { speechSynthesis.resume(); } catch { }
        $("ttsPlayPauseBtn").textContent = "⏸ 暂停";
      } else {
        ttsState.paused = true;
        try { speechSynthesis.pause(); } catch { }
        $("ttsPlayPauseBtn").textContent = "▶ 继续";
      }
    });
    $("ttsStopBtn").addEventListener("click", stopTts);
    $("ttsRateRange").addEventListener("input", () => {
      ttsState.rate = parseFloat($("ttsRateRange").value) || 1.0;
      $("ttsRateVal").textContent = ttsState.rate.toFixed(1) + "x";
    });
    $("ttsVoiceSelect").addEventListener("change", () => { ttsState.voiceURI = $("ttsVoiceSelect").value; });
    $("autoScrollBtn").addEventListener("click", toggleAutoScroll);
    $("autoScrollSpeed").addEventListener("input", () => { autoScroll.speed = parseInt($("autoScrollSpeed").value, 10) || 45; });
  }

  /* ---------------- 图片灯箱 ---------------- */
  function updateLightboxTransform() {
    $("lightboxImg").style.transform = `translate(${lbState.x}px, ${lbState.y}px) scale(${lbState.scale})`;
    $("lbZoomVal").textContent = Math.round(lbState.scale * 100) + "%";
  }
  function openLightbox(src, alt) {
    lbState = { scale: 1, x: 0, y: 0, dragging: false, sx: 0, sy: 0 };
    $("lightboxImg").src = src;
    $("lightboxCaption").textContent = alt || "插图高清预览（滚轮缩放，拖拽平移）";
    updateLightboxTransform();
    $("lightbox").hidden = false;
  }
  function bindLightbox() {
    $("lbClose").addEventListener("click", () => { $("lightbox").hidden = true; });
    $("lbReset").addEventListener("click", () => { lbState = { scale: 1, x: 0, y: 0, dragging: false, sx: 0, sy: 0 }; updateLightboxTransform(); });
    $("lbZoomIn").addEventListener("click", () => { lbState.scale = Math.min(4, lbState.scale + 0.25); updateLightboxTransform(); });
    $("lbZoomOut").addEventListener("click", () => { lbState.scale = Math.max(0.4, lbState.scale - 0.25); updateLightboxTransform(); });
    $("lightbox").addEventListener("click", (ev) => { if (ev.target === $("lightbox")) $("lightbox").hidden = true; });
    $("lightboxStage").addEventListener("wheel", (ev) => {
      ev.preventDefault();
      lbState.scale = Math.max(0.4, Math.min(4.5, lbState.scale + (ev.deltaY < 0 ? 0.18 : -0.18)));
      updateLightboxTransform();
    }, { passive: false });
    $("lightboxStage").addEventListener("pointerdown", (ev) => {
      lbState.dragging = true;
      lbState.sx = ev.clientX - lbState.x;
      lbState.sy = ev.clientY - lbState.y;
    });
    window.addEventListener("pointermove", (ev) => {
      if (!lbState.dragging) return;
      lbState.x = ev.clientX - lbState.sx;
      lbState.y = ev.clientY - lbState.sy;
      updateLightboxTransform();
    });
    window.addEventListener("pointerup", () => { lbState.dragging = false; });
  }

  /* ---------------- 沉浸专注模式 & 快捷键面板 ---------------- */
  function toggleZenMode(force) {
    const on = force !== undefined ? !!force : !document.body.classList.contains("zen-mode");
    document.body.classList.toggle("zen-mode", on);
    $("zenTopBar").hidden = !on;
    if (on) {
      $("zenTitle").textContent = $("bookTitle").textContent || "沉浸阅读";
      showToast("已进入沉浸专注模式（按 F 或 Esc 退出）", 2000);
    }
    const st = window.LyraEpubBridge && window.LyraEpubBridge.getState();
    if (st && st.paginator && st.ready) setTimeout(() => st.paginator.requestLayout({ keepAnchor: true }), 80);
  }

  function showHelpModal() {
    openModal("⌨ 璃鸢镜 EPUB 快捷键指南", `
      <div class="shortcut-grid">
        <span class="kbd">← / →</span><span>上一页 / 下一页</span>
        <span class="kbd">Ctrl + F</span><span>全文查找</span>
        <span class="kbd">Ctrl + B</span><span>添加书签</span>
        <span class="kbd">Ctrl + E</span><span>切换「阅读模式」与「EPUB 编辑工坊」</span>
        <span class="kbd">Ctrl + S</span><span>（编辑工坊）一键保存回原 EPUB</span>
        <span class="kbd">Ctrl + H</span><span>（编辑工坊）查找与替换</span>
        <span class="kbd">F</span><span>切换沉浸专注模式</span>
        <span class="kbd">T</span><span>呼出 / 收起语音听书朗读条</span>
        <span class="kbd">S</span><span>展开 / 折叠左侧目录栏</span>
        <span class="kbd">Backspace</span><span>返回跳转前的阅读位置</span>
        <span class="kbd">Esc</span><span>关闭浮窗 / 退出沉浸模式</span>
      </div>
    `);
  }

  /* ---------------- 排版工坊 UI 绑定 & 章节字数统计 ---------------- */
  function bindTypographyStudio() {
    document.querySelectorAll("#layoutModeGroup button").forEach((btn) => {
      btn.addEventListener("click", () => {
        extra.layoutMode = btn.dataset.layout;
        if (extra.layoutMode !== "scroll") stopAutoScroll();
        saveExtraPrefs();
        applyExtraToPaginator();
      });
    });
    $("fontFamilySelect").addEventListener("change", () => {
      extra.fontFamily = $("fontFamilySelect").value;
      saveExtraPrefs();
      applyExtraToPaginator();
    });
    $("paraGapRange").addEventListener("input", () => {
      extra.paraGap = parseFloat($("paraGapRange").value) || 1.0;
      saveExtraPrefs();
      applyExtraToPaginator();
    });
    $("indentToggle").addEventListener("change", () => {
      extra.indent = $("indentToggle").checked;
      saveExtraPrefs();
      applyExtraToPaginator();
    });
    document.querySelectorAll(".swatches button").forEach((b) => {
      b.addEventListener("click", () => {
        setTimeout(() => {
          const pf = $("pageFrame");
          if (pf) pf.classList.toggle("light-theme", LIGHT_THEMES.has(b.dataset.theme));
        }, 10);
      });
    });
  }

  function updateReadingStats(doc) {
    if (!doc) return;
    const text = (doc.getElementById("lyra-content")?.textContent || "").replace(/\s+/g, "");
    const chars = text.length;
    const mins = Math.max(1, Math.round(chars / 420));
    $("readStatsText").textContent = chars ? `本章约 ${chars.toLocaleString()} 字 · 预计 ${mins} 分钟` : "";
  }

  function bindScrubber() {
    const scrub = $("chapterScrub");
    if (!scrub) return;
    scrub.addEventListener("change", () => {
      const idx = parseInt(scrub.value, 10);
      if (Number.isFinite(idx) && window.LyraEpubBridge) {
        window.LyraEpubBridge.navigateToSpine(idx, { save: true, reason: "scrub" });
      }
    });
  }

  function bindGlobalHotkeys() {
    $("zenBtn").addEventListener("click", () => toggleZenMode());
    $("zenExitBtn").addEventListener("click", () => toggleZenMode(false));
    $("helpBtn").addEventListener("click", showHelpModal);
    $("gmClose").addEventListener("click", closeModal);
    $("glassModal").addEventListener("click", (ev) => { if (ev.target === $("glassModal")) closeModal(); });

    document.addEventListener("keydown", (ev) => {
      if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === "e") {
        ev.preventDefault();
        if (window.LyraEpubEditor) window.LyraEpubEditor.toggleMode();
        return;
      }
      if (document.body.classList.contains("editor-open")) return;
      const tag = ev.target && ev.target.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT" || (ev.target && ev.target.isContentEditable)) return;
      if (ev.key === "Escape") {
        if (!$("lightbox").hidden) { $("lightbox").hidden = true; return; }
        if (!$("glassModal").hidden) { closeModal(); return; }
        if (document.body.classList.contains("zen-mode")) { toggleZenMode(false); return; }
      }
      if (ev.key.toLowerCase() === "f" && !ev.ctrlKey && !ev.metaKey) { ev.preventDefault(); toggleZenMode(); }
      else if (ev.key.toLowerCase() === "t" && !ev.ctrlKey && !ev.metaKey) { ev.preventDefault(); $("ttsToggleBtn").click(); }
      else if (ev.key.toLowerCase() === "s" && !ev.ctrlKey && !ev.metaKey) { ev.preventDefault(); $("sidebarBtn").click(); }
      else if (ev.key === "?") { ev.preventDefault(); showHelpModal(); }
    });
  }

  function init() {
    loadExtraPrefs();
    bindTocFilter();
    bindSidebarTabs();
    bindHighlightPopover();
    bindTtsUi();
    bindLightbox();
    bindTypographyStudio();
    bindScrubber();
    bindGlobalHotkeys();

    const bridge = window.LyraEpubBridge;
    if (!bridge) return;
    applyExtraToPaginator();

    bridge.on("bookLoaded", ({ book }) => {
      stopTts();
      stopAutoScroll();
      loadNotes();
      applyExtraToPaginator();
      const wrap = $("chapterScrubWrap");
      const scrub = $("chapterScrub");
      if (book && book.spine && book.spine.length > 1) {
        wrap.hidden = false;
        scrub.max = String(book.spine.length - 1);
      } else {
        wrap.hidden = true;
      }
    });
    bridge.on("contentReady", ({ doc }) => {
      applyExtraToPaginator();
      bindChapterEnhancements(doc);
      updateReadingStats(doc);
    });
    bridge.on("pageChanged", ({ spineIndex, wholePercent }) => {
      const fill = $("readingRibbonFill");
      if (fill) fill.style.width = Math.max(0, Math.min(100, wholePercent || 0)).toFixed(1) + "%";
      const scrub = $("chapterScrub");
      if (scrub && document.activeElement !== scrub) scrub.value = String(spineIndex || 0);
    });
    bridge.on("imageClick", ({ src, alt }) => openLightbox(src, alt));
  }

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", init);
  else init();
})();
