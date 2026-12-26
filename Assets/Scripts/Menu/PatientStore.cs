using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

public enum TrainingGame { Beach, Football }

/// <summary>One finished session, kept in the patient's history.</summary>
[System.Serializable]
public class SessionEntry
{
    public string date;       // ISO 8601, UTC
    public string game;       // "Beach" or "Football"
    public int stage;
    public int score;
    public int percent;       // waves cleared / goals scored, 0..100
    public bool passed;
    public float bestAngle;
    // Added later; older records read these as 0 / empty.
    public float durationSeconds;
    public float avgAngle;     // average peak knee bend per wave / kick
    public int safetyAlerts;
    public string leg;         // "Left", "Right" or "Both"
    public float bestLeft;     // best bend of each leg in this session (0 = not trained)
    public float bestRight;
    // What was really run. Older records read these as false / 0 / empty.
    public bool stoppedEarly;   // ended before all waves / kicks were done
    public bool easier;         // therapist made values easier than the stage, so it cannot unlock
    public int planned, done;   // waves / kicks
    public int balancePauses;
    public string settings;     // targets, holds, movement or support, as used
    public bool hasExtension;   // bestExtension was measured (0 is a real value: a straight knee)
    public float bestExtension; // lowest knee angle reached, degrees
    public bool hasPain;
    public int pain;            // 0..10, entered by the therapist
    public string note;
    public string angleFile;     // full knee-angle recording, in Sessions/
    // Version 1: what was measured is stated, never guessed. Version 0 records read these as false / empty.
    public int version;
    public string id;            // never changes; the same on every device and on the server
    public string started;       // ISO 8601, UTC; date is the end
    public string origin;        // AngleOrigin: only "Camera" is a patient's measurement
    public string movement;      // "Bend", "Straighten" or "Alternate" (both)
    public string treatedLeg;    // the treated leg on that day
    public bool hasBend;         // bestAngle was measured
    public int measured;         // waves / kicks the camera saw to the end
    public bool passedBend, passedStraighten;
    public List<LegResult> legs = new List<LegResult>();
    public string voidReason;    // not empty = cancelled: still shown, never counted
    public string voidedAt;
    // Accounts (see Moalejii.cs).
    public List<RepResult> reps = new List<RepResult>(); // every wave / kick
    public string used;          // the settings as numbers, a flat JSON object
    public bool hasCameraAngle, hasSeen;
    public float cameraAngle;    // where the camera stood, degrees from the front
    public float seenPercent;    // how much of the session the camera saw the leg
    public string tracker;       // the program that found the leg in the picture
    public bool queued;          // handed to the upload queue: its content must not change any more
    public bool remote;          // measured on another device
    public string device, doctor;
    public string siteDate, notSentWhy;  // how the website names it, or why it does not go there
    public bool onWebsite;
    public List<Correction> corrections = new List<Correction>();

    public bool Voided => !string.IsNullOrEmpty(voidReason);
    /// <summary>A success percentage exists: a game in which the treated leg was really measured.</summary>
    public bool HasPercent => (game == nameof(TrainingGame.Beach) || game == nameof(TrainingGame.Football)) && (version == 0 || legs.Exists(l => l.treated && l.measured > 0));
    public bool HasBend => version > 0 ? hasBend : bestAngle > 0f;
    public bool Simulated => version > 0 && origin != nameof(AngleOrigin.Camera);
}

/// <summary>One wave or kick. "data" holds the other columns of the CSV as a flat JSON object.</summary>
[System.Serializable]
public class RepResult
{
    public int n;
    public string leg, movement, result; // "Bend", "Straighten" or "Kick"; "cleared", "missed" or "not_measured"
    public float target, best, held;
    public bool hasBest;
    public string data;
}

/// <summary>A value the doctor changed afterwards. The old one stays visible.</summary>
[System.Serializable]
public class Correction { public string field, reason, doctor, at; public bool hasOld; public float old, value; }

/// <summary>What one leg did in a session. "measured" leaves out waves / kicks during which the camera lost the leg.</summary>
[System.Serializable]
public class LegResult
{
    public string leg;
    public bool treated;
    public int planned, done, measured, cleared, score, safetyAlerts;
    public int bendPlanned, bendMeasured, bendCleared;
    public int straightenPlanned, straightenMeasured, straightenCleared;
    public bool hasBend, hasExtension;
    public float bestBend, avgBend, bestExtension;
}

