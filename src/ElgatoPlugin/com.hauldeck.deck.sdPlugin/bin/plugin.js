// HaulDeck plugin for the Elgato Stream Deck software.
// Talks to the Stream Deck app (WebSocket, as the official SDK protocol describes) and to the
// HaulDeck app on this PC (127.0.0.1:47803, one JSON message per line). Uses only Node itself.
"use strict";
const net = require("net");
const crypto = require("crypto");
const { CONTROLS, HOLD, byId } = require("./controls.js");

const UUID = "com.hauldeck.deck";
const A = {
  truck: UUID + ".truck",
  slot: UUID + ".slot",
  preset: UUID + ".preset",
  speed: UUID + ".speed",
  dial: UUID + ".dial",
};

// ---------------- arguments from the Stream Deck app ----------------
const args = {};
for (let i = 2; i < process.argv.length - 1; i++)
  if (process.argv[i].startsWith("-")) args[process.argv[i].slice(1)] = process.argv[i + 1];
let info = {};
try { info = JSON.parse(args.info || "{}"); } catch { }
const devices = {};
for (const d of info.devices || []) devices[d.id] = d;

// ---------------- tiny WebSocket client (text frames only) ----------------
function connectWs(port, onOpen, onMessage, onClose) {
  const key = crypto.randomBytes(16).toString("base64");
  const sock = net.connect(port, "127.0.0.1");
  let buf = Buffer.alloc(0), open = false;
  sock.on("connect", () => {
    sock.write(`GET / HTTP/1.1\r\nHost: 127.0.0.1:${port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n` +
      `Sec-WebSocket-Key: ${key}\r\nSec-WebSocket-Version: 13\r\n\r\n`);
  });
  sock.on("data", chunk => {
    buf = Buffer.concat([buf, chunk]);
    if (!open) {
      const end = buf.indexOf("\r\n\r\n");
      if (end < 0) return;
      buf = buf.subarray(end + 4);
      open = true;
      onOpen();
    }
    let frag = null;
    while (buf.length >= 2) {
      const op = buf[0] & 0x0f, fin = (buf[0] & 0x80) !== 0;
      let len = buf[1] & 0x7f, pos = 2;
      if (len === 126) { if (buf.length < 4) return; len = buf.readUInt16BE(2); pos = 4; }
      else if (len === 127) { if (buf.length < 10) return; len = Number(buf.readBigUInt64BE(2)); pos = 10; }
      const masked = (buf[1] & 0x80) !== 0;
      const maskAt = pos; if (masked) pos += 4;
      if (buf.length < pos + len) return;
      let data = buf.subarray(pos, pos + len);
      if (masked) { data = Buffer.from(data); for (let i = 0; i < data.length; i++) data[i] ^= buf[maskAt + (i & 3)]; }
      buf = buf.subarray(pos + len);
      if (op === 0x8) { sock.end(); return; }
      if (op === 0x9) { send(data, 0xA); continue; }           // ping -> pong
      if (op === 0x1 || op === 0x0) {
        frag = frag ? Buffer.concat([frag, data]) : data;
        if (fin) { const text = frag.toString("utf8"); frag = null; try { onMessage(JSON.parse(text)); } catch { } }
      }
    }
  });
  sock.on("close", onClose);
  sock.on("error", () => { });
  function send(payload, op = 0x1) {
    const data = Buffer.isBuffer(payload) ? payload : Buffer.from(payload, "utf8");
    const mask = crypto.randomBytes(4);
    let head;
    if (data.length < 126) { head = Buffer.alloc(2); head[1] = 0x80 | data.length; }
    else if (data.length < 65536) { head = Buffer.alloc(4); head[1] = 0x80 | 126; head.writeUInt16BE(data.length, 2); }
    else { head = Buffer.alloc(10); head[1] = 0x80 | 127; head.writeBigUInt64BE(BigInt(data.length), 2); }
    head[0] = 0x80 | op;
    const out = Buffer.from(data);
    for (let i = 0; i < out.length; i++) out[i] ^= mask[i & 3];
    sock.write(Buffer.concat([head, mask, out]));
  }
  return { send: obj => send(JSON.stringify(obj)) };
}

// ---------------- Stream Deck side ----------------
const sd = connectWs(Number(args.port),
  () => sd.send({ event: args.registerEvent, uuid: args.pluginUUID }),
  onSdMessage,
  () => process.exit(0));          // Stream Deck closed: stop

const contexts = new Map();          // context -> { action, settings, coords, device, controller }

function onSdMessage(m) {
  const ctx = m.context, p = m.payload || {};
  switch (m.event) {
    case "willAppear":
      contexts.set(ctx, { action: m.action, settings: p.settings || {}, coords: p.coordinates, device: m.device, controller: p.controller });
      draw(ctx);
      break;
    case "willDisappear": {
      const c = contexts.get(ctx);
      if (c && c.held) link.send({ type: "up", action: c.held });
      contexts.delete(ctx);
      break;
    }
    case "didReceiveSettings": {
      const c = contexts.get(ctx);
      if (c) { c.settings = p.settings || {}; draw(ctx); }
      break;
    }
    case "keyDown": keyDown(ctx); break;
    case "keyUp": keyUp(ctx); break;
    case "dialRotate": dialTurn(ctx, p.ticks || 0); break;
    case "dialDown": case "touchTap": dialPress(ctx); break;
    case "deviceDidConnect": devices[m.device] = { id: m.device, ...(m.deviceInfo || {}) }; break;
  }
}

