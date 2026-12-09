// Kai-FXBar presets: reads Premiere's "Effect Presets and Custom Items.prfpset" (XML) into plain data.
// Pure functions (shared with the node tests); applying happens in premiere.js.
//
// File shape: BinTreeItem (folder, <Name>, <Items> -> ObjectRef...) / TreeItem (preset, <Name>, <Data> ->
// FilterPresetItem) -> FilterPreset[] (one per effect: <FilterMatchName>, <MediaType>, <Type>,
// <AnchorInPoint>/<AnchorOutPoint>, <Component> -> *FilterComponent with <Params> -> *ComponentParam).
// Param values: <StartKeyframe>time,VALUE,...</StartKeyframe>, keyframes "t,VALUE,interp,...;..." where
// VALUE is a number ("23."), bool, point "x:y" (normalised) or a 64-bit ARGB colour (16 bits per channel).
(function (root) {
  "use strict";

  const VIDEO = "228cda18-3625-4d2d-951e-348879e4ed93";
  const AUDIO = "80b8e3d5-6dca-4195-aefb-cb5f407ab009";
  const INTRINSIC = { "AE.ADBE Motion": true, "AE.ADBE Opacity": true };

  function decodeXml(text) {
    return String(text || "").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&amp;/g, "&");
  }

  function tag(body, name) {
    const match = new RegExp("<" + name + "(?:\\s[^>]*)?>([^<]*)</" + name + ">").exec(body);
    return match ? decodeXml(match[1]) : null;
  }

  function refs(body, name) {
    const out = [];
    const re = new RegExp("<" + name + " Index=\"(\\d+)\" ObjectRef=\"(\\d+)\"\\s*/>", "g");
    let match;
    while ((match = re.exec(body))) out.push({ index: Number(match[1]), ref: match[2] });
    return out.sort((a, b) => a.index - b.index);
  }

  function indexObjects(xml) {
    const map = new Map();
    const re = /<(\w+) ObjectID="(\d+)"[^>]*>([\s\S]*?)<\/\1>/g;
    let match;
    while ((match = re.exec(xml))) map.set(match[2], { tag: match[1], body: match[3] });
    return map;
  }

  // "time,VALUE,..." -> VALUE (raw string)
  function startValue(raw) {
    if (!raw) return null;
    const parts = raw.split(",");
    return parts.length > 1 ? parts[1] : null;
  }

  function parseKeyframes(raw) {
    const out = [];
    for (const chunk of String(raw || "").split(";")) {
      if (!chunk) continue;
      const f = chunk.split(",");
      if (f.length < 2) continue;
      out.push({ t: Number(f[0]), v: f[1], interp: Number(f[2] || 0) });
    }
    return out;
  }

  function parseParam(obj, index) {
    const body = obj.body;
    const arb = /StartKeyframeValue/.test(body) || /^Arb/.test(obj.tag);
    return {
      index,
      name: (tag(body, "Name") || "").trim(),
      control: Number(tag(body, "ParameterControlType") || -1),
      start: startValue(tag(body, "StartKeyframe")),
      keyframes: tag(body, "IsTimeVarying") === "true" ? parseKeyframes(tag(body, "Keyframes")) : [],
      arb
    };
  }

  function parseFilterPreset(objects, ref) {
    const preset = objects.get(ref);
    if (!preset || preset.tag !== "FilterPreset") return null;
    const body = preset.body;
    const componentRef = (/<Component ObjectRef="(\d+)"/.exec(body) || [])[1];
    const component = objects.get(componentRef);
    const params = [];
    let displayName = "";
    if (component) {
      displayName = tag(component.body, "DisplayName") || "";
      for (const p of refs(component.body, "Param")) {
        const param = objects.get(p.ref);
        if (param) params.push(parseParam(param, p.index));
      }
    }
    return {
      matchName: tag(body, "FilterMatchName") || "",
      mediaType: tag(body, "MediaType") || "",
      type: Number(tag(body, "Type") || 0),
      anchorIn: Number(tag(body, "AnchorInPoint") || 0),
      anchorOut: Number(tag(body, "AnchorOutPoint") || 0),
      displayName,
      channelType: component ? Number(tag(component.body, "ChannelType") || -1) : -1,
      description: (tag(body, "Description") || "").trim(),
      params
    };
  }

  // -> [{ name, bin, description, kind: "video"|"audio", effects: [...] }]
  function parsePresets(xml) {
    const objects = indexObjects(String(xml || ""));
    const out = [];
    const rootRef = (/<RootBin ObjectRef="(\d+)"/.exec(xml) || [])[1];
    const seen = new Set();
    (function walk(ref, path) {
      if (!ref || seen.has(ref)) return;
      seen.add(ref);
      const obj = objects.get(ref);
      if (!obj) return;
      const name = (tag(obj.body, "Name") || "").trim();
      if (obj.tag === "BinTreeItem") {
        const next = ref === rootRef ? path : path.concat(name);
        for (const item of refs(obj.body, "Item")) walk(item.ref, next);
        return;
      }
      if (obj.tag !== "TreeItem") return;
      const dataRef = (/<Data ObjectRef="(\d+)"/.exec(obj.body) || [])[1];
      const data = objects.get(dataRef);
      if (!data || data.tag !== "FilterPresetItem") return;
      const effects = refs(data.body, "FilterPreset").map((p) => parseFilterPreset(objects, p.ref)).filter(Boolean);
      if (!effects.length) return;
      const audio = effects.some((e) => e.mediaType === AUDIO);
      out.push({
        name,
        bin: path.filter((p) => p && p !== "Presets").join(" / ") || "Presets",
        description: effects.map((e) => e.description).find(Boolean) || "",
        kind: audio ? "audio" : "video",
        effects
      });
    })(rootRef, []);
    return out;
  }

  // Raw VALUE string -> { kind, value }; colour channels are 0..255.
  function parseValue(raw) {
    const text = String(raw == null ? "" : raw).trim();
    if (text === "true" || text === "false") return { kind: "bool", value: text === "true" };
    const point = /^(-?[\d.eE+-]+):(-?[\d.eE+-]+)$/.exec(text);
    if (point) return { kind: "point", x: Number(point[1]), y: Number(point[2]) };
    if (/^\d{12,}$/.test(text)) {
      const big = BigInt(text);
      const channel = (shift) => Number((big >> BigInt(shift)) & 0xFFFFn) / 256;
      return { kind: "color", a: channel(48), r: channel(32), g: channel(16), b: channel(0) };
    }
    const number = Number(text.endsWith(".") ? text.slice(0, -1) : text);
    if (text !== "" && Number.isFinite(number)) return { kind: "number", value: number };
    return { kind: "unknown", raw: text };
  }

  // Keyframe time (source ticks in the preset) -> offset from the target clip's in point.
  // type 0 = Scale (stretch over the clip), 1 = Anchor to In Point, 2 = Anchor to Out Point.
  function keyframeOffset(effect, t, clipDuration) {
    const presetDuration = effect.anchorOut - effect.anchorIn;
    if (effect.type === 1) return t - effect.anchorIn;
    if (effect.type === 2) return clipDuration - (effect.anchorOut - t);
    if (presetDuration > 0) return (t - effect.anchorIn) * (clipDuration / presetDuration);
    return t - effect.anchorIn;
  }

  // Audio presets store each effect once per channel layout (0 mono, 1 stereo, 2 5.1), one after the
  // other. Group those runs back into one effect with its variants.
  function audioEffects(preset) {
    const groups = [];
    for (const effect of preset.effects) {
      if (effect.mediaType !== AUDIO) continue;
      const last = groups[groups.length - 1];
      const sameRun = last && last.displayName === effect.displayName && !last.variants.some((v) => v.channelType === effect.channelType);
      if (sameRun) last.variants.push(effect);
      else groups.push({ displayName: effect.displayName, variants: [effect] });
    }
    return groups;
  }

  // Variant for a clip channel type (0 mono, 1 stereo, 2 5.1): exact, else stereo, else the first.
  function pickVariant(group, channelType) {
    return group.variants.find((v) => v.channelType === channelType) ||
      group.variants.find((v) => v.channelType === 1) || group.variants[0];
  }

  // "Internal Volume Stereo" / "Internal Volume Mono" / "Internal Volume 5.1" -> 1 / 0 / 2
  function channelTypeFromMatchName(matchName) {
    const text = String(matchName || "");
    if (/5.1/.test(text)) return 2;
    if (/Stereo/i.test(text)) return 1;
    if (/Mono/i.test(text)) return 0;
    return -1;
  }

  function isAudioIntrinsic(effect) {
    return /^Internal (Channel )?Volume/.test(effect.matchName) || /^(Volume|Channel Volume)$/.test(effect.displayName);
  }

  root.KaiPresets = { parsePresets, parseValue, keyframeOffset, audioEffects, pickVariant, channelTypeFromMatchName, isAudioIntrinsic, VIDEO, AUDIO, INTRINSIC };
  if (typeof module !== "undefined" && module.exports) module.exports = root.KaiPresets;
})(typeof globalThis !== "undefined" ? globalThis : this);
