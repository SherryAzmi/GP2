// Sessions, check-ups and phone readings: saving, reading back, cancelling, correcting, moving, and the website's pull.
import {
  Fail, bad, conflict, notFound, json, now, body, shape, opt, uuid, bool, num, int, one, text, time, list, flat, doctor,
  hashOf, isUuid, lock, unlock, auditRow,
} from './lib.js';
import { allow } from './access.js';

const LEG = one('Left', 'Right');
const ANGLE = opt(num(0, 180));
const COUNT = opt(int(0, 10_000));
const PERCENT = opt(num(0, 100));
const common = {
  id: uuid, patient_id: uuid, started_at: time, ended_at: time, treated_leg: LEG, movement: one('Bend', 'Straighten', 'Both'),
  origin: one('Camera', 'Simulator', 'Mixed'), duration_s: num(0, 86_400), pain: opt(int(0, 10)), camera_angle: opt(num(0, 360)), seen_percent: PERCENT,
  tracker: opt(text(80)), settings_version: opt(int(0, 1e6)), device_name: opt(text(80)), app_version: opt(text(40)), ...doctor,
};
const SESSION = shape({
  ...common, game: one('Beach', 'Football', 'CheckUp'), kind: one('game', 'checkup'), stage: opt(int(0, 1000)),
  planned: COUNT, done: COUNT, measured: COUNT, stopped_early: bool, eased: bool, success_percent: PERCENT, score: opt(num(0, 1e9)),
  passed: opt(bool), safety_alerts: COUNT, balance_pauses: COUNT, settings: opt(flat(4096)),
  legs: list(shape({
    leg: LEG, treated: bool, planned: COUNT, done: COUNT, measured: COUNT, cleared: COUNT, score: opt(num(0, 1e9)), success_percent: PERCENT,
    safety_alerts: COUNT, best_bend: ANGLE, avg_bend: ANGLE, straightest: ANGLE, avg_hold_s: opt(num(0, 3600)), highest_target: ANGLE, lowest_target: ANGLE,
  }), 2),
  reps: list(shape({
    n: int(0, 10_000), leg: LEG, movement: one('Bend', 'Straighten', 'Kick'), target: opt(num(-180, 180)), best: ANGLE, hold_s: opt(num(0, 3600)),
    result: one('cleared', 'missed', 'not_measured'), data: opt(flat(2048)),
  }), 500),
  curve_chunks: int(0, 100), note: opt(text(2000)),
});
const READING = shape({
  ...common, leg: LEG, best_bend: ANGLE, straightest: ANGLE, over_limit: bool, safety_limit: opt(num(20, 150)),
  samples: list((v, f) => {
    if (!Array.isArray(v) || v.length !== 2) throw bad(f);
    return [num(0, 3.6e6)(v[0], f), ANGLE(v[1], f)];
  }, 36_000),
});
const CURVE = shape({ samples: list((v, f) => {
  if (!Array.isArray(v) || v.length !== 4) throw bad(f);
  return [num(0, 8.64e7)(v[0], f), ANGLE(v[1], f), opt(num(-180, 180))(v[2], f), one('L', 'R')(v[3], f)];
}, 40_000) });

function together(m) {
  if (m.ended_at < m.started_at) throw bad('ended_at');
  if (m.movement === 'Bend' && (m.straightest ?? null) !== null) throw bad('straightest', 'Only bending was trained.');
  if (m.movement === 'Straighten' && (m.best_bend ?? null) !== null) throw bad('best_bend', 'Only straightening was trained.');
}

// The treated leg's numbers. In a session they are in "legs", in a phone reading at the top.
function treated(doc, isReading) {
  if (isReading) return doc.leg === doc.treated_leg ? doc : null;
  return doc.legs.find((l) => l.leg === doc.treated_leg) ?? null;
}

const INSERT = `INSERT INTO measures (id, patient_id, kind, hash, started_at, game, treated_leg, origin, other_leg, seen_percent, best_bend, straightest, pain,
  doc, curve_chunks, device, saved_at, moved_from, site_date) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)`;
const GAME = { Beach: 'Beach', Football: 'Football', CheckUp: 'Check-up' };

