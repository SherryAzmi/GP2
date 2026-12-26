using System;
using System.Collections;
using System.IO;
using System.Net.Sockets;
using System.Text;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Plays the real scenes with a pretend camera app. Needs GP2_DATA pointing at an empty folder (they refuse to run
/// otherwise), so a test can never write into the clinic's patients.
/// </summary>
public class PlayTests
{
    static UdpClient udp;

    static void Camera(float left, float right, bool video = false)
    {
        udp ??= new UdpClient();
        var c = System.Globalization.CultureInfo.InvariantCulture;
        byte[] b = Encoding.UTF8.GetBytes("{" + (video ? "\"video\": true, " : "") + $"\"left\": {left.ToString(c)}, \"right\": {right.ToString(c)}}}");
        udp.Send(b, b.Length, "127.0.0.1", 5065);
    }

    static void NeedTestFolder()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GP2_DATA"))) Assert.Ignore("Set GP2_DATA to an empty folder first.");
        LogAssert.ignoreFailingMessages = true; // no headset on a test machine
    }

    static PatientRecord Patient(string game)
    {
        var p = PatientStore.Create("Test " + game);
        p.operatedLeg = "Left";
        p.safetyLimit = 100f;
        p.comfortableMaxAngle = 80f;
        p.sprayAllowed = true;
        PatientStore.Save();
        SessionConfig.Active = true;
        SessionConfig.PatientId = p.id;
        SessionConfig.Stage = 1;
        SessionConfig.Movement = WaveGameManager.Movement.Bend;
        return p;
    }

    [UnityTest, Timeout(280000)]
    public IEnumerator Beach_LostCameraIsNotAMissAndNeverSprays()
    {
        NeedTestFolder();
        EditorSceneManager.OpenScene("Assets/Scenes/BeachScene.unity");
        yield return new EnterPlayMode();
        LogAssert.ignoreFailingMessages = true;
        var p = Patient("beach");
        SessionConfig.Game = TrainingGame.Beach;
        // Scene objects started before the patient was chosen: load it again as the menu does.
        UnityEngine.SceneManagement.SceneManager.LoadScene("BeachScene");
        yield return null; yield return null;
        var game = UnityEngine.Object.FindFirstObjectByType<WaveGameManager>();
        for (int i = 0; i < 10; i++) { Camera(20f, 90f); yield return null; }
        game.wavesPerSession = 3;
        game.approachSeconds = 1f;
        game.RequestStart();
        int splashes = CloudSync.SplashesAsked;
        Time.timeScale = 2f;

        // Wave 1 cleared, wave 2 lost in the middle, wave 3 really missed. The healthy leg stays at 90 the whole time.
        int afterLost = -1;
        float until = Time.realtimeSinceStartup + 120f;
        while (p.history.Count == 0 && Time.realtimeSinceStartup < until)
        {
            var live = Draft();
            int done = live?.done ?? 0;
            if (done == 0) Camera(70f, 90f);
            else if (done == 1) Camera(-1f, 90f);
            else
            {
                if (afterLost < 0) afterLost = CloudSync.SplashesAsked;
                Camera(10f, 90f);
            }
            yield return null;
        }
        Time.timeScale = 1f;
        Assert.AreEqual(1, p.history.Count, "the session was saved");
        var e = p.history[0];
        Debug.Log("[PlayTest] beach " + JsonUtility.ToJson(e));
        Assert.AreEqual(splashes, afterLost, "no spray for the cleared wave or while the camera was lost");
        Assert.AreEqual(splashes + 1, CloudSync.SplashesAsked, "one spray for the real miss");
        Assert.AreEqual(3, e.done);
        Assert.AreEqual(2, e.measured);
        Assert.AreEqual(1, e.legs[0].cleared);
        Assert.AreEqual(50, e.percent);
        Assert.AreEqual("Camera", e.origin);
        Assert.IsTrue(e.hasBend);
        Assert.AreEqual(70f, e.bestAngle, 0.5f, "the treated leg's angle, not the healthy leg's 90");
        Assert.IsFalse(e.hasExtension, "only bending was trained");
        Assert.IsFalse(e.passed);
        Assert.IsFalse(File.Exists(Path.Combine(DataFolder.Path, "session-in-progress.json")));
        yield return new ExitPlayMode();
    }

    [UnityTest, Timeout(280000)]
    public IEnumerator Beach_SprayLooksAtTheWholeWaveAndALowerLimitStops()
    {
        NeedTestFolder();
        EditorSceneManager.OpenScene("Assets/Scenes/BeachScene.unity");
        yield return new EnterPlayMode();
        LogAssert.ignoreFailingMessages = true;
        var p = Patient("whole wave");
        SessionConfig.Game = TrainingGame.Beach;
        UnityEngine.SceneManagement.SceneManager.LoadScene("BeachScene");
        yield return null; yield return null;
        var game = UnityEngine.Object.FindFirstObjectByType<WaveGameManager>();
        for (int i = 0; i < 5; i++) yield return null;
        game.wavesPerSession = 6;
        game.approachSeconds = 2f;
        game.RequestStart();
        int splashes = CloudSync.SplashesAsked;
        Time.timeScale = 2f;

        // Wave 1: the camera connects in the middle. Wave 2: past the limit while the wave comes, then a miss.
        // Wave 3: a real miss. Then the limit goes down and the leg is in doubt (settings from another device).
        float until = Time.realtimeSinceStartup + 120f, inWave = 0f;
        int afterTwo = -1;
        while (p.history.Count == 0 && Time.realtimeSinceStartup < until)
        {
            int done = Draft()?.done ?? 0;
            inWave = Field<bool>(game, "waveActive") ? inWave + Time.deltaTime : 0f;
            if (done == 0) { if (inWave > 1f) Camera(10f, 90f); }
            else if (done == 1) Camera(inWave > 0.2f && inWave < 1f ? 110f : 10f, 90f);
            else
            {
                if (afterTwo < 0) afterTwo = CloudSync.SplashesAsked;
                Camera(10f, 90f);
                if (done == 3) { p.operatedLeg = ""; p.safetyLimit = 70f; }
            }
            yield return null;
        }
        Time.timeScale = 1f;
        Assert.AreEqual(1, p.history.Count, "the session was stopped and saved");
        var e = p.history[0];
        Debug.Log("[PlayTest] whole wave " + JsonUtility.ToJson(e));
        Assert.AreEqual(splashes, afterTwo, "no spray after simulator angles or after passing the limit");
        Assert.AreEqual(splashes + 1, CloudSync.SplashesAsked, "one spray for the real miss");
        StringAssert.Contains("Mixed", e.reps[0].data);
        StringAssert.Contains("Camera", e.reps[1].data);
        Assert.AreEqual(3, e.done);
        Assert.IsTrue(e.stoppedEarly);
        Assert.AreEqual("Left", e.treatedLeg, "the leg of the session, not the one changed meanwhile");
        yield return new ExitPlayMode();
    }

    [UnityTest, Timeout(280000)]
    public IEnumerator Beach_SimulatorNeverSpraysOrOpensAStage()
    {
        NeedTestFolder();
        EditorSceneManager.OpenScene("Assets/Scenes/BeachScene.unity");
        yield return new EnterPlayMode();
        LogAssert.ignoreFailingMessages = true;
        var p = Patient("simulator");
        SessionConfig.Game = TrainingGame.Beach;
        UnityEngine.SceneManagement.SceneManager.LoadScene("BeachScene");
        yield return null; yield return null;
        var game = UnityEngine.Object.FindFirstObjectByType<WaveGameManager>();
        for (int i = 0; i < 5; i++) yield return null;
        game.wavesPerSession = 2;
        game.approachSeconds = 1f;
        game.RequestStart();
        int splashes = CloudSync.SplashesAsked;
        Time.timeScale = 3f;
        float until = Time.realtimeSinceStartup + 90f;
        while (p.history.Count == 0 && Time.realtimeSinceStartup < until) yield return null;
        Time.timeScale = 1f;
        Assert.AreEqual(1, p.history.Count);
        Debug.Log("[PlayTest] simulator " + JsonUtility.ToJson(p.history[0]));
        Assert.AreEqual(splashes, CloudSync.SplashesAsked, "missed waves with the simulator must not spray");
        Assert.AreEqual("Simulator", p.history[0].origin);
        Assert.AreEqual(1, p.beach.Unlocked(WaveGameManager.Movement.Bend));
        yield return new ExitPlayMode();
    }

    [UnityTest, Timeout(280000)]
    public IEnumerator Football_BalanceAndCameraLossEndTheKickWithoutAMiss()
    {
        NeedTestFolder();
        EditorSceneManager.OpenScene("Assets/Scenes/TrainingGround.unity");
        yield return new EnterPlayMode();
        LogAssert.ignoreFailingMessages = true;
        var p = Patient("football");
        SessionConfig.Game = TrainingGame.Football;
        UnityEngine.SceneManagement.SceneManager.LoadScene("TrainingGround");
        yield return null; yield return null;
        var game = UnityEngine.Object.FindFirstObjectByType<KickGameManager>();
        for (int i = 0; i < 10; i++) { Camera(5f, 60f); yield return null; }
        Assert.IsTrue(game.usesSupport, "support is on unless the doctor says otherwise");
        game.kicksPerSession = 3;
        game.RequestStart();
        Time.timeScale = 2f;

        // Kick 1: a good one. Kick 2: balance lost after the wind-up. Kick 3: camera lost after the wind-up.
        float until = Time.realtimeSinceStartup + 150f, phase = 0f;
        int seen = 0;
        Vector3 home = game.head.position;
        bool moved = false;
        while (p.history.Count == 0 && Time.realtimeSinceStartup < until)
        {
            int done = Draft()?.done ?? 0;
            if (done != seen) { seen = done; phase = 0f; }
            bool kicking = Field<float>(game, "currentTarget") < 0f && Field<int>(game, "activeTarget") >= 0;
            if (kicking) phase += Time.deltaTime;
            if (done == 0) Camera(kicking ? Mathf.Max(4f, 50f - 200f * phase) : 50f, 60f);
            else if (done == 1)
            {
                Camera(50f, 60f);
                if (kicking && !moved) { game.head = new GameObject("LeaningHead").transform; game.head.position = home + Vector3.right * 1f; moved = true; }
            }
            else
            {
                if (moved) { game.head.position = home; moved = false; }
                if (!kicking) Camera(50f, 60f); else Camera(-1f, 60f);
            }
            yield return null;
        }
        Time.timeScale = 1f;
        Assert.AreEqual(1, p.history.Count, "the session was saved");
        var e = p.history[0];
        Debug.Log("[PlayTest] football " + JsonUtility.ToJson(e));
        Assert.AreEqual(3, e.done);
        Assert.AreEqual(1, e.measured, "only the good kick counts");
        Assert.AreEqual(1, e.legs[0].cleared);
        Assert.AreEqual(100, e.percent);
        Assert.IsFalse(e.passed, "one measured kick out of three opens nothing");
        Assert.AreEqual(50f, e.bestAngle, 1f);
        Assert.IsTrue(e.hasExtension);
        Assert.AreEqual(4f, e.bestExtension, 1f);
        yield return new ExitPlayMode();
    }

    [Serializable] class Draft_ { public SessionEntry entry = null; }

    static SessionEntry Draft()
    {
        string f = Path.Combine(DataFolder.Path, "session-in-progress.json");
        try { return File.Exists(f) ? JsonUtility.FromJson<Draft_>(File.ReadAllText(f))?.entry : null; }
        catch (IOException) { return null; }
    }

    static T Field<T>(object o, string name) =>
        (T)o.GetType().GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(o);
}
