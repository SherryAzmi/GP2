using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>Turns our records into what the knee-rehab server takes (cloud/API.md) and back. Not measured is always null.</summary>
internal static class Packer
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;
    const int ChunkSamples = 15000; // about 400 KB

    public static string Time(DateTime utc) => utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", C);
    static bool When(string iso, out DateTime d) => DateTime.TryParse(iso, C, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d);
    static JToken Num(bool has, float v) => has ? new JValue(Math.Round(v, 2)) : JValue.CreateNull();
    static JToken Text(string s, int max) => string.IsNullOrWhiteSpace(s) ? JValue.CreateNull() : new JValue(s.Length > max ? s.Substring(0, max) : s);
    static JToken Percent(int part, int of) => of > 0 ? new JValue((int)Math.Round(100.0 * part / of)) : JValue.CreateNull();
    public static string Movement(string ours) => ours == "Alternate" ? "Both" : ours;
    public static string Leg(bool left) => left ? "Left" : "Right";

    /// <summary>One finished session. Its content never changes afterwards: corrections are sent on their own.</summary>
    public static JObject Session(PatientRecord p, SessionEntry e, int chunks, string doctorId, string doctorName, string device, string app)
    {
        When(e.date, out var end);
        if (!When(e.started, out var start) || start > end) start = end.AddSeconds(-e.durationSeconds);
        bool checkUp = e.game == "CheckUp", bend = e.movement != "Straighten", straight = e.movement != "Bend";
        var legs = new JArray();
        foreach (var l in e.legs)
        {
            if (l.done == 0 && l.planned == 0) continue;
            var cleared = e.reps.Where(r => r.leg == l.leg && r.result == "cleared").ToList();
            var held = e.reps.Where(r => r.leg == l.leg && r.result != "not_measured").ToList();
            legs.Add(new JObject
            {
                ["leg"] = l.leg, ["treated"] = l.leg == e.treatedLeg, ["planned"] = l.planned, ["done"] = l.done, ["measured"] = l.measured,
                ["cleared"] = l.cleared, ["score"] = l.score, ["success_percent"] = Percent(l.cleared, l.measured), ["safety_alerts"] = l.safetyAlerts,
                ["best_bend"] = Num(bend && l.hasBend, l.bestBend), ["avg_bend"] = Num(bend && l.hasBend, l.avgBend),
                ["straightest"] = Num(straight && l.hasExtension, l.bestExtension),
                ["avg_hold_s"] = Num(held.Count > 0, held.Count > 0 ? held.Average(r => r.held) : 0f),
                ["highest_target"] = Num(cleared.Count > 0, cleared.Count > 0 ? cleared.Max(r => r.target) : 0f),
                ["lowest_target"] = Num(cleared.Count > 0, cleared.Count > 0 ? cleared.Min(r => r.target) : 0f),
            });
        }
        if (checkUp)
            legs.Add(new JObject
            {
                ["leg"] = e.leg, ["treated"] = e.leg == e.treatedLeg, ["safety_alerts"] = e.safetyAlerts,
                ["best_bend"] = Num(bend && e.hasBend, e.bestAngle), ["straightest"] = Num(straight && e.hasExtension, e.bestExtension),
            });
        var main = e.legs.Find(l => l.leg == e.treatedLeg); // success is the treated leg's, or unknown
        JToken game(JToken v) => checkUp ? JValue.CreateNull() : v;
        var settings = string.IsNullOrEmpty(e.used) ? new JObject() : JObject.Parse(e.used);
        settings["text"] = Text(e.settings, 1000);
        settings["safety_limit"] = p.SafetyLimit;
        settings["comfortable_max"] = p.comfortableMaxAngle;
        settings["extension_goal"] = p.extensionGoal;
        if (!checkUp) { settings["passed_bend"] = e.passedBend; settings["passed_straighten"] = e.passedStraighten; }
        return new JObject
        {
            ["id"] = e.id, ["patient_id"] = p.id, ["started_at"] = Time(start), ["ended_at"] = Time(end),
            ["game"] = e.game, ["kind"] = checkUp ? "checkup" : "game", ["stage"] = game(e.stage), ["movement"] = Movement(e.movement),
            ["treated_leg"] = e.treatedLeg, ["origin"] = e.origin, ["duration_s"] = Math.Round(e.durationSeconds, 1),
            ["planned"] = game(e.planned), ["done"] = game(e.done), ["measured"] = game(e.measured), ["stopped_early"] = e.stoppedEarly, ["eased"] = e.easier,
            ["success_percent"] = game(main != null ? Percent(main.cleared, main.measured) : JValue.CreateNull()), ["score"] = game(e.score), ["passed"] = game(e.passed),
            ["safety_alerts"] = e.safetyAlerts, ["balance_pauses"] = game(e.balancePauses), ["pain"] = e.hasPain ? e.pain : JValue.CreateNull(),
            ["camera_angle"] = Num(e.hasCameraAngle, e.cameraAngle), ["seen_percent"] = Num(e.hasSeen, e.seenPercent), ["tracker"] = Text(e.tracker, 80),
            ["settings"] = settings, ["settings_version"] = p.settingsVersion > 0 ? p.settingsVersion : JValue.CreateNull(), ["legs"] = legs,
            ["reps"] = new JArray(e.reps.Take(500).Select(r => new JObject
            {
                ["n"] = r.n, ["leg"] = r.leg, ["movement"] = r.movement, ["target"] = Math.Round(r.target, 2), ["best"] = Num(r.hasBest, r.best),
                ["hold_s"] = Num(r.result != "not_measured", r.held), ["result"] = r.result,
                ["data"] = string.IsNullOrEmpty(r.data) ? new JObject() : JObject.Parse(r.data),
            })),
            ["curve_chunks"] = chunks, ["note"] = Text(e.note, 2000),
            ["doctor_id"] = doctorId, ["doctor_name"] = doctorName, ["device_name"] = device, ["app_version"] = app,
        };
    }

    /// <summary>
    /// The angle recording as [ms, angle, target, leg] in pieces. A null angle is a gap: the camera lost the leg, or the
    /// session was paused. Recordings without a clock and leg column (older program) give nothing.
    /// </summary>
    public static List<JArray> Curve(string[] lines, string startedAt)
    {
        var chunks = new List<JArray>();
        if (lines.Length < 2 || !When(startedAt, out var start)) return chunks;
        var head = lines[0].Split(',');
        int utc = Array.IndexOf(head, "utc"), leg = Array.IndexOf(head, "leg");
        if (utc < 0 || leg < 0) return chunks;
        var all = new List<JArray>();
        long last = -1;
        string lastLeg = null;
        foreach (var line in lines.Skip(1))
        {
            var c = line.Split(',');
            if (c.Length <= Math.Max(utc, leg) || !When(c[utc], out var at)) continue; // a half-written last line
            long ms = (long)(at - start).TotalMilliseconds;
            if (ms < 0 || ms < last || (c[leg] != "Left" && c[leg] != "Right")) continue;
            string l = c[leg].Substring(0, 1);
            if (last >= 0 && ms - last > 1000) all.Add(new JArray(last + 1, null, null, lastLeg));
            all.Add(new JArray(ms, Value(c[1]), Value(c[2]), l));
            last = ms;
            lastLeg = l;
        }
        for (int i = 0; i < all.Count; i += ChunkSamples) chunks.Add(new JArray(all.Skip(i).Take(ChunkSamples)));
        return chunks;
    }
    static JToken Value(string s) => float.TryParse(s, NumberStyles.Float, C, out float v) ? new JValue(Math.Round(Math.Max(0f, Math.Min(180f, v)), 1)) : JValue.CreateNull();

    // ---- reading back ----

    static bool Has(JToken t) => t != null && t.Type != JTokenType.Null;
    static float F(JToken t) => Has(t) ? (float)t : 0f;
    static int I(JToken t) => Has(t) ? (int)Math.Round((double)t) : 0;
    static bool B(JToken t) => Has(t) && (bool)t;

    /// <summary>A session or phone reading from the server as a history entry.</summary>
    public static SessionEntry Entry(JObject s, bool reading)
    {
        var e = new SessionEntry
        {
            version = 1, remote = true, id = (string)s["id"], date = (string)s["ended_at"], started = (string)s["started_at"],
            game = reading ? "Phone" : (string)s["game"], stage = I(s["stage"]), score = I(s["score"]), percent = I(s["success_percent"]),
            passed = B(s["passed"]), durationSeconds = F(s["duration_s"]), safetyAlerts = reading && B(s["over_limit"]) ? 1 : I(s["safety_alerts"]),
            stoppedEarly = B(s["stopped_early"]), easier = B(s["eased"]), planned = I(s["planned"]), done = I(s["done"]), measured = I(s["measured"]),
            balancePauses = I(s["balance_pauses"]), origin = (string)s["origin"], treatedLeg = (string)s["treated_leg"],
            movement = (string)s["movement"] == "Both" ? "Alternate" : (string)s["movement"],
            hasCameraAngle = Has(s["camera_angle"]), cameraAngle = F(s["camera_angle"]), hasSeen = Has(s["seen_percent"]), seenPercent = F(s["seen_percent"]),
            tracker = (string)s["tracker"], device = (string)s["device_name"], doctor = (string)s["doctor_name"],
        };
        if (s["settings"] is JObject used)
        {
            e.settings = (string)used["text"];
            e.used = used.ToString(Formatting.None);
            e.passedBend = Has(used["passed_bend"]) ? B(used["passed_bend"]) : e.passed && e.movement != "Straighten";
            e.passedStraighten = Has(used["passed_straighten"]) ? B(used["passed_straighten"]) : e.passed && e.movement != "Bend";
        }
        var legs = reading ? new JArray(s) : s["legs"] as JArray ?? new JArray();
        foreach (var l in legs)
        {
            var r = new LegResult
            {
                leg = (string)l["leg"], treated = (string)l["leg"] == e.treatedLeg, planned = I(l["planned"]), done = I(l["done"]), measured = I(l["measured"]),
                cleared = I(l["cleared"]), score = I(l["score"]), safetyAlerts = I(l["safety_alerts"]), hasBend = Has(l["best_bend"]), bestBend = F(l["best_bend"]),
                avgBend = F(l["avg_bend"]), hasExtension = Has(l["straightest"]), bestExtension = F(l["straightest"]),
            };
            e.legs.Add(r);
            if (r.hasBend && r.leg == "Left") e.bestLeft = r.bestBend;
            if (r.hasBend && r.leg == "Right") e.bestRight = r.bestBend;
        }
        e.leg = e.legs.Count == 2 ? "Both" : e.legs.Count == 1 ? e.legs[0].leg : e.treatedLeg;
        var main = e.legs.Find(l => l.treated);
        if (main != null)
        {
            e.hasBend = main.hasBend; e.bestAngle = main.bestBend; e.avgAngle = main.avgBend;
            e.hasExtension = main.hasExtension; e.bestExtension = main.bestExtension;
        }
        Update(e, s);
        return e;
    }

    /// <summary>What can change after a session was saved: cancelled, corrected, moved, and its way to the website.</summary>
    public static void Update(SessionEntry e, JObject s)
    {
        if (Has(s["void_reason"])) { e.voidReason = (string)s["void_reason"]; e.voidedAt = (string)s["voided_at"]; }
        e.hasPain = Has(s["pain"]);
        e.pain = I(s["pain"]);
        e.siteDate = (string)s["site_date"];
        e.onWebsite = B(s["sent_to_website"]);
        e.notSentWhy = (string)s["not_sent_why"];
        e.corrections.Clear();
        foreach (var c in s["corrections"] as JArray ?? new JArray())
        {
            e.corrections.Add(new Correction
            {
                field = (string)c["field"], hasOld = Has(c["old"]), old = F(c["old"]), value = F(c["new"]), reason = (string)c["reason"],
                doctor = (string)c["doctor_name"], at = (string)c["at"],
            });
            Apply(e, (string)c["field"], F(c["new"]));
        }
    }

    public static void Apply(SessionEntry e, string field, float value)
    {
        var main = e.legs.Find(l => l.leg == e.treatedLeg);
        if (field == "pain") { e.hasPain = true; e.pain = (int)Math.Round(value); }
        else if (field == "best_bend") { e.bestAngle = value; if (main != null) main.bestBend = value; if (e.treatedLeg == "Left") e.bestLeft = value; else e.bestRight = value; }
        else if (field == "straightest") { e.bestExtension = value; if (main != null) main.bestExtension = value; }
    }

    // ---- training settings ----

    public static JObject Settings(PatientRecord p, string id, string reason, string doctorId, string doctorName) => new JObject
    {
        ["id"] = id, ["main_leg"] = p.operatedLeg, ["safety_limit"] = p.safetyLimit, ["comfortable_max"] = p.comfortableMaxAngle,
        ["extension_goal"] = p.extensionGoal, ["support"] = !p.noSupport, ["spray_allowed"] = p.sprayAllowed,
        ["stages"] = new JObject
        {
            ["beach_bend"] = p.beach.Unlocked(WaveGameManager.Movement.Bend), ["beach_straighten"] = p.beach.Unlocked(WaveGameManager.Movement.Straighten),
            ["football"] = p.football.unlockedStage,
        },
        ["notes"] = Text(p.notes, 2000), ["reason"] = Text(reason, 500), ["doctor_id"] = doctorId, ["doctor_name"] = doctorName,
    };

    public static void Use(PatientRecord p, JObject s)
    {
        p.operatedLeg = (string)s["main_leg"];
        p.safetyLimit = p.savedLimit = F(s["safety_limit"]);
        p.comfortableMaxAngle = F(s["comfortable_max"]);
        p.extensionGoal = F(s["extension_goal"]);
        p.noSupport = !B(s["support"]);
        p.sprayAllowed = B(s["spray_allowed"]);
        p.notes = (string)s["notes"] ?? "";
        if (Has(s["version"])) p.settingsVersion = I(s["version"]);
    }

    /// <summary>Until the doctor decides, the safer of the two everywhere. Two different legs = none: no session can start.</summary>
    public static void UseSafer(PatientRecord p, JObject here, JObject server)
    {
        p.operatedLeg = (string)here["main_leg"] == (string)server["main_leg"] ? (string)here["main_leg"] : "";
        p.safetyLimit = Math.Min(F(here["safety_limit"]), F(server["safety_limit"]));
        p.comfortableMaxAngle = Math.Min(F(here["comfortable_max"]), F(server["comfortable_max"]));
        p.extensionGoal = Math.Max(F(here["extension_goal"]), F(server["extension_goal"]));
        p.noSupport = !(B(here["support"]) || B(server["support"]));
        p.sprayAllowed = B(here["spray_allowed"]) && B(server["spray_allowed"]);
        p.stageCap = new[]
        {
            Math.Min(I(here["stages"]?["beach_bend"]), I(server["stages"]?["beach_bend"])),
            Math.Min(I(here["stages"]?["beach_straighten"]), I(server["stages"]?["beach_straighten"])),
            Math.Min(I(here["stages"]?["football"]), I(server["stages"]?["football"])),
        };
        p.Recount();
    }

    static readonly (string key, string name)[] Shown =
    {
        ("main_leg", "Treated leg"), ("safety_limit", "Safety limit (°)"), ("comfortable_max", "Comfortable max bend (°)"), ("extension_goal", "Straightening goal (°)"),
        ("support", "Stands with a support"), ("spray_allowed", "Water spray allowed"), ("notes", "Notes"),
    };
    public static List<string[]> Differences(JObject here, JObject server)
    {
        string show(JToken t) => !Has(t) ? "-" : t.Type == JTokenType.Boolean ? ((bool)t ? "Yes" : "No") : t.Type is JTokenType.Float or JTokenType.Integer ? ((double)t).ToString("0.#", C) : (string)t;
        return Shown.Select(x => new[] { x.name, show(here[x.key]), show(server[x.key]) }).Where(d => d[1] != d[2]).ToList();
    }
}
