using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Assembly-CSharp-Editor")]

/// <summary>
/// The only door between the screens and everything about accounts, the website and the knee-rehab server.
/// Screens call these and redraw on <see cref="Changed"/>. All calls return at once; "done" runs on the main thread with
/// null when it worked, or a short English message to show. See cloud/API.md for what is sent.
/// </summary>
public static class Moalejii
{
    public enum Account { SignedOut, NeedsCode, SignedIn, Locked }
    public enum Sending { Waiting, Sending, Saved, Refused, NoAccess, Conflict, SignedOut }

    /// <summary>A patient in the doctor's list, from the website.</summary>
    [Serializable]
    public class ListedPatient
    {
        public string id, firstName, lastName, birthDate, gender, procedure, side, surgeryDate;
        public bool hasLastBend;
        public float lastBend;
        public string Name => (firstName + " " + lastName).Trim();
        public int Age
        {
            get
            {
                if (!DateTime.TryParse(birthDate, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var b)) return 0;
                var t = DateTime.Today;
                int age = t.Year - b.Year;
                return Math.Max(0, b.Date > t.AddYears(-age) ? age - 1 : age);
            }
        }
    }

    /// <summary>One value on the website, with its state there.</summary>
    [Serializable]
    public class SiteReading
    {
        public string type, side, recordedAt, source, state; // state: "confirmed", "waiting", "changed" or "unknown"
        public float value, original;
    }

    /// <summary>An opened patient file. The medical history is only ever in memory, never saved.</summary>
    public class PatientFile
    {
        public ListedPatient patient;
        public string phone, code, planNotes;
        public float heightCm, weightKg;
        public int bendGoal;
        public List<KeyValuePair<string, string>> medical = new List<KeyValuePair<string, string>>();
        public List<KeyValuePair<string, string>> incidents = new List<KeyValuePair<string, string>>();
        public List<SiteReading> readings = new List<SiteReading>();
        public List<NoteText> notes = new List<NoteText>();
        public bool wrongLink;       // connected on the website to another knee-rehab id: start nothing
        public bool fromCache;       // no internet: shown from this computer
        public string syncedAt;
    }
    public class NoteText { public string about, text, doctor, at; }

    /// <summary>The training settings on the server differ from the ones on this computer.</summary>
    public class SettingsConflict { public string patientId; public List<string[]> differences = new List<string[]>(); } // name, here, server

    public static event Action Changed;
    internal static void Notify() => Changed?.Invoke();

    // ================= settings file =================

    internal class Addresses { public string site, rehab; public bool allowTestCertificate; }
    static Addresses config;
    static bool configRead;
    internal static Addresses Config { get { ReadConfig(); return config; } }

    static void ReadConfig()
    {
        if (configRead) return;
        configRead = true;
        config = null;
        string file = Path.Combine(DataFolder.Path, "moalejii.json");
        if (!Vault.Available || !File.Exists(file)) return;
        try
        {
            var c = JsonConvert.DeserializeObject<Addresses>(File.ReadAllText(file));
            bool dev = Debug.isDebugBuild; // true in the Editor and in development builds only
            if (!Safe(ref c.site, false) || !Safe(ref c.rehab, dev)) { ConfigProblem = "moalejii.json needs https addresses for site and rehab."; Debug.LogWarning("[Moalejii] " + ConfigProblem); return; }
            c.allowTestCertificate &= dev && new Uri(c.site).IsLoopback && new Uri(c.rehab).IsLoopback; // never for a real address
            config = c;
        }
        catch (Exception e) { ConfigProblem = "moalejii.json could not be read."; Debug.LogWarning("[Moalejii] moalejii.json: " + e.Message); }
    }

