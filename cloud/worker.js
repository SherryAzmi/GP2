// knee-rehab: details of every knee session, for the Unity games, the phone app and the Moalejii website. See API.md.
import { Fail, json, notFound, sameKey, auditRow } from './src/lib.js';
import { device, allow } from './src/access.js';
import { save, saveCurve, readOne, cancel, correct, move, pull, detailOne } from './src/measures.js';
import { readFile, saveSettings, addNote, file } from './src/patient.js';
import { makeStation, send, listen } from './src/live.js';
import { admin } from './src/admin.js';
import { legacy } from './src/legacy.js';

export { LiveRoom } from './src/live.js';

const ITEM = /^\/v1\/(sessions|readings)\/([\w-]{1,64})(?:\/(void|corrections|move))?$/;

async function v1(request, env, url, who) {
  const path = url.pathname, method = request.method;
  if (method === 'GET' && path === '/v1/me') return json({ ok: true, patients: (await allow(env, who)).length, now: Date.now() });
  if (method === 'POST' && path === '/v1/sessions') return save(request, env, who, false);
  if (method === 'POST' && path === '/v1/readings') return save(request, env, who, true);
  if (method === 'POST' && path === '/v1/stations') return makeStation(request, env, who);
  if (method === 'POST' && path === '/v1/live') return send(request, env, who);
  let m = path.match(/^\/v1\/sessions\/([\w-]{1,64})\/curve\/(\d{1,3})$/);
  if (m && method === 'PUT') return saveCurve(request, env, who, m[1], Number(m[2]));
  m = path.match(/^\/v1\/patients\/([\w-]{1,64})(?:\/(settings|notes))?$/);
  if (m && !m[2] && method === 'GET') return readFile(env, who, m[1]);
  if (m && m[2] && method === 'POST') return (m[2] === 'settings' ? saveSettings : addNote)(request, env, who, m[1]);
  m = path.match(ITEM);
  if (m && !m[3] && method === 'GET') return readOne(env, who, m[2], m[1] === 'readings');
  if (m && m[3] && method === 'POST') return { void: cancel, corrections: correct, move }[m[3]](request, env, who, m[2], m[1] === 'readings');
  throw notFound();
}

async function answer(request, env) {
  const url = new URL(request.url), path = url.pathname;
  if (path.startsWith('/v1/')) {
    const who = await device(request);
    try { return await v1(request, env, url, who); } catch (e) {
      if (e instanceof Fail && e.status === 403) await auditRow(env, who, `${request.method} ${path}`.slice(0, 120), 'no_access').run();
      throw e;
    }
  }
  const key = (request.headers.get('Authorization') || '').replace(/^Bearer /, '');
  if (path.startsWith('/admin/')) {
    if (!(await sameKey(key, env.ADMIN_KEY))) throw new Fail(401, 'signed_out', 'Wrong key.');
    return admin(request, env, url);
  }
  const m = path.match(/^\/patients\/([\w-]{1,64})\/(sessions|detail)$/);
  if (m && request.method === 'GET' && await sameKey(key, env.PULL_KEY)) {
    await auditRow(env, { app: 'website' }, m[2] === 'detail' ? 'read' : 'pull', 'ok', m[1]).run();
    if (m[2] === 'sessions') return pull(env, m[1]);
    const session = url.searchParams.get('session'), reading = url.searchParams.get('reading');
    return session || reading ? detailOne(env, m[1], session || reading, !session) : json(await file(env, m[1]));
  }
  if (path === '/live' && request.headers.get('Upgrade') === 'websocket') {
    const answered = await listen(request, env, url);
    if (answered) return answered;
  }
  if (env.LEGACY === 'on') return legacy(request, env, url);
  throw new Fail(401, 'signed_out', 'Wrong key.');
}

export default {
  async fetch(request, env) {
    try { return await answer(request, env); } catch (e) {
      if (e instanceof Fail) return json(e.body, e.status);
      const ref = crypto.randomUUID().slice(0, 8);
      console.error(ref, e.stack || e); // never the request itself: it is health data
      return json({ error: 'server', message: 'Something went wrong. Try again.', ref }, 500);
    }
  },
};
