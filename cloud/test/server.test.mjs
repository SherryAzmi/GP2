// Runs the real worker on this PC against a pretend Moalejii website. Nothing goes online.   node --test test/
import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn, spawnSync } from 'node:child_process';
import { randomUUID as id, randomBytes } from 'node:crypto';
import { fileURLToPath } from 'node:url';

const CLOUD = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const TMP = fs.mkdtempSync(path.join(os.tmpdir(), 'knee-test-'));
const BASE = 'http://127.0.0.1:8798', DR = { doctor_id: id(), doctor_name: 'Dr Test' };
const A = 'mjar_' + 'a'.repeat(40), B = 'mjar_' + 'b'.repeat(40);
const p1 = id(), p2 = id(), pB = id();
const site = { [A]: [p1, p2], [B]: [pB] }; // token -> patients; the tests change it
let down = false, asked = 0, worker, website;
const doctorWith = (...patients) => { const t = 'mjar_' + randomBytes(30).toString('hex'); site[t] = patients; return t; };
const keys = Object.fromEntries(['PULL_KEY', 'ADMIN_KEY', 'THERAPIST_KEY', 'DEVICE_KEY', 'PHONE_KEY'].map((k) => [k, randomBytes(24).toString('hex')]));
const NOTES_KEY = `1:${randomBytes(32).toString('base64')}`;

const env = { ...process.env, WRANGLER_SEND_METRICS: 'false', CI: '1', NO_COLOR: '1' };
const wrangler = path.join(spawnSync('npm root -g', { shell: true, encoding: 'utf8' }).stdout.trim(), 'wrangler', 'bin', 'wrangler.js');
const DIR = path.join(TMP, 'cloud'), STATE = path.join(TMP, 'state');
const d1 = (...args) => {
  const r = spawnSync(process.execPath, [wrangler, 'd1', ...args, '--local', '--persist-to', STATE], { cwd: DIR, env, encoding: 'utf8' });
  assert.equal(r.status, 0, r.stdout + r.stderr);
  return r.stdout;
};
// Blocks this program for a second; connections kept open meanwhile may be gone, so each request uses its own (see call).
const sql = (q) => JSON.parse(d1('execute', 'knee-rehab', '--json', '--command', q))[0].results;

async function call(token, method, url, body, headers = {}) {
  const r = await fetch(BASE + url, { method, headers: { ...(token ? { Authorization: `Bearer ${token}` } : {}), 'Content-Type': 'application/json', Connection: 'close', ...headers }, body: body === undefined ? undefined : JSON.stringify(body) });
  const t = await r.text();
  let j; try { j = JSON.parse(t); } catch { j = t; }
  return { s: r.status, j };
}
const post = (token, url, body, h) => call(token, 'POST', url, body, h);
const get = (token, url) => call(token, 'GET', url);
const pull = async (patient) => (await get(keys.PULL_KEY, `/patients/${patient}/sessions`)).j;

let clock = Date.parse('2026-12-01T08:00:00.000Z');
const leg = (l, isTreated, more = {}) => ({ leg: l, treated: isTreated, planned: 10, done: 10, measured: 9, cleared: 7, score: 700, success_percent: 78, safety_alerts: 0,
  best_bend: 71.2, avg_bend: 60.1, straightest: null, avg_hold_s: 2.1, highest_target: 48, lowest_target: 20, ...more });