/// <summary>A patient's progress in one game: highest stage they may play, sessions and best results.</summary>
[System.Serializable]
public class GameProgress
{
    public int unlockedStage = 1;      // football, and beach records from before the two movements were kept apart
    public int unlockedBend;           // beach: 0 = not kept apart yet
    public int unlockedStraighten;
    public int sessions;
    public int bestScore;
    public int bestPercent;

    /// <summary>Highest stage open for a movement. Alternate trains both, so both must have reached it.</summary>
    public int Unlocked(WaveGameManager.Movement m)
    {
        int bend = unlockedBend > 0 ? unlockedBend : unlockedStage, straighten = unlockedStraighten > 0 ? unlockedStraighten : unlockedStage;
        return m == WaveGameManager.Movement.Bend ? bend : m == WaveGameManager.Movement.Straighten ? straighten : Mathf.Min(bend, straighten);
    }
}

[System.Serializable]
public class PatientRecord
{
    public string id;
    public string name;
    public int age;
    public string operatedLeg = "Right";
    [Tooltip("Largest knee bend this patient can comfortably reach; stage targets scale with it")]
    public float comfortableMaxAngle = 90f;
    public string notes = "";
    public float safetyLimit;    // 0 = not set, use the default
    public float extensionGoal;  // straightest angle to ask for; 0 = fully straight
    public bool noSupport;       // football: true = the doctor decided the patient stands without a walker or bar
    public bool sprayAllowed;    // water spray on a beach splash; off until a clinician allows it (healed wound)

    // Accounts: what came from the website is only shown here, never edited.
    public int settingsVersion;  // newest version of the training settings this computer knows; 0 = none
    public float savedLimit;     // the safety limit in that version
    public int[] stageCap;       // two versions of the settings: the lower stages, until the doctor chooses
    public bool wrongLink;       // the website reads another patient's knee sessions into this file
    public string planNotes, syncedAt;
    public int bendGoal;

    public const float DefaultSafetyLimit = 110f;
    /// <summary>Football: how straight counts as straight for this patient.</summary>
    public float KickStraightLeg => Mathf.Max(10f, extensionGoal);
    public float SafetyLimit => safetyLimit > 0f ? Mathf.Min(safetyLimit, DefaultSafetyLimit) : DefaultSafetyLimit;
    /// <summary>Stage straighten targets, never straighter than this patient's goal.</summary>
    public float StraightenHardest(int stage) => Mathf.Max(Stages.BeachStraightenHardest(stage), extensionGoal);
    public float StraightenEasiest(int stage) => Mathf.Max(Stages.BeachStraightenEasiest(stage), StraightenHardest(stage) + 5f);

    /// <summary>Cancels a session: it stays in the history with the reason, but no longer counts anywhere.</summary>
    public void VoidSession(SessionEntry entry, string reason)
    {
        entry.voidReason = reason;
        entry.voidedAt = System.DateTime.UtcNow.ToString("o");
        Recount();
    }

    /// <summary>Totals and open stages, worked out again from the sessions that still count.</summary>
    public void Recount()
    {
        foreach (var game in new[] { TrainingGame.Beach, TrainingGame.Football })
        {
            var prog = Progress(game);
            prog.sessions = prog.bestScore = prog.bestPercent = 0;
            int stage = 1, bend = 1, straighten = 1;
            foreach (var e in history)
            {
                if (e.game != game.ToString() || e.Voided) continue;
                prog.sessions++;
                if (!e.stoppedEarly)
                {
                    prog.bestScore = Mathf.Max(prog.bestScore, e.score);
                    prog.bestPercent = Mathf.Max(prog.bestPercent, e.percent);
                }
                bool old = e.version == 0;
                if (e.passed) stage = Next(stage, e.stage);
                if (old ? e.passed : e.passedBend) bend = Next(bend, e.stage);
                if (old ? e.passed : e.passedStraighten) straighten = Next(straighten, e.stage);
            }
            if (stageCap != null && stageCap.Length == 3)
            {
                bend = Mathf.Min(bend, Mathf.Max(1, stageCap[0]));
                straighten = Mathf.Min(straighten, Mathf.Max(1, stageCap[1]));
                stage = Mathf.Min(stage, Mathf.Max(1, stageCap[2]));
            }
            prog.unlockedStage = game == TrainingGame.Beach ? Mathf.Min(bend, straighten) : stage;
            prog.unlockedBend = bend;
            prog.unlockedStraighten = straighten;
        }
    }

