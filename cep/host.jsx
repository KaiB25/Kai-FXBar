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