function session(patient, more = {}) {
  clock += 3600e3;
  return { id: id(), patient_id: patient, started_at: new Date(clock).toISOString(), ended_at: new Date(clock + 300e3).toISOString(), game: 'Beach', kind: 'game', stage: 1,
    movement: 'Bend', treated_leg: 'Left', origin: 'Camera', duration_s: 300, planned: 10, done: 10, measured: 9, stopped_early: false, eased: false, success_percent: 78, score: 700,
    passed: false, safety_alerts: 0, balance_pauses: 0, pain: 3, camera_angle: null, seen_percent: null, tracker: 'test', settings: { text: 'bend 20-48', bend_targets: [20, 48], support: true },
    settings_version: 1, legs: [leg('Left', true)], reps: [{ n: 1, leg: 'Left', movement: 'Bend', target: 40, best: 44.1, hold_s: 2, result: 'cleared', data: { target_start: 10 } }],
    curve_chunks: 0, note: null, device_name: 'Clinic PC', app_version: '1.0', ...DR, ...more };
}
function reading(patient, more = {}) {
  clock += 3600e3;
  return { id: id(), patient_id: patient, started_at: new Date(clock).toISOString(), ended_at: new Date(clock + 20e3).toISOString(), leg: 'Left', treated_leg: 'Left', movement: 'Both',
    origin: 'Camera', camera_angle: 85, duration_s: 20, best_bend: 101.2, straightest: 4, seen_percent: 93, pain: null, over_limit: false, safety_limit: 110, settings_version: 1,
    tracker: 'test', samples: [[0, 12.5], [100, null]], device_name: 'Pixel', app_version: '1.0', ...DR, ...more };
}
const settings = (more = {}) => ({ id: id(), base_version: 0, main_leg: 'Left', safety_limit: 100, comfortable_max: 80, extension_goal: 10, support: true, spray_allowed: false,
  stages: { beach_bend: 1, beach_straighten: 1, football: 1 }, notes: null, reason: null, ...DR, ...more });

before(async () => {
  website = http.createServer((q, a) => {
    asked++;
    if (down) return q.socket.destroy();
    const list = site[(q.headers.authorization || '').slice(7)];
    a.writeHead(list ? 200 : 401, { 'Content-Type': 'application/json' });
    a.end(JSON.stringify(list ? { patients: list.map((x) => ({ id: x, first_name: 'Secretname', last_name: 'X' })) } : { error: 'no' }));
  }).listen(8799, '127.0.0.1');
  fs.cpSync(CLOUD, DIR, { recursive: true, filter: (f) => !['.dev.vars', '.wrangler', 'node_modules', 'test', 'e2e'].includes(path.basename(f)) });
  fs.writeFileSync(path.join(DIR, '.dev.vars'), Object.entries({ ...keys, NOTES_KEY, MOALEJII_URL: 'http://127.0.0.1:8799', LEGACY: 'on' }).map(([k, v]) => `${k}=${v}`).join('\n'));
  // Start from the database that is online today, with old rows in it.
  const old = fs.readFileSync(path.join(DIR, 'migrations', '0001_first_version.sql'), 'utf8').split('-- Knee readings from')[0];
  fs.writeFileSync(path.join(DIR, 'old.sql'), old + `
    INSERT INTO sessions (patient_id, date, game, score, best_bend, straightest, pain) VALUES ('abcd1234', '2026-11-01', 'Beach', 500, 60, -1, -1);
    INSERT INTO sessions (patient_id, date, game, score, best_bend, straightest, pain) VALUES ('abcd1234', '2026-11-02', 'Beach', 400, 65, 5, 2);`);
  d1('execute', 'knee-rehab', '--file', 'old.sql');
  d1('migrations', 'apply', 'knee-rehab');
  worker = spawn(process.execPath, [wrangler, 'dev', '--local', '--persist-to', STATE, '--ip', '127.0.0.1', '--port', '8798', '--inspector-port', '9398', '--show-interactive-dev-session=false', '--live-reload=false'], { cwd: DIR, env });
  let log = '';
  worker.stdout.on('data', (x) => { log += x; }); worker.stderr.on('data', (x) => { log += x; });
  for (let i = 0; i < 80; i++) {
    try { if ((await fetch(BASE + '/v1/me')).status === 401) return; } catch { /* not up yet */ }
    await new Promise((r) => setTimeout(r, 500));
  }
  throw new Error('worker did not start:\n' + log);
});
after(() => {
  if (worker) spawnSync('taskkill', ['/PID', String(worker.pid), '/T', '/F']);
  website.closeAllConnections(); website.close();
  try { fs.rmSync(TMP, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 }); } catch { /* Windows may still hold a file */ }
});

test('the old database is kept and -1 became empty', async () => {
  const r = await get(keys.THERAPIST_KEY, '/patients/abcd1234/sessions');
  assert.deepEqual(r.j.map((x) => [x.best_bend, x.straightest, x.pain]), [[60, null, null], [65, 5, 2]]);
});