    static int Next(int open, int passedStage) => passedStage >= open ? Mathf.Min(Stages.Count, passedStage + 1) : open;

    public string surgeryType = "";
    public string surgeryDate = "";   // as typed, e.g. 2026-10-02 or 2/10/2026
    public string therapist = "";
    public string phone = "";
    public float heightCm;
    public float weightKg;
    public string created;
    public string lastVisit;
    public GameProgress beach = new GameProgress();
    public GameProgress football = new GameProgress();
    public List<SessionEntry> history = new List<SessionEntry>();

    public GameProgress Progress(TrainingGame g) => g == TrainingGame.Beach ? beach : football;
    public bool IsLeftLeg => operatedLeg == "Left";

    /// <summary>Whole weeks since surgery, or -1 when the date is missing or not readable.</summary>
    public int WeeksSinceSurgery
    {
        get
        {
            if (string.IsNullOrWhiteSpace(surgeryDate)) return -1;
            string[] formats = { "yyyy-MM-dd", "d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "d MMM yyyy", "d MMMM yyyy" };
            if (!System.DateTime.TryParseExact(surgeryDate.Trim(), formats, System.Globalization.CultureInfo.InvariantCulture,
                                               System.Globalization.DateTimeStyles.None, out var d)) return -1;
            int days = (System.DateTime.Today - d.Date).Days;
            return days < 0 ? -1 : days / 7;
        }
    }

    public float TotalMinutes
    {
        get
        {
            float s = 0f;
            foreach (var e in history) s += e.durationSeconds;
            return s / 60f;
        }
    }
}

/// <summary>
/// Training stages. Each game has five, from a gentle warm-up to the hardest settings. A patient starts at stage 1;
/// finishing a session at their highest unlocked stage with at least <see cref="PassFraction"/> success
/// (waves cleared / goals scored) unlocks the next one. Earlier stages can always be replayed.
/// Bend targets scale with the patient's own comfortable maximum, so stage 5 is hard for everyone, never unsafe.
/// </summary>
public static class Stages
{
    public const int Count = 5;
    public const float PassFraction = 0.7f;

    static readonly string[] Names = { "Warm-up", "Building", "Steady", "Strong", "Champion" };
    public static string Name(int stage) => $"Stage {stage} · {Names[Mathf.Clamp(stage, 1, Count) - 1]}";

    static int I(int stage) => Mathf.Clamp(stage, 1, Count) - 1;

    // ---- Beach waves (seated) ----
    public static int BeachWaves(int s) => new[] { 6, 8, 10, 12, 14 }[I(s)];
    public static float BeachStartHold(int s) => new[] { 1.5f, 2f, 2.5f, 3f, 3.5f }[I(s)];
    public static float BeachMaxHold(int s) => new[] { 3f, 3.5f, 4f, 5f, 6f }[I(s)];
    public static float BeachBendMin(int s, float comfortableMax) => new[] { 0.25f, 0.3f, 0.35f, 0.4f, 0.45f }[I(s)] * comfortableMax;
    public static float BeachBendMax(int s, float comfortableMax) => new[] { 0.6f, 0.7f, 0.8f, 0.9f, 1f }[I(s)] * comfortableMax;
    public static float BeachStraightenEasiest(int s) => new[] { 60f, 50f, 40f, 30f, 25f }[I(s)];
    public static float BeachStraightenHardest(int s) => new[] { 25f, 18f, 12f, 6f, 0f }[I(s)];

    // ---- Penalty practice (standing) ----
    public static int Kicks(int s) => new[] { 6, 8, 10, 12, 14 }[I(s)];
    public static float KickStartPercent(int s) => new[] { 0.3f, 0.35f, 0.4f, 0.45f, 0.5f }[I(s)];
    public static float KickMinPercent(int s) => new[] { 0.25f, 0.3f, 0.3f, 0.35f, 0.4f }[I(s)];
    public static float KickMaxPercent(int s) => new[] { 0.55f, 0.65f, 0.75f, 0.85f, 0.95f }[I(s)];
    public static float KickHoldSeconds(int s) => new[] { 0.3f, 0.5f, 0.7f, 0.9f, 1.2f }[I(s)];
    public static float KickAttemptSeconds(int s) => new[] { 15f, 13f, 12f, 10f, 9f }[I(s)];

