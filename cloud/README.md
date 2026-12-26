# knee-rehab server (Cloudflare Worker + D1)

Keeps the details of every knee session for the Unity games, the phone app and the Moalejii website. The website holds the accounts and the
patients; here a patient is only their Moalejii id. What each part sends and gets is in [API.md](API.md).

**What is online today is the first version** (since 2026-12-18). Everything new here has only run on this PC. Store real patient data online
only after the doctor / supervisor approves it.

## Test on this PC (nothing goes online)

    node --test test/

It starts its own server with made-up data (needs `wrangler` installed globally, ports 8798 and 8799 free) and takes under a minute.
The tests together with a local copy of the website are not in this repository.

## Keys
Never in git. For local work they go in `.dev.vars`; online with `wrangler secret put <NAME>`.

| Name | Who has it | Opens |
|---|---|---|
| `PULL_KEY` | the website's owner | reading every patient's sessions and notes (it changes nothing). Treat it like a password |
| `ADMIN_KEY` | you | export, delete, the access log |
| `NOTES_KEY` | you, **with a copy in a safe place** | the encrypted notes: `1:<base64 of 32 random bytes>`. Lost key = lost notes |
| `THERAPIST_KEY`, `DEVICE_KEY`, `PHONE_KEY` | first version only | the old paths, while `LEGACY = "on"` |

A new notes key goes in front, and the old one stays behind it so old notes can still be read: `2:<new>,1:<old>`.
Doctors have no key: Unity and the phone use the device token they get from the website when the doctor signs in.
Unity gets station keys from the server itself (one computer and its spray device).

## Go online (only after approval, in this order)
1. Back up: `wrangler d1 export knee-rehab --remote --output backup.sql` (health data: keep it encrypted, not in this folder).
2. Put the website's address in `MOALEJII_URL` in `wrangler.toml`. Leave `LEGACY = "on"`.
3. `wrangler d1 migrations apply knee-rehab --remote`. It keeps the old tables.
4. `node make-keys.js` (makes `PULL_KEY`, `ADMIN_KEY` and `NOTES_KEY`, keeps a copy in your user folder), then `wrangler deploy`.
5. The website's owner changes to the new pull key; check that importing works.
6. Update Unity, the phones, then the spray device (new address and its station's key).
7. `LEGACY = "off"`, deploy, and `wrangler secret delete` the three old keys.

## Backup, restore and deleting a patient
- D1 can go back 7 days (free plan) or 30 days (paid): `wrangler d1 time-travel`. Also export regularly, as in step 1.
- Deleting (a patient's legal request): `DELETE /admin/patients/<id>`. The answer has a line for the **deletion list**: keep that list in a file outside
  the database. After every restore, send its ids to `POST /admin/deletions`, or the deleted patient comes back.
- The website cannot delete here. Its owner must tell the person responsible for this server about every deleted account. Unity PCs, phones and
  old backups must be cleaned too.

## Spray device
Test the server without hardware: `node pretend-device.js http://127.0.0.1:8788 <spray key>`.
Test the hardware without a server, Unity or a patient: `node test-splash.js`.
It gets a spray only from its own station, and only for a patient whose settings allow it.
During the trial one device can use the fixed `DEVICE_KEY` instead, without a station (see API.md).

Rules for the real device: only on a fully healed wound with clinician approval; off at boot and on
disconnect; maximum spray time and gap enforced on the device; ignore old messages; a physical off switch;
low voltage, electronics sealed away from the water; watch for a wet floor. Needs a clock (NTP) to judge
message age. Have someone who knows electronics check it before it goes near a person.