test('a session is saved once, and other content with the same id is a conflict', async () => {
  const s = session(p1);
  assert.deepEqual(await post(A, '/v1/sessions', s), { s: 201, j: { id: s.id, status: 'saved' } });
  const { note, ...reordered } = s;
  assert.deepEqual(await post(A, '/v1/sessions', { score: 0, ...reordered }), { s: 200, j: { id: s.id, status: 'already' } });
  const c = await post(A, '/v1/sessions', { ...s, pain: 4 });
  assert.equal(c.s, 409); assert.equal(c.j.error, 'conflict');
  const both = await Promise.all([1, 2, 3, 4].map(() => post(A, '/v1/sessions', session(p1, { id: s.id, started_at: s.started_at, ended_at: s.ended_at }))));
  assert.ok(both.every((x) => x.s === 200));
  assert.equal((await get(A, `/v1/sessions/${s.id}`)).j.reps[0].data.target_start, 10);
});

test('the same session sent four times at once is saved once', async () => {
  const s = session(p2);
  const r = await Promise.all([1, 2, 3, 4].map(() => post(A, '/v1/sessions', s)));
  assert.deepEqual(r.map((x) => x.s).sort(), [200, 200, 200, 201]);
  assert.equal((await pull(p2)).length, 1);
});

test('a doctor reaches only their own patients, and learns nothing about others', async () => {
  const s = session(p1); await post(A, '/v1/sessions', s);
  assert.equal((await post(B, '/v1/sessions', session(p1))).j.error, 'no_access');
  assert.equal((await get(B, `/v1/patients/${p1}`)).s, 403);
  const other = await get(B, `/v1/sessions/${s.id}`), unknown = await get(B, `/v1/sessions/${id()}`);
  assert.deepEqual(other, unknown); assert.equal(other.s, 404);
  for (const [what, b] of [['void', { reason: 'x', ...DR }], ['corrections', { id: id(), field: 'pain', value: 1, reason: 'x', ...DR }], ['move', { to_patient: pB, new_id: id(), reason: 'x', ...DR }]])
    assert.equal((await post(B, `/v1/sessions/${s.id}/${what}`, b)).s, 404, what);
  assert.equal((await call(B, 'PUT', `/v1/sessions/${s.id}/curve/0`, { samples: [] })).s, 404);
  assert.equal((await post(B, `/v1/patients/${p1}/settings`, settings())).s, 403);
  assert.equal((await post(B, `/v1/patients/${p1}/notes`, { id: id(), about: null, text: 'x', replaces: null, ...DR })).s, 403);
  assert.equal((await post(A, `/v1/sessions/${s.id}/move`, { to_patient: pB, new_id: id(), reason: 'x', ...DR })).s, 403);
});

test('a new patient works at once, a disconnected device is refused, and no answer means no access', async () => {
  const fresh = id(), D = 'mjar_' + 'd'.repeat(40);
  site[D] = [p1];
  assert.equal((await get(D, '/v1/me')).j.patients, 1);
  site[D] = [p1, fresh];
  assert.equal((await get(D, `/v1/patients/${fresh}`)).s, 200);
  const n = asked;
  for (let i = 0; i < 5; i++) assert.equal((await get(D, `/v1/patients/${id()}`)).s, 403);
  assert.equal(asked, n, 'the website is not asked again for every wrong patient');
  delete site[D];
  sql('UPDATE access_cache SET checked_at = 0');
  assert.deepEqual([(await get(D, '/v1/me')).s, (await get(D, '/v1/me')).j.error], [401, 'signed_out']);
  down = true;
  const r = await get(A, '/v1/me'); down = false;
  assert.deepEqual([r.s, r.j.error], [503, 'cannot_check']);
  assert.equal((await get('mjar_' + 'z'.repeat(40), '/v1/me')).s, 401);
});