    public static string Describe(TrainingGame g, int s) => g == TrainingGame.Beach
        ? $"{BeachWaves(s)} waves  ·  hold {BeachStartHold(s):0.#}–{BeachMaxHold(s):0.#} s  ·  bend up to {BeachBendMax(s, 100f):0}% of max"
        : $"{Kicks(s)} kicks  ·  hold {KickHoldSeconds(s):0.#} s  ·  wind-up up to {KickMaxPercent(s) * 100f:0}% of max";
}

/// <summary>Saves and loads patient records as JSON in the app's persistent data folder.</summary>
public static class PatientStore
{
    [System.Serializable] class Root { public List<PatientRecord> patients = new List<PatientRecord>(); }

    static Root data;
    // With accounts every doctor has an encrypted file of their own; patients.json is then left exactly as it is.
    static bool Accounts => Moalejii.Configured;
    static string FilePath => Path.Combine(DataFolder.Path, "patients.json");
    static string AccountFile => Path.Combine(Moalejii.StoreFolder, "patients.dat");

    static Root Data
    {
        get
        {
            if (data != null) return data;
            if (Accounts)
            {
                if (Moalejii.StoreFolder == null) return new Root(); // nobody is signed in
                string text = Vault.Read(AccountFile, Moalejii.DoctorId);
                if (text == null) Vault.KeepDamaged(AccountFile); // never write over patients that could not be opened
                return data = text == null ? new Root() : JsonUtility.FromJson<Root>(text);
            }
            data = Read(FilePath);
            if (data == null && File.Exists(FilePath))
            {
                // Damaged file: keep a copy for recovery before anything is saved over it, then try the backup.
                File.Copy(FilePath, FilePath + $".damaged-{System.DateTime.Now:yyyyMMdd_HHmmss}", true);
                data = Read(FilePath + ".bak");
            }
            if (data == null) data = new Root();
            return data;
        }
    }

