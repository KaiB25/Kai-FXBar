// Kai-FXBar bridge: connects to Kai-FXBar Helper (the Ctrl+Space popup) on 127.0.0.1 and serves it
// search results and apply requests. The helper is the WebSocket server; this side reconnects forever.
(function (root) {
  "use strict";
  const C = root.KaiCore;
  const H = root.KaiHost;
  const URL = "ws://127.0.0.1:47321/kai-fxbar";
  const VERSION = "0.9.0";
  
  let socket = null;
  let open = false;
  let timer = null;
  let started = false;

  function send(message) {
    if (!socket || !open) return;
    try { socket.send(JSON.stringify(message)); } catch (error) { H.log("bridge send failed", String(error)); }
  }

  function resultsFor(query, kind, showHidden, context) {
    return C.browse(query || "", { kind: kind || "", showHidden: !!showHidden, context: context || "" }).map((r) => ({
      key: r.item.key,
      name: r.item.name,
      kind: r.item.kind,
      section: r.section,
      sub: r.item.kind === "preset" ? (r.item.sub || "") : r.item.duplicate ? r.item.matchName : "",
      favorite: r.favorite,
      hidden: r.hidden
    }));
  }

  async function handle(message) {
    const id = message.id;
    if (message.type === "search") {
      try { await C.start(); } catch (_) {}
      // context "auto": work out the selection context now (popup just opened) and report it back.
      let context = message.context || "";
      if (context === "auto") context = await H.selectionContext();
      send({ type: "results", id, items: resultsFor(message.query, message.kind, message.showHidden, context), total: C.items.length, context });
    } else if (message.type === "apply") {
      const outcome = await C.applyKey(message.key, { editPoint: !!message.editPoint, existing: message.existing || null });
      send({ type: "applied", id, ok: outcome.ok, message: outcome.message, needEditPoint: !!outcome.needEditPoint });
    } else if (message.type === "replace") {
      const outcome = await C.replaceKey(message.key, message.spans);
      send({ type: "applied", id, ok: outcome.ok, message: outcome.message });
    } else if (message.type === "toggle") {
      C.toggle(message.what, message.key);
      send({ type: "toggled", id });
    } else if (message.type === "reload") {
      try { await C.reload(); } catch (_) {}
      const count = C.counts();
      send({ type: "reloaded", id, message: count.vfx + " video FX · " + count.afx + " audio FX · " + count.vtr + " transition" });
    } else if (message.type === "config") {
      if (message.presetsPath) C.setPresetsPath(message.presetsPath).catch(() => {});
      if (message.hotkey && message.hotkey !== C.hotkey) { C.hotkey = message.hotkey; C.notify({ type: "hotkey", ok: true, spec: message.hotkey }); }
      if (typeof message.colorScale === "number") H.setColorScale(message.colorScale);
    } else if (message.type === "diagnose") {
      try { await C.start(); } catch (_) {}
      const report = await H.diagnose(C.items);
      send({ type: "diagnosed", id, report });
    } else if (message.type === "debugTrack") {
      try { send({ type: "debugTrack", id, data: await H.debugTrack(Number(message.track) || 0) }); }
      catch (error) { send({ type: "debugTrack", id, error: String(error && error.stack || error) }); }
    } else if (message.type === "paramProbe") {
      try { send({ type: "paramProbe", id, data: await H.paramProbe(4) }); }
      catch (error) { send({ type: "paramProbe", id, error: String(error && error.stack || error) }); }
    } else if (message.type === "hotkeyRecorded") {
      C.notify({ type: "hotkeyRecorded", ok: !!message.ok, spec: message.spec || "", error: message.error || "" });
    } else if (message.type === "hotkeySet") {
      if (message.ok) C.hotkey = message.spec;
      C.notify({ type: "hotkey", ok: !!message.ok, spec: message.spec, error: message.error || "" });
    } else if (message.type === "tryCreate") {
      send({ type: "tryCreate", id, data: await H.tryCreate(message.names) });
    } else if (message.type === "ping") {
      send({ type: "pong", id });
    }
  }

  function schedule() {
    if (timer) return;
    timer = setTimeout(() => { timer = null; connect(); }, 3000);
  }

  function connect() {
    if (socket) return;
    try {
      socket = new WebSocket(URL);
    } catch (error) {
      socket = null;
      schedule();
      return;
    }
    socket.onopen = () => {
      open = true;
      H.log("bridge connected");
      send({ type: "hello", role: "uxp", version: VERSION });
    };
    socket.onmessage = (event) => {
      let message;
      try { message = JSON.parse(event.data); } catch (_) { return; }
      handle(message).catch((error) => H.log("bridge handle failed", String(error && error.stack || error)));
    };
    socket.onclose = () => {
      if (open) H.log("bridge disconnected");
      open = false;
      socket = null;
      schedule();
    };
    socket.onerror = () => {};
  }

  root.KaiBridge = {
    start() { if (!started) { started = true; connect(); } },
    connected() { return open; },
    // Ask Kai-FXBar Helper to use another popup shortcut; the answer comes back as a "hotkey" core event.
    // While the panel's shortcut field has focus the helper stops catching its hotkey.
    captureHotkey(on) {
      if (open) send({ type: "hotkeyCapture", on: !!on });
    },
    // Ask the helper to record the next key combination pressed in Premiere.
    recordHotkey(on) {
      if (!open) return false;
      send({ type: "recordHotkey", on: on !== false });
      return true;
    },
    setHotkey(spec) {
      if (!open) return false;
      send({ type: "setHotkey", spec: String(spec || "") });
      return true;
    }
  };
})(globalThis);
