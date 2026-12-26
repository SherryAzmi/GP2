# GP2: physiotherapist side, handoff

Written 2026-11-28 by Claude (Sonnet 5.5). Weekly usage on the first account was at 90 %, stages 1 and 2 were then built (see STATUS).

## 0. Paste this into the new account

> Read `C:\Users\Abood\Desktop\GP2_physiotherapist_handoff.md` and continue from the STATUS section. Work in `C:\Users\Abood\GP2`. Use the Unity CLI (not Unity MCP) to save tokens. Finish and test one stage at a time. Before my usage runs out, update the handoff file. I write in Arabic (Levantine) or English.

## STATUS (updated 2026-11-28, evening) - read this first
- Branch `physio-stage1` (local commits only, nothing pushed): stage 1 `5cded83`, stage 2, and the `com.unity.pipeline` package.
- **Stage 1 DONE and tested** in Play mode: logs/leaderboard keyed by patient id, stopped sessions saved, settings recorded (`SessionEntry.settings/stoppedEarly/easier/planned/done`), eased sessions do not unlock, safe save with `.bak`, name locked from menu.
- **Stage 2 DONE and tested:** `KickGame/FootballSetupPanel.cs`, `Scripts/SessionControls.cs` (PAUSE / STOP & SAVE on the PC, both games).
- Not checked: with headset and camera; mouse clicks by a person; how the PC overlay looks with Quest Link; patient HUD shows no "paused" text on the beach.
- **Stage 3 DONE (mostly tested):** per-patient safety limit and straightening goal (patient form), best straightening saved and charted, pain 0-10 + note + delete in Session log (click a row), delete patient in Edit profile. Tested: limit applied, extension saved, screens display. NOT tested by clicking: pain save, delete session, delete patient.
- **Stage 4 DONE:** `Scripts/TherapistMonitor.cs` (live angle, 20 s graph, target/limit, alerts, camera state on the PC), EXPORT CSV in Session log (to Documents/KneeRehabReports). Tested in Play mode. Not done: printable summary, auto-starting KneeTracker, linking its recording.
- **Stage 5 DONE locally, NOT deployed:** `cloud/` (Worker, D1 schema, Durable Object, README with deploy steps), `Assets/Scripts/CloudSync.cs`. Unity does nothing without `cloud.json` beside patients.json. Tested end to end against `wrangler dev`. Open: per-therapist login, deleting online when deleted locally, re-send happens only at the next session of that patient, http works only locally (use https).
- **Report button** (printable HTML) added. **Spray software DONE:** per-patient WATER SPRAY switch (off by default), splash message, `cloud/pretend-device.js`; tested locally. Not done: ESP32 firmware and hardware.
- **Knee angles (user: this is the data the physiotherapist needs):** every session records the full curve to `Sessions/angles_<id>_*.csv` (~20 Hz, marked camera or simulator) and Session log > click a row shows the graph. Curves are NOT uploaded online (live + summaries only); deleting a session/patient does not delete the CSV files.
- Leftovers DONE: optional dashboard PIN (Settings; hash in PlayerPrefs key `GP2.Pin`, delete that registry value if forgotten; files are NOT encrypted), leaderboard shows other players as "Player N", beach shows "Paused" to the patient, deleting a patient also removes their log files and scores (online copies are not removed). Deleting one session removes its angle file only.
- Tested by invoking the buttons in Play mode: pain save, CSV export (20 columns), delete session, delete patient, PIN wrong/right.
- **First screen = who wears the only headset (PATIENT / DOCTOR)**, as the user asked. DOCTOR → AR check-up: `Scripts/CheckUpSession.cs` + `Scenes/CheckUp.unity` (passthrough rig, live angle panel, hand-placed bone overlay with right trigger, STOP & SAVE, history entry game="CheckUp"). User chose this "AR check-up" behaviour. Tested without a headset only: **passthrough, trigger placement and panel position are UNVERIFIED**. Passthrough over Link usually must be enabled in the Meta Horizon Link app (developer runtime features). The overlay is placed by hand; the proposal says image anchor (not built).
- User has no second Quest 3.
- Added: image anchor = QR code with text `KNEE` via MRUK (unverified, may not work over Link); relay of knee angles to a second headset (`second-headset.txt`, tested to this PC only; Android build never made). Measurements cannot be set from a second headset (not built).
- **Spray device code: someone else will do it (user, 2026-11-28). Do not write it.** The earlier Unity splash message, switch and `cloud/pretend-device.js` stay for that person.
- **Windows build made:** `Desktop/KneeRehab_Build/KneeRehab.exe` with a copy of KneeTracker inside; `Scripts/Sensor/CameraAppLauncher.cs` starts it (build only) and closes it on exit. Verified: build runs, camera app starts and closes. Rebuild after code changes (BuildPipeline to that path; copy KneeTracker again if the folder is deleted).
- Next: user runs `Desktop/GP2_test_guide.md`, then fix what fails. Cloud deploy only after the doctor approves. Doctor list: `Desktop/GP2_data_for_doctor.md`. No Cloudflare resources created.
- Data backup: `AppData/LocalLow/DefaultCompany/GP2_backup_20261128`.
- Unity CLI works with the open Editor: `unity command --project-path . --caller plugin --skill unity-cli script eval '<C#>'`. After editing scripts run `UnityEditor.AssetDatabase.Refresh()` through it, then check `EditorUtility.scriptCompilationFailed` (`unity recompile` alone reported up_to_date).

