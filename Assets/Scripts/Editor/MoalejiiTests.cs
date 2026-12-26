using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>Accounts, encryption and uploads against a pretend website and server. Needs GP2_DATA pointing at an empty folder.</summary>
public class MoalejiiTests
{
    /// <summary>Knows just enough of the website and the server. Everything asked is written down.</summary>
    internal class Pretend : HttpMessageHandler
    {
        public readonly List<(string method, string path, JObject body, string token, string cookie, string header)> asked = new List<(string, string, JObject, string, string, string)>();
        public Func<string, string, JObject, (int, JObject)?> special;
        public bool offline, twoFactor;
        public string role = "physio", doctor = "a", linkedTo;
        public List<string> patients = new List<string> { P1, P2 };
        public JObject file = new JObject { ["settings"] = null, ["sessions"] = new JArray(), ["readings"] = new JArray(), ["notes"] = new JArray() };
        public readonly Dictionary<string, string> tokens = new Dictionary<string, string>(); // token -> doctor
        bool codeOk;
        int version;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            if (offline) throw new HttpRequestException("no internet");
            string Head(string n) => r.Headers.TryGetValues(n, out var v) ? v.First() : null;
            var body = r.Content == null ? null : JsonConvert.DeserializeObject<JObject>(await r.Content.ReadAsStringAsync(), Web.Plain);
            string path = r.RequestUri.AbsolutePath, token = Head("Authorization")?.Replace("Bearer ", "");
            asked.Add((r.Method.Method, path, body, token, Head("Cookie"), Head("X-Requested-With")));
            string cookie = null;
            var (status, answer) = special?.Invoke(r.Method.Method, path, body) ?? Answer(r.Method.Method, path, body, token, Head("Cookie"), ref cookie);
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(answer.ToString(Formatting.None), Encoding.UTF8, "application/json") };
            if (cookie != null) response.Headers.TryAddWithoutValidation("Set-Cookie", cookie);
            return response;
        }

        (int, JObject) Answer(string method, string path, JObject body, string token, string given, ref string cookie)
        {
            var ok = new JObject { ["ok"] = true };
            (int, JObject) no(int s, string e) => (s, new JObject { ["error"] = e, ["message"] = e });
            if (r(path, "/api/auth/login"))
            {
                if ((string)body["password"] != "right") return no(401, "wrong");
                cookie = "__Host-mj_sid=secret-" + doctor + "; Path=/; HttpOnly; Secure";
                codeOk = !twoFactor;
                return (200, new JObject { ["ok"] = true, ["mfa_required"] = twoFactor });
            }
            if (path.StartsWith("/api/ar/pair"))
            {
                string t = "mjar_" + doctor + tokens.Count;
                tokens[t] = doctor;
                return (200, new JObject { ["token"] = t });
            }
            if (path.StartsWith("/api/"))
            {
                if (given != "__Host-mj_sid=secret-" + doctor) return no(401, "sign in");
                if (path == "/api/auth/mfa") { codeOk = (string)body["code"] == "123456"; return codeOk ? (200, ok) : no(401, "code"); }
                if (!codeOk) return no(401, "code first");
                if (path == "/api/me") return (200, new JObject { ["user"] = new JObject { ["id"] = DoctorIdOf(doctor), ["role"] = role, ["first_name"] = "Doc", ["last_name"] = doctor } });
                if (path == "/api/physio/ar/pair") return (200, new JObject { ["code"] = "ABCD-EFGH" });
                if (path == "/api/physio/patients") return (200, new JObject { ["patients"] = new JArray(patients.Select(p => new JObject { ["id"] = p, ["first_name"] = "Secretname", ["last_name"] = p.Substring(0, 2), ["dob"] = "1980-01-01", ["last_rom"] = null })) });
                if (path == "/api/physio/vr") return (200, new JObject { ["items"] = new JArray() });
                if (path.EndsWith("/rehab")) { linkedTo = (string)body["rehab_id"]; return (200, ok); }
                if (path.StartsWith("/api/physio/patients/"))
                    return (200, new JObject
                    {
                        ["rehab"] = linkedTo == null ? null : new JObject { ["rehab_id"] = linkedTo }, ["user"] = new JObject { ["phone"] = "0790000000" },
                        ["patient"] = new JObject { ["patient_code"] = "MJ-1", ["medical"] = new JObject { ["allergies"] = "penicillinword" } }, ["summary"] = new JObject(), ["metrics"] = new JArray(), ["incidents"] = new JArray(),
                    });
                return (200, ok);
            }
            if (token == null || !tokens.ContainsKey(token)) return no(401, "signed_out");
            if (path == "/v1/me") return (200, new JObject { ["ok"] = true, ["now"] = (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds });
            if (path.EndsWith("/settings")) return (201, new JObject { ["version"] = ++version });
            if (method == "GET" && path.StartsWith("/v1/patients/")) return (200, file);
            return (201, ok);
        }
        static bool r(string a, string b) => a == b;
        public int Count(string method, string part) => asked.Count(a => a.method == method && a.path.Contains(part));
    }

    internal const string P1 = "11111111-1111-4111-8111-111111111111", P2 = "22222222-2222-4222-8222-222222222222";
    static string DoctorIdOf(string d) => d == "a" ? "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa" : "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";

    Pretend server;
    DateTime now;
    string oldFile;

    [SetUp]
    public void Begin()
    {
        string data = Environment.GetEnvironmentVariable("GP2_DATA");
        if (string.IsNullOrEmpty(data)) Assert.Ignore("Set GP2_DATA to an empty folder first.");
        LogAssert.ignoreFailingMessages = true;
        string own = Path.Combine(data, "accounts-" + Guid.NewGuid().ToString("N").Substring(0, 8)); // every test its own folder
        Directory.CreateDirectory(own);
        before = data;
        Environment.SetEnvironmentVariable("GP2_DATA", own);
        File.WriteAllText(Path.Combine(own, "moalejii.json"), "{\"site\":\"https://site.test\",\"rehab\":\"https://rehab.test\"}");
        oldFile = "{\"patients\":[{\"id\":\"old\",\"name\":\"Old test patient\"}]}";
        File.WriteAllText(Path.Combine(own, "patients.json"), oldFile);
        server = new Pretend();
        now = DateTime.UtcNow;
        Moalejii.Now = () => now;
        SessionConfig.Active = false;
        SessionConfig.PatientId = null;
        Restart();
    }
    string before;

    [TearDown]
    public void End()
    {
        if (before == null) return;
        string own = DataFolder.Path;
        Moalejii.ResetForTests();
        Moalejii.Now = () => DateTime.UtcNow;
        Web.TestServer = null;
        Environment.SetEnvironmentVariable("GP2_DATA", before);
        Assert.AreEqual(oldFile, File.ReadAllText(Path.Combine(own, "patients.json")), "the old program's patients are never touched");
        foreach (var f in Directory.GetFiles(own, "*", SearchOption.AllDirectories).Where(f => f.Contains("moalejii" + Path.DirectorySeparatorChar)))
        {
            string raw = Encoding.UTF8.GetString(File.ReadAllBytes(f));
            foreach (var word in new[] { "Secretname", "mjar_", P1, "0790000000", "secret-", "right" }) Assert.IsFalse(raw.Contains(word), $"{word} can be read in {f}");
        }
        SessionConfig.PatientId = null;
    }

    /// <summary>As if the program was closed and opened again.</summary>
    void Restart()
    {
        Moalejii.ResetForTests();
        Web.TestServer = server;
    }

    string message;
    IEnumerator Do(Action<Action<string>> call)
    {
        bool ready = false;
        call(m => { message = m; ready = true; });
        for (float until = Time.realtimeSinceStartup + 10f; !ready && Time.realtimeSinceStartup < until;) yield return null;
        Assert.IsTrue(ready, "no answer");
    }
    IEnumerator Until(Func<bool> done, string what)
    {
        for (float until = Time.realtimeSinceStartup + 10f; !done() && Time.realtimeSinceStartup < until;) yield return null;
        Assert.IsTrue(done(), what);
    }
    IEnumerator SignIn(string doctor = "a")
    {
        server.doctor = doctor;
        yield return Do(d => Moalejii.SignIn("doc@x.test", "right", d));
        Assert.IsNull(message);
        Assert.AreEqual(Moalejii.Account.SignedIn, Moalejii.State);
    }

    static SessionEntry Played(string patient, Action<SessionEntry> more = null)
    {
        var e = new SessionEntry
        {
            id = Guid.NewGuid().ToString(), started = DateTime.UtcNow.AddMinutes(-5).ToString("o"), game = "Beach", stage = 1, origin = "Camera", movement = "Bend", leg = "Left", durationSeconds = 300f, settings = "x",
        };
        e.legs.Add(new LegResult { leg = "Left", planned = 6, done = 6, measured = 6, cleared = 6, bendPlanned = 6, bendMeasured = 6, bendCleared = 6, hasBend = true, bestBend = 71.234f, avgBend = 60f });
        more?.Invoke(e);
        PatientStore.RecordSession(patient, e, out _);
        return e;
    }
    static PatientRecord Ready(string id)
    {
        var p = PatientStore.Get(id);
        p.operatedLeg = "Left"; p.safetyLimit = 100f; p.comfortableMaxAngle = 80f; p.extensionGoal = 10f;
        return p;
    }

    [UnityTest]
    public IEnumerator SignInTwoFactorAndWhatIsSent()
    {
        yield return Do(d => Moalejii.SignIn("doc@x.test", "nope", d));
        StringAssert.Contains("wrong", message);
        server.twoFactor = true;
        yield return Do(d => Moalejii.SignIn("doc@x.test", "right", d));
        Assert.IsNull(message);
        Assert.AreEqual(Moalejii.Account.NeedsCode, Moalejii.State);
        Assert.AreEqual(0, Moalejii.Patients.Count);
        yield return Do(d => Moalejii.EnterCode("000000", d));
        Assert.IsNotNull(message);
        yield return Do(d => Moalejii.EnterCode("123456", d));
        Assert.IsNull(message);
        Assert.AreEqual(Moalejii.Account.SignedIn, Moalejii.State);
        Assert.AreEqual(2, Moalejii.Patients.Count);
        Assert.AreEqual(2, PatientStore.All.Count);
        Assert.AreEqual(0f, PatientStore.All[0].safetyLimit, "the limit is the doctor's decision");
        Assert.IsTrue(server.asked.Where(a => a.method != "GET" && a.path.StartsWith("/api/")).All(a => a.header == "ngar"));
        Assert.IsTrue(server.asked.Where(a => a.path.StartsWith("/v1/")).All(a => a.cookie == null), "the website's cookie never goes to the other server");
        // Signing out hides everything; the same token is used next time.
        yield return Do(Moalejii.SignOut);
        Assert.AreEqual(Moalejii.Account.SignedOut, Moalejii.State);
        Assert.AreEqual(0, PatientStore.All.Count);
        Assert.IsNull(PatientStore.Get(P1));
        server.twoFactor = false;
        yield return SignIn();
        Assert.AreEqual(1, server.tokens.Count);
    }

    [UnityTest]
    public IEnumerator PatientsOfTheWebsiteCannotSignIn()
    {
        server.role = "patient";
        yield return Do(d => Moalejii.SignIn("doc@x.test", "right", d));
        StringAssert.Contains("physiotherapists", message);
        Assert.AreEqual(Moalejii.Account.SignedOut, Moalejii.State);
        Assert.AreEqual(1, server.Count("POST", "/api/auth/logout"));
    }

    [UnityTest]
    public IEnumerator PinLockAndTwelveHours()
    {
        yield return SignIn();
        yield return Do(d => Moalejii.SetPin("1234", d)); Assert.IsNotNull(message, "too easy");
        yield return Do(d => Moalejii.SetPin("٨٣٥١", d)); Assert.IsNull(message);
        now = now.AddMinutes(31);
        SessionConfig.Active = true;
        Assert.AreEqual(Moalejii.Account.SignedIn, Moalejii.State, "never during a session");
        SessionConfig.Active = false;
        now = now.AddMinutes(31);
        Assert.AreEqual(Moalejii.Account.Locked, Moalejii.State);
        Assert.AreEqual(0, PatientStore.All.Count);
        yield return Do(d => Moalejii.Unlock("8351", d));
        Assert.AreEqual(2, PatientStore.All.Count);

        // Restart without internet: the PIN is enough within 12 hours.
        server.offline = true;
        Restart();
        Assert.AreEqual(Moalejii.Account.Locked, Moalejii.State);
        yield return Do(d => Moalejii.Unlock("8351", d));
        Assert.IsNull(message);
        Assert.AreEqual(2, PatientStore.All.Count);
        Moalejii.PatientFile file = null;
        yield return Do(d => Moalejii.Open(P1, (f, m) => { file = f; d(m); }));
        Assert.IsTrue(file.fromCache);
        now = now.AddHours(12);
        Assert.AreEqual(Moalejii.Account.SignedOut, Moalejii.State);
        Restart();
        Assert.AreEqual(Moalejii.Account.SignedOut, Moalejii.State);
    }

    [UnityTest]
    public IEnumerator FiveWrongPinsSignOutAlsoAcrossRestarts()
    {
        yield return SignIn();
        yield return Do(d => Moalejii.SetPin("8351", d));
        for (int i = 0; i < 5; i++)
        {
            Restart();
            Assert.AreEqual(Moalejii.Account.Locked, Moalejii.State);
            yield return Do(d => Moalejii.Unlock("9999", d));
        }
        Assert.AreEqual(Moalejii.Account.SignedOut, Moalejii.State);
        Restart();
        Assert.AreEqual(Moalejii.Account.SignedOut, Moalejii.State);
    }

    [UnityTest]
    public IEnumerator TurningTheClockBackDoesNotHelp()
    {
        yield return SignIn();
        yield return Do(d => Moalejii.SetPin("8351", d));
        now = now.AddHours(-3);
        Restart();
        Assert.AreEqual(Moalejii.Account.SignedOut, Moalejii.State);
    }

    static string Mine(string file) => Directory.GetFiles(DataFolder.Path, file, SearchOption.AllDirectories).FirstOrDefault();

    [UnityTest]
    public IEnumerator NothingIsThrownAwayWhenAFileCannotBeOpenedOrSaved()
    {
        yield return SignIn();
        yield return Do(d => Moalejii.SetPin("8351", d));
        var p = Ready(P1);
        PatientStore.Save();
        var cut = new SessionEntry { id = Guid.NewGuid().ToString(), started = now.ToString("o"), game = "Beach", stage = 1, origin = "Camera", movement = "Bend", leg = "Left", treatedLeg = "Left" };
        cut.legs.Add(new LegResult { leg = "Left", planned = 6, done = 2, measured = 2, bendPlanned = 6, bendMeasured = 2, hasBend = true, bestBend = 50f });

        // A session cut off by a crash; meanwhile the website gave its patient to someone else.
        PatientStore.SaveDraft(P1, cut);
        server.patients.Remove(P1);
        Restart();
        yield return SignIn();
        yield return Until(() => server.Count("POST", "/v1/sessions") == 1, "it was put back and sent, although its patient left the list");
        Assert.AreEqual(cut.id, (string)server.asked.First(x => x.path == "/v1/sessions").body["id"]);
        server.patients.Add(P1);
        Restart();
        yield return SignIn();

        // The disk does not take the finished session: its draft must stay.
        p = Ready(P1);
        PatientStore.SaveDraft(P1, cut);
        string file = Mine("patients.dat"), draft = Mine("session-in-progress.dat");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        cut.id = Guid.NewGuid().ToString();
        PatientStore.RecordSession(P1, cut, out _);
        File.SetAttributes(file, FileAttributes.Normal);
        Assert.IsTrue(File.Exists(draft), "the only copy on the disk");

        // Patients that do not open are copied before anything new is written.
        foreach (var f in new[] { file, file + ".bak" }) File.WriteAllText(f, "broken");
        Restart();
        yield return Do(d => Moalejii.Unlock("8351", d));
        PatientStore.Save();
        Assert.IsNotNull(Mine("patients.dat.damaged-*"));
        Assert.IsNotNull(Mine("session-in-progress.dat.kept-*"), "its patient is not here, so it is put aside");
    }

    [UnityTest]
    public IEnumerator EmptySessionsAndUnmeasuredLegsSendNothingWrong()
    {
        yield return SignIn();
        var p = Ready(P1);
        Played(P1, e => e.origin = "None");
        Assert.AreEqual(0, p.history.Count, "stopped before the first wave: nothing to keep");
        Played(P1, e =>
        {
            e.leg = "Both"; e.treatedLeg = "Left";
            e.legs[0].measured = e.legs[0].cleared = e.legs[0].bendMeasured = e.legs[0].bendCleared = 0; e.legs[0].hasBend = false;
            e.legs.Add(new LegResult { leg = "Right", planned = 6, done = 6, measured = 6, cleared = 6, hasBend = true, bestBend = 100f });
            p.operatedLeg = ""; // changed on another device while it ran
        });
        var s = p.history[0];
        Assert.AreEqual("Left", s.treatedLeg);
        Assert.IsFalse(s.HasPercent);

        PatientStore.SendUnsent();
        yield return Until(() => Moalejii.WaitingCount == 0, "sent");
        var sent = server.asked.First(a => a.path == "/v1/sessions").body;
        Assert.AreEqual(JTokenType.Null, sent["success_percent"].Type, "not 0%: the treated leg was never measured");
    }

    [UnityTest]
    public IEnumerator SessionSurvivesACrashAndNoInternetAndIsSentOnce()
    {
        yield return SignIn();
        yield return Do(d => Moalejii.SetPin("8351", d));
        Ready(P1);
        PatientStore.Save();
        server.offline = true;
        var e = Played(P1);
        Assert.AreEqual(Moalejii.Sending.Waiting, Moalejii.StateOf(e.id));
        Assert.AreEqual(1, Moalejii.WaitingCount, "saved here, still asking for the pain");
        Restart(); // the program closed on the results screen
        yield return Do(d => Moalejii.Unlock("8351", d));
        Assert.AreEqual(1, PatientStore.Get(P1).history.Count);
        Restart(); // and once more with the session in the queue
        yield return Do(d => Moalejii.Unlock("8351", d));
        Assert.AreEqual(1, Moalejii.WaitingCount);
        server.offline = false;
        Moalejii.RetryNow();
        yield return Until(() => Moalejii.WaitingCount == 0, "sent");
        Assert.AreEqual(1, server.Count("POST", "/v1/sessions"));
        Assert.AreEqual("All uploaded", Moalejii.SyncText);
        var sent = server.asked.First(a => a.path == "/v1/sessions").body;
        Assert.AreEqual(71.23, (double)sent["legs"][0]["best_bend"], 0.001);
        Assert.AreEqual(JTokenType.Null, sent["legs"][0]["straightest"].Type, "not trained is null");
        Assert.AreEqual(JTokenType.Null, sent["pain"].Type);
        Assert.IsFalse(sent.ToString().Contains("Secretname"));
        StringAssert.IsMatch(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", (string)sent["started_at"]);
        PatientStore.SendUnsent();
        Moalejii.RetryNow();
        yield return null;
        Assert.AreEqual(1, server.Count("POST", "/v1/sessions"));
    }

    [UnityTest]
    public IEnumerator EveryAnswerIsHandledAndNothingBlocksTheOthers()
    {
        yield return SignIn();
        Ready(P1); Ready(P2);
        var answers = new Dictionary<string, int>();
        server.special = (m, path, b) => path == "/v1/sessions" && answers.TryGetValue((string)b["id"], out int s) && s != 0 ? (s, new JObject { ["error"] = "x", ["message"] = "because " + s }) : ((int, JObject)?)null;
        var made = new Dictionary<int, SessionEntry>();
        server.offline = true;
        foreach (int s in new[] { 400, 403, 409, 413, 0 })
        {
            var e = Played(s == 0 ? P2 : P1);
            answers[e.id] = s;
            made[s] = e;
            PatientStore.Send(s == 0 ? P2 : P1, e.id);
        }
        yield return Do(d => Moalejii.Cancel(PatientStore.Get(P1), made[400], "wrong leg", false, d));
        server.offline = false;
        Moalejii.RetryNow();
        yield return Until(() => Moalejii.StateOf(made[0].id) == Moalejii.Sending.Saved, "the good one went through");
        Assert.AreEqual(Moalejii.Sending.Refused, Moalejii.StateOf(made[400].id));
        Assert.AreEqual(Moalejii.Sending.NoAccess, Moalejii.StateOf(made[403].id));
        Assert.AreEqual(Moalejii.Sending.Conflict, Moalejii.StateOf(made[409].id));
        Assert.AreEqual(Moalejii.Sending.Refused, Moalejii.StateOf(made[413].id));
        Assert.AreEqual("because 400", Moalejii.WhyNotSent(made[400].id));
        Assert.AreEqual(0, server.Count("POST", "/void"), "a cancel waits for its session");
        // 503: later. 401: stop and say so.
        answers[made[400].id] = 503;
        Moalejii.RetryNow();
        yield return Until(() => Moalejii.StateOf(made[400].id) == Moalejii.Sending.Waiting, "waits");
        yield return null;
        answers[made[400].id] = 0;
        server.tokens.Clear();
        Moalejii.RetryNow();
        yield return Until(() => Moalejii.StateOf(made[400].id) == Moalejii.Sending.SignedOut, "disconnected");
        StringAssert.Contains("Not connected", Moalejii.SyncText);
        yield return SignIn(); // connects again with a new token
        yield return Until(() => Moalejii.StateOf(made[400].id) == Moalejii.Sending.Saved, "sent in the end");
        Assert.AreEqual(1, server.Count("POST", "/void"));
    }

    [UnityTest]
    public IEnumerator OneDoctorNeverSendsOrSeesAnothersSessions()
    {
        yield return SignIn("a");
        Ready(P1);
        server.offline = true;
        var e = Played(P1);
        PatientStore.Send(P1, e.id);
        server.offline = false;
        yield return Do(Moalejii.SignOut);
        server.patients = new List<string> { P2 };
        yield return SignIn("b");
        Assert.AreEqual(1, PatientStore.All.Count);
        Assert.IsNull(PatientStore.Get(P1));
        Moalejii.RetryNow();
        yield return Until(() => Moalejii.WaitingCount == 0, "b has nothing");
        Assert.AreEqual(0, server.Count("POST", "/v1/sessions"));
        yield return Do(Moalejii.SignOut);
        server.patients = new List<string> { P1 };
        yield return SignIn("a");
        yield return Until(() => Moalejii.WaitingCount == 0, "a's went");
        var sent = server.asked.Single(a => a.path == "/v1/sessions");
        Assert.AreEqual("a", server.tokens[sent.token]);
    }

    [UnityTest]
    public IEnumerator WrongLinkIsNoticedAndTheFirstLinkIsMade()
    {
        yield return SignIn();
        Moalejii.PatientFile file = null;
        yield return Do(d => Moalejii.Open(P1, (f, m) => { file = f; d(m); }));
        Assert.AreEqual(P1, server.linkedTo);
        Assert.IsFalse(file.wrongLink || file.fromCache);
        Assert.AreEqual("penicillinword", file.medical[0].Value);
        server.linkedTo = "somebody-else";
        yield return Do(d => Moalejii.Open(P1, (f, m) => { file = f; d(m); }));
        Assert.IsTrue(file.wrongLink);
        server.offline = true;
        yield return Do(d => Moalejii.Open(P1, (f, m) => { file = f; d(m); }));
        Assert.IsTrue(file.wrongLink, "still known without internet");
        Assert.AreEqual(0, file.medical.Count, "the medical history is not kept");
        Assert.AreEqual("0790000000", file.phone);
    }

    static JObject ServerSettings(int version, float limit, string leg = "Left") => new JObject
    {
        ["version"] = version, ["main_leg"] = leg, ["safety_limit"] = limit, ["comfortable_max"] = 70, ["extension_goal"] = 5, ["support"] = false, ["spray_allowed"] = true,
        ["stages"] = new JObject { ["beach_bend"] = 1, ["beach_straighten"] = 1, ["football"] = 1 }, ["notes"] = null,
    };

    [UnityTest]
    public IEnumerator SettingsHaveVersionsAndTheSaferOneCountsUntilTheDoctorChooses()
    {
        yield return SignIn();
        var p = Ready(P1);
        yield return Do(d => Moalejii.SaveSettings(p, null, d));
        Assert.IsNull(message);
        yield return Until(() => p.settingsVersion == 1, "version 1");
        p.safetyLimit = 105f;
        yield return Do(d => Moalejii.SaveSettings(p, "", d));
        StringAssert.Contains("why", message);
        yield return Do(d => Moalejii.SaveSettings(p, "Supervisor agreed", d));
        yield return Until(() => p.settingsVersion == 2, "version 2");

        // Another computer saved version 3 with a limit of 90.
        server.special = (m, path, b) => m == "POST" && path.EndsWith("/settings") ? (409, new JObject { ["error"] = "conflict", ["message"] = "changed", ["current"] = ServerSettings(3, 90f) }) : ((int, JObject)?)null;
        p.safetyLimit = 100f;
        yield return Do(d => Moalejii.SaveSettings(p, null, d));
        yield return Until(() => Moalejii.Conflict(P1) != null, "conflict");
        Assert.AreEqual(90f, p.safetyLimit); Assert.AreEqual(70f, p.comfortableMaxAngle); Assert.AreEqual(10f, p.extensionGoal);
        Assert.IsFalse(p.noSupport); Assert.IsFalse(p.sprayAllowed);
        CollectionAssert.AreEqual(new[] { "Safety limit (°)", "100", "90" }, Moalejii.Conflict(P1).differences.Find(x => x[0].StartsWith("Safety")));
        yield return Do(d => Moalejii.SaveSettings(p, null, d));
        Assert.IsNotNull(message, "choose first");

        Assert.IsNotNull(Moalejii.Conflict(P1), "still there");
        server.special = null;
        yield return Do(d => Moalejii.SolveConflict(P1, false, d));
        Assert.AreEqual(100f, p.safetyLimit);
        yield return Until(() => Moalejii.WaitingCount == 0, "sent");
        var last = server.asked.Last(a => a.path.EndsWith("/settings")).body;
        Assert.AreEqual(3, (int)last["base_version"]);
        Assert.AreEqual(100f, (float)last["safety_limit"]);
        Assert.IsNotNull((string)last["reason"], "raising needs a reason");
    }

    [UnityTest]
    public IEnumerator TwoDifferentLegsMeansNoLeg()
    {
        yield return SignIn();
        var p = Ready(P1);
        server.special = (m, path, b) => m == "POST" && path.EndsWith("/settings") ? (409, new JObject { ["error"] = "conflict", ["current"] = ServerSettings(1, 90f, "Right") }) : ((int, JObject)?)null;
        yield return Do(d => Moalejii.SaveSettings(p, null, d));
        yield return Until(() => Moalejii.Conflict(P1) != null, "conflict");
        Assert.AreEqual("", p.operatedLeg);
        server.special = null;
        yield return Do(d => Moalejii.SolveConflict(P1, true, d));
        Assert.AreEqual("Right", p.operatedLeg);
    }

    [UnityTest]
    public IEnumerator SessionsOfOtherDevicesAppearOnceAndOpenStages()
    {
        yield return SignIn();
        Ready(P1);
        var mine = Played(P1);
        PatientStore.Send(P1, mine.id);
        yield return Until(() => Moalejii.WaitingCount == 0, "sent");
        var own = (JObject)server.asked.First(a => a.path == "/v1/sessions").body.DeepClone();
        own["pain"] = 4; own["site_date"] = own["started_at"]; own["sent_to_website"] = true;
        own["corrections"] = new JArray(new JObject { ["field"] = "pain", ["old"] = null, ["new"] = 4, ["reason"] = "asked later", ["doctor_name"] = "Dr", ["at"] = "2026-12-26T10:00:00.000Z" });
        var other = (JObject)own.DeepClone();
        other["id"] = Guid.NewGuid().ToString(); other["stage"] = 2; other["passed"] = true; other["device_name"] = "Room 2"; other["corrections"] = new JArray();
        ((JObject)other["settings"])["passed_bend"] = true;
        var phone = new JObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["started_at"] = "2026-12-01T10:00:00.000Z", ["ended_at"] = "2026-12-01T10:00:20.000Z", ["leg"] = "Left", ["treated_leg"] = "Left", ["movement"] = "Straighten",
            ["origin"] = "Camera", ["best_bend"] = null, ["straightest"] = 0, ["duration_s"] = 20, ["device_name"] = "Pixel", ["corrections"] = new JArray(),
        };
        ((JArray)server.file["sessions"]).Add(own); ((JArray)server.file["sessions"]).Add(other); ((JArray)server.file["readings"]).Add(phone);
        for (int i = 0; i < 2; i++) yield return Do(d => Moalejii.Open(P1, (f, m) => d(m)));
        var p = PatientStore.Get(P1);
        Assert.AreEqual(3, p.history.Count);
        Assert.AreEqual("Phone", p.history[0].game);
        Assert.IsTrue(p.history[0].hasExtension && p.history[0].bestExtension == 0f && !p.history[0].hasBend, "0 is a real straight knee, null is not measured");
        Assert.AreEqual(4, p.history.Find(e => e.id == mine.id).pain);
        Assert.AreEqual(3, p.beach.Unlocked(WaveGameManager.Movement.Bend));
        Assert.AreEqual(1, p.beach.Unlocked(WaveGameManager.Movement.Straighten));
    }

    [UnityTest]
    public IEnumerator CancelCorrectMoveAndNote()
    {
        yield return SignIn();
        var p = Ready(P1); Ready(P2).operatedLeg = "Right";
        var a = Played(P1); var b = Played(P1);
        PatientStore.Send(P1, a.id);
        Assert.AreEqual(2, p.beach.Unlocked(WaveGameManager.Movement.Bend));
        yield return Do(d => Moalejii.Correct(p, a, "best_bend", 70f, "", d)); Assert.IsNotNull(message);
        yield return Do(d => Moalejii.Correct(p, a, "straightest", 5f, "typo", d)); StringAssert.Contains("not measured", message);
        yield return Do(d => Moalejii.Correct(p, a, "best_bend", 70f, "read wrong", d)); Assert.IsNull(message);
        Assert.AreEqual(71.234f, a.corrections[0].old, 0.001f);
        yield return Do(d => Moalejii.AddNote(p, a, "Some swelling", d));
        yield return Do(d => Moalejii.Move(p, b, P2, "wrong file", d)); Assert.IsNull(message);
        yield return Do(d => Moalejii.Cancel(p, a, "test", false, d)); Assert.IsNull(message);
        Assert.IsTrue(a.Voided && b.Voided);
        Assert.AreEqual(1, p.beach.Unlocked(WaveGameManager.Movement.Bend), "locked again");
        var copy = PatientStore.Get(P2).history.Single();
        Assert.AreEqual("Right", copy.treatedLeg);
        Assert.IsFalse(copy.passed, "the other patient's treated leg was not trained");
        yield return Until(() => Moalejii.WaitingCount == 0, "sent");
        var order = server.asked.Where(x => x.method == "POST" && x.path.StartsWith("/v1/")).Select(x => x.path.Replace(a.id, "A").Replace(b.id, "B").Replace(P1, "P1")).ToList();
        Assert.Less(order.IndexOf("/v1/sessions"), order.IndexOf("/v1/sessions/A/corrections"));
        Assert.Less(order.IndexOf("/v1/sessions/A/corrections"), order.IndexOf("/v1/patients/P1/notes"));
        Assert.Less(order.IndexOf("/v1/patients/P1/notes"), order.IndexOf("/v1/sessions/A/void"));
        Assert.AreEqual(copy.id, (string)server.asked.First(x => x.path.EndsWith("/move")).body["new_id"]);
    }

    [Test]
    public void CurveKeepsGaps()
    {
        var lines = new List<string> { "seconds,angle_deg,target_deg,from_camera,progress,leg,utc" };
        void add(int ms, string angle, string leg = "Left") => lines.Add($"0,{angle},40.0,1,x,{leg},{new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms):yyyy-MM-dd'T'HH:mm:ss.fff'Z'}");
        add(-50, "9.0"); add(0, "10.0"); add(50, ""); add(100, "12.5"); add(5000, "13.0"); add(5050, "14.0", "Right");
        lines.Add("0,1");
        var c = Packer.Curve(lines.ToArray(), "2026-01-01T10:00:00.0000000Z");
        Assert.AreEqual("[[[0,10.0,40.0,\"L\"],[50,null,40.0,\"L\"],[100,12.5,40.0,\"L\"],[101,null,null,\"L\"],[5000,13.0,40.0,\"L\"],[5050,14.0,40.0,\"R\"]]]", new JArray(c).ToString(Formatting.None));
    }

    [Test]
    public void OnlySafeAddresses()
    {
        foreach (var (site, rehab, fine) in new[] { ("http://site.test", "https://r.test", false), ("https://site.test", "http://r.test", false), ("https://site.test", "http://127.0.0.1:8788", true), ("https://s.test", "https://r.test", true), ("nonsense", "https://r.test", false) })
        {
            File.WriteAllText(Path.Combine(DataFolder.Path, "moalejii.json"), $"{{\"site\":\"{site}\",\"rehab\":\"{rehab}\"}}");
            Restart();
            Assert.AreEqual(fine, Moalejii.Configured, site + " " + rehab);
            Assert.AreEqual(fine, Moalejii.ConfigProblem == null);
        }
        foreach (var (site, allowed) in new[] { ("https://site.test", false), ("https://127.0.0.1:8789", true) })
        {
            File.WriteAllText(Path.Combine(DataFolder.Path, "moalejii.json"), $"{{\"site\":\"{site}\",\"rehab\":\"http://127.0.0.1:8788\",\"allowTestCertificate\":true}}");
            Restart();
            Assert.AreEqual(allowed, Moalejii.Config.allowTestCertificate, "an unknown certificate is only ever accepted from this computer");
        }
    }
}
