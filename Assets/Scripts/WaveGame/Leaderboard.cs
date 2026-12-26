using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

[Serializable]
public class LeaderboardEntry
{
    public string patient;
    public string patientId; // empty when the session was not started from the menu
    public int score;
    public int cleared, waves;
    public float bestAngle;
    public string mode;   // Left, Right or Both
    public string date;   // ISO 8601, UTC
}

/// <summary>
/// All-time high scores, kept in a small JSON file next to the session CSVs:
/// [persistentDataPath]/leaderboard.json. Ranked by total score of a session.
/// </summary>
public static class Leaderboard
{
    [Serializable]
    class Store { public List<LeaderboardEntry> entries = new List<LeaderboardEntry>(); }

    const int MaxEntries = 100;
    static string FilePath => Path.Combine(DataFolder.Path, "leaderboard.json");

    /// <summary>With accounts nothing is written: the scores come from the signed-in doctor's own patients.</summary>
    static List<LeaderboardEntry> FromSessions()
    {
        var list = new List<LeaderboardEntry>();
        foreach (var p in PatientStore.All)
            foreach (var e in p.history)
                if (e.game == "Beach" && !e.Voided && !e.Simulated)
                    list.Add(new LeaderboardEntry { patient = p.name, patientId = p.id, score = e.score, cleared = e.legs.Count > 0 ? e.legs.ConvertAll(l => l.cleared).Sum() : 0, waves = e.measured, bestAngle = e.bestAngle, mode = e.leg, date = e.date });
        list.Sort(Better);
        return list;
    }
    static int Better(LeaderboardEntry a, LeaderboardEntry b) => b.score != a.score ? b.score.CompareTo(a.score) : string.CompareOrdinal(a.date, b.date);

    public static List<LeaderboardEntry> Load()
    {
        if (Moalejii.Configured) return FromSessions();
        try
        {
            if (File.Exists(FilePath))
            {
                var store = JsonUtility.FromJson<Store>(File.ReadAllText(FilePath));
                if (store?.entries != null) return store.entries;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Leaderboard] Could not read {FilePath}: {e.Message}");
        }
        return new List<LeaderboardEntry>();
    }

    /// <summary>Removes a deleted patient's scores.</summary>
    public static void Remove(string patientId)
    {
        if (string.IsNullOrEmpty(patientId) || Moalejii.Configured) return;
        var list = Load();
        if (list.RemoveAll(e => e.patientId == patientId) == 0) return;
        try
        {
            File.WriteAllText(FilePath, JsonUtility.ToJson(new Store { entries = list }, true));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Leaderboard] Could not save {FilePath}: {e.Message}");
        }
    }

    /// <summary>Saves the entry and returns the sorted list and the entry's 1-based rank.</summary>
    public static List<LeaderboardEntry> Add(LeaderboardEntry entry, out int rank)
    {
        var list = Load();
        list.Add(entry);
        list.Sort(Better);
        if (list.Count > MaxEntries) list.RemoveRange(MaxEntries, list.Count - MaxEntries);
        rank = list.IndexOf(entry) + 1; // 0 + 1 = not on the board any more
        if (Moalejii.Configured) return list;
        try
        {
            File.WriteAllText(FilePath, JsonUtility.ToJson(new Store { entries = list }, true));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Leaderboard] Could not save {FilePath}: {e.Message}");
        }
        return list;
    }
}