// The website tells readings apart by date + game + leg, so two with the same start time get 1 ms between them.
async function siteDate(env, patient, game, leg, started) {
  const { results } = await env.DB.prepare('SELECT site_date FROM measures WHERE patient_id=? AND game=? AND treated_leg=? AND site_date>=? ORDER BY site_date LIMIT 100')
    .bind(patient, game, leg, started).all();
  const used = new Set(results.map((r) => r.site_date));
  let t = Date.parse(started);
  while (used.has(new Date(t).toISOString())) t++;
  return new Date(t).toISOString();
}

async function insert(env, who, doc, isReading, hash, more = {}) {
  const kind = isReading ? 'reading' : doc.kind;
  const game = isReading ? 'Phone reading' : GAME[doc.game];
  const t = treated(doc, isReading);
  const v = more.values ?? { best_bend: t?.best_bend ?? null, straightest: t?.straightest ?? null, pain: doc.pain };
  return env.DB.prepare(INSERT).bind(doc.id, doc.patient_id, kind, hash, doc.started_at, game, doc.treated_leg, doc.origin, t ? 0 : 1, doc.seen_percent,
    v.best_bend, v.straightest, v.pain, JSON.stringify(doc), doc.curve_chunks ?? 0, who.device, now(), more.movedFrom ?? null,
    await siteDate(env, doc.patient_id, game, doc.treated_leg, doc.started_at));
}
export const noteRow = async (env, n) => env.DB.prepare('INSERT INTO notes (id, patient_id, about, replaces, text, hash, doctor_id, doctor_name, at) VALUES (?,?,?,?,?,?,?,?,?)')
  .bind(n.id, n.patient_id, n.about, n.replaces, await lock(env, n.text), await hashOf(n), n.doctor_id, n.doctor_name, now());

export async function save(request, env, who, isReading) {
  const doc = await body(request, isReading ? READING : SESSION, isReading ? 900_000 : 1_000_000);
  together(doc);
  if (!isReading) {
    if ((doc.kind === 'checkup') !== (doc.game === 'CheckUp')) throw bad('kind');
    if (new Set(doc.legs.map((l) => l.leg)).size !== doc.legs.length) throw bad('legs');
    for (const l of doc.legs) {
      if (l.treated !== (l.leg === doc.treated_leg)) throw bad('legs', 'treated does not match treated_leg.');
      together({ ...doc, best_bend: l.best_bend, straightest: l.straightest });
    }
  }
  await allow(env, who, doc.patient_id);
  const hash = await hashOf(doc);
  const action = isReading ? 'reading.add' : 'session.add';
  const already = async () => {
    const old = await env.DB.prepare('SELECT hash, patient_id FROM measures WHERE id=?').bind(doc.id).first();
    if (!old) return null;
    if (old.hash === hash) return json({ id: doc.id, status: 'already' });
    await auditRow(env, who, action, 'conflict', doc.patient_id, doc.id).run();
    throw conflict('Something different was already saved with this id.');
  };
  const { samples, reps, note, ...rest } = doc;
  const part = (kind, data) => hashOf(data).then((h) => env.DB.prepare('INSERT INTO parts VALUES (?,?,0,?,?)').bind(doc.id, kind, h, JSON.stringify(data)));
  // A second try covers two devices saving the same start time at the same moment.
  for (let attempt = 0; ; attempt++) {
    const answer = await already();
    if (answer) return answer;
    try {
      await env.DB.batch([
        await insert(env, who, rest, isReading, hash),
        await part(isReading ? 'samples' : 'reps', isReading ? samples : reps),
        ...(note ? [await noteRow(env, { id: crypto.randomUUID(), patient_id: doc.patient_id, about: doc.id, replaces: null, text: note, doctor_id: doc.doctor_id, doctor_name: doc.doctor_name })] : []),
        auditRow(env, who, action, 'ok', doc.patient_id, doc.id),
      ]);
      return json({ id: doc.id, status: 'saved' }, 201);
    } catch (e) { if (attempt >= 3 || !/UNIQUE/i.test(String(e))) throw e; }
  }
}

/** The row, only if this device may use its patient. Without access the answer is the same as for an unknown id. */
async function find(env, who, id, isReading) {
  const row = isUuid(id) && await env.DB.prepare(`SELECT * FROM measures WHERE id=? AND kind ${isReading ? '=' : '<>'} 'reading'`).bind(id).first();
  if (!row) { await allow(env, who); throw notFound(); }
  try { await allow(env, who, row.patient_id); } catch (e) {
    if (e instanceof Fail && e.status === 403) {
      await auditRow(env, who, 'read', 'no_access', row.patient_id, id).run();
      throw notFound();
    }
    throw e;
  }
  return row;
}

