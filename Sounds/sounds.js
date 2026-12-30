// Briksy sounds. Sits between the game and the server, forwards everything untouched
// and plays sounds for what happens nearby. Player.exe is not modified.
//   node sounds.js <localPort> <serverIp> <serverPort> <playerKey>
'use strict';
const net = require('net');
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');
const { spawn } = require('child_process');

const SUPABASE = process.env.BRIKSY_URL || 'https://hxfwdrqicsfhfttgzagi.supabase.co';
const ANON_KEY = 'sb_publishable_iHlQ8e2mu_C-rPXuyU2ZXg_E3xqJNW5';
const [localPort, serverIp, serverPort, playerKey] = process.argv.slice(2);
const CATEGORY = { message: 'system', friend_join: 'system', jump: 'game', death: 'game', footsteps: 'game' };
const NEAR = 15, FAR = 80; // full volume up to NEAR, silent after FAR

// ---------- settings ----------
const iniFile = path.join(__dirname, 'sounds.ini');
const settings = { game: true, system: true };
try {
  for (const line of fs.readFileSync(iniFile, 'utf8').split(/\r?\n/)) {
    const m = line.match(/^\s*(game|system)\s*=\s*(on|off)\s*$/i);
    if (m) settings[m[1].toLowerCase()] = m[2].toLowerCase() === 'on';
  }
} catch { /* first run */ }
function saveSettings() {
  const word = v => (v ? 'on' : 'off');
  try { fs.writeFileSync(iniFile, `[sounds]\r\ngame=${word(settings.game)}\r\nsystem=${word(settings.system)}\r\n`); }
  catch (e) { console.log('Could not save the settings:', e.message); }
}

// ---------- audio ----------
const loops = new Set();
let winPlayer = null;
function audio(line) {
  if (process.env.BRIKSY_SOUND_LOG) fs.appendFileSync(process.env.BRIKSY_SOUND_LOG, `${Date.now()} ${line}\n`);
  if (process.platform !== 'win32') return linuxAudio(line);
  if (winPlayer && winPlayer.stdin.writable) winPlayer.stdin.write(line + '\n');
}
if (process.platform === 'win32') {
  winPlayer = spawn(path.join(__dirname, '..', '..', 'Briksy.exe'), ['--audio', __dirname],
    { stdio: ['pipe', 'ignore', 'ignore'], windowsHide: true });
  winPlayer.on('error', e => console.log('Audio is not available:', e.message));
  winPlayer.stdin.on('error', () => {});
}
const linuxLoops = {};
function linuxAudio(line) {
  const [action, name, volume = '1'] = line.split(' ');
  const file = path.join(__dirname, name + '.wav');
  const start = () => {
    const tries = [['paplay', [`--volume=${Math.round(volume * 65536)}`, file]], ['pw-play', [`--volume=${volume}`, file]], ['aplay', ['-q', file]]];
    const run = i => {
      const child = spawn(tries[i][0], tries[i][1], { stdio: 'ignore' });
      child.on('error', () => { if (tries[i + 1]) run(i + 1); });
      if (action === 'loop') {
        linuxLoops[name] = child;
        child.on('exit', code => { if (code === 0 && linuxLoops[name] === child) start(); });
      }
    };
    run(0);
  };
  if (action === 'stop') {
    const child = linuxLoops[name];
    delete linuxLoops[name];
    if (child) child.kill();
  } else start();
}
function play(name, volume = 1) {
  if (settings[CATEGORY[name]] && volume > 0.03) audio(`play ${name} ${volume.toFixed(2)}`);
}
function walking(on) {
  on = on && settings.game;
  if (on === loops.has('footsteps')) return;
  if (on) { loops.add('footsteps'); audio('loop footsteps 0.7'); }
  else { loops.delete('footsteps'); audio('stop footsteps'); }
}

// ---------- what is happening in the game ----------
let myId = null, myName = '', joinedAt = 0;
const me = { pos: null };
const players = new Map(); // netId -> { name, pos }
let friends = new Set();
if (/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(playerKey || '')) {
  fetch(`${SUPABASE}/rest/v1/rpc/friend_names`, {
    method: 'POST', headers: { apikey: ANON_KEY, 'Content-Type': 'application/json' },
    body: JSON.stringify({ key: playerKey })
  }).then(r => (r.ok ? r.json() : [])).then(list => { friends = new Set(list.map(n => String(n).toLowerCase())); })
    .catch(() => console.log('Could not load the friend list.'));
}

function volumeAt(pos) {
  if (!pos || !me.pos) return 0.6;
  const d = Math.hypot(pos[0] - me.pos[0], pos[1] - me.pos[1], pos[2] - me.pos[2]);
  return d <= NEAR ? 1 : Math.max(0, (FAR - d) / (FAR - NEAR));
}

// Jumps and steps are worked out from how a position changes
function track(who, pos, mine) {
  const now = Date.now(), old = who.pos, dt = now - (who.at || 0);
  who.pos = pos; who.at = now;
  if (!old) return;
  const flat = Math.hypot(pos[0] - old[0], pos[1] - old[1]), up = pos[2] - old[2];
  if (flat > 15 || Math.abs(up) > 15) { who.rising = 0; return; } // teleport or respawn
  if (dt > 250) who.air = false; // stood still, so it is on the ground
  who.rising = up > 0.25 && dt < 250 ? (who.rising || 0) + 1 : 0;
  if (who.rising === 2 && !who.air) { who.air = true; play('jump', mine ? 1 : volumeAt(pos) * 0.6); }
  if (Math.abs(up) < 0.05) { who.flatCount = (who.flatCount || 0) + 1; if (who.flatCount >= 3) who.air = false; }
  else who.flatCount = 0;
  if (mine) {
    clearTimeout(who.stop);
    walking(!who.air && flat > 0.05 && Math.abs(up) < 0.6);
    who.stop = setTimeout(() => walking(false), 260);
  }
}

