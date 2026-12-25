# Knee rehab VR: data we plan to save (for the doctor's review)

Please mark each line: keep, remove, or change.

## 1. Patient profile
| Data | Why | Stored where (proposed) |
|---|---|---|
| Patient ID (random code) | Links all records without using the name | PC and online |
| Name, phone | Identify and contact the patient | **PC only** |
| Age, height, weight | Describe the patient | PC and online |
| Surgery type and date, operated leg | Weeks since surgery | PC and online |
| Therapist name, notes | Follow-up | PC only |
| Safety bending limit (now 110° for everyone) | Per-patient limit | PC and online |
| Comfortable maximum bend, straightening goal | Set the targets | PC and online |

## 2. Each session
Date and time, game, stage, leg, duration, finished or stopped early, targets and hold times used, repetitions planned and done, success %, score, best bend, **best straightening**, average bend, safety alerts, balance pauses, walker/support used, **pain (0–10)**, therapist note.

**Knee angle (the main measure):** the whole angle curve of each session, many samples per second, with the target, kept on the clinic PC and shown as a graph. Online: live while a session runs and per-session best, average and straightest.

## 3. Each repetition (wave or kick)
Target angle, angle reached, hold time, success, time.

## 4. Live, during a session (online, for the spray device and the therapist)
Patient ID, knee angle, target, leg, game state, safety alert, time. No names or phones.

## Questions for the doctor
1. Which of these are needed? Anything missing (swelling, fatigue, walking distance)?
2. Is pain recorded before, after, or both?
3. Who sets each patient's safety limit, and what should the default be?
4. What straightening goal is safe?
5. May the system unlock harder stages by itself, or only with the therapist's approval?
6. May de-identified patient data be stored online (Cloudflare)? Is written consent needed?
7. Is water spray on the leg acceptable, and from which week after surgery?

Already built and saved on the clinic PC: everything in sections 1 and 2 (including best straightening, pain, note, safety limit and straightening goal). **Not yet online:** the cloud part is written and tested on the PC only, waiting for your approval.
