# KneePhone: the doctor's phone app (معالجي · Moalejii)

An Android app (no Unity). The doctor signs in with the Moalejii website's email and password, picks a patient, and measures the knee
with the phone's camera. Readings go to our knee-rehab server, where Unity and the website read them.
What is sent and answered: `../cloud/API.md`. Name, logo, colours and font follow the website. The font, Readex Pro, is under the SIL Open Font License.

Measuring works like `KneeTracker` on the PC (YOLOX finds the person, RTMPose the joints), with the result rules of Unity's
`AngleMeasure`: a value counts when the knee stayed there 0.2 seconds. Everything is measured on the phone, also without internet.

## Privacy and safety
- Only the patient's face is blurred, in the same picture that is measured. Other people's faces, and a patient the app has not found, are not.
- No picture or video is saved or sent. The server gets angles, times, the leg and the patient's account id; no name.
- On the phone, the patient list, files and waiting readings are encrypted with a key in the phone's own key store. The password is never
  kept, and the medical history is only shown when asked for and never saved.
- 30 quiet minutes lock the app (PIN; without a PIN: sign in again), 12 hours sign out. Five wrong PINs: sign in again. Never during a measurement.
- Measuring needs the treated leg and the safety limit, which the doctor sets in Unity. Past the limit: words, sound and vibration.
- A reading that saw the knee less than 70% of the time is saved, but does not go to the website.

## Build
Needs Android Studio (for its SDK and Java). In this folder:

    ./get-models.ps1
    $env:JAVA_HOME = 'C:\Program Files\Android\Android Studio\jbr'
    ./gradlew assembleRelease "-Pmoalejii.url=https://<the website>"     # app/build/outputs/apk/release/app-release.apk
    ./gradlew testDebugUnitTest                                          # pictures of the screens: app/build/test-pictures

The two addresses are `moalejii.url` and `knee.url` in `gradle.properties`; only https is taken. **`moalejii.url` is empty until the accounts
go live, and an app built like that cannot sign in.**

To test against the real website and server code on this PC, start a local copy of both, run Unity's stack test once
(it sets the test patient's leg and limit), and set `GP2_STACK` to the folder of its `stack.json` before the tests.

## The release key: back it up
Releases are signed with the key in `<your user folder>/Moalejii-keys` (`moalejii-release.jks` and `keystore.properties`), outside the repository.
**Keep a copy of that folder in a second safe place.** Without it no update can be installed over the app any more. Never commit it.
The first version was signed with another key: remove it from the phone before installing this one. That deletes its readings, so write
down what is still needed first.

## Use
1. Android 8 or newer, 64-bit. Copy the APK to the phone, open it, and allow installing from that source.
2. Sign in, choose a PIN, pick the patient (new patients are made on the website; add them by their MJ- code).
3. "Measure the knee", check name, age and leg. Phone at the patient's side, hip height, 2-3 m away, whole body in view. If it can't be
   exactly at the side, set the camera's angle.
4. Pick bend, straighten or both, and record. Check the result, ask about pain, save. It uploads by itself; the line at the top says what still waits.

The app starts with the accurate model and changes to the lighter one if the phone needs more than 80 ms per picture.
This measures for follow-up; it is not a certified medical device. Compare it with a goniometer before relying on it.
