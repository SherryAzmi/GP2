# Test guide: physiotherapist side

Use a fake patient. Mark each line pass / fail.

## Before you start
1. Connect the Quest 3 (Link). For the doctor mode, turn on **passthrough over Link** in the Meta Horizon Link app (developer runtime features).
2. Run `Desktop\KneeRehab_Build\KneeRehab.exe`. It starts the camera app by itself (from the `KneeTracker` folder inside the build); do not move files out of that folder.
3. Put the camera at the patient's side, about hip height, 2-3 m away, whole body in view. Alt+Tab switches between the game and the camera window.
4. Make a **QR code containing only the text `KNEE`** (any QR generator), print it about 8 cm wide.

## A. Patient wears the headset (PATIENT)
| # | Do | Expect |
|---|---|---|
| 1 | First screen | Asks who wears the headset |
| 2 | New patient; set safety limit and straightening goal | Saved in the patient file |
| 3 | Start Beach stage 1, press Start on the setup screen | PC shows live angle, graph, "camera connected", Pause, Stop & save |
| 4 | Press Pause, then Resume | Game freezes; patient sees "Paused"; headset still moves normally |
| 5 | Finish all waves | Session in Session log |
| 6 | Click the session | Angle graph, no "SIMULATOR" text; save pain and a note |
| 7 | Start Beach again, press Stop & save half way | Log shows "stopped x/y" |
| 8 | Start Football; change values on the setup screen | Values are used; easier values show "eased" and do not unlock |
| 9 | Report, Export CSV | Files in Documents/KneeRehabReports |
| 10 | Check the PC screen during a game | Can you read the live view while the patient plays? |

## B. Doctor wears the headset (DOCTOR)
| # | Do | Expect |
|---|---|---|
| 1 | Press EXIT, choose DOCTOR, pick the patient, Start session | Offers AR check-up |
| 2 | Start it | You see the **real room**, the angle panel on the left, a bone shape |
| 3 | Show the KNEE QR code beside the knee | The bone shape jumps to it (may not work over Link: note it) |
| 4 | Without the marker, hold the right trigger | The bone shape follows your hand; release to leave it |
| 5 | Patient bends and straightens | Shin of the bone shape and the angle follow |
| 6 | Press Stop & save on the PC | "AR check-up" in Session log with its graph |

## C. Accuracy (for the report)
Hold the knee at 0°, 45°, 90° measured with a goniometer; write down the value on screen.

## D. Second headset (only if you get one; never tried)
1. Make an Android build that contains only `Assets/Scenes/CheckUp.unity` and install it on the second Quest.
2. On the PC create `second-headset.txt` next to `patients.json` containing the headset's IP address.
3. Both on the same Wi-Fi. The camera app and a game or check-up must be running on the PC.
The second headset receives the angles only: no patient data, and measurements cannot be entered from it.
Anyone on that Wi-Fi could send it false angles, so use a private network.

## If something fails
Write down the test number, what you saw, and the file `AppData\LocalLow\DefaultCompany\GP2\Player.log`.
