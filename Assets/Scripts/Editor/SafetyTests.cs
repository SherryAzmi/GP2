using System.Collections.Generic;
using NUnit.Framework;

/// <summary>The rules that keep a patient safe. Run: Window > General > Test Runner > EditMode.</summary>
public class SafetyTests
{
    const AngleOrigin Cam = AngleOrigin.Camera;

    [Test]
    public void WindUpIsNeverAboveTheLimitWhateverIsTyped()
    {
        for (float limit = 40f; limit <= 110f; limit += 5f)
        for (float comfort = 20f; comfort <= 140f; comfort += 5f)
        for (float straight = 0f; straight <= 40f; straight += 5f)
        for (float percent = 0.2f; percent <= 1.01f; percent += 0.1f)
        {
            bool ok = SafetyRules.TryWindUp(percent, comfort, limit, straight, out float target);
            Assert.LessOrEqual(target, limit - 5f + 0.001f);
            Assert.LessOrEqual(target, comfort + 0.001f);
            if (ok) Assert.GreaterOrEqual(target, straight + 10f - 0.001f);
        }
    }

    [Test]
    public void TheOldFiftyDegreeCaseIsRefused()
    {
        Assert.IsFalse(SafetyRules.TryWindUp(0.8f, 30f, 40f, 40f, out float target));
        Assert.AreEqual(30f, target, 0.001f); // it was 50
    }

    [Test]
    public void SprayNeedsARealMissSeenByTheCamera()
    {
        Assert.IsTrue(SafetyRules.MaySpray(true, true, Cam, true, false, false));
        Assert.IsFalse(SafetyRules.MaySpray(false, true, Cam, true, false, false), "not allowed for the patient");
        Assert.IsFalse(SafetyRules.MaySpray(true, false, Cam, true, false, false), "healthy leg");
        Assert.IsFalse(SafetyRules.MaySpray(true, true, AngleOrigin.Simulator, true, false, false), "camera never connected");
        Assert.IsFalse(SafetyRules.MaySpray(true, true, AngleOrigin.Mixed, true, false, false));
        Assert.IsFalse(SafetyRules.MaySpray(true, true, Cam, false, false, false), "camera lost the leg");
        Assert.IsFalse(SafetyRules.MaySpray(true, true, Cam, true, true, false), "over the limit");
        Assert.IsFalse(SafetyRules.MaySpray(true, true, Cam, true, false, true), "cleared");
    }

    [Test]
    public void PassNeedsEnoughMeasuredWaves()
    {
        Assert.IsTrue(SafetyRules.Passes(10, 10, 7, 0, Cam));
        Assert.IsTrue(SafetyRules.Passes(10, 8, 6, 0, Cam));
        Assert.IsFalse(SafetyRules.Passes(6, 1, 1, 0, Cam), "one good wave out of six proves nothing");
        Assert.IsFalse(SafetyRules.Passes(10, 7, 7, 0, Cam));
        Assert.IsFalse(SafetyRules.Passes(10, 10, 6, 0, Cam));
        Assert.IsFalse(SafetyRules.Passes(10, 10, 10, 1, Cam), "safety alert");
        Assert.IsFalse(SafetyRules.Passes(10, 10, 10, 0, AngleOrigin.Simulator));
        Assert.IsFalse(SafetyRules.Passes(10, 10, 10, 0, AngleOrigin.Mixed));
        Assert.IsFalse(SafetyRules.Passes(0, 0, 0, 0, Cam));
    }

    // ---- Best bend and straightest ----

    static AngleMeasure Feed(float dt, params float[] angles)
    {
        var m = new AngleMeasure();
        foreach (var a in angles) m.Add(a, dt);
        return m;
    }

    static float[] Repeat(float a, int n) { var r = new float[n]; for (int i = 0; i < n; i++) r[i] = a; return r; }

    static float[] Join(params float[][] parts) { var l = new List<float>(); foreach (var p in parts) l.AddRange(p); return l.ToArray(); }

    [Test]
    public void AHeldAngleIsMeasured()
    {
        var m = Feed(1f / 30f, Repeat(72f, 10));
        Assert.IsTrue(m.Has);
        Assert.AreEqual(72f, m.Bend, 0.001f);
        Assert.AreEqual(72f, m.Straight, 0.001f);
    }

