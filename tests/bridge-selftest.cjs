"use strict";
// Starts the helper in --selftest mode, connects like the UXP plugin does, answers one search
// with a large (>64 KB) result and checks the helper received it intact.
const { spawn } = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
const os = require("node:os");

const exe = path.join(__dirname, "..", "dist", "helper", "Kai-FXBar-Helper.exe");
const out = path.join(os.tmpdir(), "kai-fxbar-selftest.json");
try { fs.unlinkSync(out); } catch (_) {}
const child = spawn(exe, ["--selftest", out, "47399"], { stdio: "ignore" });

setTimeout(() => {
  const ws = new WebSocket("ws://127.0.0.1:47399/kai-fxbar");
  ws.onopen = () => ws.send(JSON.stringify({ type: "hello", role: "selftest", version: "test" }));
  ws.onmessage = (event) => {
    const msg = JSON.parse(event.data);
    if (msg.type !== "search") return;
    const items = [];
    for (let i = 0; i < 700; i++) items.push({ key: "vfx:k" + i, name: "Effect Ä " + i + " " + "y".repeat(80), kind: "vfx", sub: "", favorite: false, hidden: false });
    ws.send(JSON.stringify({ type: "results", id: msg.id, items, echo: msg.query }));
  };
}, 800);

child.on("exit", () => {
  const text = fs.existsSync(out) ? fs.readFileSync(out, "utf8").replace(/^﻿/, "") : "missing";
  if (text === "timeout" || text === "missing") { console.error("FAIL:", text); process.exit(1); }
  const map = JSON.parse(text);
  const ok = map.items.length === 700 && map.items[699].name.startsWith("Effect Ä 699") && map.echo.startsWith("gb ✓ xxx") && map.echo.length === 305;
  console.log(ok ? "PASS bridge round trip (" + text.length + " chars)" : "FAIL content mismatch");
  process.exit(ok ? 0 : 1);
});
