// Kai-FXBar: everything that talks to Premiere (UXP premierepro API, Pr 25.6+).
(function (root) {
  "use strict";
  const ppro = require("premierepro");
  const uxp = require("uxp");
  const TICKS_PER_SECOND = 254016000000;

  // ---------- log (memory + plugin data folder) ----------
  const logLines = [];
  let flushTimer = null;
  function log(...parts) {
    const line = new Date().toISOString().slice(11, 23) + " " + parts.map((p) => typeof p === "string" ? p : safeJson(p)).join(" ");
    logLines.push(line);
    if (logLines.length > 400) logLines.splice(0, logLines.length - 400);
    try { console.log("[Kai-FXBar]", line); } catch (_) {}
    if (!flushTimer) flushTimer = setTimeout(flushLog, 400);
  }
  function safeJson(value) {
    try { return JSON.stringify(value); } catch (_) { return String(value); }
  }
  async function writeDataFile(name, text) {
    const folder = await uxp.storage.localFileSystem.getDataFolder();
    const file = await folder.createFile(name, { overwrite: true });
    await file.write(text);
    return file.nativePath;
  }
  async function flushLog() {
    flushTimer = null;
    try { await writeDataFile("kai-fxbar.log", logLines.join("\n") + "\n"); } catch (_) {}
  }

  class UserError extends Error {}

  function guidStr(value) {
    if (value == null) return "";
    try { return String(typeof value.toString === "function" ? value.toString() : value); } catch (_) { return ""; }
  }
  function ticksOf(time) {
    if (!time) return NaN;
    if (typeof time.ticksNumber === "number") return time.ticksNumber;
    if (time.ticks != null) return Number(time.ticks);
    if (typeof time.seconds === "number") return time.seconds * TICKS_PER_SECOND;
    return NaN;
  }

  // ---------- catalog ----------
  async function loadCatalog() {
    const pretty = root.KaiSearch.prettyMatchName;
    const items = [];
    try {
      const matchNames = Array.from(await ppro.VideoFilterFactory.getMatchNames() || []);
      const displayNames = Array.from(await ppro.VideoFilterFactory.getDisplayNames() || []);
      const aligned = displayNames.length === matchNames.length;
      log("catalog video effects", matchNames.length, "display", displayNames.length);
      matchNames.forEach((matchName, i) => {
        items.push({ key: "vfx:" + matchName, kind: "vfx", name: (aligned && displayNames[i]) || pretty(matchName), matchName });
      });
    } catch (error) { log("catalog video effects FAILED", String(error)); }
    try {
      const displayNames = Array.from(await ppro.AudioFilterFactory.getDisplayNames() || []);
      log("catalog audio effects", displayNames.length);
      for (const name of displayNames) items.push({ key: "afx:" + name, kind: "afx", name, matchName: "" });
    } catch (error) { log("catalog audio effects FAILED", String(error)); }
    try {
      const matchNames = Array.from(await ppro.TransitionFactory.getVideoTransitionMatchNames() || []);
      log("catalog video transitions", matchNames.length);
      for (const matchName of matchNames) items.push({ key: "vtr:" + matchName, kind: "vtr", name: pretty(matchName), matchName, alias: matchName });
    } catch (error) { log("catalog video transitions FAILED", String(error)); }
    // Effects-panel names and folders.
    const meta = root.KaiMeta;
    if (meta) {
      try { await meta.loadCache(uxp.host && uxp.host.version, log); } catch (_) {}
      for (const item of items) {
        const info = meta.describe(item);
        item.uiName = item.name;
        item.name = info.name;
        item.group = info.group;
        if (info.alias) item.alias = info.alias;
      }
    }
    // Mark duplicated display names so the UI can show the match name next to them.
    const seen = new Map();
    for (const item of items) seen.set(item.kind + "|" + item.name, (seen.get(item.kind + "|" + item.name) || 0) + 1);
    for (const item of items) item.duplicate = seen.get(item.kind + "|" + item.name) > 1;
    return items;
  }

  // ---------- context / selection ----------
  async function context() {
    const project = await ppro.Project.getActiveProject();
    if (!project) throw new UserError("Chưa mở project nào.");
    const sequence = await project.getActiveSequence();
    if (!sequence) throw new UserError("Chưa mở sequence nào trên timeline.");
    return { project, sequence };
  }

  async function selectedItems(sequence) {
    const selection = await sequence.getSelection();
    return selection ? Array.from(await selection.getTrackItems() || []) : [];
  }

  function videoView(item) {
    if (item && typeof item.createAddVideoTransitionAction === "function") return item;
    try {
      if (ppro.VideoClipTrackItem && typeof ppro.VideoClipTrackItem.cast === "function") {
        const cast = ppro.VideoClipTrackItem.cast(item);
        if (cast) return cast;
      }
    } catch (_) {}
    return item;
  }

  // "video" | "audio" | "unknown"
  async function mediaKindOf(item) {
    try {
      const types = ppro.Constants && ppro.Constants.MediaType;
      const type = guidStr(await item.getMediaType());
      if (types && type) {
        if (type === guidStr(types.VIDEO)) return "video";
        if (type === guidStr(types.AUDIO)) return "audio";
      }
    } catch (_) {}
    // Fallback: built-in components tell them apart (Motion/Opacity vs Volume).
    try {
      const chain = await item.getComponentChain();
      const count = chain.getComponentCount();
      for (let i = 0; i < count; i++) {
        const matchName = String(await chain.getComponentAtIndex(i).getMatchName() || "");
        if (/ADBE (Motion|Opacity)|Graphic Group|ADBE Text/.test(matchName)) return "video";
        if (/^Internal |Volume|Panner/i.test(matchName)) return "audio";
      }
    } catch (_) {}
    return "unknown";
  }

  // ---------- transaction ----------
  function commit(project, label, makeActions) {
    let committed = false;
    project.lockedAccess(() => {
      const actions = makeActions();
      committed = project.executeTransaction((compound) => {
        for (const action of actions) {
          if (!action) throw new Error("Premiere không tạo được thao tác.");
          compound.addAction(action);
        }
      }, label);
    });
    if (!committed) throw new Error("Premiere không nhận thao tác (" + label + ").");
  }

  // ---------- effects ----------
  async function applyEffect(entry) {
    const { project, sequence } = await context();
    const selected = await selectedItems(sequence);
    if (!selected.length) throw new UserError("Chưa chọn clip nào trên timeline.");
    const want = entry.kind === "vfx" ? "video" : "audio";
    const targets = [];
    for (const item of selected) if (await mediaKindOf(item) === want) targets.push(item);
    if (!targets.length) throw new UserError("Vùng chọn không có clip " + (want === "video" ? "hình" : "tiếng") + " nào.");
    const prepared = [];
    for (const item of targets) {
      const chain = await item.getComponentChain();
      const component = want === "video"
        ? await ppro.VideoFilterFactory.createComponent(entry.matchName)
        : await ppro.AudioFilterFactory.createComponentByDisplayName(entry.name, item);
      if (!chain || !component) throw new Error("Premiere không tạo được effect " + entry.name + ".");
      prepared.push({ chain, component });
    }
    commit(project, "Kai-FXBar: " + entry.name, () => prepared.map((p) => p.chain.createAppendComponentAction(p.component)));
    log("effect", entry.kind, entry.name, "->", prepared.length, "clip(s), skipped", selected.length - targets.length);
    return { count: prepared.length, skipped: selected.length - targets.length };
  }

  // ---------- transitions ----------
  async function frameTicks(sequence) {
    try {
      const value = Number(await sequence.getTimebase());
      if (value > 0) return value;
    } catch (_) {}
    return TICKS_PER_SECOND / 30;
  }

  class NeedEditPoint extends Error {}

  // existing: transition spans from the CEP companion [{track,start,end}] (UXP 26.3 cannot read them).
  function edgeCovered(existing, track, at, tolerance) {
    return (existing || []).some((span) => span.track === track && at >= span.start - tolerance && at <= span.end + tolerance);
  }

  async function clipInfos(sequence, trackIndex) {
    const track = await sequence.getVideoTrack(trackIndex);
    const clips = Array.from(await track.getTrackItems(ppro.Constants.TrackItemType.CLIP, false) || []).map(videoView);
    const infos = [];
    for (const item of clips) infos.push({ item, start: ticksOf(await item.getStartTime()), end: ticksOf(await item.getEndTime()) });
    return infos;
  }

  // Selected video clips -> both edges (a cut shared by two selected clips is done once).
  // Nothing selected -> NeedEditPoint (popup: Premiere applies its default transition to the selected
  // edit point, then replaceTransitions swaps it) or, from the panel, the cut under the playhead.
  async function transitionJobs(sequence, selected, options) {
    const tolerance = (await frameTicks(sequence)) / 2;
    const existing = options.existing;
    const jobs = [];
    const videos = [];
    for (const raw of selected) {
      if (await mediaKindOf(raw) !== "video") continue;
      const item = videoView(raw);
      videos.push({ item, track: await item.getTrackIndex(), start: ticksOf(await item.getStartTime()), end: ticksOf(await item.getEndTime()) });
    }
    if (videos.length) {
      for (const clip of videos) {
        const abutsSelected = videos.some((other) => other !== clip && other.track === clip.track && Math.abs(other.end - clip.start) <= tolerance);
        if (!abutsSelected && !edgeCovered(existing, clip.track, clip.start, tolerance)) jobs.push({ item: clip.item, atStart: true });
        if (!edgeCovered(existing, clip.track, clip.end, tolerance)) jobs.push({ item: clip.item, atStart: false });
      }
      return { jobs, mode: "selection", clips: videos.length };
    }
    if (options.editPoint) throw new NeedEditPoint("edit point");
    const playhead = ticksOf(await sequence.getPlayerPosition());
    const trackCount = await sequence.getVideoTrackCount();
    for (let t = 0; t < trackCount; t++) {
      const clips = await clipInfos(sequence, t);
      let job = null;
      const left = clips.find((c) => Math.abs(c.end - playhead) <= tolerance);
      if (left) job = { item: left.item, atStart: false };
      else {
        const right = clips.find((c) => Math.abs(c.start - playhead) <= tolerance);
        if (right) job = { item: right.item, atStart: true };
      }
      if (job && !edgeCovered(existing, t, playhead, tolerance)) jobs.push(job);
    }
    return { jobs, mode: "playhead", clips: 0 };
  }

  async function makeTransitions(entry, count) {
    const list = [];
    for (let i = 0; i < count; i++) {
      const transition = await ppro.TransitionFactory.createVideoTransition(entry.matchName);
      if (!transition) throw new Error("Premiere không tạo được transition " + entry.name + ".");
      list.push(transition);
    }
    return list;
  }

  function addOptions(atStart, durationTicks, singleSided) {
    const options = ppro.AddTransitionOptions();
    options.setApplyToStart(atStart);
    if (singleSided && typeof options.setForceSingleSided === "function") options.setForceSingleSided(true);
    if (durationTicks > 0 && ppro.TickTime && typeof ppro.TickTime.createWithTicks === "function") {
      options.setDuration(ppro.TickTime.createWithTicks(String(Math.round(durationTicks))));
    }
    return options;
  }

  async function applyTransition(entry, options) {
    const { project, sequence } = await context();
    const selected = await selectedItems(sequence);
    const plan = await transitionJobs(sequence, selected, options || {});
    if (!plan.jobs.length) {
      throw new UserError(plan.mode === "selection"
        ? "Các clip đã chọn đều có transition ở hai đầu rồi."
        : "Không có điểm cắt nào dưới playhead (hoặc đã có transition). Chọn điểm cắt, chọn clip, hoặc đặt playhead đúng điểm cắt.");
    }
    const transitions = await makeTransitions(entry, plan.jobs.length);
    commit(project, "Kai-FXBar: " + entry.name, () => plan.jobs.map((job, i) =>
      job.item.createAddVideoTransitionAction(transitions[i], addOptions(job.atStart, 0))));
    log("transition", entry.name, plan.mode, "edges", plan.jobs.length);
    return { count: plan.jobs.length, mode: plan.mode };
  }

  // spans: transitions Premiere just added (default transition on the selected edit points), as read
  // by the CEP companion. Each is removed and replaced by entry, keeping its duration, in one Undo step.
  async function replaceTransitions(entry, spans) {
    const { project, sequence } = await context();
    const tolerance = (await frameTicks(sequence)) / 2;
    const positions = ppro.Constants.TransitionPosition;
    const byTrack = new Map();
    const jobs = [];
    for (const span of spans) {
      if (!byTrack.has(span.track)) byTrack.set(span.track, await clipInfos(sequence, span.track));
      const clips = byTrack.get(span.track);
      const near = (x, y) => Math.abs(x - y) <= tolerance;
      const inside = (time) => time > span.start + tolerance && time < span.end - tolerance;
      let job = null;
      // 1. A cut strictly inside the span: two-sided transition across two adjacent clips.
      const left = clips.find((c) => inside(c.end) && clips.some((d) => d !== c && near(d.start, c.end)));
      if (left) job = { item: left.item, atStart: false, cut: left.end, single: false };
      // 2. The span starts at a clip start: single-sided at that clip's in point (a clip edge next to a
      //    gap, or only the right side of a cut was selected).
      if (!job) { const c = clips.find((x) => near(x.start, span.start)); if (c) job = { item: c.item, atStart: true, cut: c.start, single: true }; }
      // 3. The span ends at a clip end: single-sided at that clip's out point.
      if (!job) { const c = clips.find((x) => near(x.end, span.end)); if (c) job = { item: c.item, atStart: false, cut: c.end, single: true }; }
      if (!job) { log("replace: no clip edge for span", span); continue; }
      job.duration = span.end - span.start;
      job.ratio = job.duration > 0 ? (job.cut - span.start) / job.duration : null;
      jobs.push(job);
    }
    if (!jobs.length) throw new UserError("Không xác định được điểm cắt của transition vừa áp.");
    const transitions = await makeTransitions(entry, jobs.length);
    commit(project, "Kai-FXBar: " + entry.name, () => {
      const actions = [];
      jobs.forEach((job, i) => {
        actions.push(job.item.createRemoveVideoTransitionAction(job.atStart ? positions.START : positions.END));
        actions.push(job.item.createAddVideoTransitionAction(transitions[i], addOptions(job.atStart, job.duration, job.single)));
      });
      return actions;
    });
    log("replace", entry.name, jobs.map((j) => ({ atStart: j.atStart, single: j.single, cut: j.cut, duration: j.duration, ratio: j.ratio })));
    return { count: jobs.length, mode: "editpoint" };
  }

  async function debugTrack(index) {
    const { sequence } = await context();
    const track = await sequence.getVideoTrack(index);
    const out = { track: index, clips: [] };
    const raw = Array.from(await track.getTrackItems(ppro.Constants.TrackItemType.CLIP, false) || []);
    for (const item of raw.slice(0, 12)) {
      const view = videoView(item);
      const info = { sameAfterCast: view === item };
      try { info.name = await item.getName(); } catch (e) { info.nameErr = String(e); }
      try { info.start = ticksOf(await item.getStartTime()); info.end = ticksOf(await item.getEndTime()); } catch (e) { info.timeErr = String(e); }
      info.has = {};
      for (const arg of [undefined, 0, 1, 2, "START", "END"]) {
        try { info.has[String(arg)] = await (arg === undefined ? view.hasVideoTransition() : view.hasVideoTransition(arg)); }
        catch (e) { info.has[String(arg)] = "ERR " + String(e && e.message || e); }
      }
      try { info.protoView = Object.getOwnPropertyNames(Object.getPrototypeOf(view)).filter((n) => /ransition/.test(n)); } catch (_) {}
      out.clips.push(info);
    }
    out.pproKeys = Object.keys(ppro).sort();
    const transitions = Array.from(await track.getTrackItems(ppro.Constants.TrackItemType.TRANSITION, false) || []);
    out.transitions = [];
    for (const item of transitions.slice(0, 4)) {
      const info = { typeofItem: typeof item, chain: [] };
      let proto = item;
      for (let depth = 0; proto && depth < 5; depth++) {
        try { info.chain.push(Object.getOwnPropertyNames(proto).slice(0, 40)); } catch (_) {}
        proto = Object.getPrototypeOf(proto);
      }
      try { info.str = String(item); } catch (_) {}
      for (const caster of ["VideoClipTrackItem", "AudioClipTrackItem", "VideoTransition", "TrackItem"]) {
        try {
          if (ppro[caster] && typeof ppro[caster].cast === "function") {
            const cast = ppro[caster].cast(item);
            const r = {};
            try { r.start = ticksOf(await cast.getStartTime()); r.end = ticksOf(await cast.getEndTime()); } catch (e) { r.err = String(e && e.message || e); }
            try { r.name = await cast.getName(); } catch (_) {}
            try { r.matchName = await cast.getMatchName(); } catch (_) {}
            info["cast_" + caster] = r;
          }
        } catch (e) { info["cast_" + caster] = "ERR " + String(e && e.message || e); }
      }
      out.transitions.push(info);
    }
    return out;
  }

  async function apply(entry, options) {
    if (entry.kind === "vtr") return applyTransition(entry, options);
    return applyEffect(entry);
  }

  // ---------- diagnostics (read only) ----------
  async function diagnose(items) {
    const report = { time: new Date().toISOString() };
    try { report.host = uxp.host && { name: uxp.host.name, version: uxp.host.version }; } catch (_) {}
    report.api = {
      VideoFilterFactory: !!ppro.VideoFilterFactory, AudioFilterFactory: !!ppro.AudioFilterFactory,
      TransitionFactory: !!ppro.TransitionFactory, AddTransitionOptions: typeof ppro.AddTransitionOptions,
      MediaType: ppro.Constants && ppro.Constants.MediaType ? { VIDEO: guidStr(ppro.Constants.MediaType.VIDEO), AUDIO: guidStr(ppro.Constants.MediaType.AUDIO) } : null,
      TransitionPosition: ppro.Constants && ppro.Constants.TransitionPosition ? { START: ppro.Constants.TransitionPosition.START, END: ppro.Constants.TransitionPosition.END } : null
    };
    report.catalog = { vfx: 0, afx: 0, vtr: 0 };
    for (const item of items || []) report.catalog[item.kind] = (report.catalog[item.kind] || 0) + 1;
    try {
      const { sequence } = await context();
      report.sequence = { name: sequence.name, timebase: await sequence.getTimebase(), playhead: ticksOf(await sequence.getPlayerPosition()) };
      const selectionObject = await sequence.getSelection();
      try {
        const proto = selectionObject && Object.getPrototypeOf(selectionObject);
        report.selectionMethods = proto ? Object.getOwnPropertyNames(proto) : [];
      } catch (_) {}
      try {
        const raw = selectionObject && typeof selectionObject.getItems === "function" ? await selectionObject.getItems() : null;
        report.rawItems = [];
        for (const item of Array.from(raw || []).slice(0, 20)) {
          const entry = {};
          try { entry.proto = Object.getOwnPropertyNames(Object.getPrototypeOf(item)).slice(0, 40); } catch (_) {}
          try { entry.type = await item.getType(); } catch (_) {}
          try { entry.name = await item.getName(); } catch (_) {}
          try { entry.matchName = await item.getMatchName(); } catch (_) {}
          try { entry.track = await item.getTrackIndex(); } catch (_) {}
          try { entry.start = ticksOf(await item.getStartTime()); entry.end = ticksOf(await item.getEndTime()); } catch (_) {}
          try { entry.mediaType = guidStr(await item.getMediaType()); } catch (_) {}
          report.rawItems.push(entry);
        }
      } catch (error) { report.rawItemsError = String(error); }
      try {
        report.transitions = [];
        const trackCount = await sequence.getVideoTrackCount();
        for (let t = 0; t < trackCount && t < 12; t++) {
          const track = await sequence.getVideoTrack(t);
          const list = Array.from(await track.getTrackItems(ppro.Constants.TrackItemType.TRANSITION, false) || []);
          const entry = { track: t, count: list.length, first: [] };
          for (const item of list.slice(0, 3)) {
            const info = {};
            try { info.proto = Object.getOwnPropertyNames(Object.getPrototypeOf(item)).slice(0, 30); } catch (_) {}
            try { info.name = await item.getName(); } catch (_) {}
            try { info.matchName = await item.getMatchName(); } catch (_) {}
            try { info.start = ticksOf(await item.getStartTime()); info.end = ticksOf(await item.getEndTime()); } catch (_) {}
            entry.first.push(info);
          }
          report.transitions.push(entry);
        }
      } catch (error) { report.transitionsError = String(error); }
      const selected = await selectedItems(sequence);
      report.selection = [];
      for (const item of selected.slice(0, 20)) {
        const entry = { kind: await mediaKindOf(item) };
        try { entry.type = await item.getType(); } catch (_) {}
        try { entry.selected = await item.getIsSelected(); } catch (_) {}
        try { entry.name = await item.getName(); } catch (_) {}
        try { entry.mediaType = guidStr(await item.getMediaType()); } catch (_) {}
        try { entry.track = await item.getTrackIndex(); } catch (_) {}
        try { entry.start = ticksOf(await item.getStartTime()); entry.end = ticksOf(await item.getEndTime()); } catch (_) {}
        report.selection.push(entry);
      }
    } catch (error) { report.contextError = String(error.message || error); }
    log("diagnose", report);
    try {
      report.logPath = await writeDataFile("diagnose.json", JSON.stringify(report, null, 2));
      await writeDataFile("catalog.json", JSON.stringify(items || [], null, 1));
    } catch (error) { report.writeError = String(error); }
    await flushLog();
    return report;
  }

  root.KaiHost = { loadCatalog, apply, diagnose, replaceTransitions, debugTrack, log, UserError, NeedEditPoint };
})(globalThis);