export async function saveCurve(request, env, who, id, n) {
  const row = await find(env, who, id, false);
  if (n >= row.curve_chunks) throw bad('n', 'More curve pieces than the session announced.');
  const { samples } = await body(request, CURVE, 900_000);
  for (let i = 1; i < samples.length; i++) if (samples[i][0] < samples[i - 1][0]) throw bad(`samples[${i}]`, 'Times must go up.');
  const hash = await hashOf(samples);
  const r = await env.DB.prepare("INSERT OR IGNORE INTO parts VALUES (?,'curve',?,?,?)").bind(id, n, hash, JSON.stringify(samples)).run();
  if (r.meta.changes) return json({ id, n, status: 'saved' }, 201);
  const old = await env.DB.prepare("SELECT hash FROM parts WHERE measure_id=? AND kind='curve' AND n=?").bind(id, n).first();
  if (old.hash !== hash) throw conflict('A different curve piece was already saved.');
  return json({ id, n, status: 'already' });
}

// ---- reading back ----
const BEND_MAX = 160, STRAIGHT_MAX = 60, SEEN_MIN = 70; // the website drops values above the first two
function why(r) {
  if (r.void_reason !== null) return 'cancelled';
  if (r.origin !== 'Camera') return r.origin.toLowerCase();
  if (r.other_leg) return 'other_leg';
  if (r.seen_percent !== null && r.seen_percent < SEEN_MIN) return 'low_visibility';
  if (r.best_bend === null && r.straightest === null && r.pain === null) return 'nothing_measured';
  if (!(r.best_bend !== null && r.best_bend <= BEND_MAX) && !(r.straightest !== null && r.straightest <= STRAIGHT_MAX) && r.pain === null) return 'out_of_range';
  return null;
}
// The same rule in SQL, for the pull.
const GOES = `void_reason IS NULL AND origin='Camera' AND other_leg=0 AND (seen_percent IS NULL OR seen_percent>=${SEEN_MIN})
  AND (best_bend<=${BEND_MAX} OR straightest<=${STRAIGHT_MAX} OR pain IS NOT NULL)`;

function shown(row, corrections) {
  const doc = JSON.parse(row.doc);
  const values = { best_bend: row.best_bend, straightest: row.straightest };
  if (row.kind === 'reading') { if (!row.other_leg) Object.assign(doc, values); }
  else doc.legs = doc.legs.map((l) => (l.leg === row.treated_leg ? { ...l, ...values } : l));
  return {
    ...doc, pain: row.pain, void_reason: row.void_reason, voided_at: row.voided_at, voided_by: row.voided_by, moved_to: row.moved_to, moved_from: row.moved_from,
    site_date: row.site_date, pulled_at: row.pulled_at, sent_to_website: row.pulled_at !== null, not_sent_why: row.pulled_at === null ? why(row) : null, corrections,
  };
}
const correctionOf = (c) => ({ field: c.field, old: c.old, new: c.new, reason: c.reason, doctor_name: c.doctor_name, at: c.at });

export async function patientMeasures(env, patient) {
  const newest = (test) => env.DB.prepare(`SELECT * FROM measures WHERE patient_id=? AND kind ${test} 'reading' ORDER BY started_at DESC LIMIT 500`).bind(patient);
  const [s, r, c] = await env.DB.batch([newest('<>'), newest('='), env.DB.prepare('SELECT * FROM corrections WHERE patient_id=? ORDER BY at').bind(patient)]);
  const show = (row) => shown(row, c.results.filter((x) => x.measure_id === row.id).map(correctionOf));
  return { sessions: s.results.map(show), readings: r.results.map(show) };
}
export async function whole(env, row) {
  const [p, c] = await env.DB.batch([
    env.DB.prepare('SELECT kind, n, data FROM parts WHERE measure_id=? ORDER BY kind, n').bind(row.id),
    env.DB.prepare('SELECT * FROM corrections WHERE measure_id=? ORDER BY at').bind(row.id),
  ]);
  const get = (kind) => p.results.filter((x) => x.kind === kind).flatMap((x) => JSON.parse(x.data));
  const item = shown(row, c.results.map(correctionOf));
  if (row.kind === 'reading') return { ...item, samples: get('samples') };
  const complete = p.results.filter((x) => x.kind === 'curve').length === row.curve_chunks;
  return { ...item, reps: get('reps'), curve: complete ? get('curve') : null };
}
export async function readOne(env, who, id, isReading) {
  const row = await find(env, who, id, isReading);
  await auditRow(env, who, 'read', 'ok', row.patient_id, id).run();
  return json(await whole(env, row));
}

