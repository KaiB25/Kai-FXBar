// Kai-FXBar meta: Effects-panel names and folders for each catalog entry.
// Source 1: Premiere's own plugin cache (<install>/txt/KnownPluginCache.txt): PiPL mName / mCategory per
//           match name, the same strings the Effects panel shows.
// Source 2: fallback tables below for Premiere-native transitions/effects and audio effects, which are not
//           in that cache, and vendor guesses for third-party plugins.
(function (root) {
  "use strict";

  function clean(text) {
    return String(text || "").replace(/^\$\$\$[^=]*=/, "").replace(/#\{comment\}.*$/, "").trim();
  }

  // PiPLString values are JSON strings inside the cache JSON.
  function parseCache(text) {
    const map = new Map();
    let data;
    try { data = JSON.parse(text); } catch (_) { return map; }
    (function walk(node) {
      if (Array.isArray(node)) { node.forEach(walk); return; }
      if (!node || typeof node !== "object") return;
      for (const key of Object.keys(node)) {
        const value = node[key];
        if (key === "PiPLString" && typeof value === "string") {
          try {
            const pipl = JSON.parse(value);
            if (pipl.mMatchName && !map.has(pipl.mMatchName)) map.set(pipl.mMatchName, { name: clean(pipl.mName), group: clean(pipl.mCategory) });
          } catch (_) {}
        } else walk(value);
      }
    })(data);
    return map;
  }

  // Premiere-native transitions (not in the AE plugin cache): match name -> [panel name, folder].
  const NATIVE_TRANSITIONS = {
    "ADBE Additive Dissolve": ["Additive Dissolve", "Dissolve"],
    "ADBE Film Dissolve": ["Film Dissolve", "Dissolve"],
    "ADBE Cross Zoom": ["Cross Zoom", "Zoom"],
    "ADBE Iris Cross": ["Iris Cross", "Iris"],
    "ADBE Iris Diamond": ["Iris Diamond", "Iris"],
    "ADBE Iris Round": ["Iris Round", "Iris"],
    "ADBE Iris Square": ["Iris Box", "Iris"],
    "ADBE Page Turn": ["Page Turn", "Page Peel"],
    "ADBE Push": ["Push", "Slide"],
    "ADBE Slide": ["Slide", "Slide"],
    "ADBE Band Slide": ["Band Slide", "Slide"],
    "ADBE Band Wipe": ["Band Wipe", "Wipe"],
    "ADBE CheckerBoard": ["Checker Board", "Wipe"],
    "ADBE Checker Wipe": ["Checker Wipe", "Wipe"],
    "ADBE Paint Splatter": ["Paint Splatter", "Wipe"],
    "ADBE Pinwheel": ["Pinwheel", "Wipe"],
    "ADBE Random Blocks": ["Random Blocks", "Wipe"],
    "ADBE Random Wipe": ["Random Wipe", "Wipe"],
    "ADBE Spiral Boxes": ["Spiral Boxes", "Wipe"],
    "ADBE Venetian Blinds": ["Venetian Blinds", "Wipe"],
    "ADBE Wedge Wipe": ["Wedge Wipe", "Wipe"],
    "ADBE Wipe": ["Wipe", "Wipe"],
    "ADBE Zig-Zag Blocks": ["Zig-Zag Blocks", "Wipe"]
  };

  // Premiere-native video effects (PR.ADBE ...) and other built-ins missing from the cache.
  const NATIVE_EFFECTS = {
    "PR.ADBE Color Replace": ["Color Replace", "Image Control"],
    "PR.ADBE Color Pass": ["Color Pass", "Image Control"],
    "PR.ADBE Gamma Correction": ["Gamma Correction", "Image Control"],
    "PR.ADBE Extract": ["Extract", "Adjust"],
    "PR.ADBE Levels": ["Levels", "Adjust"],
    "PR.ADBE Lens Distortion": ["Lens Distortion", "Distort"],
    "AE.ADBE PPro Metadata": ["Metadata & Timecode Burn-in", "Video"]
  };

  const AUDIO_GROUPS = [
    ["Amplitude and Compression", ["Amplify", "Channel Mixer", "DeEsser", "Dynamics", "Dynamics Processing", "Hard Limiter", "Multiband Compressor", "Single-band Compressor", "Tube-modeled Compressor", "Balance", "Bass", "Treble", "Volume", "Channel Volume", "Mute", "Invert", "Swap Channels", "Fill Left with Right", "Fill Right with Left"]],
    ["Delay and Echo", ["Analog Delay", "Delay", "Multitap Delay"]],
    ["Filter and EQ", ["FFT Filter", "Graphic Equalizer (10 Bands)", "Graphic Equalizer (20 Bands)", "Graphic Equalizer (30 Bands)", "Notch Filter", "Parametric Equalizer", "Scientific Filter", "Simple Notch Filter", "Simple Parametric EQ", "Bandpass", "Highpass", "Lowpass"]],
    ["Modulation", ["Chorus/Flanger", "Flanger", "Phaser"]],
    ["Noise Reduction/Restoration", ["Adaptive Noise Reduction", "Automatic Click Remover", "DeHummer", "DeNoise", "DeReverb"]],
    ["Reverb", ["Convolution Reverb", "Studio Reverb", "Surround Reverb"]],
    ["Special", ["Distortion", "GuitarSuite", "Loudness Meter", "Loudness Radar", "Mastering", "Vocal Enhancer"]],
    ["Stereo Imagery", ["Stereo Expander", "Binauralizer - Ambisonics", "Panner - Ambisonics"]],
    ["Time and Pitch", ["Pitch Shifter"]]
  ];
  const AUDIO_GROUP_OF = new Map();
  for (const [group, names] of AUDIO_GROUPS) for (const name of names) AUDIO_GROUP_OF.set(name, group);

  // Third-party plugins without cache data: folder = vendor.
  const VENDORS = [
    [/^AE\.Digital Anarchy/i, "Digital Anarchy"],
    [/mocha/i, "Boris FX Mocha"],
    [/^AE\.BCC|Continuum/i, "BCC"],
    [/^AE\.S_|Sapphire/i, "Sapphire"],
    [/^AE\.(Red ?Giant|Universe)|^AE\.Uni\./i, "Red Giant Universe"],
    [/Impact/i, "Film Impact"]
  ];

  let cache = null;

  // Reads <Premiere install>/txt/KnownPluginCache.txt. hostVersion "26.3.2" -> "Adobe Premiere Pro 2026".
  async function loadCache(hostVersion, log) {
    if (cache) return cache;
    cache = new Map();
    const major = parseInt(String(hostVersion || "26"), 10) || 26;
    const year = major >= 20 ? 2000 + major : 2026;
    const path = "C:/Program Files/Adobe/Adobe Premiere Pro " + year + "/txt/KnownPluginCache.txt";
    try {
      const fs = require("fs");
      const text = fs.readFileSync("file:/" + path, { encoding: "utf-8" });
      cache = parseCache(text);
    } catch (error) {
      try {
        const { localFileSystem } = require("uxp").storage;
        const entry = await localFileSystem.getEntryWithUrl("file:/" + path);
        cache = parseCache(await entry.read());
      } catch (error2) {
        if (log) log("meta: cannot read plugin cache", String(error), String(error2));
      }
    }
    if (log) log("meta: plugin cache entries", cache.size);
    return cache;
  }

  // item: { kind, name, matchName } -> { name, group, alias }
  function describe(item) {
    const fromCache = cache && item.matchName ? cache.get(item.matchName) : null;
    let name = item.name, group = "";
    if (item.kind === "afx") {
      group = AUDIO_GROUP_OF.get(item.name) || "Audio Effects";
    } else if (fromCache && fromCache.name) {
      name = fromCache.name;
      group = fromCache.group;
    } else {
      const bare = String(item.matchName || "").replace(/^(AE|PR)\.(?=ADBE )/, "");
      const table = item.kind === "vtr" ? NATIVE_TRANSITIONS : NATIVE_EFFECTS;
      const known = table[item.matchName] || table[bare];
      if (known) { name = known[0]; group = known[1]; }
      else {
        const vendor = VENDORS.find(([pattern]) => pattern.test(item.matchName || ""));
        group = vendor ? vendor[1] : (item.kind === "vtr" ? "Transition khác" : "Effect khác");
      }
    }
    const alias = name !== item.name ? item.name : (item.alias || "");
    return { name, group: group || "Khác", alias };
  }

  // Video effects Premiere knows (plugin cache) that the UXP factory does not list. Transition-only
  // folders and internal components are left out; callers still check createComponent works.
  const TRANSITION_FOLDERS = /^(Dissolve|Wipe|Slide|Iris|Page Peel|Zoom|Lights & Blurs|Transformers|Animation|Grunge & Distort|Smart Tools|Text|Transition)$/;
  const INTERNAL = /SourceSettings|^AE.ADBE (Shape|Text|Graphic|Motion|Opacity|AEMask)/;
  function unlistedEffects(listed) {
    const out = [];
    if (!cache) return out;
    for (const [matchName, info] of cache) {
      if (listed.has(matchName) || INTERNAL.test(matchName)) continue;
      if (!info.group || TRANSITION_FOLDERS.test(info.group) || /Importer/.test(info.group)) continue;
      out.push({ matchName, name: info.name, group: info.group });
    }
    return out;
  }

  root.KaiMeta = { loadCache, describe, parseCache, clean, unlistedEffects };
  if (typeof module !== "undefined" && module.exports) module.exports = root.KaiMeta;
})(typeof globalThis !== "undefined" ? globalThis : this);
