// Small tools shared by every part: answers, checks on what is sent, hashes and note encryption.

export class Fail extends Error {
  constructor(status, error, message, more = {}) { super(message); this.status = status; this.body = { error, message, ...more }; }
}
export const bad = (field, message = `${field} is not valid.`) => new Fail(400, 'bad', message, { field });
export const noAccess = () => new Fail(403, 'no_access', 'This device may not use this patient.');
export const notFound = () => new Fail(404, 'not_found', 'Not found.');
export const conflict = (message, more) => new Fail(409, 'conflict', message, more);
export const json = (data, status = 200) => Response.json(data, { status, headers: { 'Cache-Control': 'no-store' } });
export const now = () => new Date().toISOString();

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
export const isUuid = (v) => typeof v === 'string' && UUID.test(v);

// ---- checks: each takes (value, field) and returns the clean value or throws ----
const check = (ok) => (v, f) => { if (!ok(v)) throw bad(f); return v; };
export const uuid = check(isUuid);
export const bool = check((v) => typeof v === 'boolean');
export const num = (lo, hi) => check((v) => typeof v === 'number' && v >= lo && v <= hi);
export const int = (lo, hi) => check((v) => Number.isInteger(v) && v >= lo && v <= hi);
export const one = (...options) => check((v) => options.includes(v));
export const text = (max) => (v, f) => {
  if (typeof v !== 'string' || !v.trim() || v.length > max) throw bad(f);
  return v.replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/g, '');
};
export const time = check((v) => typeof v === 'string' && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$/.test(v) &&
  !Number.isNaN(Date.parse(v)) && new Date(v).toISOString() === v && v >= '2020' && Date.parse(v) < Date.now() + 86_000_000);
export const opt = (rule) => (v, f) => (v === undefined || v === null ? null : rule(v, f));
export const list = (rule, max) => (v, f) => {
  if (!Array.isArray(v) || v.length > max) throw bad(f);
  return v.map((x, i) => rule(x, `${f}[${i}]`));
};
// Only the named fields are kept, so anything extra (a name, a phone) is never stored.
export const shape = (rules) => (v, f = '') => {
  if (!v || typeof v !== 'object' || Array.isArray(v)) throw bad(f || 'body', 'An object was expected.');
  return Object.fromEntries(Object.entries(rules).map(([k, rule]) => [k, rule(v[k], f ? `${f}.${k}` : k)]));
};
// Free settings: simple values only, and nothing that looks like a person's details.
export const flat = (maxBytes) => (v, f) => {
  const simple = (x) => x === null || ['number', 'boolean'].includes(typeof x) || (typeof x === 'string' && x.length <= 1000);
  if (!v || typeof v !== 'object' || Array.isArray(v) || JSON.stringify(v).length > maxBytes) throw bad(f);
  for (const [k, x] of Object.entries(v)) {
    if (!/^\w{1,40}$/.test(k) || /name|phone|mail|birth|address/i.test(k)) throw bad(`${f}.${k}`);
    if (!simple(x) && !(Array.isArray(x) && x.length <= 50 && x.every(simple))) throw bad(`${f}.${k}`);
  }
  return v;
};
export const doctor = { doctor_id: uuid, doctor_name: text(120) };

export async function body(request, rule, max = 100_000) {
  const tooLong = () => new Fail(413, 'too_long', 'Too long.');
  if (Number(request.headers.get('Content-Length')) > max) throw tooLong();
  const raw = await request.text();
  if (raw.length > max) throw tooLong();
  let v;
  try { v = JSON.parse(raw); } catch { throw bad('body', 'Not valid JSON.'); }
  return rule(v);
}

// ---- hashes ----
export async function sha256(s) {
  const d = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(s));
  return [...new Uint8Array(d)].map((b) => b.toString(16).padStart(2, '0')).join('');
}
const sorted = (v) => {
  if (Array.isArray(v)) return v.map(sorted);
  if (!v || typeof v !== 'object') return v;
  return Object.fromEntries(Object.keys(v).sort().filter((k) => v[k] !== null && v[k] !== undefined).map((k) => [k, sorted(v[k])]));
};
export const hashOf = (v) => sha256(JSON.stringify(sorted(v)));
// Comparing hashes takes the same time wherever a wrong key differs.
export async function sameKey(given, key) {
  return !!key && !!given && (await sha256(given)) === (await sha256(key));
}
export const newKey = () => b64(crypto.getRandomValues(new Uint8Array(32))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=/g, '');

// ---- notes: AES-GCM. NOTES_KEY = "2:<base64>,1:<base64>": the first is used for new notes, the others can still be read ----
const b64 = (bytes) => { let s = ''; for (const b of bytes) s += String.fromCharCode(b); return btoa(s); };
const unb64 = (s) => Uint8Array.from(atob(s), (c) => c.charCodeAt(0));
async function noteKey(env, version) {
  const all = String(env.NOTES_KEY || '').split(',').map((x) => x.trim().split(':')).filter((x) => x.length === 2);
  const found = version ? all.find((x) => x[0] === version) : all[0];
  if (!found) throw new Error('NOTES_KEY is missing' + (version ? ` version ${version}` : ''));
  return [found[0], await crypto.subtle.importKey('raw', unb64(found[1]), 'AES-GCM', false, ['encrypt', 'decrypt'])];
}
export async function lock(env, plain) {
  if (plain === null) return null;
  const [version, key] = await noteKey(env);
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const data = await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, key, new TextEncoder().encode(plain));
  return `${version}.${b64(iv)}.${b64(new Uint8Array(data))}`;
}
export async function unlock(env, stored) {
  if (stored === null) return null;
  const [version, iv, data] = stored.split('.');
  const [, key] = await noteKey(env, version);
  return new TextDecoder().decode(await crypto.subtle.decrypt({ name: 'AES-GCM', iv: unb64(iv) }, key, unb64(data)));
}

// Who did what, when, from which device. "who" comes from access.js.
export const auditRow = (env, who, action, result, patient = null, target = null) => env.DB.prepare(
  'INSERT INTO audit (at, action, result, patient_id, target, device, device_id, app, doctor_id) VALUES (?,?,?,?,?,?,?,?,?)'
).bind(now(), action, result, patient, target, who.device ?? null, who.deviceId ?? null, who.app ?? null, who.doctorId ?? null);