test('only the treated leg, seen by the camera, goes to the website', async () => {
  const P = id(), A = doctorWith(P);
  const good = session(P, { movement: 'Both', legs: [leg('Left', true, { best_bend: 66, straightest: 5, planned: 5, done: 4, score: 300, success_percent: 60 }), leg('Right', false, { best_bend: 120, straightest: 0 })] });
  const items = {
    good, simulator: session(P, { origin: 'Simulator' }), mixed: session(P, { origin: 'Mixed' }), other_leg: session(P, { legs: [leg('Right', false)] }),
    nothing_measured: session(P, { pain: null, legs: [leg('Left', true, { best_bend: null, avg_bend: null })] }), cancelled: session(P), out_of_range: session(P, { pain: null, legs: [leg('Left', true, { best_bend: 170 })] }),
    checkup: session(P, { game: 'CheckUp', kind: 'checkup', stage: null, planned: null, done: null, measured: null, success_percent: null, score: null, passed: null, reps: [], movement: 'Straighten',
      legs: [{ leg: 'Left', treated: true, straightest: 0 }], pain: null }),
  };
  for (const [k, s] of Object.entries(items)) assert.equal((await post(A, '/v1/sessions', s)).s, 201, k);
  await post(A, `/v1/sessions/${items.cancelled.id}/void`, { reason: 'wrong patient', ...DR });
  const phone = reading(P), dark = reading(P, { seen_percent: 69 }), healthy = reading(P, { leg: 'Right' });
  for (const r of [phone, dark, healthy]) assert.equal((await post(A, '/v1/readings', r)).s, 201);
  const f = (await get(A, `/v1/patients/${P}`)).j;
  const reason = (x) => [...f.sessions, ...f.readings].find((y) => y.id === x.id).not_sent_why;
  for (const [k, s] of Object.entries(items)) assert.equal(reason(s), ['good', 'checkup'].includes(k) ? null : k);
  assert.deepEqual([phone, dark, healthy].map(reason), [null, 'low_visibility', 'other_leg']);
  const rows = await pull(P);
  assert.deepEqual(rows.map((r) => [r.game, r.leg, r.best_bend, r.straightest, r.pain, r.date]), [
    ['Beach', 'Left', 66, 5, 3, good.started_at], ['Check-up', 'Left', null, 0, null, items.checkup.started_at], ['Phone reading', 'Left', 101.2, 4, null, phone.started_at]]);
  assert.deepEqual([rows[0].planned, rows[0].done, rows[0].score, rows[0].success_percent], [5, 4, 300, 60]);
  assert.deepEqual(await pull(P), rows, 'a second pull is identical');
  assert.deepEqual(await get(keys.PULL_KEY, '/patients/connection-check/sessions'), { s: 200, j: [] });
});

test('success is never the other leg\'s, nor zero when the treated leg was not measured', async () => {
  const P = id(), A = doctorWith(P);
  await post(A, '/v1/sessions', session(P, { pain: 3, success_percent: 100, legs: [leg('Right', false), leg('Left', true, { best_bend: null, avg_bend: null, straightest: null, measured: 0, cleared: 0, success_percent: null })] }));
  assert.deepEqual((await pull(P)).map((r) => [r.success_percent, r.best_bend, r.pain]), [[null, null, 3]]);
});

test('what was pulled never changes, except a pain given later', async () => {
  const P = id(), A = doctorWith(P);
  const early = session(P), late = session(P, { pain: null });
  await post(A, '/v1/sessions', early); await post(A, '/v1/sessions', late);
  const fix = (s, field, value) => post(A, `/v1/sessions/${s.id}/corrections`, { id: id(), field, value, reason: 'typing mistake', ...DR });
  assert.equal((await fix(early, 'best_bend', 70)).j.website_has_old, false);
  assert.deepEqual((await pull(P)).map((r) => [r.best_bend, r.pain]), [[70, 3], [71.2, null]]);
  assert.equal((await fix(early, 'best_bend', 50)).j.website_has_old, true);
  assert.equal((await fix(late, 'pain', 6)).j.website_has_old, false);
  assert.deepEqual((await pull(P)).map((r) => [r.best_bend, r.pain]), [[70, 3], [71.2, 6]]);
  const shown = (await get(A, `/v1/sessions/${early.id}`)).j;
  assert.equal(shown.legs[0].best_bend, 50);
  assert.deepEqual(shown.corrections.map((c) => [c.old, c.new]), [[71.2, 70], [70, 50]]);
  assert.equal((await fix(early, 'straightest', 5)).s, 400, 'a value that was not measured cannot be corrected');
  assert.equal((await fix(early, 'pain', 11)).s, 400);
  assert.equal((await post(A, '/v1/sessions', early)).j.status, 'already', 'sending again after a correction');
});

