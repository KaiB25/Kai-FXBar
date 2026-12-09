"use strict";
// Runs plugin/premiere.js against a fake premierepro module.
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const T = 254016000000; // ticks per second
const FRAME = T / 25;
const VIDEO = "video-guid", AUDIO = "audio-guid";

function makeWorld({ selected = [], playhead = 0, tracks = [] } = {}) {
  const log = { actions: [], labels: [] };
  const time = (ticks) => ({ ticks: String(ticks), ticksNumber: ticks, seconds: ticks / T });
  function clip(kind, track, start, end, opts = {}) {
    const chain = { comps: [], getComponentCount() { return this.comps.length; }, getComponentAtIndex(i) { return this.comps[i]; },
      createAppendComponentAction(c) { return { type: "append", clip: item, comp: c }; } };
    const item = {
      kind, name: opts.name || kind + track + "@" + start,
      getMediaType: async () => kind === "video" ? VIDEO : AUDIO,
      getTrackIndex: async () => track,
      getStartTime: async () => time(start), getEndTime: async () => time(end),
      getName: async () => item.name,
      getComponentChain: async () => chain,
      hasVideoTransition: async (pos) => !!(opts.has && opts.has[pos]),
      createAddVideoTransitionAction: (tr, o) => ({ type: "transition", clip: item, atStart: o.atStart, tr })
    };
    return item;
  }
  const ppro = {
    Constants: { MediaType: { VIDEO, AUDIO }, TransitionPosition: { START: 0, END: 1 }, TrackItemType: { CLIP: 1 } },
    VideoFilterFactory: { getMatchNames: async () => ["AE.ADBE Gaussian Blur 2"], getDisplayNames: async () => ["Gaussian Blur"], createComponent: async (m) => ({ m }) },
    AudioFilterFactory: { getDisplayNames: async () => ["DeNoise"], createComponentByDisplayName: async (n, item) => ({ n, item }) },
    TransitionFactory: { getVideoTransitionMatchNames: async () => ["ADBE Cross Dissolve New"], createVideoTransition: async (m) => ({ m }) },
    AddTransitionOptions() { const o = { atStart: null, setApplyToStart(v) { o.atStart = v; return o; } }; return o; },
    Project: { getActiveProject: async () => project }
  };
  const sequence = {
    name: "Seq",
    getSelection: async () => ({ getTrackItems: async () => selected }),
    getTimebase: async () => String(FRAME),
    getPlayerPosition: async () => time(playhead),
    getVideoTrackCount: async () => tracks.length,
    getVideoTrack: async (i) => ({ getTrackItems: () => tracks[i] })
  };
  const project = {
    getActiveSequence: async () => sequence,
    lockedAccess(cb) { cb(); },
    executeTransaction(cb, label) { log.labels.push(label); cb({ addAction(a) { log.actions.push(a); } }); return true; }
  };
  const fakeFolder = { createFile: async () => ({ write: async () => {}, nativePath: "x" }) };
  const sandbox = {
    console, setTimeout, Date, localStorage: { _m: {}, getItem(k) { return this._m[k] || null; }, setItem(k, v) { this._m[k] = String(v); } }, JSON, Math, Number, String, Array, Map, Set, Error,
    require: (name) => name === "premierepro" ? ppro : { storage: { localFileSystem: { getDataFolder: async () => fakeFolder } }, host: { name: "premierepro", version: "26.3.2" } }
  };
  sandbox.globalThis = sandbox;
  const dir = path.join(__dirname, "..", "plugin");
  vm.createContext(sandbox);
  vm.runInContext(fs.readFileSync(path.join(dir, "search.js"), "utf8"), sandbox);
  vm.runInContext(fs.readFileSync(path.join(dir, "premiere.js"), "utf8"), sandbox);
  vm.runInContext(fs.readFileSync(path.join(dir, "core.js"), "utf8"), sandbox);
  return { H: sandbox.KaiHost, C: sandbox.KaiCore, log, clip };
}

test("catalog lists video, audio, transitions", async () => {
  const { H } = makeWorld();
  const items = await H.loadCatalog();
  assert.deepEqual(JSON.parse(JSON.stringify(items.map((i) => i.kind + ":" + i.name))), ["vfx:Gaussian Blur", "afx:DeNoise", "vtr:Cross Dissolve"]);
});

