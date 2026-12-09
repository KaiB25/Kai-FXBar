"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const S = require("../plugin/search.js");

const items = [
  { key: "vfx:AE.ADBE Warp Stabilizer", kind: "vfx", name: "Warp Stabilizer" },
  { key: "vfx:AE.ADBE Gaussian Blur 2", kind: "vfx", name: "Gaussian Blur" },
  { key: "vfx:AE.ADBE Lumetri", kind: "vfx", name: "Lumetri Color" },
  { key: "vfx:AE.ADBE Volumetric Rays", kind: "vfx", name: "Volumetric Rays" },
  { key: "afx:DeNoise", kind: "afx", name: "DeNoise" },
  { key: "vtr:ADBE Cross Dissolve New", kind: "vtr", name: "Cross Dissolve" },
  { key: "vtr:ADBE Dip To Black", kind: "vtr", name: "Dip to Black" },
  { key: "vtr:FI Light Leaks", kind: "vtr", name: "Impact Light Leaks" }
];
const state = () => ({ favorites: new Set(), hidden: new Set(), recents: [] });
const top = (q, st) => (S.search(items, q, st || state())[0] || {}).item?.name;

test("first letters with spaces", () => {
  assert.equal(top("w s"), "Warp Stabilizer");
  assert.equal(top("v r"), "Volumetric Rays");
  assert.equal(top("g b"), "Gaussian Blur");
});

test("compact initials and prefixes", () => {
  assert.equal(top("gb"), "Gaussian Blur");
  assert.equal(top("lum"), "Lumetri Color");
  assert.equal(top("leak"), "Impact Light Leaks");
  assert.equal(top("dip"), "Dip to Black");
});

test("kind prefix filters", () => {
  const results = S.search(items, "t:", { ...state(), showHidden: true });
  assert.ok(results.length === 3 && results.every((r) => r.item.kind === "vtr"));
  assert.equal(top("a:de"), "DeNoise");
});

test("hidden excluded, favorites boosted, empty query shows favorites + recents", () => {
  const st = state();
  st.hidden.add("vfx:AE.ADBE Gaussian Blur 2");
  assert.notEqual(top("gb", st), "Gaussian Blur");
  const st2 = state();
  st2.favorites.add("vtr:ADBE Cross Dissolve New");
  st2.recents.push("vfx:AE.ADBE Lumetri");
  const empty = S.search(items, "", st2).map((r) => r.item.name);
  assert.deepEqual(empty, ["Cross Dissolve", "Lumetri Color"]);
});

test("no match returns nothing", () => {
  assert.equal(S.search(items, "zzzz", state()).length, 0);
});

test("prettyMatchName", () => {
  assert.equal(S.prettyMatchName("ADBE Cross Dissolve New"), "Cross Dissolve");
  assert.equal(S.prettyMatchName("AE.ADBE Iris Box"), "Iris Box");
  assert.equal(S.prettyMatchName("ADBE Dip To Black"), "Dip To Black");
});
