// The first version's paths, only while LEGACY=on: for the switch from the old programs to the new ones.
// Secrets, never committed: THERAPIST_KEY (the clinic PC), DEVICE_KEY (the spray device, listen only) and
// PHONE_KEY (the doctor's phone app: it can only add readings, so a lost phone can't be used to read patient data).

const json = (data, status = 200) => Response.json(data, { status });

const PATIENT = ['id', 'operated_leg', 'age', 'height_cm', 'weight_kg', 'surgery_type', 'surgery_date',
  'safety_limit', 'comfortable_max', 'extension_goal', 'updated'];
const SESSION = ['patient_id', 'date', 'game', 'stage', 'leg', 'duration_s', 'done', 'planned', 'stopped_early', 'eased',
  'success_percent', 'score', 'best_bend', 'avg_bend', 'straightest', 'safety_alerts', 'balance_pauses', 'pain', 'settings'];

const READING = ['id', 'patient_id', 'taken_at', 'leg', 'camera_angle', 'duration_s', 'max_bend', 'min_bend',
  'seen_percent', 'samples'];
const MAX_READING_BYTES = 400_000;
// A code, not a name: the clinic PC's 8-character id, or anything short with a digit in it (P001).
const PATIENT_CODE = /^(?=.*\d)[A-Za-z0-9_-]{1,32}$|^[0-9a-f]{8}$/i;

const between = (value, low, high) => typeof value === 'number' && value >= low && value <= high;

function readingProblem(r) {
  if (!r || typeof r !== 'object') return 'not a reading';
  if (!/^[0-9a-f-]{36}$/.test(r.id)) return 'id';
  if (typeof r.patient_id !== 'string' || !PATIENT_CODE.test(r.patient_id)) return 'patient_id';
  if (!/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$/.test(r.taken_at)) return 'taken_at';
  if (r.leg !== 'Left' && r.leg !== 'Right') return 'leg';
  if (!between(r.camera_angle, 1, 90)) return 'camera_angle';
  if (!between(r.duration_s, 0, 3600)) return 'duration_s';
  if (!between(r.max_bend, 0, 180) || !between(r.min_bend, 0, 180)) return 'bend';
  if (!between(r.seen_percent, 0, 100)) return 'seen_percent';
  if (!Array.isArray(r.samples) || r.samples.length > 10_000 ||
    !r.samples.every((s) => Array.isArray(s) && s.length === 2 && between(s[0], 0, 3.6e6) && between(s[1], 0, 180))) return 'samples';
  return null;
}

// The first version sends -1 for "not measured".
const empty = (column, v) => (v === undefined || (['pain', 'straightest'].includes(column) && v < 0) ? null : v);

// Only the listed columns are stored, so anything extra (a name, a phone) is dropped.
function upsert(env, table, columns, row) {
  return env.DB.prepare(
    `INSERT OR REPLACE INTO ${table} (${columns.join(',')}) VALUES (${columns.map(() => '?').join(',')})`
  ).bind(...columns.map((c) => empty(c, row[c])));
}

export async function legacy(request, env, url) {
  const key = (request.headers.get('Authorization') || '').replace('Bearer ', '') || url.searchParams.get('key');
  const therapist = !!env.THERAPIST_KEY && key === env.THERAPIST_KEY;
  const device = !!env.DEVICE_KEY && key === env.DEVICE_KEY;
  const phone = !!env.PHONE_KEY && key === env.PHONE_KEY;
  if (!therapist && !device && !phone) return json({ error: 'unauthorized' }, 401);

  const room = () => env.LIVE.get(env.LIVE.idFromName('clinic'));

  // Readings from the doctor's phone. The phone makes the id, so sending the same reading again changes nothing.
  if (url.pathname === '/readings' && request.method === 'POST' && (phone || therapist)) {
    const text = await request.text();
    if (text.length > MAX_READING_BYTES) return json({ error: 'too long' }, 413);
    let reading = null;
    try { reading = JSON.parse(text); } catch { /* reported just below */ }
    const problem = readingProblem(reading);
    if (problem) return json({ error: `bad reading: ${problem}` }, 400);
    const row = { ...reading, samples: JSON.stringify(reading.samples) };
    await env.DB.prepare(
      `INSERT OR IGNORE INTO readings (${READING.join(',')}) VALUES (${READING.map(() => '?').join(',')})`
    ).bind(...READING.map((c) => row[c])).run();
    return json({ saved: reading.id });
  }
  if (phone) return json({ error: 'forbidden' }, 403);

  // Device (or therapist) listens for live messages.
  if (url.pathname === '/live' && request.headers.get('Upgrade') === 'websocket') return room().fetch(request);
  if (!therapist) return json({ error: 'forbidden' }, 403);

  if (url.pathname === '/live' && request.method === 'POST') return room().fetch(request);

  if (url.pathname === '/sync' && request.method === 'POST') {
    const body = await request.json().catch(() => null);
    if (!body?.patient?.id) return json({ error: 'patient.id required' }, 400);
    const sessions = (body.sessions || []).filter((s) => s.date).slice(0, 200);
    await env.DB.batch([
      upsert(env, 'patients', PATIENT, body.patient),
      ...sessions.map((s) => upsert(env, 'sessions', SESSION, { ...s, patient_id: body.patient.id })),
    ]);
    return json({ saved: sessions.length });
  }

  const match = url.pathname.match(/^\/patients\/([\w-]+)\/sessions$/);
  if (match && request.method === 'GET') {
    const { results } = await env.DB.prepare('SELECT * FROM sessions WHERE patient_id = ? ORDER BY date')
      .bind(match[1]).all();
    return json(results);
  }
  const readings = url.pathname.match(/^\/patients\/([\w-]+)\/readings$/);
  if (readings && request.method === 'GET') {
    const { results } = await env.DB.prepare('SELECT * FROM readings WHERE patient_id = ? ORDER BY taken_at')
      .bind(readings[1]).all();
    return json(results.map((r) => ({ ...r, samples: JSON.parse(r.samples) })));
  }
  return json({ error: 'not found' }, 404);
}
