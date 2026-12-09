"use strict";
// Dev tool: stands in for Kai-FXBar Helper on 127.0.0.1:47321 (stop the helper first), waits for the
// plugin inside Premiere to connect, sends one request and prints the reply.
// Usage: node scripts/probe.cjs diagnose | search "<query>" | apply "<key>"
const net = require("node:net");
const crypto = require("node:crypto");

const [type = "diagnose", arg = ""] = process.argv.slice(2);
const targetRole = process.env.PROBE_ROLE || "uxp";
const request = { type, id: 1 };
if (type === "search") { request.query = arg; if (process.env.PROBE_CONTEXT) request.context = process.env.PROBE_CONTEXT; }
if (type === "apply") request.key = arg;
if (type === "debugTrack") request.track = Number(arg);
if (type === "tryCreate") request.names = arg.split("|");
if (type === "jsx") { request.fn = arg; if (process.env.PROBE_ARGS) request.args = JSON.parse(process.env.PROBE_ARGS); }

function frame(text) {
  const payload = Buffer.from(text, "utf8");
  let head;
  if (payload.length < 126) head = Buffer.from([0x81, payload.length]);
  else if (payload.length < 65536) { head = Buffer.alloc(4); head[0] = 0x81; head[1] = 126; head.writeUInt16BE(payload.length, 2); }
  else { head = Buffer.alloc(10); head[0] = 0x81; head[1] = 127; head.writeBigUInt64BE(BigInt(payload.length), 2); }
  return Buffer.concat([head, payload]);
}

const server = net.createServer((socket) => {
  let buffer = Buffer.alloc(0), upgraded = false, message = [];
  socket.on("data", (chunk) => {
    buffer = Buffer.concat([buffer, chunk]);
    if (!upgraded) {
      const end = buffer.indexOf("\r\n\r\n");
      if (end < 0) return;
      const key = /Sec-WebSocket-Key:\s*(.+)\r\n/i.exec(buffer.slice(0, end).toString())[1].trim();
      const accept = crypto.createHash("sha1").update(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").digest("base64");
      socket.write("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
      buffer = buffer.slice(end + 4);
      upgraded = true;
    }
    while (buffer.length >= 2) {
      let length = buffer[1] & 0x7f, offset = 2;
      if (length === 126) { if (buffer.length < 4) return; length = buffer.readUInt16BE(2); offset = 4; }
      else if (length === 127) { if (buffer.length < 10) return; length = Number(buffer.readBigUInt64BE(2)); offset = 10; }
      const masked = (buffer[1] & 0x80) !== 0;
      const total = offset + (masked ? 4 : 0) + length;
      if (buffer.length < total) return;
      const mask = masked ? buffer.slice(offset, offset + 4) : null;
      const payload = Buffer.from(buffer.slice(offset + (masked ? 4 : 0), total));
      if (mask) for (let i = 0; i < payload.length; i++) payload[i] ^= mask[i % 4];
      const fin = (buffer[0] & 0x80) !== 0, opcode = buffer[0] & 0x0f;
      buffer = buffer.slice(total);
      if (opcode === 8) { socket.end(); return; }
      if (opcode !== 1 && opcode !== 0) continue;
      message.push(payload);
      if (!fin) continue;
      const msg = JSON.parse(Buffer.concat(message).toString("utf8"));
      message = [];
      if (msg.type === "hello") { if ((msg.role || "uxp") === targetRole) {
        if (process.env.PROBE_PRESETS) socket.write(frame(JSON.stringify({ type: "config", presetsPath: process.env.PROBE_PRESETS })));
        setTimeout(() => socket.write(frame(JSON.stringify(request))), process.env.PROBE_PRESETS ? 1500 : 0);
      }
      continue; }
      if (msg.id === 1) {
        console.log(JSON.stringify(msg, null, 2));
        socket.destroy();
        server.close();
        process.exit(0);
      }
    }
  });
});
server.listen(47321, "127.0.0.1", () => console.error("probe listening, waiting for the plugin…"));
setTimeout(() => { console.error("timeout: the plugin did not connect"); process.exit(1); }, 20000);
