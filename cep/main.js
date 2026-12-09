// Kai-FXBar Companion: headless CEP extension. Connects to Kai-FXBar Helper (127.0.0.1:47321) as
// role "cep" and answers ExtendScript reads (transition positions) the UXP API cannot provide.
(function () {
  "use strict";
  var URL = "ws://127.0.0.1:47321/kai-fxbar";
  var socket = null, timer = null;

  function evalScript(script, callback) {
    window.__adobe_cep__.evalScript(script, callback);
  }

  function hostPath() {
    var raw = String(window.__adobe_cep__.getSystemPath("extension") || "");
    raw = raw.replace(/^file:\/{2,3}/, "");
    try { raw = decodeURI(raw); } catch (e) {}
    return raw + "/host.jsx";
  }

  function send(message) {
    if (socket && socket.readyState === 1) socket.send(JSON.stringify(message));
  }

  function handle(message) {
    if (message.type === "snapshot") {
      evalScript("kaiFxbarTransitions()", function (result) {
        var data;
        try { data = JSON.parse(result); } catch (e) { data = { error: String(result) }; }
        data.type = "snapshot";
        data.id = message.id;
        send(data);
      });
    } else if (message.type === "qeProbe") {
      evalScript("kaiFxbarQeProbe()", function (result) {
        var data;
        try { data = { lists: JSON.parse(result) }; } catch (e) { data = { error: String(result) }; }
        data.type = "qeProbe"; data.id = message.id; send(data);
      });
    } else if (message.type === "jsx") {
      // Named ExtendScript functions only (kaiFxbar*); host.jsx is re-read on every call so it can be
      // updated without restarting Premiere.
      var fn = String(message.fn || "");
      if (!/^kaiFxbar[A-Za-z0-9]+$/.test(fn)) { send({ type: "jsx", id: message.id, error: "bad function" }); return; }
      var args = message.args === undefined ? "" : JSON.stringify(JSON.stringify(message.args));
      var script = "$.evalFile(new File(" + JSON.stringify(hostPath()) + "));" + fn + "(" + args + ")";
      evalScript(script, function (result) {
        var data;
        try { data = { result: JSON.parse(result) }; } catch (e) { data = { error: String(result) }; }
        data.type = "jsx"; data.id = message.id; send(data);
      });
    } else if (message.type === "ping") {
      send({ type: "pong", id: message.id });
    }
  }

  function schedule() {
    if (!timer) timer = setTimeout(function () { timer = null; connect(); }, 3000);
  }

  function connect() {
    if (socket) return;
    try { socket = new WebSocket(URL); } catch (e) { socket = null; schedule(); return; }
    socket.onopen = function () { send({ type: "hello", role: "cep", version: "0.9.0" }); };
    socket.onmessage = function (event) {
      var message;
      try { message = JSON.parse(event.data); } catch (e) { return; }
      handle(message);
    };
    socket.onclose = function () { socket = null; schedule(); };
    socket.onerror = function () {};
  }

  connect();
})();
