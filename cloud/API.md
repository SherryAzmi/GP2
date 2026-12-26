# knee-rehab API, version 1

The contract between the server (`cloud/`), Unity (`Assets/Scripts`), the phone (`KneePhone/`) and the Moalejii website.
Nobody changes it alone: a change here is a change in all of them.

## General
- JSON, UTF-8. Dates are UTC with milliseconds: `2026-12-25T18:30:00.000Z`. Ids are lower-case UUIDs made by the device.
- "Not measured" is `null`. Never `-1`, never `0`.
- `patient_id` is the patient's Moalejii account id. No patient name, phone, email or birth date is ever sent.
- `leg` is `"Left"` or `"Right"`. `origin` is `"Camera"`, `"Simulator"` or `"Mixed"`. `movement` is `"Bend"`, `"Straighten"` or `"Both"`
  (Unity's `Alternate` is sent as `Both`). What was not trained is `null`: bending only has `straightest: null`.
- Errors: `{"error": "<code>", "message": "<English>", "field": "<optional>"}`. Clients act on `error`, not on `message`.

| Status | `error` | What the client does with a queued item |
|---|---|---|
| 200 / 201 | | saved (200 = the very same item was already there): remove from the queue |
| 400 | `bad` | keep, mark "refused", do not retry by itself, continue with the next item |
| 401 | `signed_out` | keep, stop this doctor's queue, ask to connect again |
| 403 | `no_access` | keep, mark "no access", continue with the next item |
| 404 | `not_found` | |
| 409 | `conflict` | keep, mark "conflict", continue. For settings the body also has `current` |
| 413 | `too_long` | like 400 |
| 429 | `slow_down` | wait, retry |
| 503 | `cannot_check` | the website did not answer, so access could not be checked: retry later |
| 500 | `server` | a fault on the server (or any other answer): wait, retry |

## Who may do what
| Key | Header | Allowed |
|---|---|---|
| Device token `mjar_...` (from the website's Mobile AR pairing) | `Authorization: Bearer mjar_...` | `/v1/*`, only patients in that token's `GET {MOALEJII_URL}/api/ar/patients` |
| `PULL_KEY` (website) | `Authorization: Bearer ...` | `GET /patients/:id/sessions` and `GET /patients/:id/detail`, nothing else |
| Station send key | `X-Station-Key: ...` together with a device token | `POST /v1/live`, its own station |
| Station spray key | `Authorization: Bearer ...`, or `?key=` for the WebSocket only | listen on `GET /live`, its own station |
| `ADMIN_KEY` (owner, by hand) | `Authorization: Bearer ...` | `/admin/*` |
| Old `THERAPIST_KEY`, `DEVICE_KEY`, `PHONE_KEY` | as before | old paths, only while `LEGACY=on` |

Access answers are cached 5 minutes in D1 by a hash of the token. If a patient is not in a cached answer the website is asked again, at most
once a minute per token. No answer = `503 cannot_check` (fail closed). The website says who the *device* is, not who the doctor is, so
`doctor_id` / `doctor_name` are recorded as told by the app.

Clients also send `X-Device-Id` (a UUID kept on the device), `X-App` (`unity/1.0`, `phone/1.0`) and `X-Doctor-Id` (Moalejii user id): for the audit.

## Sessions (games and the AR check-up)
`POST /v1/sessions` (max 1 MB)

```json
{
  "id": "uuid", "patient_id": "uuid",
  "started_at": "...Z", "ended_at": "...Z",
  "game": "Beach", "kind": "game", "stage": 1, "movement": "Bend", "treated_leg": "Left",
  "origin": "Camera",
  "duration_s": 312.5, "planned": 10, "done": 10, "measured": 9, "stopped_early": false, "eased": false,
  "success_percent": 78, "score": 700, "passed": false,
  "safety_alerts": 0, "balance_pauses": 0, "pain": 3,
  "camera_angle": null, "seen_percent": null, "tracker": "mediapipe-heavy",
  "settings": { "text": "as shown to the doctor", "bend_targets": [20, 48], "hold_s": [1.5, 3], "support": true,
                "safety_limit": 100, "comfortable_max": 80, "extension_goal": 10, "attempt_s": 20, "rest_s": 5, "tolerance": 5 },
  "settings_version": 4,
  "legs": [ { "leg": "Left", "treated": true, "planned": 10, "done": 10, "measured": 9, "cleared": 7, "score": 700,
              "success_percent": 78, "safety_alerts": 0, "best_bend": 71.2, "avg_bend": 60.1, "straightest": null,
              "avg_hold_s": 2.1, "highest_target": 48, "lowest_target": 20 } ],
  "reps": [ { "n": 1, "leg": "Left", "movement": "Bend", "target": 40, "best": 44.1, "hold_s": 2, "result": "cleared", "data": {} } ],
  "curve_chunks": 1,
  "note": null,
  "doctor_id": "uuid", "doctor_name": "Dr Sara", "device_name": "Clinic PC", "app_version": "1.0"
}
```
- `game`: `Beach`, `Football`, `CheckUp`. `kind`: `game` or `checkup`. For a check-up `stage`, `planned`, `done`, `measured`,
  `success_percent`, `score`, `passed` are `null` and `reps` is empty.
- Rep `result`: `cleared`, `missed`, `not_measured`. `data` holds every other column the local file has (max 2 KB each, 500 reps).
- `settings` is any flat JSON up to 4 KB. `note` (max 2000 characters) is stored encrypted.
- Limits: angles 0..180, pain 0..10, percent 0..100. At most two `legs`, only the ones that were trained;
  `treated` is true exactly for the one whose `leg` = `treated_leg`. If only the other leg was trained nothing goes to the website (`other_leg`).
- Rep `movement` is `Bend`, `Straighten` or `Kick`.
- Answer: `201 {"id", "status": "saved"}`, or `200 {"id", "status": "already"}` for the same content, or `409 conflict` for the same id with
  different content (compared by a hash of the canonical JSON: keys sorted, `null` and missing are equal).
- Sending again after a void or correction is still "already".

`PUT /v1/sessions/:id/curve/:n` (n from 0, below `curve_chunks`; max 900 KB each) `{"samples": [[ms, angle|null, target|null, "L"|"R"], ...]}`.
`ms` counts from `started_at`; a `null` angle is a gap where the camera lost the leg. Same chunk again = 200; different = 409.
Sent after the session itself. A client's item is finished only when all chunks are in.

## Phone readings
`POST /v1/readings` (max 900 KB)
```json
{ "id": "uuid", "patient_id": "uuid", "started_at": "...Z", "ended_at": "...Z", "leg": "Left", "treated_leg": "Left", "movement": "Both",
  "origin": "Camera", "camera_angle": 85, "duration_s": 20.5, "best_bend": 101.2, "straightest": 4.0, "seen_percent": 93, "pain": null,
  "over_limit": false, "safety_limit": 110, "settings_version": 4,
  "tracker": "...", "samples": [[0, 12.5], [100, null]],
  "doctor_id": "uuid", "doctor_name": "Dr Sara", "device_name": "Pixel", "app_version": "1.0" }
```

## Reading back
- `GET /v1/patients/:pid` -> `{"settings": {...}|null, "sessions": [...], "readings": [...], "notes": [...]}`: newest first, up to 500 of each,
  without reps, curves and samples. Each session and reading also has `void_reason`, `voided_at`, `voided_by`, `moved_to`, `moved_from`,
  `site_date` (the date text on the website), `pulled_at`, `sent_to_website` (bool) and `not_sent_why` (`null`, `simulator`, `mixed`, `other_leg`, `cancelled`, `low_visibility`,
  `nothing_measured`, `out_of_range`), and `corrections: [{field, old, new, reason, doctor_name, at}]`; the values shown are the corrected ones.
- `GET /v1/sessions/:id` -> the full session with `reps` and `curve: [[ms, angle, target, leg], ...]` (`null` while chunks are missing).
- `GET /v1/readings/:id` -> the full reading with `samples`.
- `GET /v1/me` -> `{"ok": true, "patients": 5, "now": 1766700000000}`: is this device still connected? `now` is the server's clock (Unix milliseconds), so a
  device whose own clock is wrong can still send a correct `t` to `/v1/live`.

## Changing
- `POST /v1/sessions/:id/void` and `POST /v1/readings/:id/void` `{"reason": "...", "doctor_id", "doctor_name"}`. A second time = 200, nothing changes.
- `POST /v1/sessions/:id/corrections` and `/v1/readings/:id/corrections` `{"id": "uuid", "field": "pain", "value": 4, "reason": "...", "doctor_id", "doctor_name"}`.
  Fields: `pain`, `best_bend`, `straightest` (the treated leg; only if it was measured). The old value stays. After the website has pulled the row, it keeps the old value: the answer says `"website_has_old": true`.
- `POST /v1/sessions/:id/move` and `/v1/readings/:id/move` `{"to_patient": "uuid", "new_id": "uuid", "reason", "doctor_id", "doctor_name"}`: needs access to both
  patients; voids the original (reason starts with "moved") and makes a linked copy. If the right patient has the other knee treated, that leg's numbers count in the copy. The same `new_id` again = 200.
- `POST /v1/patients/:pid/notes` `{"id": "uuid", "about": "session uuid"|null, "text": "...", "replaces": "note uuid"|null, "doctor_id", "doctor_name"}`. Encrypted. An edit is a new row.
- `POST /v1/patients/:pid/settings`:
```json
{ "id": "uuid", "base_version": 3, "main_leg": "Left", "safety_limit": 100, "comfortable_max": 80, "extension_goal": 10, "support": true,
  "spray_allowed": false, "stages": {"beach_bend": 2, "beach_straighten": 1, "football": 1}, "notes": null,
  "reason": null, "doctor_id": "uuid", "doctor_name": "Dr Sara" }
```
  Answer `201 {"version": 4}`. `base_version` is 0 for the first. If it is not the newest: `409 {"error": "conflict", "current": {...}}`.
  Every change is a new row. Raising `safety_limit` needs a `reason`. `safety_limit` 20..150, `comfortable_max` <= `safety_limit`. Until the doctor decides, a client uses
  the safer of both: lower limit, lower comfortable max, higher extension goal, lower stages, support yes, spray no.

## Stations (live angle and spray)
- `POST /v1/stations` `{"id": "uuid", "name": "Room 1"}` -> `201 {"id", "send_key", "spray_key"}`, shown once, stored as hashes. Again with the same id by the same
  device makes new keys and the old ones stop.
- `POST /v1/live` with a device token and `X-Station-Key`: `{"type": "angle", "patient_id", "angle", "target", "limit", "leg", "t"}` (max 5 a second) or
  `{"type": "splash", "patient_id", "ms", "t"}`. `t` is Unix milliseconds; more than 3 s off is refused (`400 bad`, field `t`). `ms` is at most 2000. A splash also needs the
  patient's newest settings to have `spray_allowed: true`, otherwise `403 no_access`.
- While `LEGACY = "on"` there is also one single spray device with the fixed `DEVICE_KEY`: it gets every splash, from any computer, and `X-Station-Key` may be
  left out for a splash. The same checks apply. Meant for one device in a trial: turn it off before there are several rooms.
- `GET /live` (WebSocket) with the spray key, or with `X-Station-Key` for the therapist's monitor: gets that station's messages only, without `patient_id`.

## The website's pull
`GET /patients/:id/sessions` with `PULL_KEY`: a JSON array, oldest first, one row per session or phone reading:
`{"date", "game", "stage", "leg", "duration_s", "done", "planned", "stopped_early", "success_percent", "score", "best_bend", "avg_bend", "straightest", "safety_alerts", "balance_pauses", "pain"}`.
- `date` is `started_at` (1 ms later if that patient already has the same date, game and leg: the website tells rows apart by these). With two legs, `planned`, `done`,
  `score` and `success_percent` are the treated leg's. `game` is `Beach`, `Football`, `Check-up` or `Phone reading`. `leg` and all angles are the treated leg's.
- Only origin Camera, not voided, the treated leg, `seen_percent` null or >= 70, and at least one of `best_bend`, `straightest`, `pain` measured. A bend above 160 or a straightening above 60 goes as `null`.
- The first pull freezes `date`, `game`, `leg` and the values (`pulled_at`). A `pain` first given after that still goes. An unknown id (`connection-check`) answers `200 []`.

`GET /patients/:id/detail` with `PULL_KEY`: what `GET /v1/patients/:pid` returns. With `?session=:id` or `?reading=:id`: the full one, only if it belongs to `:id`.
For the website's "knee sessions" section (the last stage).

## Owner tools
- `GET /admin/patients/:id/export` -> everything about one patient, notes decrypted, also what the first version saved under this id.
- `DELETE /admin/patients/:id` `{"confirm": ":id"}` -> removes all rows; answers counts and the line to add to the deletion list kept outside D1. The audit keeps only that it happened.
- `POST /admin/deletions` `{"ids": [...]}` -> applies that list again after a restore.
- `GET /admin/audit?patient=:id`.

## Settings and secrets
Vars: `MOALEJII_URL`, `LEGACY` (`on` / `off`). Secrets, never in git: `PULL_KEY`, `ADMIN_KEY`, `NOTES_KEY` (`<version>:<base64 of 32 bytes>`, several separated by commas, the
first is used for new notes), and the old ones while `LEGACY=on`.

## Moalejii calls the clients make themselves (fixed; not ours to change)
Always https. Every non-GET browser-session call has `X-Requested-With: ngar`; the cookie `__Host-mj_sid` stays in memory only.
1. `POST /api/auth/login` `{email, password}` -> `{ok, mfa_required}`; then, if required, `POST /api/auth/mfa` `{code}`. 401 wrong, 423 locked, 429 slow down.
2. `GET /api/me` -> `user.role` must be `physio`, otherwise sign out at once and say this program is for physiotherapists.
3. No stored token for this doctor: `POST /api/physio/ar/pair` -> `{code}`; `POST /api/ar/pair` `{code, device_name}` (no cookie) -> `{token}`. Store it encrypted, per doctor.
4. `GET /api/physio/patients`; `GET /api/physio/patients/:id` (writes the patient's access log: only when the doctor opens the file); `POST /api/physio/link` `{code}`.
5. On every file open look at `rehab.rehab_id`: `null` -> `POST /api/physio/patients/:id/rehab` `{"rehab_id": ":id"}`; equal to the id -> fine; anything else -> stop, warn, start nothing.
6. `GET /api/physio/vr` lists readings still waiting. `POST /api/physio/metrics/:id/review` `{"action": "reject", "note"}` only after the doctor agrees.
7. Sign out: `POST /api/auth/logout`. The device token stays, encrypted, for the same doctor.
