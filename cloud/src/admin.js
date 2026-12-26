// The owner's tools, used by hand: export, delete, and the access log.
import { bad, json, notFound, body, shape, list, uuid, text, now, isUuid, sha256, auditRow } from './lib.js';
import { file } from './patient.js';
import { whole } from './measures.js';

const OWNER = { app: 'admin' };

async function remove(env, id) {
  const del = (sql) => env.DB.prepare(sql).bind(id);
  const names = ['parts', 'measures', 'corrections', 'training_settings', 'notes', 'audit', 'old_patients', 'old_sessions', 'old_readings'];
  const results = await env.DB.batch([
    del('DELETE FROM parts WHERE measure_id IN (SELECT id FROM measures WHERE patient_id=?)'),
    ...['measures', 'corrections', 'training_settings', 'notes', 'audit'].map((t) => del(`DELETE FROM ${t} WHERE patient_id=?`)),
    del('DELETE FROM patients WHERE id=?'), del('DELETE FROM sessions WHERE patient_id=?'), del('DELETE FROM readings WHERE patient_id=?'),
    env.DB.prepare('DELETE FROM access_cache'), // it lists patient ids
    auditRow(env, OWNER, 'delete', 'ok', null, (await sha256(id)).slice(0, 16)),
  ]);
  return Object.fromEntries(names.map((n, i) => [n, results[i].meta.changes]));
}

export async function admin(request, env, url) {
  const m = url.pathname.match(/^\/admin\/patients\/([\w-]{1,64})(\/export)?$/);
  if (m && m[2] && request.method === 'GET') {
    const id = m[1];
    await auditRow(env, OWNER, 'export', 'ok', id).run();
    const [rows, settings, old, oldReadings, audit] = await env.DB.batch([
      env.DB.prepare('SELECT * FROM measures WHERE patient_id=? ORDER BY started_at').bind(id),
      env.DB.prepare('SELECT version, doc, reason, doctor_name, at FROM training_settings WHERE patient_id=? ORDER BY version').bind(id),
      env.DB.prepare('SELECT * FROM sessions WHERE patient_id=? ORDER BY date').bind(id),
      env.DB.prepare('SELECT * FROM readings WHERE patient_id=?').bind(id),
      env.DB.prepare('SELECT at, action, result, target, doctor_id FROM audit WHERE patient_id=? ORDER BY n').bind(id),
    ]);
    const all = [];
    for (const r of rows.results) all.push(await whole(env, r));
    const { settings: current, notes } = await file(env, id);
    return json({
      patient_id: id, exported_at: now(), sessions: all.filter((x) => !x.samples), readings: all.filter((x) => x.samples), settings: current, notes,
      settings_history: settings.results.map(({ doc, ...s }) => ({ ...s, ...JSON.parse(doc) })), first_version_sessions: old.results, first_version_readings: oldReadings.results, access_log: audit.results,
    });
  }
  if (m && !m[2] && request.method === 'DELETE') {
    const b = await body(request, shape({ confirm: text(64) }));
    if (b.confirm !== m[1]) throw bad('confirm', 'Repeat the patient id to confirm.');
    return json({ removed: await remove(env, m[1]), add_to_deletion_list: { id: m[1], at: now() } });
  }
  if (url.pathname === '/admin/deletions' && request.method === 'POST') {
    const { ids } = await body(request, shape({ ids: list(text(64), 1000) }));
    for (const id of ids) await remove(env, id);
    return json({ removed: ids.length });
  }
  if (url.pathname === '/admin/audit' && request.method === 'GET') {
    const id = url.searchParams.get('patient');
    const { results } = await env.DB.prepare(`SELECT * FROM audit ${id ? 'WHERE patient_id=?' : ''} ORDER BY n DESC LIMIT 1000`).bind(...(id ? [id] : [])).all();
    return json(results);
  }
  throw notFound();
}
