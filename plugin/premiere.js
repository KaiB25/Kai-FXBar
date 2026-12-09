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

  async function hasTransition(item, atStart) {
    try {
      const positions = ppro.Constants.TransitionPosition;
      return !!(await item.hasVideoTransition(atStart ? positions.START : positions.END));
    } catch (_) { return false; }
  }

  // Selected video clips -> both edges (a cut shared by two selected clips is done once).
  // Nothing selected -> the cut under the playhead on every video track that has one.
  async function transitionJobs(sequence, selected) {
    const tolerance = (await frameTicks(sequence)) / 2;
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
        if (!abutsSelected && !(await hasTransition(clip.item, true))) jobs.push({ item: clip.item, atStart: true });
        if (!(await hasTransition(clip.item, false))) jobs.push({ item: clip.item, atStart: false });
      }
      return { jobs, mode: "selection", clips: videos.length };
    }
    const playhead = ticksOf(await sequence.getPlayerPosition());
    const clipType = ppro.Constants.TrackItemType.CLIP;
    const trackCount = await sequence.getVideoTrackCount();
    for (let t = 0; t < trackCount; t++) {
      const track = await sequence.getVideoTrack(t);
      const clips = Array.from(await track.getTrackItems(clipType, false) || []).map(videoView);
      let job = null;
      for (const clip of clips) {
        const end = ticksOf(await clip.getEndTime());
        if (Math.abs(end - playhead) <= tolerance) { job = { item: clip, atStart: false }; break; }
      }
      if (!job) {
        for (const clip of clips) {
          const start = ticksOf(await clip.getStartTime());
          if (Math.abs(start - playhead) <= tolerance) { job = { item: clip, atStart: true }; break; }
        }
      }
      if (job && !(await hasTransition(job.item, job.atStart))) jobs.push(job);
    }
    return { jobs, mode: "playhead", clips: 0 };
  }

  async function applyTransition(entry) {
    const { project, sequence } = await context();
    const selected = await selectedItems(sequence);
    const plan = await transitionJobs(sequence, selected);
    if (!plan.jobs.length) {
      throw new UserError(plan.mode === "selection"
        ? "Các clip đã chọn đều có transition ở hai đầu rồi."
        : "Không có điểm cắt nào dưới playhead (hoặc đã có transition). Chọn clip hoặc đặt playhead đúng điểm cắt.");
    }
    const prepared = [];
    for (const job of plan.jobs) {
      const transition = await ppro.TransitionFactory.createVideoTransition(entry.matchName);
      if (!transition) throw new Error("Premiere không tạo được transition " + entry.name + ".");
      prepared.push({ job, transition });
    }
    commit(project, "Kai-FXBar: " + entry.name, () => prepared.map(({ job, transition }) => {
      const options = ppro.AddTransitionOptions();
      options.setApplyToStart(job.atStart);
      return job.item.createAddVideoTransitionAction(transition, options);
    }));
    log("transition", entry.name, plan.mode, "edges", prepared.length);
    return { count: prepared.length, mode: plan.mode };
  }

  async function apply(entry) {
    if (entry.kind === "vtr") return applyTransition(entry);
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
      const selected = await selectedItems(sequence);
      report.selection = [];
      for (const item of selected.slice(0, 20)) {
        const entry = { kind: await mediaKindOf(item) };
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

  root.KaiHost = { loadCatalog, apply, diagnose, log, UserError };
})(globalThis);
