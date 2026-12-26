using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Best bend and straightest knee of one attempt, the same way in every program (the phone app has the same class):
/// a value only counts when the knee stayed there for <see cref="HoldSeconds"/>, so one wrong picture can never
/// become a record. Impossible jumps and moments without a fresh angle start the count again.
/// </summary>
public class AngleMeasure
{
    public const float HoldSeconds = 0.2f;
    /// <summary>More than this between two readings is a tracking mistake, not a knee.</summary>
    public const float JumpDegrees = 40f;
    /// <summary>A longer gap between readings is not a hold.</summary>
    public const float GapSeconds = 0.25f;

    readonly List<Vector2> window = new List<Vector2>(); // time, angle
    float clock;

    public bool Has { get; private set; }
    public float Bend { get; private set; }
    public float Straight { get; private set; }

    public void Add(float angle, float deltaTime)
    {
        if (deltaTime <= 0f) return; // paused
        clock += deltaTime;
        if (window.Count > 0 && (deltaTime > GapSeconds || Mathf.Abs(angle - window[window.Count - 1].y) > JumpDegrees)) window.Clear();
        window.Add(new Vector2(clock, angle));
        if (clock - window[0].x < HoldSeconds - 0.0001f) return;
        // Keep the shortest run of readings that still covers the hold.
        while (window.Count > 2 && clock - window[1].x >= HoldSeconds - 0.0001f) window.RemoveAt(0);
        float low = float.MaxValue, high = float.MinValue;
        foreach (var w in window)
        {
            low = Mathf.Min(low, w.y);
            high = Mathf.Max(high, w.y);
        }
        Bend = Has ? Mathf.Max(Bend, low) : low;
        Straight = Has ? Mathf.Min(Straight, high) : high;
        Has = true;
    }

    /// <summary>The leg was not seen: what follows is a new run of readings.</summary>
    public void Break() => window.Clear();
}

/// <summary>Remembers whether a session used the camera, the simulator or both.</summary>
public struct OriginTally
{
    bool camera, simulator;

    public void Note(bool fromCamera)
    {
        if (fromCamera) camera = true; else simulator = true;
    }

    public AngleOrigin Origin => camera && simulator ? AngleOrigin.Mixed : camera ? AngleOrigin.Camera
                               : simulator ? AngleOrigin.Simulator : AngleOrigin.None;
}
