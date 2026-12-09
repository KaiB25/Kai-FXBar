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
