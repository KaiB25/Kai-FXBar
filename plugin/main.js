// Kai-FXBar panel UI (the popup from Kai-FXBar Helper is the main way in; the panel is for browsing,
// favourites and hidden items).
(function () {
  "use strict";
  const { entrypoints } = require("uxp");
  const C = globalThis.KaiCore;
  const H = globalThis.KaiHost;

  const KIND_LABEL = { vfx: "Video FX", afx: "Audio FX", vtr: "Transition", preset: "Preset", atr: "Audio Transition" };
  const KIND_SHORT = { vfx: "V", afx: "A", vtr: "T", preset: "P", atr: "X" };
  const FILTERS = [null, "vfx", "afx", "vtr"];

  let results = [];
  let cursor = 0;
  let mounted = false;

  const $ = (id) => document.getElementById(id);

  function status(text, tone) {
    const el = $("status");
    if (!el) return;
    el.textContent = text || "";
    el.className = "status" + (tone ? " " + tone : "");
  }

  function escapeHtml(text) {
    return String(text).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  }

  function renderTabs() {
    for (const tab of document.querySelectorAll(".tab")) {
      const value = tab.getAttribute("data-kind") || null;
      tab.classList.toggle("on", value === C.state.kindFilter);
    }
    $("toggle-hidden").classList.toggle("on", C.state.showHidden);
  }

  function refresh() {
    results = C.search($("q").value);
    if (cursor >= results.length) cursor = Math.max(0, results.length - 1);
    renderList();
  }

  function renderList() {
    const list = $("list");
    if (!C.items.length) { list.innerHTML = '<div class="empty">Đang đọc danh sách effect…</div>'; return; }
    if (!results.length) {
      const hint = $("q").value.trim() ? "Không tìm thấy." : "Gõ tên effect / transition. Mục ★ yêu thích và dùng gần đây sẽ hiện ở đây. Ctrl+Space trong Premiere mở popup.";
      list.innerHTML = '<div class="empty">' + hint + "</div>";
      return;
    }
    list.innerHTML = results.map((result, index) => {
      const item = result.item;
      const sub = item.duplicate || item.kind === "vtr" ? '<span class="sub">' + escapeHtml(item.matchName) + "</span>" : "";
      return '<div class="row' + (index === cursor ? " cur" : "") + (result.hidden ? " hid" : "") + '" data-i="' + index + '">' +
        '<span class="kind k-' + item.kind + '" title="' + KIND_LABEL[item.kind] + '">' + KIND_SHORT[item.kind] + "</span>" +
        '<span class="name">' + escapeHtml(item.name) + sub + "</span>" +
        '<span class="act fav' + (result.favorite ? " on" : "") + '" data-act="fav" title="Yêu thích (Alt+F)">★</span>' +
        '<span class="act hide' + (result.hidden ? " on" : "") + '" data-act="hide" title="Ẩn khỏi kết quả (Alt+H)">⊘</span>' +
        "</div>";
    }).join("");
    const current = list.querySelector(".row.cur");
    if (current) {
      const top = current.offsetTop, bottom = top + current.offsetHeight;
      if (top < list.scrollTop) list.scrollTop = top;
      else if (bottom > list.scrollTop + list.clientHeight) list.scrollTop = bottom - list.clientHeight;
    }
  }

  function move(delta) {
    if (!results.length) return;
    cursor = (cursor + delta + results.length) % results.length;
    renderList();
  }

  function toggleAt(what, index) {
    const result = results[index];
    if (result) C.toggle(what, result.item.key);
  }

  async function applyAt(index) {
    const result = results[index];
    if (!result) return;
    status("Đang áp " + result.item.name + "…");
    const outcome = await C.applyKey(result.item.key);
    status(outcome.message, outcome.ok ? "ok" : "err");
    if (outcome.ok) { $("q").value = ""; cursor = 0; refresh(); }
    focusSearch();
  }

  function catalogStatus() {
    const count = C.counts();
    status(count.vfx + " video FX · " + count.afx + " audio FX · " + count.vtr + " transition" + (globalThis.KaiBridge && globalThis.KaiBridge.connected() ? " · popup: đã nối" : " · popup: chưa nối helper"));
  }

  async function reloadCatalog() {
    status("Đang đọc danh sách effect từ Premiere…");
    try { await C.reload(); catalogStatus(); } catch (error) { status("Không đọc được danh sách: " + error, "err"); }
  }

  async function diagnose() {
    status("Đang chẩn đoán…");
    const report = await H.diagnose(C.items);
    const sel = report.selection ? report.selection.map((s) => s.kind).join(", ") || "không có" : "-";
    status("Chẩn đoán: " + (report.host ? report.host.version : "?") + " · vùng chọn: " + sel + (report.contextError ? " · " + report.contextError : "") + " · đã ghi diagnose.json", report.contextError ? "err" : "ok");
  }

  function focusSearch() {
    const input = $("q");
    try { input.focus(); input.select(); } catch (_) {}
  }

  function onKey(event) {
    const key = event.key;
    if (key === "ArrowDown") { move(1); event.preventDefault(); }
    else if (key === "ArrowUp") { move(-1); event.preventDefault(); }
    else if (key === "PageDown") { move(10); event.preventDefault(); }
    else if (key === "PageUp") { move(-10); event.preventDefault(); }
    else if (key === "Enter") { applyAt(cursor); event.preventDefault(); }
    else if (key === "Escape") { $("q").value = ""; cursor = 0; refresh(); event.preventDefault(); }
    else if (key === "Tab") {
      const next = (FILTERS.indexOf(C.state.kindFilter) + (event.shiftKey ? FILTERS.length - 1 : 1)) % FILTERS.length;
      C.state.kindFilter = FILTERS[next]; C.saveState(); renderTabs(); cursor = 0; refresh(); event.preventDefault();
    }
    else if (event.altKey && (key === "f" || key === "F")) { toggleAt("fav", cursor); event.preventDefault(); }
    else if (event.altKey && (key === "h" || key === "H")) { toggleAt("hide", cursor); event.preventDefault(); }
  }

  function rowOf(target) {
    let el = target;
    while (el && el !== $("list") && !(el.getAttribute && el.getAttribute("data-i") != null)) el = el.parentNode;
    return el && el !== $("list") ? el : null;
  }

  function onListClick(event) {
    const row = rowOf(event.target);
    if (!row) return;
    const index = Number(row.getAttribute("data-i"));
    const action = event.target.getAttribute && event.target.getAttribute("data-act");
    if (action === "fav") return toggleAt("fav", index);
    if (action === "hide") return toggleAt("hide", index);
    cursor = index;
    renderList();
    focusSearch();
  }

  function onListDoubleClick(event) {
    const row = rowOf(event.target);
    if (!row || (event.target.getAttribute && event.target.getAttribute("data-act"))) return;
    applyAt(Number(row.getAttribute("data-i")));
  }

  // ---- popup shortcut (stored by Kai-FXBar Helper) ----
  const MODIFIER_KEYS = { Control: 1, Shift: 1, Alt: 1, Meta: 1, OS: 1 };
  function comboFrom(event) {
    const parts = [];
    if (event.ctrlKey) parts.push("Ctrl");
    if (event.altKey) parts.push("Alt");
    if (event.shiftKey) parts.push("Shift");
    if (event.metaKey) parts.push("Win");
    let key = event.key;
    const code = String(event.code || "");
    // UXP may leave key empty (or give a control character) for Ctrl/Alt combos: fall back to code.
    if (!key || key.length === 1 && key.charCodeAt(0) < 32 || key === "Unidentified") {
      if (/^Key[A-Z]$/.test(code)) key = code.slice(3);
      else if (/^Digit\d$/.test(code)) key = code.slice(5);
      else if (code === "Space") key = " ";
      else if (/^F\d{1,2}$/.test(code)) key = code;
      else if (code === "Backquote") key = "`";
    }
    if (!key || MODIFIER_KEYS[key]) return parts.join("+") + (parts.length ? "+" : "");
    let name = key === " " ? "Space" : key.length === 1 ? key.toUpperCase() : key;
    if (name === "Escape") name = "Esc";
    parts.push(name);
    return parts.join("+");
  }
  function hotkeyStatus(text, tone) {
    const el = $("hotkey-status");
    el.textContent = text;
    el.className = "hint" + (tone ? " " + tone : "");
  }
  function mountHotkey() {
    const input = $("hotkey");
    input.value = C.hotkey || "";
    input.addEventListener("keydown", (event) => {
      if (event.key === "Tab") return;
      if (event.key === "Enter" && !event.ctrlKey && !event.altKey && !event.shiftKey) { saveHotkey(); event.preventDefault(); return; }
      if (event.key === "Backspace" && !event.ctrlKey && !event.altKey) { input.value = ""; event.preventDefault(); return; }
      input.value = comboFrom(event);
      event.preventDefault();
      event.stopPropagation();
    });
    input.addEventListener("focus", () => { if (globalThis.KaiBridge) globalThis.KaiBridge.captureHotkey(true); });
    input.addEventListener("blur", () => { if (globalThis.KaiBridge) globalThis.KaiBridge.captureHotkey(false); });
    $("hotkey-save").addEventListener("click", saveHotkey);
  }
  function saveHotkey() {
    const spec = $("hotkey").value.trim();
    if (!spec || spec.endsWith("+")) { hotkeyStatus("Tổ hợp chưa đủ: cần thêm phím chính (vd Space, F, F9).", "err"); return; }
    if (!globalThis.KaiBridge || !globalThis.KaiBridge.setHotkey(spec)) { hotkeyStatus("Chưa nối được Kai-FXBar Helper.", "err"); return; }
    hotkeyStatus("Đang lưu " + spec + "…");
  }

  function mount() {
    if (mounted || !$("q")) return;
    mounted = true;
    mountHotkey();
    renderTabs();
    $("q").addEventListener("input", () => { cursor = 0; refresh(); });
    $("q").addEventListener("keydown", onKey);
    $("list").addEventListener("click", onListClick);
    $("list").addEventListener("dblclick", onListDoubleClick);
    for (const tab of document.querySelectorAll(".tab")) {
      tab.addEventListener("click", () => {
        C.state.kindFilter = tab.getAttribute("data-kind") || null;
        C.saveState(); renderTabs(); cursor = 0; refresh(); focusSearch();
      });
    }
    $("toggle-hidden").addEventListener("click", () => { C.state.showHidden = !C.state.showHidden; renderTabs(); refresh(); focusSearch(); });
    $("reload").addEventListener("click", () => reloadCatalog().then(focusSearch));
    $("diagnose").addEventListener("click", () => diagnose().then(focusSearch));
    C.onChange((event) => {
      if (event.type === "hotkey") {
        if (document.activeElement !== $("hotkey") || event.ok) $("hotkey").value = C.hotkey || "";
        if (event.error) hotkeyStatus(event.error, "err");
        else if (event.ok) hotkeyStatus("Phím mở popup: " + event.spec + " (chỉ khi Premiere đang được chọn).", "ok");
        return;
      }
      refresh();
      if (event.type === "catalog") catalogStatus();
    });
    refresh();
    if (C.items.length) catalogStatus();
  }

  function boot() {
    C.start().catch(() => {});
    if (globalThis.KaiBridge) globalThis.KaiBridge.start();
    mount();
  }

  entrypoints.setup({
    plugin: {
      create() { boot(); }
    },
    panels: {
      fxbar: {
        show() { mount(); setTimeout(focusSearch, 50); },
        hide() {}
      }
    }
  });

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot);
  else boot();
})();