/** What a key does right now: { kind: "control"|"preset"|"empty", id }. */
function target(c) {
  if (c.action === A.truck) return c.settings.control ? { kind: "control", id: c.settings.control } : { kind: "empty" };
  if (c.action === A.preset) {
    const n = Number(c.settings.slot || 1);
    const p = presets.find(x => x.kind !== "dial" && x.slot === n);
    return p ? { kind: "preset", id: p.id, preset: p } : { kind: "empty", label: "Preset " + n };
  }
  if (c.action === A.slot) {
    const n = slotNumber(c);
    const id = layout[n - 1];
    if (!id) return { kind: "empty", label: "" };
    if (id.startsWith("preset:")) {
      const pid = id.slice(7), p = presets.find(x => x.id === pid);
      return { kind: "preset", id: pid, preset: p || { id: pid, name: "Preset" } };
    }
    return { kind: "control", id };
  }
  return { kind: "empty" };
}

/** Layout slot: picked by hand, or worked out from where the key sits on the deck. */
function slotNumber(c) {
  const s = Number(c.settings.slot || 0);
  if (s > 0) return s;
  const dev = devices[c.device], cols = dev && dev.size ? dev.size.columns : 5;
  const co = c.coords || { column: 0, row: 0 };
  return co.row * cols + co.column + 1;
}

function keyDown(ctx) {
  const c = contexts.get(ctx); if (!c) return;
  if (c.action === A.speed) { metric = !metric; drawAll(); return; }
  const t = target(c);
  if (t.kind === "preset") { link.send({ type: "preset", id: t.id }); return; }
  if (t.kind !== "control") return;
  if (HOLD.has(t.id)) {
    if (c.held) link.send({ type: "up", action: c.held });   // a lift got lost: clean up first
    c.held = t.id;
    link.send({ type: "down", action: t.id });
  } else {
    link.send({ type: "press", action: t.id });
  }
}

function keyUp(ctx) {
  const c = contexts.get(ctx); if (!c || !c.held) return;
  link.send({ type: "up", action: c.held });
  c.held = null;
}

function dialId(c) {
  if (c.settings.dial && c.settings.dial !== "auto") return c.settings.dial;
  const n = Number(c.settings.dialSlot || (c.coords ? c.coords.column + 1 : 1));
  return layoutDials[n - 1] || null;
}

function dialTurn(ctx, ticks) {
  const c = contexts.get(ctx); if (!c) return;
  const id = dialId(c); if (id && ticks) link.send({ type: "dial", id, diff: ticks });
}

function dialPress(ctx) {
  const c = contexts.get(ctx); if (!c) return;
  const id = dialId(c); if (id) link.send({ type: "dial_press", id });
}

// ---------------- drawing ----------------
const COLORS = { on: "#1E8C3C", off: "#282420", offline: "#5A1919", preset: "#46320F", empty: "#191919", speed: "#000000" };
const esc = s => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

function svgKey(bg, lines) {
  lines = lines.filter(l => l !== "");
  const size = lines.length > 2 ? 24 : 28, gap = size + 6;
  const top = 72 - ((lines.length - 1) * gap) / 2;
  const text = lines.map((l, i) =>
    `<text x="72" y="${top + i * gap}" font-family="Segoe UI, Arial, sans-serif" font-size="${size}" font-weight="600" fill="#F2EDE4" text-anchor="middle" dominant-baseline="middle">${esc(l)}</text>`).join("");
  return "data:image/svg+xml;charset=utf8," +
    `<svg xmlns="http://www.w3.org/2000/svg" width="144" height="144" viewBox="0 0 144 144"><rect width="144" height="144" rx="16" fill="${bg}"/>${text}</svg>`;
}

/** Split a label into at most 3 short lines. */
function wrap(label) {
  const words = String(label).split(" "), out = [];
  let cur = "";
  for (const w of words) {
    if ((cur + " " + w).trim().length > 9 && cur) { out.push(cur); cur = w; } else cur = (cur + " " + w).trim();
  }
  if (cur) out.push(cur);
  return out.slice(0, 3);
}

function gameRunning() { return appConnected && hostConnected && !!state.sdkactive; }

function isOn(id) {
  const ctl = byId[id];
  if (!ctl || !ctl.on || !gameRunning()) return false;
  return ctl.on.some(k => { const v = state[k]; return typeof v === "number" ? v > 0.1 : !!v; });
}

