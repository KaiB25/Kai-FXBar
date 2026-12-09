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
      createAddVideoTransitionAction: (tr, o) => ({ type: "transition", clip: item, atStart: o.atStart, duration: o.duration, single: o.single, tr }),
      createRemoveVideoTransitionAction: (pos) => ({ type: "remove", clip: item, pos })
    };
    return item;
  }
  const ppro = {
    Constants: { MediaType: { VIDEO, AUDIO }, TransitionPosition: { START: 1, END: 2 }, TrackItemType: { CLIP: 1 } },
    VideoFilterFactory: { getMatchNames: async () => ["AE.ADBE Gaussian Blur 2"], getDisplayNames: async () => ["Gaussian Blur"], createComponent: async (m) => ({ m }) },
    AudioFilterFactory: { getDisplayNames: async () => ["DeNoise"], createComponentByDisplayName: async (n, item) => ({ n, item }) },
    TransitionFactory: { getVideoTransitionMatchNames: async () => ["ADBE Cross Dissolve New"], createVideoTransition: async (m) => ({ m }) },
    AddTransitionOptions() { const o = { atStart: null, duration: null, single: false, setApplyToStart(v) { o.atStart = v; return o; }, setDuration(d) { o.duration = d.ticks; return o; }, setForceSingleSided(v) { o.single = v; return o; } }; return o; },
    TickTime: { createWithTicks: (ticks) => ({ ticks }) },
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
  assert.deepEqual(JSON.parse(JSON.stringify(items.map((i) => i.kind + ":" + i.name))), ["vfx:Gaussian Blur", "afx:DeNoise", "vtr:Cross Dissolve", "atr:Constant Gain", "atr:Constant Power", "atr:Exponential Fade"]);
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
  const b = world.clip("video", 0, 2 * T, 4 * T, { name: "B" });
  const w = makeWorld({ selected: [a, b] });
  // The companion reports a transition already sitting on B's end (4 s).
  const existing = [{ track: 0, start: 4 * T - 10 * FRAME, end: 4 * T + 10 * FRAME }];
  const res = await w.H.apply({ kind: "vtr", name: "Cross Dissolve", matchName: "ADBE Cross Dissolve New" }, { existing });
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

test("transition with nothing selected asks for the edit-point flow when the popup can do it", async () => {
  const world = makeWorld();
  const a = world.clip("video", 0, 0, 2 * T);
  const w = makeWorld({ selected: [], playhead: 2 * T, tracks: [[a]] });
  await assert.rejects(w.H.apply({ kind: "vtr", name: "X", matchName: "x" }, { editPoint: true }), (e) => e instanceof w.H.NeedEditPoint);
  const res = await w.C.applyKey("vtr:ADBE Cross Dissolve New", { editPoint: true }).catch((e) => e);
  assert.equal(res.ok, false);
});

test("replace swaps the default transition at the cut, keeping its duration, in one transaction", async () => {
  const world = makeWorld();
  const a = world.clip("video", 1, 0, 2 * T, { name: "A" });
  const b = world.clip("video", 1, 2 * T, 4 * T, { name: "B" });
  const c = world.clip("video", 1, 5 * T, 8 * T, { name: "C" }); // after a gap: single-sided at its start
  const w = makeWorld({ tracks: [[], [a, b, c]] });
  const spans = [
    { track: 1, start: 2 * T - 12 * FRAME, end: 2 * T + 13 * FRAME },
    { track: 1, start: 5 * T, end: 5 * T + 25 * FRAME }
  ];
  const res = await w.H.replaceTransitions({ kind: "vtr", name: "Cross Dissolve", matchName: "ADBE Cross Dissolve New" }, spans);
  assert.equal(res.mode, "editpoint");
  assert.equal(res.count, 2);
  assert.equal(w.log.labels.length, 1);
  const summary = w.log.actions.map((x) => x.type + ":" + x.clip.name + ":" + (x.type === "remove" ? x.pos : (x.atStart ? "start" : "end") + ":" + x.duration));
  assert.deepEqual([...summary], ["remove:A:2", "transition:A:end:" + 25 * FRAME, "remove:C:1", "transition:C:start:" + 25 * FRAME]);
});

test("replace keeps single-sided shapes: clip edges next to gaps and one side of a cut", async () => {
  const world = makeWorld();
  const a = world.clip("video", 0, 0, 2 * T, { name: "A" });
  const b = world.clip("video", 0, 2 * T, 4 * T, { name: "B" });        // adjacent to A
  const c = world.clip("video", 0, 6 * T, 9 * T, { name: "C" });        // gap before and after
  const w = makeWorld({ tracks: [[a, b, c]] });
  const spans = [
    { track: 0, start: 2 * T, end: 2 * T + 25 * FRAME },                // only B's in side of the A|B cut
    { track: 0, start: 6 * T, end: 6 * T + 25 * FRAME },                // C in point (gap before)
    { track: 0, start: 9 * T - 25 * FRAME, end: 9 * T },                // C out point (gap after)
    { track: 0, start: 2 * T - 12 * FRAME, end: 2 * T + 13 * FRAME }    // A|B cut, two-sided
  ];
  await w.H.replaceTransitions({ kind: "vtr", name: "X", matchName: "x" }, spans);
  const adds = w.log.actions.filter((x) => x.type === "transition").map((x) => x.clip.name + ":" + (x.atStart ? "start" : "end") + ":" + (x.single ? "single" : "double"));
  assert.deepEqual([...adds], ["B:start:single", "C:start:single", "C:end:single", "A:end:double"]);
});

test("core.browse: selection context hides the other media kind", async () => {
  const w = makeWorld();
  await w.C.start();
  const kinds = (ctx) => [...new Set(w.C.browse("", { context: ctx }).map((r) => r.item.kind))].sort().join(",");
  assert.equal(kinds("video"), "vfx,vtr");
  assert.equal(kinds("audio"), "afx,atr");
  assert.equal(kinds(""), "afx,atr,vfx,vtr");
});