// ---- changing ----
const REASON = text(500);
export async function cancel(request, env, who, id, isReading) {
  const row = await find(env, who, id, isReading);
  const b = await body(request, shape({ reason: REASON, ...doctor }));
  if (row.void_reason !== null) return json({ id, status: 'already' });
  await env.DB.batch([
    env.DB.prepare('UPDATE measures SET void_reason=?, voided_at=?, voided_by=? WHERE id=? AND void_reason IS NULL').bind(b.reason, now(), b.doctor_name, id),
    auditRow(env, who, 'cancel', 'ok', row.patient_id, id),
  ]);
  return json({ id, status: 'cancelled', on_website: row.pulled_at !== null });
}

export async function correct(request, env, who, id, isReading) {
  const row = await find(env, who, id, isReading);
  const b = await body(request, shape({ id: uuid, field: one('pain', 'best_bend', 'straightest'), value: num(0, 180), reason: REASON, ...doctor }));
  if (b.field === 'pain') int(0, 10)(b.value, 'value');
  const old = await env.DB.prepare('SELECT * FROM corrections WHERE id=?').bind(b.id).first();
  if (old) {
    if (old.measure_id !== id || old.field !== b.field || old.new !== b.value) throw conflict('Another correction was already saved with this id.');
    return json({ id: b.id, status: 'already', website_has_old: row.pulled_at !== null });
  }
  if (row.void_reason !== null) throw bad('id', 'This one was cancelled.');
  if (b.field !== 'pain' && row[b.field] === null) throw bad('field', 'This was not measured, so there is nothing to correct.');
  // The old value is read inside the same transaction, so two corrections at once still give a true chain.
  const [, , after] = await env.DB.batch([
    env.DB.prepare(`INSERT INTO corrections SELECT ?, id, patient_id, ?, ${b.field}, ?, ?, ?, ?, ? FROM measures WHERE id=?`)
      .bind(b.id, b.field, b.value, b.reason, b.doctor_id, b.doctor_name, now(), id),
    env.DB.prepare(`UPDATE measures SET ${b.field}=? WHERE id=?`).bind(b.value, id),
    env.DB.prepare('SELECT * FROM measures WHERE id=?').bind(id),
    auditRow(env, who, 'correct', 'ok', row.patient_id, id),
  ]);
  const r = after.results[0];
  const hasOld = r.pulled_at !== null && !(b.field === 'pain' && r.pulled_pain === null);
  return json({ id: b.id, status: 'saved', website_has_old: hasOld }, 201);
}