test("video effect goes only to selected video clips, one transaction", async () => {
  const world = makeWorld();
  const v1 = world.clip("video", 0, 0, T), a1 = world.clip("audio", 0, 0, T), v2 = world.clip("video", 1, 0, T);
  const w = makeWorld({ selected: [v1, a1, v2] });
  const res = await w.H.apply({ kind: "vfx", name: "Gaussian Blur", matchName: "AE.ADBE Gaussian Blur 2" });
  assert.equal(res.count, 2);
  assert.equal(res.skipped, 1);
  assert.equal(w.log.labels.length, 1);
  assert.equal(w.log.actions.length, 2);
});

test("audio effect needs audio clips", async () => {
  const world = makeWorld();
  const v1 = world.clip("video", 0, 0, T);
  const w = makeWorld({ selected: [v1] });
  await assert.rejects(w.H.apply({ kind: "afx", name: "DeNoise" }), /clip tiếng/);
});

test("no selection for an effect is a user error", async () => {
  const w = makeWorld({ selected: [] });
  await assert.rejects(w.H.apply({ kind: "vfx", name: "Gaussian Blur", matchName: "x" }), /Chưa chọn clip/);
});

test("transition on selected clips: both edges, shared cut once, existing skipped", async () => {
  const world = makeWorld();
  const a = world.clip("video", 0, 0, 2 * T, { name: "A" });
  const b = world.clip("video", 0, 2 * T, 4 * T, { name: "B", has: { 1: true } }); // B already has END transition
  const w = makeWorld({ selected: [a, b] });
  const res = await w.H.apply({ kind: "vtr", name: "Cross Dissolve", matchName: "ADBE Cross Dissolve New" });
  const edges = w.log.actions.map((x) => x.clip.name + (x.atStart ? ":start" : ":end"));
  assert.deepEqual([...edges], ["A:start", "A:end"]);
  assert.equal(res.count, 2);
});

test("transition with no selection uses the cut under the playhead per track", async () => {
  const world = makeWorld();
  const a = world.clip("video", 0, 0, 2 * T, { name: "A" });
  const b = world.clip("video", 0, 2 * T, 4 * T, { name: "B" });
  const c = world.clip("video", 1, 2 * T, 3 * T, { name: "C" }); // V2 clip starting at playhead
  const d = world.clip("video", 2, 0, 5 * T, { name: "D" });     // no cut on V3
  const w = makeWorld({ selected: [], playhead: 2 * T + 3, tracks: [[a, b], [c], [d]] });
  const res = await w.H.apply({ kind: "vtr", name: "Cross Dissolve", matchName: "ADBE Cross Dissolve New" });
  assert.equal(res.mode, "playhead");
  assert.deepEqual([...w.log.actions.map((x) => x.clip.name + (x.atStart ? ":start" : ":end"))], ["A:end", "C:start"]);
});

test("transition with no cut under the playhead is a user error", async () => {
  const world = makeWorld();
  const d = world.clip("video", 0, 0, 5 * T);
  const w = makeWorld({ selected: [], playhead: T, tracks: [[d]] });
  await assert.rejects(w.H.apply({ kind: "vtr", name: "X", matchName: "x" }), /Không có điểm cắt/);
});

test("core: search, apply by key, recents and favourites persist", async () => {
  const world = makeWorld();
  const v1 = world.clip("video", 0, 0, T);
  const w = makeWorld({ selected: [v1] });
  await w.C.start();
  assert.equal(w.C.search("gb")[0].item.name, "Gaussian Blur");
  const res = await w.C.applyKey("vfx:AE.ADBE Gaussian Blur 2");
  assert.equal(res.ok, true);
  assert.match(res.message, /Gaussian Blur → 1 clip/);
  assert.equal(w.C.state.recents[0], "vfx:AE.ADBE Gaussian Blur 2");
  w.C.toggle("fav", "vtr:ADBE Cross Dissolve New");
  const empty = w.C.search("", { kind: "" }).map((r) => r.item.name);
  assert.deepEqual([...empty], ["Cross Dissolve", "Gaussian Blur"]);
  const bad = await w.C.applyKey("afx:DeNoise");
  assert.equal(bad.ok, false);
  assert.match(bad.message, /clip tiếng/);
});
