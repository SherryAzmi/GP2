// One patient's file: training settings with versions, notes, and everything together.
import { bad, conflict, json, now, body, shape, opt, uuid, bool, num, int, one, text, doctor, hashOf, lock, unlock, auditRow, isUuid, notFound } from './lib.js';
import { allow } from './access.js';
import { patientMeasures, noteRow, notesOf } from './measures.js';

const STAGE = int(1, 100);
const SETTINGS = shape({
  id: uuid, base_version: int(0, 1e6), main_leg: one('Left', 'Right'), safety_limit: num(20, 150), comfortable_max: num(5, 150), extension_goal: num(0, 90),
  support: bool, spray_allowed: bool, stages: shape({ beach_bend: STAGE, beach_straighten: STAGE, football: STAGE }), notes: opt(text(2000)), reason: opt(text(500)), ...doctor,
});

export async function settingsOf(env, patient) {
  const r = await env.DB.prepare('SELECT * FROM training_settings WHERE patient_id=? ORDER BY version DESC LIMIT 1').bind(patient).first();
  return r && { version: r.version, ...JSON.parse(r.doc), notes: await unlock(env, r.notes), reason: r.reason, doctor_id: r.doctor_id, doctor_name: r.doctor_name, at: r.at };
}

export async function saveSettings(request, env, who, patient) {
  if (!isUuid(patient)) throw notFound();
  await allow(env, who, patient);
  const b = await body(request, SETTINGS);
  if (b.comfortable_max > b.safety_limit) throw bad('comfortable_max', 'The comfortable bend cannot be above the safety limit.');
  if (b.extension_goal >= b.comfortable_max) throw bad('extension_goal', 'The straightening goal must be below the comfortable bend.');
  const hash = await hashOf(b);
  const same = async () => {
    const old = await env.DB.prepare('SELECT version, hash, patient_id FROM training_settings WHERE id=?').bind(b.id).first();
    if (!old) return null;
    if (old.hash !== hash || old.patient_id !== patient) throw conflict('Something different was already saved with this id.', { current: await settingsOf(env, patient) });
    return json({ version: old.version, status: 'already' });
  };
  const before = await same();
  if (before) return before;
  const current = await settingsOf(env, patient);
  const changed = async () => {
    await auditRow(env, who, 'settings', 'conflict', patient).run();
    return conflict('The settings were changed on another device.', { current: await settingsOf(env, patient) });
  };
  if ((current?.version ?? 0) !== b.base_version) throw await changed();
  if (current && b.safety_limit > current.safety_limit && !b.reason) throw bad('reason', 'Raising the safety limit needs a reason.');
  const { id, base_version, notes, reason, doctor_id, doctor_name, ...doc } = b;
  try {
    await env.DB.batch([
      env.DB.prepare('INSERT INTO training_settings (patient_id, version, id, hash, doc, notes, reason, doctor_id, doctor_name, at) VALUES (?,?,?,?,?,?,?,?,?,?)')
        .bind(patient, base_version + 1, id, hash, JSON.stringify(doc), await lock(env, notes), reason, doctor_id, doctor_name, now()),
      auditRow(env, who, 'settings', 'ok', patient, id),
    ]);
  } catch (e) { // another device wrote this version in the same moment
    if (!/UNIQUE/i.test(String(e))) throw e;
    const again = await same();
    if (again) return again;
    throw await changed();
  }
  return json({ version: base_version + 1, status: 'saved' }, 201);
}

export async function addNote(request, env, who, patient) {
  if (!isUuid(patient)) throw notFound();
  await allow(env, who, patient);
  const b = await body(request, shape({ id: uuid, about: opt(uuid), text: text(2000), replaces: opt(uuid), ...doctor }));
  const row = { ...b, patient_id: patient };
  const old = await env.DB.prepare('SELECT hash FROM notes WHERE id=?').bind(b.id).first();
  if (old) {
    if (old.hash !== (await hashOf(row))) throw conflict('Another note was already saved with this id.');
    return json({ id: b.id, status: 'already' });
  }
  if (b.about && !(await env.DB.prepare('SELECT 1 FROM measures WHERE id=? AND patient_id=?').bind(b.about, patient).first())) throw bad('about');
  if (b.replaces && !(await env.DB.prepare('SELECT 1 FROM notes WHERE id=? AND patient_id=?').bind(b.replaces, patient).first())) throw bad('replaces');
  await env.DB.batch([await noteRow(env, row), auditRow(env, who, 'note', 'ok', patient, b.id)]);
  return json({ id: b.id, status: 'saved' }, 201);
}

export async function file(env, patient) {
  const [settings, measures, notes] = await Promise.all([settingsOf(env, patient), patientMeasures(env, patient), notesOf(env, patient)]);
  return { settings, ...measures, notes };
}
export async function readFile(env, who, patient) {
  if (!isUuid(patient)) throw notFound();
  await allow(env, who, patient);
  await auditRow(env, who, 'read', 'ok', patient).run();
  return json(await file(env, patient));
}