function unpack(body) {
  if (body[0] !== 0x78) return body;
  try { return zlib.inflateSync(body); } catch { return body; }
}
function reader(b) {
  let o = 0;
  return {
    u8: () => b.readUInt8(o++),
    u32: () => { const v = b.readUInt32LE(o); o += 4; return v; },
    float: () => { const v = b.readFloatLE(o); o += 4; return v; },
    text: () => { const end = b.indexOf(0, o); if (end < 0) throw new Error('bad string'); const v = b.toString('latin1', o, end); o = end + 1; return v; }
  };
}

function fromServer(body) {
  const r = reader(unpack(body));
  switch (r.u8()) {
    case 1: // welcome
      myId = r.u32(); r.u32(); r.u32(); myName = r.text(); joinedAt = Date.now();
      break;
    case 3: // players
      for (let n = r.u8(); n > 0; n--) {
        const id = r.u32(), name = r.text(); r.u32(); r.u8(); r.u8();
        const isNew = !players.has(id);
        players.set(id, { name });
        if (isNew && id !== myId && Date.now() - joinedAt > 3000 && friends.has(name.toLowerCase())) play('friend_join');
      }
      break;
    case 4: { // figure update
      const letters = r.text(), id = r.u32();
      let n = 0;
      while ('ABC'.includes(letters[n] || '?')) n++;
      if (!n) break;
      const who = id === myId ? me : players.get(id);
      if (!who) break;
      const pos = who.pos ? who.pos.slice() : [0, 0, 0];
      for (let i = 0; i < n; i++) pos['ABC'.indexOf(letters[i])] = r.float();
      if (id === myId) { me.pos = pos; me.at = 0; } else track(who, pos, false);
      break;
    }
    case 5: players.delete(r.u32()); break;
    case 6: { // chat: heard only when the speaker is close
      const m = r.text().match(/([A-Za-z0-9_-]{3,36})\\c1:\\c0/);
      if (!m) break;
      const speaker = [...players.values()].find(p => p.name === m[1]);
      play('message', m[1] === myName ? 1 : volumeAt(speaker && speaker.pos));
      break;
    }
    case 8: { // death
      const id = r.u32();
      if (r.u8() && id === myId) { walking(false); play('death'); }
      break;
    }
  }
}

// Returns true when the packet was a /sound command, so the server never sees it
function soundCommand(body, reply) {
  const r = reader(unpack(body));
  const type = r.u8();
  if (type === 2) { track(me, [r.float(), r.float(), r.float()], true); return false; }
  if (type !== 3) return false;
  const command = r.text();
  let args = '';
  try { args = r.text(); } catch { /* the game sends none for a bare command */ }
  const full = (command === 'chat' ? args : `/${command} ${args}`).trim().toLowerCase();
  const m = full.match(/^\/sounds?(?:\s+(game|system))?(?:\s+(on|off))?$/);
  if (!m) return false;
  if (m[1] && m[2]) { settings[m[1]] = m[2] === 'on'; saveSettings(); if (!settings.game) walking(false); }
  const word = v => (v ? 'ON' : 'OFF');
  reply(`[Sounds] Game: ${word(settings.game)}  System: ${word(settings.system)}`);
  if (!(m[1] && m[2])) reply('[Sounds] Type /sound game off or /sound system off (or on).');
  return true;
}

// ---------- forwarding ----------
function frames(onFrame) {
  let buffer = Buffer.alloc(0);
  return chunk => {
    buffer = Buffer.concat([buffer, chunk]);
    for (;;) {
      if (!buffer.length) return;
      const first = buffer[0];
      const head = first & 1 ? 1 : first & 2 ? 2 : first & 4 ? 3 : 4;
      if (buffer.length < head) return;
      const size = head === 1 ? first >> 1
        : head === 2 ? (buffer.readUInt16LE(0) >> 2) + 0x80
        : head === 3 ? (buffer[2] << 13) + (buffer[1] << 5) + (first >> 3) + 0x4080
        : buffer.readUInt32LE(0) / 8 + 0x204080;
      if (buffer.length < head + size) return;
      onFrame(buffer.subarray(0, head + size), buffer.subarray(head, head + size));
      buffer = buffer.subarray(head + size);
    }
  };
}
function chatPacket(text) {
  const body = Buffer.concat([Buffer.from([6]), Buffer.from(text + '\0', 'latin1')]);
  return Buffer.concat([Buffer.from([(body.length << 1) + 1]), body]); // short messages only
}

const proxy = net.createServer(game => {
  proxy.close(); // one game per proxy
  clearTimeout(idle);
  const server = net.connect(Number(serverPort), serverIp);
  game.setNoDelay(true); server.setNoDelay(true);
  // A sound problem must never break the game, so every handler is wrapped
  const toGame = frames((raw, body) => { game.write(raw); try { fromServer(body); } catch { /* unknown packet */ } });
  const toServer = frames((raw, body) => {
    let handled = false;
    try { handled = soundCommand(body, t => game.write(chatPacket(t))); } catch { /* unknown packet */ }
    if (!handled) server.write(raw);
  });
  server.on('data', toGame);
  game.on('data', toServer);
  const end = () => {
    walking(false);
    game.destroy(); server.destroy();
    if (winPlayer) winPlayer.stdin.end();
    setTimeout(() => process.exit(0), 300);
  };
  for (const s of [game, server]) { s.on('error', end); s.on('close', end); }
});
const idle = setTimeout(() => process.exit(0), 90000);
proxy.on('error', e => { console.log(e.message); process.exit(1); });
proxy.listen(Number(localPort), '127.0.0.1');