function speedText() {
  if (!appConnected) return ["HaulDeck", "app?"];
  if (!hostConnected) return ["Game", "PC?"];
  if (!state.sdkactive) return ["Game", "off"];
  const ms = Math.abs(Number(state.speed) || 0);
  const lines = [String(Math.round(metric ? ms * 3.6 : ms * 2.23694)), metric ? "km/h" : "mph"];
  const cc = Number(state.cruise) || 0;
  if (cc > 0.1) lines.push("CC " + Math.round(metric ? cc * 3.6 : cc * 2.23694));
  return lines;
}

function pcDialText(id) {
  if (id === "pc:sys_volume") return { title: "PC volume", value: "" };
  if (id === "pc:app_volume") return { title: pcAppName || "App", value: pcAppVolume >= 0 ? pcAppVolume + "%" : "" };
  const p = presets.find(x => x.id === id);
  return { title: p ? p.name : "Dial", value: "" };
}

const lastImage = new Map();
function setImage(ctx, image) {
  if (lastImage.get(ctx) === image) return;     // nothing changed: don't redraw
  lastImage.set(ctx, image);
  sd.send({ event: "setImage", context: ctx, payload: { image, target: 0 } });
}

function draw(ctx) {
  const c = contexts.get(ctx); if (!c) return;
  if (c.action === A.dial || c.controller === "Encoder") {
    const id = dialId(c);
    const t = id ? pcDialText(id) : { title: "HaulDeck", value: "no dial" };
    const key = JSON.stringify(t);
    if (lastImage.get(ctx) !== key) {
      lastImage.set(ctx, key);
      sd.send({ event: "setFeedback", context: ctx, payload: { title: t.title, value: t.value } });
    }
    return;
  }
  if (c.action === A.speed) { setImage(ctx, svgKey(COLORS.speed, speedText())); return; }

  const t = target(c);
  if (t.kind === "empty") { setImage(ctx, svgKey(COLORS.empty, t.label ? [t.label, "empty"] : [""])); return; }
  if (t.kind === "preset") {
    const p = t.preset;
    const bg = p.running ? COLORS.on : hostConnected ? COLORS.preset : COLORS.offline;
    const mark = p.repeat ? (p.running ? "■ " : "▶ ") : "★ ";
    setImage(ctx, svgKey(bg, wrap(mark + (p.name || "Preset"))));
    return;
  }
  const ctl = byId[t.id];
  const online = gameRunning() || (t.id.startsWith("pc_") && appConnected);
  const bg = !online ? COLORS.offline : isOn(t.id) ? COLORS.on : COLORS.off;
  setImage(ctx, svgKey(bg, wrap(ctl ? ctl.label : t.id)));
}

let drawQueued = false;
function drawAll() {
  if (drawQueued) return;
  drawQueued = true;
  setTimeout(() => { drawQueued = false; for (const ctx of contexts.keys()) draw(ctx); }, 50);
}

// ---------------- HaulDeck app side ----------------
let appConnected = false, hostConnected = false, state = {}, metric = false;
let layout = [], layoutDials = [], presets = [], pcAppName = "", pcAppVolume = -1;

const lower = o => Object.fromEntries(Object.entries(o || {}).map(([k, v]) => [k.toLowerCase(), v]));

const link = (() => {
  let sock = null;
  function connect() {
    let rest = "";
    const s = net.connect(47803, "127.0.0.1");
    s.setNoDelay(true);
    s.on("connect", () => { sock = s; appConnected = true; drawAll(); });
    s.on("data", d => {
      rest += d.toString("utf8");
      let i;
      while ((i = rest.indexOf("\n")) >= 0) {
        const line = rest.slice(0, i).trim(); rest = rest.slice(i + 1);
        if (line) { try { handle(JSON.parse(line)); } catch { } }
      }
    });
    s.on("error", () => { });
    s.on("close", () => {
      sock = null;
      if (appConnected || hostConnected) { appConnected = false; hostConnected = false; state = {}; drawAll(); }
      setTimeout(connect, 2000);          // HaulDeck app not running yet: try again shortly
    });
  }
  connect();
  return { send: obj => { if (sock) sock.write(JSON.stringify(obj) + "\n"); } };
})();

function handle(m) {
  switch (m.type) {
    case "layout":
      layout = Array.isArray(m.actions) ? m.actions : [];
      layoutDials = Array.isArray(m.dials) ? m.dials : [];
      break;
    case "presets":
      presets = (m.items || []).map(lower).map(p => ({ id: p.id, name: p.name, kind: p.kind, slot: p.slot, repeat: p.repeat, running: p.running }));
      break;
    case "pc":
      pcAppName = m.appName || "";
      pcAppVolume = typeof m.appVolume === "number" ? m.appVolume : -1;
      break;
    case "link":
      hostConnected = !!m.connected;
      if (!hostConnected) state = {};
      break;
    case "game":
      if (m.connected === false) state = {};
      break;
    case "state":
      hostConnected = true;
      state = lower(m);
      break;
    default:
      return;
  }
  drawAll();
}

// Release anything still held if the plugin is stopped.
process.on("exit", () => { for (const c of contexts.values()) if (c.held) link.send({ type: "up", action: c.held }); });