test('two sessions with the same start stay two on the website', async () => {
  const P = id(), A = doctorWith(P);
  const a = session(P), b = { ...session(P), started_at: a.started_at };
  const r = await Promise.all([post(A, '/v1/sessions', a), post(A, '/v1/sessions', b)]);
  assert.deepEqual(r.map((x) => x.s), [201, 201]);
  assert.equal(new Set((await pull(P)).map((x) => x.date)).size, 2);
});

test('moving to the right patient', async () => {
  const P = id(), Q = id(), A = doctorWith(P, Q);
  await post(A, `/v1/patients/${Q}/settings`, settings({ main_leg: 'Right' }));
  const s = session(P, { passed: true, settings: { passed_bend: true, limit_used: 100 }, note: 'moved note', legs: [leg('Left', true), leg('Right', false, { best_bend: 88 })], curve_chunks: 1 });
  await post(A, '/v1/sessions', s);
  await call(A, 'PUT', `/v1/sessions/${s.id}/curve/0`, { samples: [[0, 10, 40, 'L']] });
  const n = id(), b = { to_patient: Q, new_id: n, reason: 'wrong file', ...DR };
  assert.equal((await post(A, `/v1/sessions/${s.id}/move`, b)).s, 201);
  assert.equal((await post(A, `/v1/sessions/${s.id}/move`, b)).j.status, 'already');
  assert.equal((await post(A, `/v1/sessions/${s.id}/move`, { ...b, new_id: id() })).s, 409);
  assert.deepEqual(await pull(P), []);
  assert.deepEqual((await pull(Q)).map((r) => [r.leg, r.best_bend]), [['Right', 88]], 'the new patient has the other knee treated');
  const copy = (await get(A, `/v1/sessions/${n}`)).j;
  assert.deepEqual([copy.passed, copy.settings], [false, { passed_bend: false, limit_used: 100 }], 'passed with the other knee');
  assert.deepEqual([copy.moved_from, copy.curve.length, copy.reps.length], [s.id, 1, 1]);
  assert.equal((await get(A, `/v1/patients/${Q}`)).j.notes[0].text, 'moved note');
  const old = (await get(A, `/v1/sessions/${s.id}`)).j;
  assert.ok(old.moved_to === n && old.void_reason.startsWith('moved'));
});

test('curves come in pieces, with gaps where the leg was lost', async () => {
  const s = session(p1, { curve_chunks: 2 }); await post(A, '/v1/sessions', s);
  const put = (n, samples) => call(A, 'PUT', `/v1/sessions/${s.id}/curve/${n}`, { samples });
  assert.equal((await put(0, [[0, 10, 40, 'L'], [50, null, 40, 'L']])).s, 201);
  assert.equal((await get(A, `/v1/sessions/${s.id}`)).j.curve, null, 'not shown while a piece is missing');
  assert.equal((await put(1, [[100, 12, null, 'L']])).s, 201);
  assert.equal((await put(1, [[100, 12, null, 'L']])).s, 200);
  assert.equal((await put(1, [[100, 13, null, 'L']])).s, 409);
  assert.equal((await put(2, [])).s, 400);
  assert.equal((await put(0, [[5, 1, 1, 'L'], [4, 1, 1, 'L']])).s, 400);
  assert.deepEqual((await get(A, `/v1/sessions/${s.id}`)).j.curve, [[0, 10, 40, 'L'], [50, null, 40, 'L'], [100, 12, null, 'L']]);
});

