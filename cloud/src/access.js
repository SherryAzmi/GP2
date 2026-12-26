// Which patients may this device use? Only the website knows, so it is asked, and the answer is kept for 5 minutes.
import { Fail, sha256, noAccess, isUuid } from './lib.js';

const KEEP_MS = 5 * 60e3;   // the website allows 120 questions an hour for each device
const MISS_MS = 60e3;       // a patient that is not in the kept answer may be new: ask again, once a minute

export async function device(request) {
  const token = (request.headers.get('Authorization') || '').replace(/^Bearer /, '');
  if (!/^mjar_[\w-]{20,90}$/.test(token)) throw new Fail(401, 'signed_out', 'This device is not connected.');
  const short = (h, max) => (request.headers.get(h) || '').replace(/[^\w./ -]/g, '').slice(0, max) || null;
  const id = (h) => (isUuid(request.headers.get(h)) ? request.headers.get(h) : null);
  return { token, device: await sha256(token), deviceId: id('X-Device-Id'), doctorId: id('X-Doctor-Id'), app: short('X-App', 40) };
}

async function ask(env, who, missed) {
  const cannot = () => new Fail(503, 'cannot_check', 'The Moalejii website did not answer, so access could not be checked. Try again.');
  let answer;
  try {
    const res = await fetch(new URL('/api/ar/patients', env.MOALEJII_URL), {
      headers: { Authorization: `Bearer ${who.token}`, Accept: 'application/json' }, redirect: 'manual', signal: AbortSignal.timeout(8000),
    });
    if (res.status === 401) answer = null;
    else if (res.status === 200) answer = (await res.json()).patients.map((p) => p.id).filter(isUuid);
    else throw new Error(String(res.status));
  } catch { throw cannot(); }
  if (!answer) {
    await env.DB.prepare('DELETE FROM access_cache WHERE device=?').bind(who.device).run();
    throw new Fail(401, 'signed_out', 'This device was disconnected on the website. Connect it again.');
  }
  const t = Date.now();
  await env.DB.prepare(`INSERT INTO access_cache (device, patients, checked_at, missed_at) VALUES (?1,?2,?3,?4)
    ON CONFLICT (device) DO UPDATE SET patients=?2, checked_at=?3, missed_at=MAX(missed_at, ?4)`).bind(who.device, JSON.stringify(answer), t, missed ? t : 0).run();
  return answer;
}

/** All patients of this device; refuses with 403 when one of "needed" is not among them. */
export async function allow(env, who, ...needed) {
  const kept = await env.DB.prepare('SELECT * FROM access_cache WHERE device=?').bind(who.device).first();
  const fresh = kept && Date.now() - kept.checked_at < KEEP_MS;
  let patients = fresh ? JSON.parse(kept.patients) : await ask(env, who, false);
  const missing = () => needed.some((p) => !patients.includes(p));
  if (missing() && fresh && Date.now() - kept.missed_at > MISS_MS) patients = await ask(env, who, true);
  if (missing()) throw noAccess();
  return patients;
}
