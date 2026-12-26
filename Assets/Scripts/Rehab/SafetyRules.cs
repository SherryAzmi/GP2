using UnityEngine;

/// <summary>Where a session's knee angles came from. Only Camera counts as a patient's measurement.</summary>
public enum AngleOrigin { None, Simulator, Camera, Mixed }

/// <summary>
/// The rules that keep a patient safe, in one place and without any scene, so they can be tested.
/// Numbers a clinician must approve: <see cref="MinMeasured"/> and <see cref="LimitMargin"/>.
/// </summary>
public static class SafetyRules
{
    /// <summary>No target is ever closer to the safety limit than this, degrees.</summary>
    public const float LimitMargin = 5f;
    /// <summary>Smallest movement a kick asks for: the wind-up is at least this far from the straight-leg angle.</summary>
    public const float MinKickRange = 10f;
    /// <summary>Share of the planned waves / kicks that must be measured before a session can open a stage.</summary>
    public const float MinMeasured = 0.8f;

    /// <summary>A missed wave counts only when the camera's angle was up to date for at least this share of the hold.</summary>
    public const float MinFresh = 0.7f;

    /// <summary>The highest bend that may be asked of a patient.</summary>
    public static float TopTarget(float comfortableMax, float limit) => Mathf.Min(comfortableMax, limit - LimitMargin);

    /// <summary>Football wind-up. False when the patient's numbers leave no safe target: the session must not start.</summary>
    public static bool TryWindUp(float percent, float comfortableMax, float limit, float straightLeg, out float target)
    {
        float top = TopTarget(comfortableMax, limit), low = straightLeg + MinKickRange;
        target = Mathf.Min(Mathf.Max(percent * comfortableMax, low), top);
        return low <= top;
    }

    /// <summary>
    /// The spray may only answer a real miss: allowed for this patient, the camera saw the treated leg during the
    /// whole wave, the knee never passed the limit, and the angle is not from the simulator.
    /// </summary>
    public static bool MaySpray(bool allowed, bool treatedLeg, AngleOrigin origin, bool seenAllWave, bool overLimit, bool cleared)
        => allowed && treatedLeg && origin == AngleOrigin.Camera && seenAllWave && !overLimit && !cleared;

    /// <summary>Does this result open the next stage? Lost waves are not failures, but too many of them prove nothing.</summary>
    public static bool Passes(int planned, int measured, int cleared, int safetyAlerts, AngleOrigin origin)
        => origin == AngleOrigin.Camera && safetyAlerts == 0 && planned > 0
           && measured >= Mathf.CeilToInt(planned * MinMeasured - 0.0001f)
           && cleared >= Stages.PassFraction * measured - 0.0001f;
}