test('training settings: versions, two devices at once, and a reason to raise the limit', async () => {
  const P = id(), A = doctorWith(P), C = doctorWith(P);
  const url = `/v1/patients/${P}/settings`, first = settings();
  assert.equal((await post(A, url, first)).j.version, 1);
  assert.equal((await post(A, url, first)).s, 200, 'sent twice');
  const race = await Promise.all([post(A, url, settings({ base_version: 1, safety_limit: 90 })), post(C, url, settings({ base_version: 1, safety_limit: 95 }))]);
  assert.deepEqual(race.map((r) => r.s).sort(), [201, 409]);
  const lost = race.find((r) => r.s === 409).j;
  assert.equal(lost.error, 'conflict'); assert.equal(lost.current.version, 2);
  assert.equal((await post(A, url, settings({ base_version: 2, safety_limit: 120 }))).j.field, 'reason');
  assert.equal((await post(A, url, settings({ base_version: 2, safety_limit: 120, reason: 'surgeon agreed' }))).j.version, 3);
  assert.equal((await post(A, url, settings({ base_version: 3, comfortable_max: 130, safety_limit: 120 }))).s, 400);
  assert.equal(sql(`SELECT COUNT(*) n FROM training_settings WHERE patient_id='${P}'`)[0].n, 3);
});

test('notes are not readable in the database, and an edit keeps the old one', async () => {
  const P = id(), A = doctorWith(P);
  const n = { id: id(), about: null, text: 'Very private words', replaces: null, ...DR };
  assert.equal((await post(A, `/v1/patients/${P}/notes`, n)).s, 201);
  assert.equal((await post(A, `/v1/patients/${P}/notes`, n)).s, 200);
  assert.equal((await post(A, `/v1/patients/${P}/notes`, { ...n, id: id(), text: 'Better words', replaces: n.id })).s, 201);
  await post(A, `/v1/patients/${P}/settings`, settings({ notes: 'Also private' }));
  await post(A, '/v1/sessions', session(P, { note: 'Session secret' }));
  const f = (await get(A, `/v1/patients/${P}`)).j;
  assert.deepEqual(f.notes.map((x) => x.text).sort(), ['Better words', 'Session secret', 'Very private words']);
  assert.equal(f.settings.notes, 'Also private');
  const files = fs.readdirSync(STATE, { recursive: true }).map((x) => path.join(STATE, String(x))).filter((x) => /\.sqlite(-wal)?$/.test(x));
  assert.ok(files.length);
  for (const x of files) { const raw = fs.readFileSync(x).toString('latin1'); for (const w of ['Very private', 'Also private', 'Session secret', 'Secretname']) assert.ok(!raw.includes(w), `${w} in ${x}`); }
});

test('wrong values are refused and extra fields are not kept', async () => {
  const wrong = {
    pain: { pain: 11 }, ended_at: { ended_at: '2026-01-01T00:00:00.000Z' }, started_at: { started_at: '2026-12-01 10:00' }, origin: { origin: 'camera' }, straightest: { legs: [leg('Left', true, { straightest: 5 })] },
    legs: { legs: [leg('Left', false)] }, 'settings.patient_name': { settings: { patient_name: 'x' } }, patient_id: { patient_id: 'P001' }, kind: { game: 'CheckUp' }, 'legs[0].best_bend': { legs: [leg('Left', true, { best_bend: -1 })] },
  };
  for (const [field, more] of Object.entries(wrong)) {
    const r = await post(A, '/v1/sessions', session(p1, more));
    assert.deepEqual([r.s, r.j.error, r.j.field], [400, 'bad', field], field);
  }
  const s = session(p1, { first_name: 'Somebody' });
  assert.equal((await post(A, '/v1/sessions', s)).s, 201);
  assert.ok(!sql(`SELECT doc FROM measures WHERE id='${s.id}'`)[0].doc.includes('Somebody'));
  const big = await fetch(BASE + '/v1/sessions', { method: 'POST', headers: { Authorization: `Bearer ${A}` }, body: 'x'.repeat(1_100_000) });
  assert.equal(big.status, 413);
});

const listen = (url, headers) => new Promise((ok, no) => {
  const got = [], ws = new WebSocket(BASE.replace('http', 'ws') + url, headers ? { headers } : undefined);
  ws.onmessage = (m) => got.push(JSON.parse(m.data));
  ws.onopen = () => ok({ ws, got }); ws.onerror = () => no(new Error('refused'));
});
const soon = () => new Promise((r) => setTimeout(r, 400));