## 1. Project in short

- `C:\Users\Abood\GP2`: Unity 6000.3.19f1, URP, Meta Quest 3 over Quest Link. VR knee rehab after knee replacement. Graduation project.
- Games: Beach (seated, wave: bend/straighten and hold) and Training Ground/football (standing, wind-up then kick).
- Knee angle: `C:\Users\Abood\Desktop\KneeTracker\knee_tracker.py` (webcam, RTMPose) sends `{"left":x,"right":y}` by UDP to 127.0.0.1:5065, read by `Assets/Scripts/Sensor/CameraPoseJoints.cs`.
- Branch `main` (HEAD `2362a58`). `camera-sensor` is older. Teammates SherryAzmi and Shahrat Hassan also commit. GitHub `SherryAzmi/GP2` is **public**: never commit patient data or keys.
- Proposal: `Desktop\TrainingGround_VR\Next-Gen Arthroplasty ... .pdf`. Other docs: `Assets/Docs/PROJECT_REPORT.md`.

## 2. What the user decided

1. The AR clinician view is **still required** (FR-03 bone overlay, FR-04 live graphs, NFR-02 < 40 ms, NFR-04 alerts in the clinician headset).
2. One or two headsets "depending". With one: patient in VR, physiotherapist on PC.
3. The physiotherapist enters the beach measurements before the game: in their VR if connected, otherwise on the PC as now.
4. The dashboard (SherryAzmi's) may be edited. Tell SherryAzmi first.
5. Camera data must show on the physiotherapist's screen.
6. Cloud: the user has a **paid Cloudflare account** (use it, not Firebase). Live data must also be on the internet for a device.
7. Spray device (fan + water tank, sprays the leg on a beach splash; receives only): **do it last**.
8. "Start with everything."

Suggested defaults (proposed to the user, not objected to): football gets a setup screen like the beach; record flexion, extension, reps, hold time, pain, balance, safety alerts; data stays local until the Cloudflare stage.

## 3. What exists (read from code, never run by Claude)

| File | What it does |
|---|---|
| `Assets/Scripts/Menu/MainMenu.cs` (~1140 lines, UI built in code) | Therapist dashboard: Home, Patients, Patient file, Start session, Progress, Session log, Settings |
| `Assets/Scripts/Menu/PatientStore.cs` | `PatientRecord`, `SessionEntry`, `SessionExtras`, `Stages` (5 per game, unlock at 70 %), `PatientStore` (patients.json), `SessionConfig` (menu to scene) |
| `Assets/Scripts/WaveGame/DoctorPanel.cs` | Beach setup panel: name, leg, movement, ranges, waves, hold. `ConfigureCanvas/PlaceInFront` can put it in world space (`panelsInPatientView`) |
| `Assets/Scripts/WaveGame/ResultsPanel.cs`, `Leaderboard.cs` | Beach results |
| `Assets/Scripts/WaveGame/WaveGameManager.cs` | `ApplySessionConfig` ~l.165, `ApplyDoctorSettings` ~l.186, Update/ESC ~l.218, `RecordSession` ~l.354, `safetyCeilingAngle` 110 |
| `Assets/Scripts/KickGame/KickGameManager.cs` | Update/ESC l.123, `RecordSession` ~l.248, `ApplySessionConfig` ~l.275. No setup panel |
| `SessionLogger.cs`, `KickLogger.cs` | CSVs in `persistentDataPath/Sessions` |

Data: `C:\Users\Abood\AppData\LocalLow\DefaultCompany\GP2`. On this PC: one patient with 0 sessions, so **saving to patient history has never been proven to work**.

## 4. Tooling state

- Unity CLI 1.0.0-beta.13 is installed (`unity`). On 2026-11-28 `com.unity.pipeline` 1.0.1 was added to `Packages/manifest.json` (**uncommitted**, the only change in the repo).
- Next: open the project in Unity, let it resolve the package, then:
  `unity status --until-ready --project-path C:\Users\Abood\GP2`
  `unity recompile --project-path C:\Users\Abood\GP2`
  `unity command --project-path C:\Users\Abood\GP2` (lists commands). Optional: `unity skill install claude-code --local`.
  Not yet verified: the Editor was closed.
- Installed too: Node, npm, wrangler 4.131.1 (Cloudflare CLI; login not checked), Python 3.12.

## 5. What is left, and how to do it

Test every stage with the keyboard (S bends, W straightens) before moving on. Don't edit `.unity` files by hand; most UI is built in code. Commit only when the user asks; branch first.

### Stage 1: correct saving (start here)
First do the baseline test: Play `MainMenu`, create a test patient, finish a full Beach and a Football session, press Esc, check the patient file, restart Play, check again.
1. Patient id: pass `SessionConfig.PatientId` to `SessionLogger`/`KickLogger` (new `patient_id` = id, keep name only on screen) and add `patientId` to `LeaderboardEntry`.
2. Stopped sessions: both managers call `SessionConfig.ReturnToMenu()` straight from Update. Add `SaveSession(bool completed)` used by the normal end and by ESC/menu. `SessionEntry` gets `completed`. A stopped session never unlocks a stage.
3. Actual settings: add to `SessionEntry`: targets (min/max, straighten easy/hard, wind-up %), waves/kicks planned and done, hold times, movement, support, balance pauses.
4. No unlock when the therapist made values easier than the stage (compare in `WaveGameManager`).
5. When launched from the menu, lock the name field in `DoctorPanel`.
6. `PatientStore.Save`: write to a temp file then replace, keep one `.bak`. If loading fails, don't overwrite the broken file with an empty list (current code would).
Done when: finished and stopped sessions both appear correctly after a restart.

### Stage 2: session control
- `FootballSetupPanel` modelled on `DoctorPanel` (reuse its static `Child/Label/ConfigureCanvas` helpers): leg, comfortable max, kicks, wind-up min/max %, hold, attempt time, full-extension angle, tolerance, support yes/no, lean limit, rest, safety limit. Add `ApplyDoctorSettings` to `KickGameManager`; `RequestStart()` already exists.
- Pause and "stop and save" for both games, by therapist only.
Done when: both games can be set up and stopped without the Unity Inspector.

### Stage 3: follow-up
- `PatientRecord`: safety limit, bend range, extension target; both games use them (`BeachStraighten*` currently from fixed stage tables).
- Track best extension (lowest angle) per session; chart it in Progress.
- Pain 0–10 and therapist note after each session. Edit/delete session and patient (with confirm). PIN. Leaderboard without other patients' names.
Done when: Progress shows bend and extension.

### Stage 4: live therapist screen on PC
- Therapist monitor separate from the headset view (check how screen-space overlay behaves with Quest Link; consider Display/spectator camera).
- Live angle graph, target and limit lines, reps, alerts, camera connected/lost, stop button. CSV export and printable summary.
- KneeTracker: optionally start it from Unity; link its recording to the session.

### Stage 5: Cloudflare
- Worker (API) + D1 (patients by id, sessions, settings, reps) + R2 (CSVs) + Durable Object WebSocket (live data). Therapist login (Access or own).
- Unity saves locally first, then uploads; queue when offline.
- Live message 10–20 Hz: id, angle, target, leg, state, alert, timestamp. No names/phones.
- Never put a Cloudflare token in Unity or git. User signs in with `wrangler login` themselves. Ask before creating resources or deploying. Fake patients until the supervisor approves.

### Stage 6: therapist headset + AR
- As far as known (verify), one PC runs only one headset over Quest Link, so the second Quest 3 likely needs its own Android build with passthrough, receiving data over local Wi-Fi.
- Setup screen in VR (PC fallback), bone overlay, live graphs, alerts.
- **Spike early:** (a) PC to headset network link and delay, (b) image anchor / printed marker alignment on Quest 3.
- NFR-02 (< 40 ms) is at risk: a 30 fps camera is already ~33 ms per frame. Measure and tell the supervisor.
- With one headset: AR only as a separate check-up mode.

### Last: spray device (NOT yours: another person builds the device code)
- Unity sends a "splash" event (device id, duration, time) from the wave-missed branch in `WaveGameManager` through the Worker. Suggested hardware ESP32. Pretend device script on PC first.
- Safety: only when the wound is fully healed and a clinician allows; off by default per patient; stop button; max spray time on the device; ignore old messages; off on disconnect/reboot; low voltage, electronics sealed away from water; watch for wet floor. Someone who knows electronics must check the build.

## 6. Open questions for the user / supervisor
- Which measures does Dr. Aseel Abu Alrub want? Who sets safety limits; is 110° right?
- Approval for online patient data (the proposal excludes cloud remote telehealth, 1.5.3) and for the water spray.
- Should stages unlock automatically? Arabic UI needed?
- Second Quest 3 and printed marker available for testing? Has SherryAzmi been told?

## 7. Not possible for Claude
SUS study, testing with real patients, judging headset comfort, real-knee camera accuracy, supervisor approvals, building the hardware.