    static Root Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonUtility.FromJson<Root>(File.ReadAllText(path)) : null;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[PatientStore] Could not read {path}: {e.Message}");
            return null;
        }
    }

    /// <summary>With accounts: only while the doctor is signed in and the screen is not locked.</summary>
    public static IReadOnlyList<PatientRecord> All =>
        Accounts && !SessionConfig.Active && Moalejii.State != Moalejii.Account.SignedIn ? new List<PatientRecord>() : Data.patients;

    /// <summary>Another doctor, or nobody: read again.</summary>
    internal static void Reload() => data = null;

    /// <summary>Makes the records fit the doctor's list on the website. A patient who left it is removed here, unless something still waits.</summary>
    internal static void Match(List<Moalejii.ListedPatient> listed, System.Func<string, bool> waits)
    {
        foreach (var l in listed)
        {
            var p = Get(l.id);
            if (p == null)
            {
                p = new PatientRecord { id = l.id, operatedLeg = "", created = System.DateTime.UtcNow.ToString("o") }; // leg and limit: the doctor decides
                Data.patients.Add(p);
            }
            p.name = l.Name;
            p.age = l.Age;
        }
        Data.patients.RemoveAll(p => !listed.Exists(l => l.id == p.id) && !waits(p.id) && !p.history.Exists(Unsent) && SessionConfig.PatientId != p.id);
        Save();
    }

    static bool Unsent(SessionEntry e) => e.version > 0 && !e.queued && !e.remote;
    public static bool IsUnsent(string sessionId) => Data.patients.Exists(p => p.history.Exists(e => e.id == sessionId && Unsent(e)));
    public static int UnsentCount
    {
        get { int n = 0; foreach (var p in Data.patients) foreach (var e in p.history) if (Unsent(e)) n++; return n; }
    }

    /// <summary>
    /// Queues sessions that were saved but not handed over: the program closed while the results screen was open.
    /// Not during a session: the results screen of the last one may still be waiting for the pain.
    /// </summary>
    public static void SendUnsent()
    {
        if (!Accounts || SessionConfig.Active) return;
        foreach (var p in Data.patients.ToArray())
            foreach (var e in p.history.ToArray()) if (Unsent(e)) Moalejii.Queue(p, e);
    }

    /// <summary>The results screen is done with this session: pain and note are in, so it can go.</summary>
    public static void Send(string patientId, string sessionId)
    {
        var p = Get(patientId);
        var e = p?.history.Find(x => x.id == sessionId);
        if (e == null) return;
        Save();
        if (Accounts) Moalejii.Queue(p, e); else CloudSync.Push(p); // only when set up
    }

    /// <summary>A session that was measured in another patient's file.</summary>
    internal static void Receive(PatientRecord to, SessionEntry e)
    {
        e.treatedLeg = to.operatedLeg;
        if (e.legs.Count > 0 && e.game != "CheckUp" && e.game != "Phone") Judge(e);
        to.history.Add(e);
        to.history.Sort((a, b) => string.CompareOrdinal(a.date, b.date));
        to.Recount();
    }

    public static PatientRecord Get(string id) => Data.patients.Find(p => p.id == id);

    /// <summary>Adds a session that has no stage (the AR check-up).</summary>
    public static void RecordCheckUp(string id, SessionEntry e)
    {
        var p = Get(id);
        if (p == null) return;
        Finish(p, e);
        Save();
        if (!Accounts) CloudSync.Push(p); // with accounts the start menu asks for the pain first
    }

    static void Finish(PatientRecord p, SessionEntry e)
    {
        e.version = 1;
        if (string.IsNullOrEmpty(e.id)) e.id = System.Guid.NewGuid().ToString();
        e.date = p.lastVisit = System.DateTime.UtcNow.ToString("o");
        if (string.IsNullOrEmpty(e.treatedLeg)) e.treatedLeg = p.operatedLeg;
        e.angleFile = TherapistMonitor.CurrentFile;
        Moalejii.Touched();
        p.history.Add(e);
    }

    // ---- A session in progress is kept in a small file, so a crash never loses it ----

    [System.Serializable] class DraftFile { public string patient, savedAt, angleFile; public SessionEntry entry; }
    static string DraftPath => Path.Combine(DataFolder.Path, "session-in-progress.json");
    static string AccountDraft => Path.Combine(Moalejii.StoreFolder, "session-in-progress.dat");

    /// <summary>Called after every wave / kick with what has been done so far.</summary>
    public static void SaveDraft(string patientId, SessionEntry soFar)
    {
        if (Get(patientId) == null) return;
        try
        {
            string temp = DraftPath + ".tmp", text = JsonUtility.ToJson(new DraftFile
            {
                patient = patientId, savedAt = System.DateTime.UtcNow.ToString("o"),
                angleFile = TherapistMonitor.CurrentFile, entry = soFar,
            });
            if (Accounts) { Vault.Write(AccountDraft, text, Moalejii.DoctorId); return; }
            File.WriteAllText(temp, text);
            File.Copy(temp, DraftPath, true);
            File.Delete(temp);
        }
        catch (System.Exception e) { Debug.LogWarning("[PatientStore] Could not save the running session: " + e.Message); }
    }

    static void DropDraft()
    {
        try { if (Accounts) Vault.Delete(AccountDraft); else File.Delete(DraftPath); }
        catch (System.Exception e) { Debug.LogWarning("[PatientStore] Could not remove the finished draft: " + e.Message); }
    }

    /// <summary>Puts a session that was cut off by a crash into the history, marked as stopped. True when there was one.</summary>
    public static bool RecoverDraft()
    {
        if (Accounts && Moalejii.StoreFolder == null) return false; // after signing in
        if (!File.Exists(Accounts ? AccountDraft : DraftPath)) return false;
        DraftFile draft = null;
        try { draft = JsonUtility.FromJson<DraftFile>(Accounts ? Vault.Read(AccountDraft, Moalejii.DoctorId) : File.ReadAllText(DraftPath)); }
        catch (System.Exception e) { Debug.LogWarning("[PatientStore] The unfinished session could not be read: " + e.Message); }
        if (draft?.entry != null && !Measured(draft.entry)) { DropDraft(); return false; }
        var p = draft?.entry != null ? Get(draft.patient) : null;
        if (p == null) { KeepDraftAside(); return false; } // unreadable, or the patient is not here: nothing is thrown away
        bool recovered = !p.history.Exists(e => e.id == draft.entry.id);
        if (recovered)
        {
            var e = draft.entry;
            e.stoppedEarly = true;
            e.passed = e.passedBend = e.passedStraighten = false;
            Finish(p, e);
            e.date = draft.savedAt;
            e.angleFile = draft.angleFile;
            p.Recount();
            if (!Save()) { p.history.Remove(e); return false; } // the draft stays for the next start
            Send(p.id, e.id);
        }
        DropDraft();
        return recovered;
    }

    /// <summary>False when it stopped before the first moment of the first wave / kick: there is nothing to keep.</summary>
    static bool Measured(SessionEntry e) => e.origin != nameof(AngleOrigin.None);

    static void KeepDraftAside()
    {
        string file = Accounts ? AccountDraft : DraftPath;
        try
        {
            File.Move(file, file + $".kept-{System.DateTime.Now:yyyyMMdd_HHmmss_fff}");
            Debug.LogWarning("[PatientStore] An unfinished session could not be put back; its file was kept.");
        }
        catch (System.Exception e) { Debug.LogWarning("[PatientStore] Could not keep the unfinished session: " + e.Message); }
    }

    public static void Delete(PatientRecord p)
    {
        if (Accounts) return; // patients belong to the website
        if (!Data.patients.Remove(p)) return;
        Save();
        // The backup would still hold the deleted patient, so replace it too.
        File.Copy(FilePath, FilePath + ".bak", true);
        DeleteLogs($"*_{p.id}_*.csv");
        Leaderboard.Remove(p.id);
    }

    /// <summary>Removes recordings from Sessions/ (a file name or a pattern).</summary>
    public static void DeleteLogs(string pattern)
    {
        try
        {
            string folder = Path.Combine(DataFolder.Path, "Sessions");
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder, pattern)) File.Delete(file);
        }
        catch (IOException e)
        {
            Debug.LogWarning($"[PatientStore] Could not delete {pattern}: {e.Message}");
        }
    }

    public static PatientRecord Create(string name)
    {
        var p = new PatientRecord
        {
            id = System.Guid.NewGuid().ToString("N").Substring(0, 8),
            name = name,
            age = 0,
            created = System.DateTime.UtcNow.ToString("o"),
        };
        Data.patients.Add(p);
        Save();
        return p;
    }

    /// <summary>False when the disk did not take it.</summary>
    public static bool Save()
    {
        try
        {
            if (Accounts)
            {
                if (Moalejii.StoreFolder != null && data != null) Vault.Write(AccountFile, JsonUtility.ToJson(data), Moalejii.DoctorId);
                return true;
            }
            // Write beside the file first, so a crash half-way never leaves a broken patient list.
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(Data, true));
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak");
            else File.Move(temp, FilePath);
            return true;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[PatientStore] Could not save {FilePath}: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Stores a session. Percent and stages come from the treated leg alone: the healthy leg never helps to open a
    /// stage. Returns true when a new stage opened. It is safe on this computer now; <see cref="Send"/> uploads it once
    /// the pain is entered.
    /// </summary>
    public static bool RecordSession(string id, SessionEntry e, out bool passed)
    {
        passed = false;
        var p = Get(id);
        if (p == null) return false;
        if (!Measured(e)) { DropDraft(); return false; }
        if (e.treatedLeg != "Left" && e.treatedLeg != "Right") e.treatedLeg = p.operatedLeg; // the game says which leg it was
        Judge(e);
        passed = e.passed;
        var prog = p.Progress(e.game == nameof(TrainingGame.Beach) ? TrainingGame.Beach : TrainingGame.Football);
        System.Enum.TryParse(e.movement, out WaveGameManager.Movement move);
        int before = e.game == nameof(TrainingGame.Beach) ? prog.Unlocked(move) : prog.unlockedStage;
        Finish(p, e);
        p.Recount();
        int after = e.game == nameof(TrainingGame.Beach) ? prog.Unlocked(move) : prog.unlockedStage;
        if (Save()) DropDraft(); // otherwise the draft is the only copy on the disk
        if (!Accounts) CloudSync.Push(p); // only when set up
        return after > before;
    }

    /// <summary>Fills in the session's own numbers and decides what it passed.</summary>
    public static void Judge(SessionEntry e)
    {
        LegResult main = null;
        int planned = 0;
        e.done = e.measured = e.safetyAlerts = e.score = 0;
        e.bestLeft = e.bestRight = 0f;
        foreach (var l in e.legs)
        {
            l.treated = l.leg == e.treatedLeg;
            if (main == null || l.treated) main = l;
            e.done += l.done;
            e.measured += l.measured;
            planned += l.planned;
            e.safetyAlerts += l.safetyAlerts;
            e.score += l.score;
            if (l.hasBend && l.leg == "Left") e.bestLeft = l.bestBend;
            if (l.hasBend && l.leg == "Right") e.bestRight = l.bestBend;
        }
        e.planned = Mathf.Max(e.planned, planned); // the second leg may not have started
        e.passed = e.passedBend = e.passedStraighten = false;
        if (main == null) return;
        e.percent = main.measured > 0 ? Mathf.RoundToInt(100f * main.cleared / main.measured) : 0;
        e.hasBend = main.hasBend;
        e.bestAngle = main.hasBend ? main.bestBend : 0f;
        e.avgAngle = main.hasBend ? main.avgBend : 0f;
        e.hasExtension = main.hasExtension;
        e.bestExtension = main.hasExtension ? main.bestExtension : 0f;
        if (e.stoppedEarly || e.easier || !main.treated) return;
        System.Enum.TryParse(e.origin, out AngleOrigin origin);
        // Any alert in the session, also with the healthy leg, means: talk to the patient before going harder.
        if (e.game == nameof(TrainingGame.Football))
        {
            e.passed = SafetyRules.Passes(main.planned, main.measured, main.cleared, e.safetyAlerts, origin);
            return;
        }
        e.passedBend = SafetyRules.Passes(main.bendPlanned, main.bendMeasured, main.bendCleared, e.safetyAlerts, origin);
        e.passedStraighten = SafetyRules.Passes(main.straightenPlanned, main.straightenMeasured, main.straightenCleared, e.safetyAlerts, origin);
        e.passed = (main.bendPlanned == 0 || e.passedBend) && (main.straightenPlanned == 0 || e.passedStraighten);
    }
}

