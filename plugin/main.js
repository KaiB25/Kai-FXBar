// Kai-FXBar panel UI.
(function () {
  "use strict";
  const { entrypoints } = require("uxp");
  const S = globalThis.KaiSearch;
  const H = globalThis.KaiHost;

  const KIND_LABEL = { vfx: "Video FX", afx: "Audio FX", vtr: "Transition" };
  const KIND_SHORT = { vfx: "V", afx: "A", vtr: "T" };
  const FILTERS = [null, "vfx", "afx", "vtr"];
  const STORE_KEY = "kai-fxbar.state.v1";
  const MAX_RESULTS = 60;

  let items = [];
  let results = [];
  let cursor = 0;
  let busy = false;
  const state = { favorites: new Set(), hidden: new Set(), recents: [], kindFilter: null, showHidden: false };

  const $ = (id) => document.getElementById(id);

  // ---------- persistence ----------
  function loadState() {
    try {
      const saved = JSON.parse(localStorage.getItem(STORE_KEY) || "{}");
      state.favorites = new Set(saved.favorites || []);
      state.hidden = new Set(saved.hidden || []);
      state.recents = Array.isArray(saved.recents) ? saved.recents.slice(0, 30) : [];
      state.kindFilter = FILTERS.includes(saved.kindFilter) ? saved.kindFilter : null;
    } catch (_) {}
  }
  function saveState() {
    try {
      localStorage.setItem(STORE_KEY, JSON.stringify({
        favorites: [...state.favorites], hidden: [...state.hidden], recents: state.recents, kindFilter: state.kindFilter
      }));
    } catch (_) {}
  }

  // ---------- rendering ----------
  function status(text, tone) {
    const el = $("status");
    el.textContent = text || "";
    el.className = "status" + (tone ? " " + tone : "");
  }

  function escapeHtml(text) {
    return String(text).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  }

  function renderTabs() {
    for (const tab of document.querySelectorAll(".tab")) {
      const value = tab.getAttribute("data-kind") || null;
      tab.classList.toggle("on", value === state.kindFilter);
    }
    $("toggle-hidden").classList.toggle("on", state.showHidden);
  }

  function refresh() {
    results = S.search(items, $("q").value, state, MAX_RESULTS);
    if (cursor >= results.length) cursor = Math.max(0, results.length - 1);
    renderList();
  }

  function renderList() {
    const list = $("list");
    if (!items.length) { list.innerHTML = '<div class="empty">Đang đọc danh sách effect…</div>'; return; }
    if (!results.length) {
      const hint = $("q").value.trim() ? "Không tìm thấy." : "Gõ tên effect / transition. Mục ★ yêu thích và dùng gần đây sẽ hiện ở đây.";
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

  // ---------- actions ----------
  function move(delta) {
    if (!results.length) return;
    cursor = (cursor + delta + results.length) % results.length;
    renderList();
  }

  function toggle(set, index) {
    const result = results[index];
    if (!result) return;
    const key = result.item.key;
    if (set.has(key)) set.delete(key); else set.add(key);
    saveState();
    refresh();
  }

  async function applyAt(index) {
    const result = results[index];
    if (!result || busy) return;
    const item = result.item;
    busy = true;
    status("Đang áp " + item.name + "…");
    try {
      const outcome = await H.apply(item);
      state.recents = [item.key, ...state.recents.filter((key) => key !== item.key)].slice(0, 30);
      saveState();
      let text;
      if (item.kind === "vtr") text = "✓ " + item.name + ": " + outcome.count + (outcome.mode === "playhead" ? " điểm cắt dưới playhead" : " đầu clip");
      else text = "✓ " + item.name + " → " + outcome.count + " clip" + (outcome.skipped ? " (bỏ qua " + outcome.skipped + " clip khác loại)" : "");
      status(text, "ok");
      $("q").value = "";
      cursor = 0;
      refresh();
    } catch (error) {
      const message = error instanceof H.UserError ? error.message : "Lỗi: " + (error && error.message || error);
      status(message, "err");
      H.log("apply FAILED", item.key, String(error && error.stack || error));
    } finally {
      busy = false;
      focusSearch();
    }
  }

  async function reloadCatalog() {
    status("Đang đọc danh sách effect từ Premiere…");
    items = await H.loadCatalog();
    const count = { vfx: 0, afx: 0, vtr: 0 };
    for (const item of items) count[item.kind]++;
    status(count.vfx + " video FX · " + count.afx + " audio FX · " + count.vtr + " transition");
    refresh();
  }

  async function diagnose() {
    status("Đang chẩn đoán…");
    const report = await H.diagnose(items);
    const sel = report.selection ? report.selection.map((s) => s.kind).join(", ") || "không có" : "-";
    status("Chẩn đoán: " + (report.host ? report.host.version : "?") + " · vùng chọn: " + sel + (report.contextError ? " · " + report.contextError : "") + " · đã ghi diagnose.json", report.contextError ? "err" : "ok");
  }

  function focusSearch() {
    const input = $("q");
    try { input.focus(); input.select(); } catch (_) {}
  }

  // ---------- events ----------
  function onKey(event) {
    const key = event.key;
    if (key === "ArrowDown") { move(1); event.preventDefault(); }
    else if (key === "ArrowUp") { move(-1); event.preventDefault(); }
    else if (key === "PageDown") { move(10); event.preventDefault(); }
    else if (key === "PageUp") { move(-10); event.preventDefault(); }
    else if (key === "Enter") { applyAt(cursor); event.preventDefault(); }
    else if (key === "Escape") { $("q").value = ""; cursor = 0; refresh(); event.preventDefault(); }
    else if (key === "Tab") {
      const next = (FILTERS.indexOf(state.kindFilter) + (event.shiftKey ? FILTERS.length - 1 : 1)) % FILTERS.length;
      state.kindFilter = FILTERS[next]; saveState(); renderTabs(); cursor = 0; refresh(); event.preventDefault();
    }
    else if (event.altKey && (key === "f" || key === "F")) { toggle(state.favorites, cursor); event.preventDefault(); }
    else if (event.altKey && (key === "h" || key === "H")) { toggle(state.hidden, cursor); event.preventDefault(); }
  }

  function onListClick(event) {
    let el = event.target;
    let action = null;
    while (el && el !== $("list")) {
      if (!action && el.getAttribute && el.getAttribute("data-act")) action = el.getAttribute("data-act");
      if (el.getAttribute && el.getAttribute("data-i") != null) break;
      el = el.parentNode;
    }
    if (!el || el === $("list")) return;
    const index = Number(el.getAttribute("data-i"));
    if (action === "fav") return toggle(state.favorites, index);
    if (action === "hide") return toggle(state.hidden, index);
    cursor = index;
    renderList();
    focusSearch();
  }

  function onListDoubleClick(event) {
    let el = event.target;
    while (el && el !== $("list") && !(el.getAttribute && el.getAttribute("data-i") != null)) el = el.parentNode;
    if (!el || el === $("list")) return;
    if (event.target.getAttribute && event.target.getAttribute("data-act")) return;
    applyAt(Number(el.getAttribute("data-i")));
  }

  function init() {
    loadState();
    renderTabs();
    $("q").addEventListener("input", () => { cursor = 0; refresh(); });
    $("q").addEventListener("keydown", onKey);
    $("list").addEventListener("click", onListClick);
    $("list").addEventListener("dblclick", onListDoubleClick);
    for (const tab of document.querySelectorAll(".tab")) {
      tab.addEventListener("click", () => {
        state.kindFilter = tab.getAttribute("data-kind") || null;
        saveState(); renderTabs(); cursor = 0; refresh(); focusSearch();
      });
    }
    $("toggle-hidden").addEventListener("click", () => { state.showHidden = !state.showHidden; renderTabs(); refresh(); focusSearch(); });
    $("reload").addEventListener("click", () => reloadCatalog().then(focusSearch));
    $("diagnose").addEventListener("click", () => diagnose().then(focusSearch));
    refresh();
    reloadCatalog().then(focusSearch).catch((error) => { status("Không đọc được danh sách: " + error, "err"); H.log("catalog FAILED", String(error)); });
  }

  entrypoints.setup({
    panels: {
      fxbar: {
        show() { setTimeout(focusSearch, 50); },
        hide() {}
      }
    }
  });

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", init);
  else init();
})();
