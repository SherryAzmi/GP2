-- Everything for the shared Moalejii accounts. patient_id is the patient's Moalejii account id; no names are stored.

-- One row per game session, AR check-up or phone reading. Never overwritten: changes go to "corrections" or the void columns.
CREATE TABLE measures (
  id TEXT PRIMARY KEY,
  patient_id TEXT NOT NULL,
  kind TEXT NOT NULL,                 -- game, checkup, reading
  hash TEXT NOT NULL,                 -- of what was sent, to tell "sent twice" from "two different things"
  started_at TEXT NOT NULL,
  game TEXT NOT NULL,                 -- as the website sees it: Beach, Football, Check-up, Phone reading
  treated_leg TEXT NOT NULL,
  origin TEXT NOT NULL,               -- Camera, Simulator, Mixed
  other_leg INTEGER NOT NULL,         -- 1 = the treated leg was not measured
  seen_percent REAL,
  best_bend REAL, straightest REAL, pain REAL,   -- treated leg, newest corrected values; NULL = not measured
  doc TEXT NOT NULL,                  -- the rest, as sent (JSON), without repetitions, curve and note
  curve_chunks INTEGER NOT NULL DEFAULT 0,
  device TEXT NOT NULL, saved_at TEXT NOT NULL,
  void_reason TEXT, voided_at TEXT, voided_by TEXT,
  moved_to TEXT, moved_from TEXT UNIQUE,
  site_date TEXT NOT NULL,            -- the date text the website gets; never changes, unique for patient + game + leg
  pulled_at TEXT, pulled_bend REAL, pulled_straightest REAL, pulled_pain REAL   -- what the website got
);
CREATE UNIQUE INDEX measures_site ON measures (patient_id, game, treated_leg, site_date);
CREATE INDEX measures_patient ON measures (patient_id, started_at);

-- Repetitions, knee-angle curve and phone samples, in pieces below D1's row limit.
CREATE TABLE parts (
  measure_id TEXT NOT NULL, kind TEXT NOT NULL, n INTEGER NOT NULL, hash TEXT NOT NULL, data TEXT NOT NULL,
  PRIMARY KEY (measure_id, kind, n)
);

CREATE TABLE corrections (
  id TEXT PRIMARY KEY, measure_id TEXT NOT NULL, patient_id TEXT NOT NULL, field TEXT NOT NULL,
  old REAL, new REAL NOT NULL, reason TEXT NOT NULL, doctor_id TEXT, doctor_name TEXT, at TEXT NOT NULL
);
CREATE INDEX corrections_patient ON corrections (patient_id);

-- Every change is a new version, so the history stays. The key makes two devices unable to write the same version.
CREATE TABLE training_settings (
  patient_id TEXT NOT NULL, version INTEGER NOT NULL, id TEXT NOT NULL UNIQUE, hash TEXT NOT NULL,
  doc TEXT NOT NULL, notes TEXT,      -- notes are encrypted
  reason TEXT, doctor_id TEXT, doctor_name TEXT, at TEXT NOT NULL,
  PRIMARY KEY (patient_id, version)
);

CREATE TABLE notes (
  id TEXT PRIMARY KEY, patient_id TEXT NOT NULL, about TEXT, replaces TEXT,
  text TEXT NOT NULL,                 -- encrypted: <key version>.<iv>.<text>
  hash TEXT NOT NULL, doctor_id TEXT, doctor_name TEXT, at TEXT NOT NULL
);
CREATE INDEX notes_patient ON notes (patient_id);

-- One Unity computer and its spray device. Only hashes of the keys are kept.
CREATE TABLE stations (
  id TEXT PRIMARY KEY, name TEXT NOT NULL, device TEXT NOT NULL,
  send_hash TEXT NOT NULL UNIQUE, spray_hash TEXT NOT NULL UNIQUE, at TEXT NOT NULL
);

-- The website's last answer about a device, for 5 minutes.
CREATE TABLE access_cache (device TEXT PRIMARY KEY, patients TEXT NOT NULL, checked_at INTEGER NOT NULL, missed_at INTEGER NOT NULL DEFAULT 0);

CREATE TABLE audit (
  n INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, action TEXT NOT NULL, result TEXT NOT NULL,
  patient_id TEXT, target TEXT, device TEXT, device_id TEXT, app TEXT, doctor_id TEXT
);
CREATE INDEX audit_patient ON audit (patient_id, n);