export async function move(request, env, who, id, isReading) {
  const row = await find(env, who, id, isReading);
  const b = await body(request, shape({ to_patient: uuid, new_id: uuid, reason: REASON, ...doctor }));
  if (b.to_patient === row.patient_id) throw bad('to_patient', 'It already belongs to this patient.');
  await allow(env, who, b.to_patient);
  if (row.moved_to) {
    if (row.moved_to === b.new_id) return json({ id: b.new_id, status: 'already' });
    throw conflict('It was already moved.');
  }
  if (row.void_reason !== null) throw conflict('It was cancelled.');
  // The right patient may have the other knee treated: then other numbers count.
  const settings = await env.DB.prepare('SELECT doc FROM training_settings WHERE patient_id=? ORDER BY version DESC LIMIT 1').bind(b.to_patient).first();
  const leg = settings ? JSON.parse(settings.doc).main_leg : row.treated_leg;
  const doc = { ...JSON.parse(row.doc), id: b.new_id, patient_id: b.to_patient, treated_leg: leg };
  if (doc.legs) doc.legs = doc.legs.map((l) => ({ ...l, treated: l.leg === leg }));
  const same = leg === row.treated_leg;
  const values = same ? { best_bend: row.best_bend, straightest: row.straightest, pain: row.pain } : undefined;
  if (!same) {
    doc.pain = row.pain;
    // What the other knee passed opens no stage for this one.
    if (doc.passed) doc.passed = false;
    if (doc.settings) for (const k of ['passed_bend', 'passed_straighten']) if (doc.settings[k]) doc.settings[k] = false;
  }
  try {
    await env.DB.batch([
      await insert(env, who, doc, isReading, await hashOf({ moved: id, to: b.new_id }), { movedFrom: id, values }),
      env.DB.prepare('INSERT INTO parts SELECT ?, kind, n, hash, data FROM parts WHERE measure_id=?').bind(b.new_id, id),
      env.DB.prepare(`INSERT INTO corrections SELECT lower(hex(randomblob(16))), ?, ?, field, old, new, reason, doctor_id, doctor_name, at FROM corrections
        WHERE measure_id=? AND (field='pain' OR ?)`).bind(b.new_id, b.to_patient, id, same ? 1 : 0),
      env.DB.prepare('INSERT INTO notes SELECT lower(hex(randomblob(16))), ?, ?, NULL, text, hash, doctor_id, doctor_name, at FROM notes WHERE about=?').bind(b.to_patient, b.new_id, id),
      env.DB.prepare('UPDATE measures SET void_reason=?, voided_at=?, voided_by=?, moved_to=? WHERE id=?').bind(`moved: ${b.reason}`, now(), b.doctor_name, b.new_id, id),
      auditRow(env, who, 'move.from', 'ok', row.patient_id, id),
      auditRow(env, who, 'move.to', 'ok', b.to_patient, b.new_id),
    ]);
  } catch (e) { if (/UNIQUE/i.test(String(e))) throw conflict('It was already moved, or the new id is used.'); throw e; }
  return json({ id: b.new_id, status: 'moved', on_website: row.pulled_at !== null }, 201);
}

// ---- the website ----
// What the website got once never changes (it would import it a second time), except a pain first given later.
export async function pull(env, patient) {
  const [, rows] = await env.DB.batch([
    env.DB.prepare(`UPDATE measures SET pulled_bend = CASE WHEN pulled_at IS NULL AND best_bend<=${BEND_MAX} THEN best_bend ELSE pulled_bend END,
      pulled_straightest = CASE WHEN pulled_at IS NULL AND straightest<=${STRAIGHT_MAX} THEN straightest ELSE pulled_straightest END,
      pulled_pain = COALESCE(pulled_pain, pain), pulled_at = COALESCE(pulled_at, ?)
      WHERE patient_id=? AND ${GOES} AND (pulled_at IS NULL OR (pulled_pain IS NULL AND pain IS NOT NULL))`).bind(now(), patient),
    env.DB.prepare('SELECT * FROM measures WHERE patient_id=? AND pulled_at IS NOT NULL AND void_reason IS NULL ORDER BY site_date').bind(patient),
  ]);
  return json(rows.results.map((r) => {
    const d = JSON.parse(r.doc), l = treated(d, r.kind === 'reading');
    const own = (k) => (l ?? d)[k] ?? null; // the treated leg's own count, never the other leg's
    return {
      date: r.site_date, game: r.game, stage: d.stage ?? null, leg: r.treated_leg, duration_s: d.duration_s, done: own('done'), planned: own('planned'),
      stopped_early: d.stopped_early ?? false, success_percent: own('success_percent'), score: own('score'), best_bend: r.pulled_bend, avg_bend: l?.avg_bend ?? null,
      straightest: r.pulled_straightest, safety_alerts: r.kind === 'reading' ? Number(!!d.over_limit) : own('safety_alerts'), balance_pauses: d.balance_pauses ?? null, pain: r.pulled_pain,
    };
  }));
}
export async function detailOne(env, patient, id, isReading) {
  const row = isUuid(id) && await env.DB.prepare(`SELECT * FROM measures WHERE id=? AND patient_id=? AND kind ${isReading ? '=' : '<>'} 'reading'`).bind(id, patient).first();
  if (!row) throw notFound();
  return json(await whole(env, row));
}
export async function notesOf(env, patient) {
  const { results } = await env.DB.prepare('SELECT * FROM notes WHERE patient_id=? ORDER BY at DESC LIMIT 500').bind(patient).all();
  return Promise.all(results.map(async (n) => ({ id: n.id, about: n.about, replaces: n.replaces, text: await unlock(env, n.text), doctor_id: n.doctor_id, doctor_name: n.doctor_name, at: n.at })));
}
