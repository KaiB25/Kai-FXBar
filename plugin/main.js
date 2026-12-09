// Kai-FXBar panel UI (the popup from Kai-FXBar Helper is the main way in; the panel is for browsing,
// favourites and hidden items).
(function () {
  "use strict";
  const { entrypoints } = require("uxp");
  const C = globalThis.KaiCore;
  const H = globalThis.KaiHost;

  const KIND_LABEL = { vfx: "Video FX", afx: "Audio FX", vtr: "Transition", preset: "Preset" };
  const KIND_SHORT = { vfx: "V", afx: "A", vtr: "T", preset: "P" };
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

  function mount() {
    if (mounted || !$("q")) return;
    mounted = true;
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
    C.onChange((event) => { refresh(); if (event.type === "catalog") catalogStatus(); });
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