test('the single spray device with the fixed key works without a station, with the same rules', async () => {
  const P = id(), token = doctorWith(P), device = await listen(`/live?key=${keys.DEVICE_KEY}`);
  const splash = (more = {}, headers = {}) => post(token, '/v1/live', { type: 'splash', patient_id: P, ms: 500, t: Date.now(), ...more }, headers);
  assert.equal((await splash()).s, 403, 'not allowed for this patient yet');
  await post(token, `/v1/patients/${P}/settings`, settings({ spray_allowed: true }));
  assert.equal((await splash()).s, 200);
  assert.equal((await splash({ patient_id: pB })).s, 403);
  assert.equal((await splash({ t: Date.now() - 4000 })).s, 400);
  assert.equal((await splash({}, { 'X-Station-Key': 'wrong' })).s, 403);
  assert.equal((await post(token, '/v1/live', { type: 'angle', patient_id: P, angle: 33, target: 40, limit: 100, leg: 'Left', t: Date.now() })).s, 403, 'only the spray goes there');
  const s = (await post(token, '/v1/stations', { id: id(), name: 'Trial' })).j;
  assert.equal((await splash({}, { 'X-Station-Key': s.send_key })).s, 200, 'a station reaches it too');
  await soon();
  assert.deepEqual(device.got.map((m) => m.type), ['splash', 'splash']);
  assert.ok(!JSON.stringify(device.got).includes(P));
  device.ws.close();
});

test('several spray devices can use one station key at the same time', async () => {
  const P = id(), token = doctorWith(P), s = (await post(token, '/v1/stations', { id: id(), name: 'Trial' })).j;
  const devices = [await listen(`/live?key=${s.spray_key}`), await listen(`/live?key=${s.spray_key}`), await listen(`/live?key=${s.spray_key}`)];
  await post(token, `/v1/patients/${P}/settings`, settings({ spray_allowed: true }));
  const r = await post(token, '/v1/live', { type: 'splash', patient_id: P, ms: 500, t: Date.now() }, { 'X-Station-Key': s.send_key });
  assert.equal(r.j.listeners, 3);
  await soon();
  for (const d of devices) { assert.deepEqual(d.got.map((m) => m.type), ['splash']); d.ws.close(); }
});

test('a spray reaches only its own station, and only when the doctor allowed it', async () => {
  const P = id(), A = doctorWith(P), B = doctorWith(P);
  const one = (await post(A, '/v1/stations', { id: id(), name: 'Room 1' })).j, two = (await post(B, '/v1/stations', { id: id(), name: 'Room 2' })).j;
  const l1 = await listen(`/live?key=${one.spray_key}`), l2 = await listen(`/live?key=${two.spray_key}`);
  await assert.rejects(listen(`/live?key=${one.send_key}`), 'the send key cannot listen as a spray device');
  const splash = (station, more = {}, token = A) => post(token, '/v1/live', { type: 'splash', patient_id: P, ms: 500, t: Date.now(), ...more }, { 'X-Station-Key': station.send_key });
  assert.equal((await splash(one)).s, 403, 'no settings yet');
  await post(A, `/v1/patients/${P}/settings`, settings());
  assert.equal((await splash(one)).s, 403, 'not allowed');
  await post(A, `/v1/patients/${P}/settings`, settings({ base_version: 1, spray_allowed: true }));
  assert.equal((await splash(one)).s, 200);
  assert.equal((await splash(one, { t: Date.now() - 4000 })).j.field, 't');
  assert.equal((await splash(one, { ms: 5000 })).s, 400);
  assert.equal((await splash(one, { patient_id: pB })).s, 403);
  assert.equal((await splash({ send_key: one.spray_key })).s, 403, 'the spray key cannot send');
  assert.equal((await post(A, '/v1/live', { type: 'angle', patient_id: P, angle: 33, target: 40, limit: 100, leg: 'Left', t: Date.now() }, { 'X-Station-Key': one.send_key })).s, 200);
  await soon();
  assert.deepEqual(l1.got.map((m) => m.type), ['splash', 'angle']);
  assert.ok(!JSON.stringify(l1.got).includes(P)); assert.deepEqual(l2.got, []);
  const again = await post(A, '/v1/stations', { id: one.id, name: 'Room 1' });
  assert.equal(again.s, 201);
  await soon();
  assert.ok(l1.ws.readyState >= 2, 'a listener with the old key is cut off');
  assert.equal((await splash(one)).s, 403, 'the old send key stopped');
  assert.equal((await post(B, '/v1/stations', { id: one.id, name: 'x' })).s, 403);
  l2.ws.close();
});

