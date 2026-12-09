// Kai-FXBar core: catalog, user state (favourites, hidden, recents), search and apply.
// Shared by the panel (main.js) and the popup bridge (bridge.js).
(function (root) {
  "use strict";
  const S = root.KaiSearch;
  const H = root.KaiHost;
  const STORE_KEY = "kai-fxbar.state.v1";
  const KINDS = [null, "vfx", "afx", "vtr"];

  const core = {
    items: [],
    byKey: new Map(),
    state: { favorites: new Set(), hidden: new Set(), recents: [], kindFilter: null, showHidden: false },
    listeners: new Set(),
    ready: null,
    busy: false
  };

  function emit(event) {
    for (const listener of core.listeners) {
      try { listener(event); } catch (_) {}
    }
  }

  core.notify = function (event) { emit(event); };
  core.hotkey = "";

  core.onChange = function (listener) { core.listeners.add(listener); return () => core.listeners.delete(listener); };

  core.loadState = function () {
    try {
      const saved = JSON.parse(localStorage.getItem(STORE_KEY) || "{}");
      core.state.favorites = new Set(saved.favorites || []);
      core.state.hidden = new Set(saved.hidden || []);
      core.state.recents = Array.isArray(saved.recents) ? saved.recents.slice(0, 30) : [];
      core.state.kindFilter = KINDS.includes(saved.kindFilter) ? saved.kindFilter : null;
    } catch (_) {}
  };

  core.saveState = function () {
    try {
      localStorage.setItem(STORE_KEY, JSON.stringify({
        favorites: [...core.state.favorites], hidden: [...core.state.hidden],
        recents: core.state.recents, kindFilter: core.state.kindFilter
      }));
    } catch (_) {}
  };

  core.baseItems = [];
  core.presetItems = [];
  core.presetsPath = "";

  function publish() {
    core.items = core.baseItems.concat(core.presetItems);
    core.byKey = new Map(core.items.map((item) => [item.key, item]));
    emit({ type: "catalog" });
  }

  core.reload = async function () {
    core.baseItems = await H.loadCatalog();
    if (core.presetsPath) await core.loadPresets(core.presetsPath);
    publish();
    return core.items;
  };

  // Video and audio presets from Premiere's preset file (path sent by Kai-FXBar Helper).
  core.loadPresets = async function (path) {
    try {
      const list = await H.loadPresetFile(path);
      const seen = new Map();
      core.presetItems = list.map((preset) => {
        const base = "preset:" + preset.bin + "/" + preset.name;
        const n = (seen.get(base) || 0) + 1;
        seen.set(base, n);
        const effects = preset.effects.map((e) => e.displayName || e.matchName).filter(Boolean);
        const audio = preset.kind === "audio";
        return {
          key: n > 1 ? base + "#" + n : base,
          kind: "preset",
          name: preset.name,
          group: preset.bin,
          matchName: "",
          sub: (audio ? "♪ " : "") + (preset.description || [...new Set(effects)].join(", ")),
          alias: [...new Set(effects)].join(" "),
          preset
        };
      });
    } catch (error) {
      H.log("presets FAILED", path, String(error && error.stack || error));
      core.presetItems = [];
    }
  };

  core.setPresetsPath = async function (path) {
    if (!path) return;
    core.presetsPath = path;
    await core.loadPresets(path);
    if (core.baseItems.length) publish();
  };

  core.counts = function () {
    const count = { vfx: 0, afx: 0, vtr: 0, atr: 0, preset: 0 };
    for (const item of core.items) count[item.kind] = (count[item.kind] || 0) + 1;
    return count;
  };

  // options: { kind (overrides the panel filter; "" = all), showHidden, limit }
  core.search = function (query, options) {
    const opts = options || {};
    const state = Object.assign({}, core.state);
    if (opts.kind !== undefined) state.kindFilter = opts.kind || null;
    if (opts.showHidden !== undefined) state.showHidden = !!opts.showHidden;
    return S.search(core.items, query, state, opts.limit || 60);
  };

  // Grouped list for the popup grid (see KaiSearch.browse).
  core.browse = function (query, options) {
    const opts = options || {};
    const state = Object.assign({}, core.state);
    state.kindFilter = opts.kind || null;
    state.showHidden = !!opts.showHidden;
    let items = core.items;
    // Selection context: video clips -> no audio items, audio clips -> no video items.
    if (opts.context === "video") items = items.filter((i) => i.kind !== "afx" && i.kind !== "atr" && !(i.kind === "preset" && i.preset && i.preset.kind === "audio"));
    else if (opts.context === "audio") items = items.filter((i) => i.kind !== "vfx" && i.kind !== "vtr" && !(i.kind === "preset" && i.preset && i.preset.kind !== "audio"));
    return S.browse(items, query, state, { limit: opts.limit || 600 });
  };

  core.toggle = function (what, key) {
    const set = what === "hide" ? core.state.hidden : core.state.favorites;
    if (set.has(key)) set.delete(key); else set.add(key);
    core.saveState();
    emit({ type: "state" });
  };

  core.describe = function (item, outcome) {
    if (item.kind === "preset") {
      let text = "✓ " + item.name + " → " + outcome.count + " clip";
      if (outcome.keys) text += " · " + outcome.keys + " keyframe";
      if (outcome.missing && outcome.missing.length) text += " · thiếu: " + outcome.missing.join(", ");
      if (outcome.paramSkipped) text += " · bỏ qua " + outcome.paramSkipped + " tham số";
      return text;
    }
    if (item.kind === "vtr") {
      const where = outcome.mode === "playhead" ? " điểm cắt dưới playhead" : outcome.mode === "editpoint" ? " điểm cắt đã chọn" : " đầu clip";
      return "✓ " + item.name + ": " + outcome.count + where;
    }
    return "✓ " + item.name + " → " + outcome.count + " clip" + (outcome.skipped ? " (bỏ qua " + outcome.skipped + " clip khác loại)" : "");
  };

  // Resolves to { ok, message } (or { ok:false, needEditPoint:true } for a transition with nothing selected
  // when options.editPoint is set). options: { editPoint, existing } (see KaiHost.apply).
  core.applyKey = async function (key, options) {
    return run(key, (item) => H.apply(item, options || {}));
  };

  // Swap the default transitions Premiere just added (spans from the CEP companion) for this one.
  core.replaceKey = async function (key, spans) {
    return run(key, (item) => H.replaceTransitions(item, spans || []));
  };

  async function run(key, action) {
    const item = core.byKey.get(key);
    if (!item) return { ok: false, message: "Không tìm thấy mục này trong danh sách (thử ⟳ đọc lại)." };
    if (core.busy) return { ok: false, message: "Đang áp lệnh trước, thử lại." };
    core.busy = true;
    try {
      const outcome = await action(item);
      core.state.recents = [key, ...core.state.recents.filter((k) => k !== key)].slice(0, 30);
      core.saveState();
      emit({ type: "state" });
      return { ok: true, message: core.describe(item, outcome) };
    } catch (error) {
      if (error instanceof H.NeedEditPoint) return { ok: false, needEditPoint: true, message: "" };
      H.log("apply FAILED", key, String(error && error.stack || error));
      return { ok: false, message: error instanceof H.UserError ? error.message : "Lỗi: " + (error && error.message || error) };
    } finally {
      core.busy = false;
    }
  }

  core.start = function () {
    if (!core.ready) {
      core.loadState();
      core.ready = core.reload().catch((error) => { H.log("catalog FAILED", String(error)); throw error; });
    }
    return core.ready;
  };

  root.KaiCore = core;
})(globalThis);
