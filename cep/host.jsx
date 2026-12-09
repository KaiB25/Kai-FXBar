// Kai-FXBar Companion (ExtendScript): read-only helpers the UXP API lacks.
// Every video transition of the active sequence: [{track, start, end}] in ticks.
function kaiFxbarTransitions() {
    var seq = app.project ? app.project.activeSequence : null;
    if (!seq) return '{"error":"no sequence"}';
    var out = [];
    for (var t = 0; t < seq.videoTracks.numTracks; t++) {
        var track = seq.videoTracks[t];
        var list = track.transitions;
        for (var i = 0; i < list.numItems; i++) {
            var item = list[i];
            out.push('{"track":' + t + ',"start":' + item.start.ticks + ',"end":' + item.end.ticks + '}');
        }
    }
    return '{"sequence":"' + String(seq.sequenceID) + '","transitions":[' + out.join(",") + ']}';
}

// Probe: what the QE effect/transition lists expose (names, categories...).
function kaiFxbarQeProbe() {
    app.enableQE();
    var out = [];
    var lists = [["vfx", "getVideoEffectList"], ["afx", "getAudioEffectList"], ["vtr", "getVideoTransitionList"], ["atr", "getAudioTransitionList"]];
    for (var l = 0; l < lists.length; l++) {
        var kind = lists[l][0], fn = qe.project[lists[l][1]];
        var info = '"kind":"' + kind + '"';
        try {
            var list = fn.call(qe.project);
            var count = list ? (list.numItems !== undefined ? list.numItems : list.length) : -1;
            info += ',"count":' + count;
            var samples = [];
            for (var i = 0; i < Math.min(3, count); i++) {
                var item = list[i];
                if (typeof item === "string") { samples.push('"str:' + item.replace(/"/g, "'") + '"'); continue; }
                var props = [];
                try { var p = item.reflect.properties; for (var k = 0; k < p.length; k++) { var v = ""; try { v = String(item[p[k].name]); } catch (e) {} props.push(p[k].name + "=" + v.replace(/"/g, "'").substr(0, 60)); } } catch (e) { props.push("reflectErr"); }
                var methods = [];
                try { var m = item.reflect.methods; for (var j = 0; j < m.length; j++) methods.push(m[j].name); } catch (e) {}
                samples.push('"' + props.join("; ") + ' || ' + methods.join(",") + '"');
            }
            info += ',"samples":[' + samples.join(",") + ']';
        } catch (e) { info += ',"error":"' + String(e).replace(/"/g, "'") + '"'; }
        out.push("{" + info + "}");
    }
    return "[" + out.join(",") + "]";
}

// ---------------------------------------------------------------------------------------------
// Called through the companion's "jsx" message: kaiFxbarX(argsJson) -> JSON string.
// ExtendScript here has no JSON object, so these build JSON by hand and read args with eval.

function kfxParse(text) { return eval("(" + text + ")"); }

function kfxJson(value) {
    if (value === null || value === undefined) return "null";
    if (typeof value === "number") return isFinite(value) ? String(value) : "null";
    if (typeof value === "boolean") return value ? "true" : "false";
    if (typeof value === "string") return '"' + value.replace(/\\/g, "\\\\").replace(/"/g, '\\"').replace(/\r/g, "\\r").replace(/\n/g, "\\n") + '"';
    if (value instanceof Array) { var parts = []; for (var i = 0; i < value.length; i++) parts.push(kfxJson(value[i])); return "[" + parts.join(",") + "]"; }
    var fields = [];
    for (var key in value) if (value.hasOwnProperty(key)) fields.push(kfxJson(key) + ":" + kfxJson(value[key]));
    return "{" + fields.join(",") + "}";
}

function kfxTracks(seq, kind) { return kind === "a" ? seq.audioTracks : seq.videoTracks; }

// Every transition in the active sequence: [{kind:"v"|"a", track, start, end}] (ticks as numbers).
function kaiFxbarAllTransitions() {
    var seq = app.project ? app.project.activeSequence : null;
    if (!seq) return kfxJson({ error: "no sequence" });
    var out = [], kinds = ["v", "a"];
    for (var k = 0; k < 2; k++) {
        var tracks = kfxTracks(seq, kinds[k]);
        for (var t = 0; t < tracks.numTracks; t++) {
            var list = tracks[t].transitions;
            for (var i = 0; i < list.numItems; i++)
                out.push({ kind: kinds[k], track: t, start: Number(list[i].start.ticks), end: Number(list[i].end.ticks) });
        }
    }
    return kfxJson({ transitions: out });
}

// Removes transitions matching the given spans: {spans:[{kind,track,start,end}]}.
function kaiFxbarRemoveTransitions(argsJson) {
    var args = kfxParse(argsJson), seq = app.project.activeSequence, removed = 0;
    for (var s = 0; s < args.spans.length; s++) {
        var span = args.spans[s], list = kfxTracks(seq, span.kind)[span.track].transitions;
        for (var i = list.numItems - 1; i >= 0; i--) {
            var item = list[i];
            if (Math.abs(Number(item.start.ticks) - span.start) < 2 && Math.abs(Number(item.end.ticks) - span.end) < 2) {
                item.remove(false, false);
                removed++;
                break;
            }
        }
    }
    return kfxJson({ removed: removed });
}

// Selected audio clips: [{track, start, end}].
function kaiFxbarSelectedAudio() {
    var seq = app.project.activeSequence, out = [];
    if (!seq) return kfxJson({ error: "no sequence" });
    var selection = seq.getSelection();
    for (var i = 0; i < selection.length; i++) {
        var item = selection[i];
        if (String(item.mediaType) !== "Audio") continue;
        for (var t = 0; t < seq.audioTracks.numTracks; t++) {
            var clips = seq.audioTracks[t].clips, found = false;
            for (var c = 0; c < clips.numItems; c++) if (clips[c].nodeId === item.nodeId) { found = true; break; }
            if (found) { out.push({ track: t, start: Number(item.start.ticks), end: Number(item.end.ticks) }); break; }
        }
    }
    return kfxJson({ clips: out });
}

function kfxAudioTransition(name) {
    var found = null;
    try { found = qe.project.getAudioTransitionByName(name); } catch (e) {}
    if (!found) {
        try {
            var list = qe.project.getAudioTransitionList();
            var count = list.numItems !== undefined ? list.numItems : list.length;
            for (var i = 0; i < count; i++) {
                var entry = list[i];
                if ((typeof entry === "string" ? entry : entry.name) === name) { found = typeof entry === "string" ? qe.project.getAudioTransitionByName(entry) : entry; break; }
            }
        } catch (e2) {}
    }
    return found;
}

function kfxQeClip(qeTrack, startTicks) {
    for (var i = 0; i < qeTrack.numItems; i++) {
        var item = null;
        try { item = qeTrack.getItemAt(i); } catch (e) {}
        if (!item || String(item.type) !== "Clip") continue;
        try { if (Math.abs(parseFloat(item.start.ticks) - startTicks) < 2) return item; } catch (e2) {}
    }
    return null;
}

function kfxTimecode(frames, frameTicks) {
    var fps = Math.round(254016000000 / frameTicks);
    function pad(v) { return v < 10 ? "0" + v : String(v); }
    return pad(Math.floor(frames / (fps * 3600))) + ":" + pad(Math.floor(frames / (fps * 60)) % 60) + ":" + pad(Math.floor(frames / fps) % 60) + ":" + pad(frames % fps);
}

// Adds an audio transition at clip edges: {name, edges:[{track, clipStart, atStart, durationTicks, single}]}.
function kaiFxbarAddAudioTransitions(argsJson) {
    var args = kfxParse(argsJson);
    app.enableQE();
    var seq = app.project.activeSequence, qeSeq = qe.project.getActiveSequence();
    var transition = kfxAudioTransition(args.name);
    if (!transition) return kfxJson({ error: "Premiere không có audio transition '" + args.name + "'." });
    var frameTicks = Number(seq.timebase), added = 0, errors = [];
    for (var e = 0; e < args.edges.length; e++) {
        var edge = args.edges[e];
        var qeClip = kfxQeClip(qeSeq.getAudioTrackAt(edge.track), edge.clipStart);
        if (!qeClip) { errors.push("A" + (edge.track + 1) + ": không thấy clip"); continue; }
        var frames = Math.max(1, Math.round((edge.durationTicks || 254016000000) / frameTicks));
        try { qeClip.addTransition(transition, !!edge.atStart, kfxTimecode(frames, frameTicks), "0", 0.5, !!edge.single, true); added++; }
        catch (err) { errors.push(String(err)); }
    }
    return kfxJson({ added: added, errors: errors });
}

// Clip edges for audio transitions on the selected audio clips (both ends; a cut shared by two selected
// clips once; edges already covered by a transition skipped): {durationTicks}.
function kaiFxbarAudioEdgesForSelection(argsJson) {
    var args = kfxParse(argsJson || "{}");
    var seq = app.project.activeSequence, sel = kfxParse(kaiFxbarSelectedAudio()).clips || [];
    var existing = kfxParse(kaiFxbarAllTransitions()).transitions || [];
    var tol = Number(seq.timebase) / 2 + 1, edges = [];
    function covered(track, at) {
        for (var i = 0; i < existing.length; i++) if (existing[i].kind === "a" && existing[i].track === track && existing[i].start - tol <= at && existing[i].end + tol >= at) return true;
        return false;
    }
    function neighbour(track, test) {
        var clips = seq.audioTracks[track].clips;
        for (var c = 0; c < clips.numItems; c++) if (test(clips[c])) return clips[c];
        return null;
    }
    for (var s = 0; s < sel.length; s++) {
        var clip = sel[s];
        var before = neighbour(clip.track, function (c) { return Math.abs(Number(c.end.ticks) - clip.start) <= tol; });
        var after = neighbour(clip.track, function (c) { return Math.abs(Number(c.start.ticks) - clip.end) <= tol; });
        var sharedStart = false;
        for (var o = 0; o < sel.length; o++) if (o !== s && sel[o].track === clip.track && Math.abs(sel[o].end - clip.start) <= tol) sharedStart = true;
        if (!sharedStart && !covered(clip.track, clip.start)) edges.push({ track: clip.track, clipStart: clip.start, atStart: true, single: !before, durationTicks: args.durationTicks || 0 });
        if (!covered(clip.track, clip.end)) {
            if (after) edges.push({ track: clip.track, clipStart: Number(after.start.ticks), atStart: true, single: false, durationTicks: args.durationTicks || 0 });
            else edges.push({ track: clip.track, clipStart: clip.start, atStart: false, single: true, durationTicks: args.durationTicks || 0 });
        }
    }
    return kfxJson({ edges: edges, selected: sel.length });
}

// Turns new audio transition spans (Premiere's default, just added) into edges for the chosen one.
function kaiFxbarAudioEdgesForSpans(argsJson) {
    var args = kfxParse(argsJson), seq = app.project.activeSequence, tol = Number(seq.timebase) / 2 + 1, edges = [];
    for (var s = 0; s < args.spans.length; s++) {
        var span = args.spans[s], clips = seq.audioTracks[span.track].clips, edge = null;
        for (var c = 0; c < clips.numItems && !edge; c++) {
            var start = Number(clips[c].start.ticks), end = Number(clips[c].end.ticks);
            if (start > span.start + tol && start < span.end - tol) {
                for (var d = 0; d < clips.numItems; d++) if (d !== c && Math.abs(Number(clips[d].end.ticks) - start) <= tol) { edge = { track: span.track, clipStart: start, atStart: true, single: false }; break; }
            }
        }
        for (var c2 = 0; c2 < clips.numItems && !edge; c2++) {
            var st = Number(clips[c2].start.ticks), en = Number(clips[c2].end.ticks);
            if (Math.abs(st - span.start) <= tol) edge = { track: span.track, clipStart: st, atStart: true, single: true };
            else if (Math.abs(en - span.end) <= tol) edge = { track: span.track, clipStart: st, atStart: false, single: true };
        }
        if (edge) { edge.durationTicks = span.end - span.start; edges.push(edge); }
    }
    return kfxJson({ edges: edges });
}

function kaiFxbarAudioTransitionNames() {
    app.enableQE();
    var names = [];
    try {
        var list = qe.project.getAudioTransitionList();
        var count = list.numItems !== undefined ? list.numItems : list.length;
        for (var i = 0; i < count; i++) names.push(typeof list[i] === "string" ? list[i] : String(list[i].name));
    } catch (e) {}
    return kfxJson({ names: names });
}