test('each key opens only its own door, and never from the address', async () => {
  const door = async (url, k, m = 'GET') => (await call(k, m, url, m === 'GET' ? undefined : {})).s;
  assert.equal(await door(`/patients/${p1}/sessions?key=${keys.PULL_KEY}`), 401);
  assert.equal(await door(`/v1/me?key=${A}`), 401);
  assert.equal(await door(`/admin/audit?key=${keys.ADMIN_KEY}`), 401);
  for (const u of ['/v1/me', '/admin/audit', '/sync']) assert.equal(await door(u, keys.PULL_KEY), 401, u);
  assert.equal(await door('/admin/audit', A), 401);
  assert.equal(await door(`/patients/${p1}/detail`, A), 401);
  assert.equal(await door(`/patients/${p1}/detail`, keys.THERAPIST_KEY), 404);
  assert.equal(await door('/v1/me', keys.ADMIN_KEY), 401);
  const s = session(p1); await post(A, '/v1/sessions', s);
  assert.equal(await door(`/patients/${p1}/detail?session=${s.id}`, keys.PULL_KEY), 200);
  assert.equal(await door(`/patients/${p2}/detail?session=${s.id}`, keys.PULL_KEY), 404);
});

test('export, delete, and deleting again after a restore', async () => {
  const P = id(), A = doctorWith(P);
  const s = session(P, { note: 'n', curve_chunks: 1 }), r = reading(P);
  const fill = async () => {
    await post(A, '/v1/sessions', s); await call(A, 'PUT', `/v1/sessions/${s.id}/curve/0`, { samples: [[0, 1, 1, 'L']] });
    await post(A, '/v1/readings', r); await post(A, `/v1/patients/${P}/settings`, settings({ id: P }));
    await post(A, `/v1/sessions/${s.id}/corrections`, { id: s.id, field: 'pain', value: 1, reason: 'x', ...DR });
  };
  await fill();
  const e = (await get(keys.ADMIN_KEY, `/admin/patients/${P}/export`)).j;
  assert.deepEqual([e.sessions.length, e.sessions[0].curve.length, e.readings[0].samples.length, e.notes[0].text, e.settings_history.length], [1, 1, 2, 'n', 1]);
  const left = () => ['measures', 'corrections', 'training_settings', 'notes', 'audit'].map((t) => `(SELECT COUNT(*) FROM ${t} WHERE patient_id='${P}')`).join('+') + `+(SELECT COUNT(*) FROM parts WHERE measure_id IN ('${s.id}','${r.id}'))`;
  assert.equal((await call(keys.ADMIN_KEY, 'DELETE', `/admin/patients/${P}`, { confirm: 'other' })).s, 400);
  const d = await call(keys.ADMIN_KEY, 'DELETE', `/admin/patients/${P}`, { confirm: P });
  assert.equal(d.j.add_to_deletion_list.id, P);
  assert.equal(sql(`SELECT ${left()} AS n`)[0].n, 0);
  await fill(); // what a restored backup would bring back
  assert.notEqual(sql(`SELECT ${left()} AS n`)[0].n, 0);
  assert.equal((await post(keys.ADMIN_KEY, '/admin/deletions', { ids: [P] })).s, 200);
  assert.equal(sql(`SELECT ${left()} AS n`)[0].n, 0);
});

test('every read, change and refusal is in the log', async () => {
  const s = session(p1); await post(A, '/v1/sessions', s); await get(A, `/v1/sessions/${s.id}`); await get(B, `/v1/sessions/${s.id}`);
  const log = (await get(keys.ADMIN_KEY, `/admin/audit?patient=${p1}`)).j.filter((x) => x.target === s.id).map((x) => [x.action, x.result]);
  assert.deepEqual(log.reverse(), [['session.add', 'ok'], ['read', 'ok'], ['read', 'no_access']]);
});
