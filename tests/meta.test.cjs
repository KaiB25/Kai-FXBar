"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const S = require("../plugin/search.js");
const M = require("../plugin/meta.js");

test("parseCache reads PiPL names and folders, stripping $$$ keys and comments", () => {
  const pipl = (match, name, cat) => JSON.stringify({ mMatchName: match, mName: name, mCategory: cat });
  const text = JSON.stringify({ AEVideoPlugins: { AEModules: [{ Effects: [
    { PiPLString: pipl("AE.AE_Impact_Light_Leaks", "$$$/X/LightLeak=Light Leak#{comment}Film Impact Plugins.", "$$$/C/LB=Lights & Blurs") },
    { PiPLString: pipl("AE.ADBE Cross Dissolve New", "$$$/X/CD=Cross Dissolve (Legacy)", "$$$/C/D=Dissolve") }
  ] }] } });
  const map = M.parseCache(text);
  assert.deepEqual(map.get("AE.AE_Impact_Light_Leaks"), { name: "Light Leak", group: "Lights & Blurs" });
  assert.equal(map.get("AE.ADBE Cross Dissolve New").name, "Cross Dissolve (Legacy)");
});

test("describe falls back to native tables, audio folders and vendors", () => {
  assert.deepEqual(M.describe({ kind: "vtr", name: "Iris Square", matchName: "ADBE Iris Square" }), { name: "Iris Box", group: "Iris", alias: "Iris Square" });
  assert.equal(M.describe({ kind: "afx", name: "DeNoise", matchName: "" }).group, "Noise Reduction/Restoration");
  assert.equal(M.describe({ kind: "vfx", name: "Beauty Box", matchName: "AE.Digital Anarchy Beauty Box6" }).group, "Digital Anarchy");
  assert.equal(M.describe({ kind: "vfx", name: "Levels", matchName: "PR.ADBE Levels" }).group, "Adjust");
});

const items = [
  { key: "vfx:blur", kind: "vfx", name: "Gaussian Blur", group: "Blur & Sharpen" },
  { key: "vfx:leaks", kind: "vfx", name: "Light Leaks", group: "Lights & Glows" },
  { key: "vtr:leak", kind: "vtr", name: "Light Leak", group: "Lights & Blurs" },
  { key: "vtr:cd", kind: "vtr", name: "Cross Dissolve", group: "Dissolve" },
  { key: "vtr:old", kind: "vtr", name: "Radial Wipe", group: "Obsolete" },
  { key: "afx:dn", kind: "afx", name: "DeNoise", group: "Noise Reduction/Restoration" }
];
const state = () => ({ favorites: new Set(), hidden: new Set(), recents: [] });

test("browse puts transitions first and groups by folder", () => {
  const all = S.browse(items, "", state()).map((r) => r.section);
  assert.deepEqual([...new Set(all)], ["Transition · Dissolve", "Transition · Lights & Blurs", "Transition · Obsolete",
    "Video · Blur & Sharpen", "Video · Lights & Glows", "Audio · Noise Reduction/Restoration"]);
  const q = S.browse(items, "light leak", state()).map((r) => r.item.key);
  assert.deepEqual(q, ["vtr:leak", "vfx:leaks"]);
});

test("browse with empty query leads with favourites and recents", () => {
  const st = state();
  st.favorites.add("afx:dn");
  st.recents.push("vfx:blur");
  const top = S.browse(items, "", st).slice(0, 2).map((r) => r.section + ":" + r.item.key);
  assert.deepEqual(top, ["★ Yêu thích:afx:dn", "Dùng gần đây:vfx:blur"]);
});

test("browse drops loose fuzzy matches when real matches exist", () => {
  const res = S.browse(items, "dissolve", state()).map((r) => r.item.key);
  assert.deepEqual(res, ["vtr:cd"]);
});