/// <summary>What the start menu asked for; read by the game scene when it starts.</summary>
public static class SessionConfig
{
    public const string MenuScene = "MainMenu";

    public static bool Active;
    public static string PatientId;
    /// <summary>What the check-up measures: Alternate = both bend and straightening.</summary>
    public static WaveGameManager.Movement CheckUpMeasures = WaveGameManager.Movement.Alternate;
    /// <summary>With one headset: true when the doctor wears it (AR check-up instead of the games).</summary>
    public static bool DoctorWearsHeadset;

    public static void LaunchCheckUp(PatientRecord patient)
    {
        Active = true;
        PatientId = patient.id;
        SceneManager.LoadScene(CheckUpSession.SceneName);
    }
    public static TrainingGame Game;
    public static int Stage = 1;
    public static WaveGameManager.Movement Movement = WaveGameManager.Movement.Bend;

    /// <summary>Why the last session was stopped by the program; the menu shows it once.</summary>
    public static string Notice;
    public const string SettingsChanged = "The session was stopped: this patient's safety limit or treated leg was changed on another device.";

    /// <summary>The settings a session was set up with are not safe any more: another leg, or a lower limit.</summary>
    public static bool MustStop(string leg, float limit) =>
        Patient is PatientRecord p && (p.wrongLink || p.operatedLeg != leg || leg != "Left" && leg != "Right" || p.SafetyLimit < limit - 0.01f);

    public static PatientRecord Patient => Active ? PatientStore.Get(PatientId) : null;

    /// <summary>Key for log files: the patient's id when launched from the menu, otherwise the typed name.</summary>
    public static string LogId(string typedName) => Active ? PatientId : typedName;

    public static void Launch(PatientRecord patient, TrainingGame game, int stage, WaveGameManager.Movement movement)
    {
        Active = true;
        PatientId = patient.id;
        Game = game;
        Stage = stage;
        Movement = movement;
        SceneManager.LoadScene(game == TrainingGame.Beach ? "BeachScene" : "TrainingGround");
    }

    /// <summary>Back to the start menu (when it is part of the build).</summary>
    public static void ReturnToMenu()
    {
        if (!Application.CanStreamedLevelBeLoaded(MenuScene)) return;
        Active = false;
        SceneManager.LoadScene(MenuScene);
    }
}