    static bool Safe(ref string address, bool plainOnThisPc)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u)) return false;
        address = u.GetLeftPart(UriPartial.Authority);
        return u.Scheme == "https" || (plainOnThisPc && u.Scheme == "http" && u.IsLoopback);
    }

    /// <summary>A moalejii.json that is there but wrong: shown instead of quietly working without accounts.</summary>
    public static string ConfigProblem { get; private set; }

    // ================= what is kept on this computer =================

    const double OfflineHours = 12, QuietMinutes = 30;
    const int PinTries = 5;
    internal static Func<DateTime> Now = () => DateTime.UtcNow;

    class Machine { public string deviceId, lastDoctor, stationId, stationName, stationKey; }
    class Doctor
    {
        public string id, name, token, pinSalt, pinHash;
        public int pinTries;
        public bool signedOut = true;
        public DateTime signedInAt, lastSeen;
        public List<ListedPatient> patients = new List<ListedPatient>();
        public Dictionary<string, JObject> conflicts = new Dictionary<string, JObject>(); // patient -> {here, server}
    }

    static bool loaded;
    static Machine machine;
    static Doctor doctor;
    static Account state;
    static Uploads uploads;
    static DateTime touched;
    static double clockOffsetMs;

    static string Root => Path.Combine(DataFolder.Path, "moalejii");
    static string MachineFile => Path.Combine(Root, "computer.dat");
    static string FolderOf(string id) => Path.Combine(Root, Vault.FolderName(id));

    static void Load()
    {
        if (loaded) return;
        loaded = true;
        ReadConfig();
        if (config == null) return;
        string text = Vault.Read(MachineFile, "computer");
        machine = text == null ? new Machine { deviceId = Guid.NewGuid().ToString() } : JsonConvert.DeserializeObject<Machine>(text);
        if (text == null) SaveMachine();
        if (machine.lastDoctor == null || !(ReadDoctor(machine.lastDoctor) is Doctor d)) return;
        // After a restart the PIN opens the same doctor's program again; without a PIN they sign in.
        if (d.signedOut || d.pinHash == null || TooOld(d)) return;
        Use(d);
        state = Account.Locked;
    }

    static void SaveMachine() => Vault.Write(MachineFile, JsonConvert.SerializeObject(machine), "computer");
    static Doctor ReadDoctor(string id)
    {
        string text = Vault.Read(Path.Combine(FolderOf(id), "doctor.dat"), id);
        return text == null ? null : JsonConvert.DeserializeObject<Doctor>(text, Web.Plain);
    }
    static void SaveDoctor() => Vault.Write(Path.Combine(FolderOf(doctor.id), "doctor.dat"), JsonConvert.SerializeObject(doctor, Web.Plain), doctor.id);

    /// <summary>12 hours after signing in, or when this computer's clock was turned back.</summary>
    static bool TooOld(Doctor d) => Now() - d.signedInAt > TimeSpan.FromHours(OfflineHours) || Now() < d.lastSeen.AddMinutes(-5);

    static void Use(Doctor d)
    {
        uploads?.Stop();
        doctor = d;
        uploads = new Uploads(FolderOf(d.id), d.id, SendStep, Saved, SettingsAnsweredConflict);
        PatientStore.Reload();
        Touched();
    }

    /// <summary>The doctor's folder, or null when nobody is signed in.</summary>
    internal static string StoreFolder { get { Load(); return doctor == null ? null : FolderOf(doctor.id); } }

    internal static void ResetForTests()
    {
        uploads?.Stop();
        loaded = configRead = false;
        ConfigProblem = null;
        config = null; machine = null; doctor = null; uploads = null;
        state = Account.SignedOut;
        clockOffsetMs = 0;
        NeedsSignIn = false;
        Web.Reset();
        PatientStore.Reload();
    }

    // ================= account =================

    /// <summary>False when moalejii.json is missing: the program then works on this computer only, as before.</summary>
    public static bool Configured => Config != null;
    public static string DoctorId { get { Load(); return doctor?.id ?? ""; } }
    public static string DoctorName { get { Load(); return doctor?.name ?? ""; } }
    public static bool Online { get; private set; }
    public static bool HasPin => doctor?.pinHash != null;
    /// <summary>The website's sign-in ended (30 quiet minutes there). Uploads go on; patient files come from this computer.</summary>
    public static bool NeedsSignIn { get; private set; }
    /// <summary>This computer could not be connected to the account, for example because five devices already are.</summary>
    public static string ConnectProblem { get; private set; }

    public static Account State
    {
        get
        {
            Load();
            if (SessionConfig.Active) { Touched(); return state; } // never during a session
            if (state is Account.SignedIn or Account.Locked && TooOld(doctor)) Leave(true);
            else if (state == Account.SignedIn && Now() - touched > TimeSpan.FromMinutes(QuietMinutes))
            {
                if (HasPin) { state = Account.Locked; Notify(); } else Leave(true);
            }
            return state;
        }
    }

    static string Clock => Math.Abs(clockOffsetMs) > 120_000 ? "  ·  " + Words.T("This computer's clock is wrong") : "";

    static async void Run(Func<Task<string>> work, Action<string> done)
    {
        string message;
        try { message = Words.T(await work()); }
        catch (Exception e)
        {
            Debug.LogWarning("[Moalejii] " + e.GetType().Name + ": " + e.Message);
            message = Words.T("Something went wrong. Try again.");
        }
        Notify();
        done?.Invoke(message);
    }

    static async Task<Answer> Site(string method, string path, JToken body = null, bool withCookie = true)
    {
        var a = await Web.Site(method, path, body, withCookie);
        Online = a.status != 0;
        return a;
    }
    static Task<Answer> Rehab(string method, string path, JToken body = null, string stationKey = null) =>
        Web.Rehab(method, path, doctor.token, machine.deviceId, doctor.id, body, stationKey);

    public static void SignIn(string email, string password, Action<string> done) => Run(async () =>
    {
        Load();
        if (!Configured) return "Not connected.";
        Web.ForgetCookie();
        var a = await Site("POST", "/api/auth/login", new JObject { ["email"] = email.Trim(), ["password"] = password });
        if (a.status == 401) return "The email or password is wrong.";
        if (a.status == 423) return "The account is locked for a few minutes after too many wrong tries.";
        if (!a.Ok) return a.Message;
        if (!Web.HasCookie) return "The website did not accept the sign-in from this program.";
        if (a.body.Value<bool?>("mfa_required") == true) { uploads?.Stop(); state = Account.NeedsCode; return null; }
        return await Enter();
    }, done);

    public static void EnterCode(string code, Action<string> done) => Run(async () =>
    {
        if (state != Account.NeedsCode) return "Sign in first.";
        var a = await Site("POST", "/api/auth/mfa", new JObject { ["code"] = Digits(code) });
        if (a.status == 401) return "That code is not right. Wait for the next one and try again.";
        if (!a.Ok) return a.Message;
        return await Enter();
    }, done);

    static async Task<string> Enter()
    {
        var me = await Site("GET", "/api/me");
        if (!me.Ok) { state = Account.SignedOut; return me.Message; }
        var user = me.body["user"];
        if ((string)user["role"] != "physio")
        {
            await Site("POST", "/api/auth/logout", new JObject());
            Web.ForgetCookie();
            state = Account.SignedOut;
            return "This program is for physiotherapists. Patients see their results on the website.";
        }
        string id = (string)user["id"];
        var d = ReadDoctor(id) ?? new Doctor { id = id };
        d.name = ("Dr " + (string)user["first_name"] + " " + (string)user["last_name"]).Trim();
        d.signedInAt = d.lastSeen = Now();
        d.signedOut = false;
        d.pinTries = 0;
        if (machine.lastDoctor != id) { machine.lastDoctor = id; SaveMachine(); }
        Use(d);
        SaveDoctor();
        state = Account.SignedIn;
        NeedsSignIn = false;
        await Connect();
        Recordings.Seal();
        PatientStore.RecoverDraft(); // before the list: its patient may have left it
        await LoadPatients();
        PatientStore.SendUnsent();
        uploads.Retry(false);
        return null;
    }

    // A device token of its own, once per doctor: uploads work with it, also when the website's sign-in has ended.
    static async Task Connect()
    {
        ConnectProblem = null;
        if (doctor.token != null)
        {
            var a = await Rehab("GET", "/v1/me");
            if (a.Ok) clockOffsetMs = a.body.Value<double>("now") - (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;
            if (a.status != 401) return;
            doctor.token = null; // disconnected on the website
        }
        var code = await Site("POST", "/api/physio/ar/pair", new JObject());
        var pair = !code.Ok ? code : await Site("POST", "/api/ar/pair", new JObject { ["code"] = code.body["code"], ["device_name"] = DeviceName }, false);
        if (!pair.Ok || (string)pair.body["token"] == null) { ConnectProblem = Words.T("This computer is not connected to the account: {0}", Words.T(pair.Message)); SaveDoctor(); return; }
        doctor.token = (string)pair.body["token"];
        SaveDoctor();
        var me = await Rehab("GET", "/v1/me");
        if (me.Ok) clockOffsetMs = me.body.Value<double>("now") - (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;
    }
    static string DeviceName => HasStation ? machine.stationName : "Unity PC"; // not the PC's own name: it is often a person's

    public static void SignOut(Action<string> done) => Run(async () =>
    {
        bool cookie = Web.HasCookie;
        Leave(true);
        if (cookie) await Site("POST", "/api/auth/logout", new JObject());
        Web.ForgetCookie();
        return null;
    }, done);

    static void Leave(bool signedOut)
    {
        uploads?.Stop();
        if (doctor != null) { doctor.signedOut = signedOut; SaveDoctor(); }
        doctor = null;
        uploads = null;
        state = Account.SignedOut;
        PatientStore.Reload();
        Notify();
    }

    /// <summary>An Arabic keyboard types ١٢٣ for 123.</summary>
    internal static string Digits(string s) => string.Concat(s.Trim().Select(c => char.IsDigit(c) ? ((int)char.GetNumericValue(c)).ToString() : c.ToString()));

    static string PinHash(string pin, string salt)
    {
        using var slow = new Rfc2898DeriveBytes(pin, Convert.FromBase64String(salt), 100_000, HashAlgorithmName.SHA256);
        return Convert.ToBase64String(slow.GetBytes(32));
    }

    public static void SetPin(string pin, Action<string> done) => Run(() =>
    {
        if (state != Account.SignedIn) return Task.FromResult("Sign in first.");
        pin = Digits(pin);
        if (pin.Length < 4 || pin.Length > 12 || !pin.All(char.IsDigit)) return Task.FromResult("Use 4 to 12 digits.");
        if (pin.Distinct().Count() == 1 || "0123456789".Contains(pin) || "9876543210".Contains(pin)) return Task.FromResult("That PIN is too easy to guess.");
        var salt = new byte[16];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(salt);
        doctor.pinSalt = Convert.ToBase64String(salt);
        doctor.pinHash = PinHash(pin, doctor.pinSalt);
        doctor.pinTries = 0;
        SaveDoctor();
        return Task.FromResult<string>(null);
    }, done);

    /// <summary>After 5 wrong tries the doctor is signed out.</summary>
    public static void Unlock(string pin, Action<string> done) => Run(() =>
    {
        if (State != Account.Locked) return Task.FromResult(state == Account.SignedIn ? null : "Sign in again.");
        doctor.pinTries++; // counted before the check, so closing the program does not give a free try
        SaveDoctor();
        if (PinHash(Digits(pin), doctor.pinSalt) != doctor.pinHash)
        {
            int left = PinTries - doctor.pinTries;
            if (left > 0) return Task.FromResult(Words.T("Wrong PIN. Tries left: {0}.", left));
            doctor.pinHash = doctor.pinSalt = null;
            Web.ForgetCookie();
            Leave(true);
            return Task.FromResult("Five wrong tries. Sign in with your email and password.");
        }
        doctor.pinTries = 0;
        doctor.lastSeen = Now();
        SaveDoctor();
        state = Account.SignedIn;
        if (!Web.HasCookie) NeedsSignIn = true;
        Touched();
        Recordings.Seal();
        PatientStore.RecoverDraft();
        PatientStore.SendUnsent();
        uploads.Go();
        return Task.FromResult<string>(null);
    }, done);

    /// <summary>Locks now (the doctor walks away).</summary>
    public static void Lock() { if (state != Account.SignedIn) return; if (HasPin) state = Account.Locked; else Leave(true); Notify(); }

    /// <summary>Call on every key press or click: 30 quiet minutes lock the screen, never during a session.</summary>
    public static void Touched() => touched = Now();

    /// <summary>Keeps uploads going; called every second by <see cref="MoalejiiRunner"/>.</summary>
    internal static void Tick()
    {
        var now = State;
        if (now is Account.SignedIn or Account.Locked) uploads?.Tick();
        if (doctor != null && Now() - doctor.lastSeen > TimeSpan.FromMinutes(5)) { doctor.lastSeen = Now(); SaveDoctor(); }
    }

    // ================= patients =================

    public static IReadOnlyList<ListedPatient> Patients => State == Account.SignedIn ? doctor.patients : (IReadOnlyList<ListedPatient>)Array.Empty<ListedPatient>();
    public static ListedPatient Listed(string id) => doctor?.patients.Find(p => p.id == id);

    public static void RefreshPatients(Action<string> done) => Run(LoadPatients, done);

    static ListedPatient FromSite(JToken t) => new ListedPatient
    {
        id = (string)t["id"], firstName = (string)t["first_name"], lastName = (string)t["last_name"], birthDate = (string)t["dob"], gender = (string)t["gender"],
        procedure = (string)t["procedure_type"], side = (string)t["side"], surgeryDate = ((string)t["surgery_date"])?.Split('T')[0],
        hasLastBend = t["last_rom"]?.Type is JTokenType.Float or JTokenType.Integer, lastBend = t["last_rom"]?.Type is JTokenType.Float or JTokenType.Integer ? (float)t["last_rom"] : 0f,
    };

    static async Task<string> LoadPatients()
    {
        if (doctor == null) return "Sign in first.";
        var mine = doctor;
        var a = await SiteAsDoctor("GET", "/api/physio/patients");
        if (!a.Ok) return a.Message;
        if (doctor != mine) return "Signed out.";
        doctor.patients = (a.body["patients"] as JArray ?? new JArray()).Select(FromSite).ToList();
        SaveDoctor();
        PatientStore.Match(doctor.patients, id => uploads.items.Exists(u => u.patientId == id));
        return null;
    }

    static async Task<Answer> SiteAsDoctor(string method, string path, JToken body = null)
    {
        if (!Web.HasCookie) { NeedsSignIn = true; return SignInAgain(); }
        var a = await Site(method, path, body);
        if (a.status != 401) return a;
        Web.ForgetCookie();
        NeedsSignIn = true;
        return SignInAgain();
    }
    static Answer SignInAgain() => new Answer { status = 401, body = new JObject { ["message"] = "The website asks you to sign in again." } };

    /// <summary>Adds a patient by the MJ-... code from the website.</summary>
    public static void AddPatient(string code, Action<string> done) => Run(async () =>
    {
        if (State != Account.SignedIn) return "Sign in first.";
        if (string.IsNullOrWhiteSpace(code)) return "Enter the patient's code (MJ-...).";
        var a = await SiteAsDoctor("POST", "/api/physio/link", new JObject { ["code"] = code.Trim() });
        if (a.status == 404) return "No patient has that code.";
        return a.Ok ? await LoadPatients() : a.Message;
    }, done);

    /// <summary>Opens the file: website details, sessions of every device, training settings, and the link check.</summary>
    public static void Open(string patientId, Action<PatientFile, string> done)
    {
        PatientFile file = null;
        Run(async () =>
        {
            if (State != Account.SignedIn) return "Sign in first.";
            var mine = doctor;
            var p = PatientStore.Get(patientId);
            var listed = Listed(patientId);
            if (p == null || listed == null) return "This patient is not in your list.";
            file = new PatientFile { patient = listed, fromCache = true, syncedAt = p.syncedAt, wrongLink = p.wrongLink };
            Cached(file, p);

            var a = await SiteAsDoctor("GET", "/api/physio/patients/" + patientId);
            if (doctor != mine) { file = null; return "Signed out."; }
            if (a.status == 403) { file = null; return "You no longer have access to this patient."; }
            if (!a.Ok) return null; // no internet: what this computer has
            FromProfile(file, p, a.body);

            // The website must read this patient's own rows. Another id there would bring in somebody else's.
            string linked = (string)(a.body["rehab"] as JObject)?["rehab_id"];
            if (linked == null)
            {
                var link = await SiteAsDoctor("POST", $"/api/physio/patients/{patientId}/rehab", new JObject { ["rehab_id"] = patientId });
                linked = link.Ok ? patientId : link.status == 400 ? "" : null; // 400: the id is used for somebody else
            }
            if (doctor != mine) { file = null; return "Signed out."; }
            file.wrongLink = p.wrongLink = linked != null && linked != patientId;

            var waiting = await SiteAsDoctor("GET", "/api/physio/vr");
            if (doctor != mine) { file = null; return "Signed out."; }
            if (waiting.Ok)
                foreach (var m in waiting.body["items"].Where(m => (string)m["patient_id"] == patientId)) file.readings.Add(ReadingOf(m, "waiting"));

            if (doctor.token != null)
            {
                var r = await Rehab("GET", "/v1/patients/" + patientId);
                if (doctor != mine) { file = null; return "Signed out."; }
                if (r.status == 401) uploads.disconnected = true;
                if (r.Ok) { FromServer(file, p, r.body); file.fromCache = false; file.syncedAt = p.syncedAt = Packer.Time(Now()); }
            }
            MarkReadings(file, p);
            PatientStore.Save();
            return null;
        }, message => done(message == null ? file : null, message));
    }

    static void Cached(PatientFile f, PatientRecord p)
    {
        f.phone = p.phone; f.heightCm = p.heightCm; f.weightKg = p.weightKg; f.planNotes = p.planNotes; f.bendGoal = p.bendGoal;
    }

    static void FromProfile(PatientFile f, PatientRecord p, JObject b)
    {
        var u = b["user"]; var x = b["patient"]; var plan = b["summary"]?["plan"] as JObject;
        p.name = f.patient.Name;
        p.age = f.patient.Age;
        p.phone = (string)u["phone"];
        p.heightCm = x.Value<float?>("height_cm") ?? 0f;
        p.weightKg = x.Value<float?>("weight_kg") ?? 0f;
        p.planNotes = (string)plan?["notes"] ?? "";
        p.bendGoal = plan?.Value<int?>("rom_goal") ?? 0;
        p.surgeryType = (string)plan?["procedure_type"] ?? "";
        p.surgeryDate = ((string)plan?["surgery_date"])?.Split('T')[0] ?? "";
        Cached(f, p);
        f.code = (string)x["patient_code"];
        if (x["medical"] is JObject medical)
            foreach (var m in medical.Properties().Where(m => m.Value.Type != JTokenType.Null))
            {
                string text = m.Value is JArray list ? string.Join(", ", list.Select(v => v.ToString(Formatting.None).Trim('"'))) : m.Value.ToString(Formatting.None).Trim('"');
                if (text.Length > 0) f.medical.Add(new KeyValuePair<string, string>(m.Name.Replace('_', ' '), text));
            }
        foreach (var i in b["incidents"] as JArray ?? new JArray())
            f.incidents.Add(new KeyValuePair<string, string>((string)i["occurred_at"], string.Join(" · ", new[] { (string)i["type"], (string)i["severity"], (string)i["description"] }.Where(s => !string.IsNullOrEmpty(s)))));
        foreach (var m in b["metrics"] as JArray ?? new JArray()) if (m["value"]?.Type is JTokenType.Float or JTokenType.Integer) f.readings.Add(ReadingOf(m, "confirmed"));
    }

    static SiteReading ReadingOf(JToken m, string readingState) => new SiteReading
    {
        type = (string)m["type"], side = (string)m["side"], recordedAt = (string)m["recorded_at"], source = (string)m["source"], state = readingState,
        value = (float)m["value"], original = (float)m["value"],
    };

    // ---- the server's side of a file ----

    static void FromServer(PatientFile f, PatientRecord p, JObject b)
    {
        var known = p.history.Where(e => !string.IsNullOrEmpty(e.id)).ToDictionary(e => e.id);
        foreach (var (list, reading) in new[] { (b["sessions"], false), (b["readings"], true) })
            foreach (JObject s in list as JArray ?? new JArray())
            {
                if (!known.TryGetValue((string)s["id"], out var e)) { p.history.Add(Packer.Entry(s, reading)); continue; }
                if (uploads.About(e.id) != null) continue; // a cancel or correction made here is still on its way
                Packer.Update(e, s);
            }
        p.history.Sort((x, y) => string.CompareOrdinal(Start(x), Start(y)));
        f.notes = (b["notes"] as JArray ?? new JArray()).Select(n => new NoteText { about = (string)n["about"], text = (string)n["text"], doctor = (string)n["doctor_name"], at = (string)n["at"] }).ToList();

        if (b["settings"] is JObject server && server.Value<int>("version") > p.settingsVersion)
        {
            var mine = uploads.Of("settings", p.id).LastOrDefault();
            if (mine == null && Conflict(p.id) == null) Packer.Use(p, server);
            else NewConflict(p, mine != null ? (JObject)mine.steps[0].body : (JObject)doctor.conflicts[p.id]["here"], server);
        }
        p.Recount();
    }
    static string Start(SessionEntry e) => string.IsNullOrEmpty(e.started) ? e.date ?? "" : e.started;

    /// <summary>The website's values next to ours: the same moment, type and leg. Pain has no leg.</summary>
    static void MarkReadings(PatientFile f, PatientRecord p)
    {
        foreach (var e in p.history.Where(e => e.onWebsite && !string.IsNullOrEmpty(e.siteDate)))
            foreach (var (type, has, value) in new[] { ("rom_flexion", e.hasBend, e.bestAngle), ("rom_extension", e.hasExtension, e.bestExtension), ("vas", e.hasPain, (float)e.pain) })
            {
                if (!has) continue;
                var there = f.readings.Find(r => r.type == type && r.recordedAt == e.siteDate && (type == "vas" || string.Equals(r.side, e.treatedLeg, StringComparison.OrdinalIgnoreCase)));
                if (there == null)
                {
                    if (!e.Voided) f.readings.Add(new SiteReading { type = type, side = e.treatedLeg.ToLowerInvariant(), recordedAt = e.siteDate, source = "vr", state = "unknown", value = value, original = value });
                    continue;
                }
                there.original = value;
                if (there.state == "confirmed" && Math.Abs(there.value - value) > 0.01f) there.state = "changed";
            }
        f.readings.Sort((x, y) => string.CompareOrdinal(x.recordedAt, y.recordedAt));
    }

    // ================= training settings =================

    /// <summary>True when the doctor must say why: the limit goes up.</summary>
    public static bool NeedsReason(PatientRecord p, float newLimit) => Configured && p.savedLimit > 0f && newLimit > p.savedLimit;

    /// <summary>Saves p's training settings as a new version. Raising the safety limit needs a reason.</summary>
    public static void SaveSettings(PatientRecord p, string reason, Action<string> done) => Run(() =>
    {
        if (!Configured) { PatientStore.Save(); return Task.FromResult<string>(null); }
        string problem = doctor == null ? "Sign in first."
            : Conflict(p.id) != null ? "Choose between the two versions of the settings first."
            : p.operatedLeg != "Left" && p.operatedLeg != "Right" ? "Choose the treated leg."
            : p.safetyLimit < 40f || p.safetyLimit > PatientRecord.DefaultSafetyLimit ? Words.T("The safety limit must be between 40° and {0:0}°.", PatientRecord.DefaultSafetyLimit)
            : p.comfortableMaxAngle > p.safetyLimit ? "The comfortable bend cannot be above the safety limit."
            : p.extensionGoal >= p.comfortableMaxAngle ? "The straightening goal must be below the comfortable bend."
            : NeedsReason(p, p.safetyLimit) && string.IsNullOrWhiteSpace(reason) ? "Say why the safety limit goes up." : null;
        if (problem != null) return Task.FromResult(problem);
        p.savedLimit = p.safetyLimit;
        PatientStore.Save();
        QueueSettings(p, reason);
        return Task.FromResult<string>(null);
    }, done);

    static void QueueSettings(PatientRecord p, string reason) => uploads.Add(new Upload
    {
        kind = "settings", patientId = p.id, about = { "settings:" + p.id },
        steps = { new Step { method = "POST", path = $"/v1/patients/{p.id}/settings", body = Packer.Settings(p, Guid.NewGuid().ToString(), reason, doctor.id, doctor.name) } },
    });

    public static SettingsConflict Conflict(string patientId) => doctor != null && doctor.conflicts.TryGetValue(patientId, out var c)
        ? new SettingsConflict { patientId = patientId, differences = Packer.Differences((JObject)c["here"], (JObject)c["server"]) } : null;

    static void NewConflict(PatientRecord p, JObject here, JObject server)
    {
        doctor.conflicts[p.id] = new JObject { ["here"] = here.DeepClone(), ["server"] = server.DeepClone() };
        SaveDoctor();
        foreach (var u in uploads.Of("settings", p.id).ToList()) uploads.Remove(u); // kept in the conflict instead
        Packer.UseSafer(p, here, server);
        PatientStore.Save();
        Notify();
    }

    static void SettingsAnsweredConflict(Upload u, Answer a)
    {
        if (u.kind != "settings" || !(a.body["current"] is JObject server) || !(PatientStore.Get(u.patientId) is PatientRecord p)) return;
        // Several changes may be waiting: the newest is what the doctor wants here.
        NewConflict(p, (JObject)(uploads.Of("settings", u.patientId).LastOrDefault() ?? u).steps[0].body, server);
    }

    public static void SolveConflict(string patientId, bool useServer, Action<string> done) => Run(() =>
    {
        var p = PatientStore.Get(patientId);
        if (doctor == null || p == null || !doctor.conflicts.TryGetValue(patientId, out var c)) return Task.FromResult<string>(null);
        var server = (JObject)c["server"];
        doctor.conflicts.Remove(patientId);
        SaveDoctor();
        p.stageCap = null;
        Packer.Use(p, server);
        if (!useServer)
        {
            int version = p.settingsVersion;
            Packer.Use(p, (JObject)c["here"]);
            p.settingsVersion = version;
            string why = (string)c["here"]["reason"]; // the doctor's own reason stays with it
            QueueSettings(p, "Chosen by the doctor between two versions." + (string.IsNullOrWhiteSpace(why) ? "" : " " + why));
        }
        p.Recount();
        PatientStore.Save();
        return Task.FromResult<string>(null);
    }, done);

    // ================= sessions =================

    /// <summary>Queues a finished session; safe to call again. PatientStore calls it when a session is saved.</summary>
    public static void Queue(PatientRecord p, SessionEntry e)
    {
        if (!Configured || doctor == null || e.version == 0 || e.remote || e.queued || e.origin == nameof(AngleOrigin.None)) return;
        var curve = Packer.Curve(Recordings.Read(e.angleFile), e.started);
        var u = new Upload { kind = "session", patientId = p.id, about = { e.id } };
        u.steps.Add(new Step { method = "POST", path = "/v1/sessions", body = Packer.Session(p, e, curve.Count, doctor.id, doctor.name, DeviceName, Application.version) });
        for (int i = 0; i < curve.Count; i++)
            u.steps.Add(new Step { method = "PUT", path = $"/v1/sessions/{e.id}/curve/{i}", body = new JObject { ["samples"] = curve[i] } });
        // In this order a crash in between sends it twice at worst, which the server notices. Never not at all.
        uploads.Add(u);
        e.queued = true;
        PatientStore.Save();
    }

    static async Task<Answer> SendStep(Upload u, Step step)
    {
        var mine = doctor;
        if (mine == null || mine.id != u.doctorId) return new Answer();
        if (mine.token == null) return new Answer { status = 401 };
        if (u.kind == "settings" && step.body["base_version"] == null)
        {
            step.body["base_version"] = PatientStore.Get(u.patientId)?.settingsVersion ?? 0;
            uploads.Save(u); // the same question again after a crash
        }
        var a = await Rehab(step.method, step.path, step.body);
        Online = a.status != 0;
        return a;
    }

    static void Saved(Upload u, Step step, Answer a)
    {
        if (u.kind != "settings" || !(PatientStore.Get(u.patientId) is PatientRecord p)) return;
        p.settingsVersion = a.body.Value<int>("version");
        PatientStore.Save();
    }

    public static Sending StateOf(string sessionId)
    {
        if (uploads == null) return Sending.SignedOut;
        var u = uploads.About(sessionId);
        if (u != null) return uploads.disconnected ? Sending.SignedOut : u.state;
        return PatientStore.IsUnsent(sessionId) ? Sending.Waiting : Sending.Saved;
    }
    public static string WhyNotSent(string sessionId) => uploads?.About(sessionId)?.why ?? "";

    /// <summary>Always shown: "All uploaded", "3 waiting for internet"...</summary>
    public static string SyncText
    {
        get
        {
            if (!Configured) return Words.T(ConfigProblem ?? "On this computer only");
            if (uploads == null) return Words.T("Signed out");
            int stuck = uploads.items.Count(u => u.state is Sending.Refused or Sending.NoAccess or Sending.Conflict) + uploads.Unreadable;
            int waiting = WaitingCount;
            string text = uploads.disconnected || doctor.token == null ? Words.T("Not connected: sign in again") + "  ·  " + Words.T("{0} waiting", waiting)
                : waiting == 0 && stuck == 0 ? Words.T("All uploaded")
                : waiting == 0 ? Words.T("{0} not accepted", stuck)
                : Words.T(Online ? "{0} waiting" : "{0} waiting for internet", waiting) + (stuck > 0 ? "  ·  " + Words.T("{0} not accepted", stuck) : "");
            return text + (doctor.conflicts.Count > 0 ? "  ·  " + Words.T("settings to choose: {0}", doctor.conflicts.Count) : "") + Clock;
        }
    }
    public static int WaitingCount => (uploads?.items.Count(u => u.state is Sending.Waiting or Sending.Sending) ?? 0) + PatientStore.UnsentCount;
    public static void RetryNow() { PatientStore.SendUnsent(); uploads?.Retry(true); Notify(); }

    static JObject By(string reason) => new JObject { ["reason"] = reason, ["doctor_id"] = doctor.id, ["doctor_name"] = doctor.name };
    static string PathOf(SessionEntry e) => (e.game == "Phone" ? "/v1/readings/" : "/v1/sessions/") + e.id;
    static string CannotChange(SessionEntry e, string reason) => doctor == null ? "Sign in first."
        : e.version == 0 ? "Sessions from the old program are only on this computer."
        : e.Voided ? "This session was cancelled."
        : string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 3 ? "Write the reason first." : null;

    /// <summary>The website's values of this session that nobody has reviewed yet.</summary>
    static async Task<string> RejectOnWebsite(PatientRecord p, SessionEntry e, string reason)
    {
        var a = await SiteAsDoctor("GET", "/api/physio/vr");
        bool all = a.Ok;
        if (a.Ok)
            foreach (var m in a.body["items"].Where(m => (string)m["patient_id"] == p.id && (string)m["recorded_at"] == e.siteDate).ToList())
                all &= (await SiteAsDoctor("POST", $"/api/physio/metrics/{(string)m["id"]}/review", new JObject { ["action"] = "reject", ["note"] = reason })).Ok;
        return all ? null : "Cancelled here. Its values still wait on the website: reject them there.";
    }

    public static void Cancel(PatientRecord p, SessionEntry e, string reason, bool rejectOnWebsite, Action<string> done) => Run(async () =>
    {
        if (!Configured) { p.VoidSession(e, reason); PatientStore.Save(); CloudSync.Push(p); return null; }
        if (CannotChange(e, reason) is string no) return no;
        reason = reason.Trim();
        Queue(p, e); // a cancelled session is kept too
        uploads.Add(new Upload { kind = "void", patientId = p.id, about = { e.id }, steps = { new Step { method = "POST", path = PathOf(e) + "/void", body = By(reason) } } });
        p.VoidSession(e, reason);
        PatientStore.Save();
        return rejectOnWebsite && e.onWebsite ? await RejectOnWebsite(p, e, reason) : null;
    }, done);

    public static void Correct(PatientRecord p, SessionEntry e, string field, float value, string reason, Action<string> done) => Run(() =>
    {
        bool has = field == "pain" ? e.hasPain : field == "best_bend" ? e.hasBend : e.hasExtension;
        float old = field == "pain" ? e.pain : field == "best_bend" ? e.bestAngle : e.bestExtension;
        if (!Configured) { Packer.Apply(e, field, value); PatientStore.Save(); return Task.FromResult<string>(null); }
        if (CannotChange(e, reason) is string no) return Task.FromResult(no);
        if (!has && field != "pain") return Task.FromResult("This was not measured, so there is nothing to correct.");
        if (value < 0f || value > (field == "pain" ? 10f : 180f)) return Task.FromResult("That value is not possible.");
        Queue(p, e);
        var body = By(reason.Trim());
        body["id"] = Guid.NewGuid().ToString();
        body["field"] = field;
        body["value"] = field == "pain" ? (int)Math.Round(value) : Math.Round(value, 1);
        uploads.Add(new Upload { kind = "correction", patientId = p.id, about = { e.id }, steps = { new Step { method = "POST", path = PathOf(e) + "/corrections", body = body } } });
        e.corrections.Add(new Correction { field = field, hasOld = has, old = old, value = value, reason = reason.Trim(), doctor = doctor.name, at = Packer.Time(Now()) });
        Packer.Apply(e, field, value);
        PatientStore.Save();
        return Task.FromResult(e.onWebsite && has ? "Corrected here. The website keeps the old value: change it there while reviewing." : null);
    }, done);

    public static void Move(PatientRecord from, SessionEntry e, string toPatientId, string reason, Action<string> done) => Run(async () =>
    {
        if (!Configured) return "Not connected.";
        if (CannotChange(e, reason) is string no) return no;
        var to = PatientStore.Get(toPatientId);
        if (to == null || to == from) return "Choose the right patient.";
        if (to.operatedLeg != "Left" && to.operatedLeg != "Right") return "Open that patient's file and choose the treated leg first.";
        Queue(from, e);
        string id = Guid.NewGuid().ToString();
        var body = By(reason.Trim());
        body["to_patient"] = to.id;
        body["new_id"] = id;
        uploads.Add(new Upload { kind = "move", patientId = from.id, about = { e.id, id }, steps = { new Step { method = "POST", path = PathOf(e) + "/move", body = body } } });
        var copy = JsonUtility.FromJson<SessionEntry>(JsonUtility.ToJson(e));
        copy.id = id;
        copy.onWebsite = false;
        copy.siteDate = null;
        PatientStore.Receive(to, copy);
        from.VoidSession(e, "moved: " + reason.Trim());
        PatientStore.Save();
        return e.onWebsite ? await RejectOnWebsite(from, e, "Wrong patient") : null;
    }, done);

    public static void AddNote(PatientRecord p, SessionEntry about, string text, Action<string> done) => Run(() =>
    {
        if (string.IsNullOrWhiteSpace(text)) return Task.FromResult("Write the note first.");
        text = text.Trim();
        if (text.Length > 2000) return Task.FromResult("A note can have 2000 characters.");
        if (about != null) about.note = string.IsNullOrEmpty(about.note) ? text : about.note + "\n" + text;
        if (Configured)
        {
            if (doctor == null) return Task.FromResult("Sign in first.");
            string id = Guid.NewGuid().ToString();
            if (about == null || about.version == 0 || about.queued || about.remote) // otherwise it goes with the session itself
                uploads.Add(new Upload
                {
                    kind = "note", patientId = p.id, about = { about != null && about.version > 0 ? about.id : "note:" + id },
                    steps = { new Step { method = "POST", path = $"/v1/patients/{p.id}/notes", body = new JObject { ["id"] = id, ["about"] = about != null && about.version > 0 ? about.id : null, ["text"] = text, ["doctor_id"] = doctor.id, ["doctor_name"] = doctor.name } } },
                });
        }
        PatientStore.Save();
        return Task.FromResult<string>(null);
    }, done);

    /// <summary>One session with its waves / kicks and curve ([ms, angle, target, leg]), from the server. Also phone readings.</summary>
    public static void Details(SessionEntry e, Action<JObject, string> done)
    {
        JObject whole = null;
        Run(async () =>
        {
            if (State != Account.SignedIn || doctor.token == null) return "Sign in first.";
            var a = await Rehab("GET", PathOf(e));
            whole = a.Ok ? a.body : null;
            return a.Ok ? null : a.Message;
        }, message => done(whole, message));
    }

    // ================= station: live angle and spray =================

    public static bool HasStation { get { Load(); return machine?.stationKey != null; } }
    public static string StationName => HasStation ? machine.stationName : "";

    /// <summary>Makes this computer a station. Gives the spray device's key, shown once.</summary>
    public static void SetUpStation(string name, Action<string, string> done)
    {
        string key = null;
        Run(async () =>
        {
            if (State != Account.SignedIn || doctor.token == null) return "Sign in first.";
            if (string.IsNullOrWhiteSpace(name)) return "Give the station a name.";
            string id = machine.stationId ?? Guid.NewGuid().ToString();
            var a = await Rehab("POST", "/v1/stations", new JObject { ["id"] = id, ["name"] = name.Trim() });
            if (a.status == 403) // made by another doctor's sign-in: this computer gets a new one
                a = await Rehab("POST", "/v1/stations", new JObject { ["id"] = id = Guid.NewGuid().ToString(), ["name"] = name.Trim() });
            if (!a.Ok) return a.Message;
            machine.stationId = id;
            machine.stationName = name.Trim();
            machine.stationKey = (string)a.body["send_key"];
            SaveMachine();
            key = (string)a.body["spray_key"];
            return null;
        }, message => done(key, message));
    }

    static bool angleOnItsWay;
    internal static async void Live(JObject message)
    {
        Load();
        bool isAngle = (string)message["type"] == "angle";
        if (doctor?.token == null || (isAngle && !HasStation)) return; // without a station the spray goes to the single device
        if (isAngle && angleOnItsWay) return; // a slow network: newer angles are better than a queue of old ones
        if (isAngle) angleOnItsWay = true;
        try
        {
            message["t"] = (long)((DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds + clockOffsetMs);
            var a = await Rehab("POST", "/v1/live", message, machine?.stationKey);
            if (!a.Ok && !isAngle) Debug.LogWarning("[Moalejii] spray not sent: " + a.Message);
        }
        finally { if (isAngle) angleOnItsWay = false; }
    }
}

/// <summary>Keeps the uploads going in every scene.</summary>
internal class MoalejiiRunner : MonoBehaviour
{
    float next;

    [RuntimeInitializeOnLoadMethod]
    static void Begin()
    {
        if (!Moalejii.Configured) return;
        DontDestroyOnLoad(new GameObject("Moalejii", typeof(MoalejiiRunner)));
    }

    void Update()
    {
        if (UnityEngine.InputSystem.Keyboard.current?.anyKey.wasPressedThisFrame == true
            || UnityEngine.InputSystem.Mouse.current?.press.wasPressedThisFrame == true) Moalejii.Touched();
        if (Time.unscaledTime < next) return;
        next = Time.unscaledTime + 1f;
        Moalejii.Tick();
    }
}
