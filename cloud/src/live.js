// Live angle and spray. Every station (one Unity computer and its spray device) has a room of its own.
import { Fail, bad, noAccess, json, now, body, shape, opt, uuid, num, int, one, text, newKey, sha256, auditRow } from './lib.js';
import { allow } from './access.js';

const room = (env, station) => env.LIVE.get(env.LIVE.idFromName(`station:${station}`));

export async function makeStation(request, env, who) {
  await allow(env, who);
  const b = await body(request, shape({ id: uuid, name: text(60) }));
  const old = await env.DB.prepare('SELECT device FROM stations WHERE id=?').bind(b.id).first();
  if (old && old.device !== who.device) throw new Fail(403, 'no_access', 'This station belongs to another device.');
  const send = newKey(), spray = newKey();
  await env.DB.batch([
    env.DB.prepare('INSERT OR REPLACE INTO stations VALUES (?,?,?,?,?,?)').bind(b.id, b.name, who.device, await sha256(send), await sha256(spray), now()),
    auditRow(env, who, 'station', 'ok', null, b.id),
  ]);
  await room(env, b.id).fetch('https://room/close', { method: 'POST' }); // whoever listens with an old key is cut off
  return json({ id: b.id, send_key: send, spray_key: spray }, 201);
}

const TIME = int(0, 1e14);
const ANGLE = shape({ type: one('angle'), patient_id: uuid, angle: num(0, 180), target: opt(num(-180, 180)), limit: opt(num(0, 180)), leg: one('Left', 'Right'), t: TIME });
const SPLASH = shape({ type: one('splash'), patient_id: uuid, ms: int(1, 2000), t: TIME });

export async function send(request, env, who) {
  const key = request.headers.get('X-Station-Key') || '';
  const station = key && await env.DB.prepare('SELECT id FROM stations WHERE send_hash=?').bind(await sha256(key)).first();
  const oneKey = env.LEGACY === 'on'; // the first version's single spray device: one room, one fixed DEVICE_KEY, no station needed
  if (!station && (key || !oneKey)) throw new Fail(403, 'no_access', 'This computer is not a station.');
  const m = await body(request, (v) => (v?.type === 'splash' ? SPLASH : ANGLE)(v), 1000);
  if (Math.abs(Date.now() - m.t) > 3000) throw bad('t', 'Too old, or this clock is wrong.');
  if (!station && m.type !== 'splash') throw new Fail(403, 'no_access', 'This computer is not a station.');
  await allow(env, who, m.patient_id);
  const { patient_id: patient, ...message } = m;
  if (m.type === 'splash') {
    const s = await env.DB.prepare('SELECT doc FROM training_settings WHERE patient_id=? ORDER BY version DESC LIMIT 1').bind(patient).first();
    const allowed = !!s && JSON.parse(s.doc).spray_allowed === true;
    await auditRow(env, who, 'splash', allowed ? 'ok' : 'no_access', patient, station?.id ?? 'clinic').run();
    if (!allowed) throw noAccess();
    if (oneKey) {
      const sent = await env.LIVE.get(env.LIVE.idFromName('clinic')).fetch('https://room/', { method: 'POST', body: JSON.stringify(message) });
      if (!station) return sent;
    }
  }
  return room(env, station.id).fetch('https://room/', { method: 'POST', body: JSON.stringify(message) });
}

/** The spray device may put its key in the address, because simple devices cannot send headers with a WebSocket. */
export async function listen(request, env, url) {
  const spray = (request.headers.get('Authorization') || '').replace(/^Bearer /, '') || url.searchParams.get('key');
  const monitor = request.headers.get('X-Station-Key');
  const station = monitor
    ? await env.DB.prepare('SELECT id FROM stations WHERE send_hash=?').bind(await sha256(monitor)).first()
    : spray && await env.DB.prepare('SELECT id FROM stations WHERE spray_hash=?').bind(await sha256(spray)).first();
  return station ? room(env, station.id).fetch(request) : null;
}

// Passes each message to everyone listening. Nothing is stored, so old messages can never be replayed.
export class LiveRoom {
  constructor(state) { this.state = state; this.recent = []; }

  async fetch(request) {
    if (request.headers.get('Upgrade') === 'websocket') {
      const [client, server] = Object.values(new WebSocketPair());
      this.state.acceptWebSocket(server);
      return new Response(null, { status: 101, webSocket: client });
    }
    const listeners = this.state.getWebSockets();
    if (new URL(request.url).pathname === '/close') {
      for (const socket of listeners) socket.close(4001, 'key changed');
      return json({ closed: listeners.length });
    }
    const message = await request.text();
    if (message.length > 1000) return json({ error: 'too_long' }, 413);
    if (message.includes('"type":"angle"')) { // a runaway sender must not flood the room; sprays always pass
      const t = Date.now();
      this.recent = this.recent.filter((x) => t - x < 1000);
      if (this.recent.length >= 10) return json({ error: 'slow_down', message: 'At most 5 a second.' }, 429);
      this.recent.push(t);
    }
    for (const socket of listeners) try { socket.send(message); } catch { /* just closing: the others still get it */ }
    return json({ listeners: listeners.length });
  }
}