    [Test]
    public void OneWrongPictureNeverBecomesARecord()
    {
        foreach (float wrong in new[] { 95f, 170f, 40f, 0f })
        {
            var m = Feed(1f / 30f, Join(Repeat(70f, 15), Repeat(wrong, 2), Repeat(70f, 15)));
            Assert.AreEqual(70f, m.Bend, 0.001f);
            Assert.AreEqual(70f, m.Straight, 0.001f);
        }
    }

    [Test]
    public void ShortOrPausedOrBrokenRunsMeasureNothing()
    {
        Assert.IsFalse(Feed(1f / 30f, Repeat(72f, 4)).Has);
        Assert.IsFalse(Feed(0f, Repeat(72f, 100)).Has, "paused");
        var m = new AngleMeasure();
        for (int i = 0; i < 20; i++) { if (i % 4 == 0) m.Break(); m.Add(80f, 1f / 30f); }
        Assert.IsFalse(m.Has, "the camera kept losing the leg");
    }

    [Test]
    public void FrameRateDoesNotChangeTheResult()
    {
        foreach (float fps in new[] { 15f, 30f, 72f, 120f })
        {
            var m = new AngleMeasure();
            for (float t = 0f; t < 4f; t += 1f / fps) m.Add(60f + 30f * UnityEngine.Mathf.Sin(t * 1.5f), 1f / fps);
            Assert.AreEqual(90f, m.Bend, 0.6f, fps + " fps");
        }
    }

    // ---- A whole session ----

    static SessionEntry Beach(string treated, string origin, params LegResult[] legs)
    {
        var e = new SessionEntry { game = "Beach", stage = 1, movement = "Bend", treatedLeg = treated, origin = origin };
        e.legs.AddRange(legs);
        PatientStore.Judge(e);
        return e;
    }

    static LegResult Bends(string leg, int cleared, float best, int measured = 10, int alerts = 0) => new LegResult
    {
        leg = leg, planned = 10, done = 10, measured = measured, cleared = cleared, bendPlanned = 10, bendMeasured = measured,
        bendCleared = cleared, hasBend = true, bestBend = best, avgBend = best, safetyAlerts = alerts,
    };

    [Test]
    public void TheHealthyLegNeverOpensAStage()
    {
        var both = Beach("Left", "Camera", Bends("Right", 10, 110f), Bends("Left", 4, 55f));
        Assert.IsFalse(both.passed);
        Assert.AreEqual(40, both.percent);
        Assert.AreEqual(55f, both.bestAngle, "the treated leg's bend, not the healthy one's");
        Assert.AreEqual(110f, both.bestRight);
        Assert.IsFalse(Beach("Left", "Camera", Bends("Right", 10, 110f)).passed, "healthy leg alone");
        Assert.IsTrue(Beach("Left", "Camera", Bends("Right", 2, 60f), Bends("Left", 9, 80f)).passed);
    }

    [Test]
    public void BendDoesNotOpenStraightenAndCancellingClosesAgain()
    {
        var p = new PatientRecord { operatedLeg = "Left" };
        var e = Beach("Left", "Camera", Bends("Left", 9, 80f));
        e.version = 1;
        p.history.Add(e);
        p.Recount();
        Assert.AreEqual(2, p.beach.Unlocked(WaveGameManager.Movement.Bend));
        Assert.AreEqual(1, p.beach.Unlocked(WaveGameManager.Movement.Straighten));
        Assert.AreEqual(1, p.beach.Unlocked(WaveGameManager.Movement.Alternate));
        p.VoidSession(e, "wrong patient");
        Assert.AreEqual(1, p.beach.Unlocked(WaveGameManager.Movement.Bend));
        Assert.AreEqual(0, p.beach.sessions);
        Assert.AreEqual(1, p.history.Count, "a measurement is never erased");
    }

    [Test]
    public void SimulatorAndAlertsNeverOpenAStage()
    {
        Assert.IsFalse(Beach("Left", "Simulator", Bends("Left", 10, 80f)).passed);
        Assert.IsFalse(Beach("Left", "Mixed", Bends("Left", 10, 80f)).passed);
        Assert.IsFalse(Beach("Left", "Camera", Bends("Left", 10, 80f, alerts: 1)).passed);
        Assert.IsTrue(Beach("Left", "Camera", Bends("Left", 10, 80f)).passed);
    }
}
