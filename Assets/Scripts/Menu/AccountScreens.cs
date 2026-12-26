using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// The menu's screens for accounts: sign-in, PIN, the website's file, training settings with versions, session details,
/// pain, notes, station. Everything they need comes from <see cref="Moalejii"/>.
/// </summary>
public partial class MainMenu
{
    const string DarkKey = "GP2.Dark";
    static bool Accounts => Moalejii.Configured;
    static string Therapist => Accounts ? Moalejii.DoctorName : PlayerPrefs.GetString(TherapistKey, "");

    // ================= language, theme, building =================

    static Font plainFont, boldFont;
    static Font PlainFont => plainFont ? plainFont : plainFont = Resources.Load<Font>("Fonts/ReadexPro-Regular");
    static Font BoldFont => boldFont ? boldFont : boldFont = Resources.Load<Font>("Fonts/ReadexPro-SemiBold");

    // In Arabic the whole page is mirrored: every box and label is placed through these.
    static int leftToRight;
    static bool Mirrored => Words.Arabic && leftToRight == 0;
    static Vector2 Side(Vector2 pos) => Mirrored ? new Vector2(-pos.x, pos.y) : pos;
    static TextAnchor Side(TextAnchor a) => !Mirrored || (int)a % 3 == 1 ? a : (int)a % 3 == 0 ? a + 2 : a - 2;
    static RectTransform Rect(string name, Transform parent, Vector2 pos, Vector2 size) => UIStyle.Rect(name, parent, Side(pos), size);
    sealed class LeftToRight : IDisposable
    {
        public LeftToRight() => leftToRight++;
        public void Dispose() => leftToRight--;
    }

    /// <summary>The dark colours, for what is built or painted while this is open.</summary>
    sealed class DarkCard : IDisposable
    {
        readonly bool was = dark;
        public DarkCard() => UseColours(true);
        public void Dispose() => UseColours(was);
    }

    void BuildAll()
    {
        if (canvasRoot) { canvasRoot.gameObject.SetActive(false); Destroy(canvasRoot.gameObject); }
        selected = null;
        websiteFile = null;
        pages.Clear();
        navButtons.Clear();
        modals.Clear();
        sessionEditor = pinBox = checkUpBox = gate = toast = null;
        beachCard = footballCard = null;
        BuildCanvas();
        BuildTitle();
        BuildDashboard();
        titleScreen.gameObject.SetActive(true);
        dashboard.gameObject.SetActive(false);
    }

    /// <summary>The same place in another language or colour.</summary>
    void Redraw()
    {
        var patient = selected;
        var file = websiteFile;
        var page = current == Page.Form ? Page.PatientFile : current;
        bool inside = dashboard.gameObject.activeSelf, atGate = gate && gate.gameObject.activeSelf;
        UseColours(PlayerPrefs.GetInt(DarkKey, 1) == 1);
        BuildAll();
        if (atGate) { Gate(); return; }
        if (!inside) return;
        ShowDashboard();
        if (patient != null) SelectPatient(patient);
        websiteFile = file;
        Show(page);
    }

    void LookButtons(Transform parent, Vector2 middle)
    {
        Button(parent, Words.Arabic ? "English" : "عربي", middle + new Vector2(-46f, 0), new Vector2(84f, 50f), Off, Ink, () => { Words.Arabic = !Words.Arabic; Redraw(); }, 18);
        Button(parent, dark ? "Light" : "Dark", middle + new Vector2(46f, 0), new Vector2(84f, 50f), Off, Ink, () =>
        {
            PlayerPrefs.SetInt(DarkKey, dark ? 0 : 1);
            PlayerPrefs.Save();
            Redraw();
        }, 18);
    }

    // ================= texts =================

    static string Today() => DateTime.Now.ToString(Words.Arabic ? "dd/MM/yyyy" : "dddd d MMMM yyyy", CultureInfo.InvariantCulture);
    static string LegText(string leg) => T(string.IsNullOrEmpty(leg) ? "-" : leg);
    static string KneeText(PatientRecord p) => T(p.operatedLeg == "Left" ? "Left knee" : p.operatedLeg == "Right" ? "Right knee" : "treated leg not chosen");
    static string StageText(SessionEntry e) => e.stage > 0 && (e.game == "Beach" || e.game == "Football") ? T("Stage {0}", e.stage) : "-";
    static float Minutes(PatientRecord p) => p.history.Where(Counts).Sum(e => e.durationSeconds) / 60f;
    static string Line(string title, string text) => $"<color={CTitle}>{T(title)}</color>   {text}\n";
    static string NoPatients() => T(Accounts ? "No patients yet. Patients are made on the website; add them here by their code." : "No patients yet. Press  + NEW PATIENT.");
    static string SavedAt(string file) => T("Saved: {0}", file) + (Accounts ? "  ·  " + T("this file is not encrypted") : "");
    static string TrainingText(PatientRecord p) => p.safetyLimit <= 0f ? T("safety limit not set yet")
        : T("comfortable max {0:0}°  ·  limit {1:0}°  ·  straighten to {2:0}°", p.comfortableMaxAngle, p.SafetyLimit, p.extensionGoal);
    static string StageInfo(TrainingGame g, int s) => g == TrainingGame.Beach
        ? T("{0} waves  ·  hold {1:0.#}–{2:0.#} s  ·  bend up to {3:0}% of max", Stages.BeachWaves(s), Stages.BeachStartHold(s), Stages.BeachMaxHold(s), Stages.BeachBendMax(s, 100f))
        : T("{0} kicks  ·  hold {1:0.#} s  ·  wind-up up to {2:0}% of max", Stages.Kicks(s), Stages.KickHoldSeconds(s), Stages.KickMaxPercent(s) * 100f);
    static string Surgery(PatientRecord p) => Empty(Moalejii.Listed(p.id)?.procedure);
    static string LastBend(PatientRecord p) => Moalejii.Listed(p.id) is { hasLastBend: true } l ? $"{l.lastBend:0}°" : "-";
    static string SurgeryDate(PatientRecord p) => Accounts ? Moalejii.Listed(p.id)?.surgeryDate : p.surgeryDate;
    static int WeeksOf(PatientRecord p) => Accounts ? Weeks(SurgeryDate(p)) : p.WeeksSinceSurgery;
    /// <summary>The newest session, also one that came from another device.</summary>
    static string LastVisit(PatientRecord p)
    {
        string last = Accounts ? null : p.lastVisit ?? p.created;
        foreach (var e in p.history) if (string.CompareOrdinal(e.date ?? "", last ?? "") > 0) last = e.date;
        return last;
    }
    static string SideName(string side) => side == "left" ? "Left" : side == "right" ? "Right" : side == "bilateral" ? "Both" : "";

    /// <summary>Where a session is on its way to the server and the website.</summary>
    static string SentText(SessionEntry e)
    {
        if (e.version == 0) return T("only here");
        string bad(string s) => $"<color={CBad}>! {T(s)}</color>";
        switch (e.remote && Moalejii.StateOf(e.id) == Moalejii.Sending.Waiting ? Moalejii.Sending.Saved : Moalejii.StateOf(e.id))
        {
            case Moalejii.Sending.Waiting: return "… " + T("waiting");
            case Moalejii.Sending.Sending: return "… " + T("sending");
            case Moalejii.Sending.SignedOut: return bad("sign in to send");
            case Moalejii.Sending.NoAccess: return bad("no access");
            case Moalejii.Sending.Refused: return bad("refused");
            case Moalejii.Sending.Conflict: return bad("conflict");
        }
        return $"<color={CGood}>{T("uploaded")}</color>";
    }

    static string WebsiteText(SessionEntry e) =>
        e.version == 0 ? T("From the old program: it stays on this computer.")
        : e.Voided && e.onWebsite ? T("Cancelled here, but the website had already read it. Reject it there too.")
        : e.Voided ? T("Cancelled: the website does not get it.")
        : e.Simulated ? T("Simulator: the website never gets it.")
        : e.hasBend && e.bestAngle > 160f || e.hasExtension && e.bestExtension > 60f ? T("The website does not accept a bend above 160° or a straightening above 60°. The other values still go there.")
        : e.onWebsite ? T("The website has read it. A doctor confirms it there.")
        : e.notSentWhy == "other_leg" ? T("Not for the website: the treated leg was not measured.")
        : !string.IsNullOrEmpty(e.notSentWhy) ? T("Not for the website: {0}", e.notSentWhy.Replace('_', ' '))
        : T("The website reads it the next time the patient's file is opened there.");

    // ================= windows on top =================

    readonly List<RectTransform> modals = new List<RectTransform>();

    RectTransform Modal(string title, Vector2 size)
    {
        var shade = Box("Shade", canvasRoot, Vector2.zero, new Vector2(4000f, 3000f), new Color(0f, 0f, 0f, 0.6f), 0f).rectTransform;
        Box("Edge", shade, Vector2.zero, size + new Vector2(6f, 6f), Edge, 1f);
        var card = SectionBox(shade, title, Vector2.zero, size);
        card.GetComponent<Image>().raycastTarget = true;
        modals.Add(shade);
        return card;
    }

    void CloseModal()
    {
        if (modals.Count == 0) return;
        var top = modals[modals.Count - 1];
        modals.RemoveAt(modals.Count - 1);
        if (top) { top.gameObject.SetActive(false); Destroy(top.gameObject); }
    }
    void CloseModals() { while (modals.Count > 0) CloseModal(); }

    RectTransform toast;
    float toastUntil;
    /// <summary>A short message at the bottom; nothing for null.</summary>
    void Say(string text)
    {
        if (!this || string.IsNullOrEmpty(text)) return;
        if (toast) Destroy(toast.gameObject);
        toast = Box("Toast", canvasRoot, new Vector2(0, -480f), new Vector2(1300f, 64f), HeaderCol, 1f).rectTransform;
        Lbl(toast, text, Vector2.zero, new Vector2(1260f, 60f), 22, Color.white, true);
        toastUntil = Time.unscaledTime + 7f;
    }

    static void Focus(InputField f) { f.Select(); f.ActivateInputField(); }

    /// <summary>Asks for one line of text, such as the reason. The window stays open while ok returns a problem.</summary>
    void Ask(string title, string explain, string placeholder, string button, Action<string, Action<string>> ok, Action<RectTransform> more = null)
    {
        var w = Modal(title, new Vector2(900f, 420f));
        Lbl(w, explain, new Vector2(0, 95f), new Vector2(820f, 90f), 22, Ink);
        var field = Field(w, new Vector2(0, 15f), 820f, placeholder, InputField.ContentType.Standard);
        var problem = Lbl(w, "", new Vector2(0, -90f), new Vector2(820f, 50f), 20, Bad, true);
        more?.Invoke(w);
        Button(w, "BACK", new Vector2(-150f, -155f), new Vector2(240f, 62f), Off, Ink, CloseModal, 22);
        Button(w, button, new Vector2(150f, -155f), new Vector2(300f, 62f), Green, Color.white, () => ok(field.text.Trim(), m =>
        {
            if (!w) return;
            if (m == null) CloseModal(); else { problem.text = m; UISound.Error(); }
        }), 22);
        Focus(field);
    }

    // ================= sign-in and lock =================

    RectTransform gate;
    Action gateEnter;

    void StartWithAccounts()
    {
        Moalejii.Changed += OnAccountsChanged;
        titleScreen.gameObject.SetActive(true);
        dashboard.gameObject.SetActive(false);
        if (SessionConfig.Notice != null) { Say(T(SessionConfig.Notice)); toastUntil += 20f; SessionConfig.Notice = null; }
        var back = Moalejii.State == Moalejii.Account.SignedIn && SessionConfig.PatientId != null ? PatientStore.Get(SessionConfig.PatientId) : null;
        if (back == null) { PatientStore.SendUnsent(); return; }
        ShowDashboard();
        SelectPatient(back);
        Show(Page.PatientFile);
        AskPain(back);
    }

    void OnDestroy() => Moalejii.Changed -= OnAccountsChanged;

    bool accountsChanged;
    void OnAccountsChanged() => accountsChanged = true;
    float nextLook;
    int lastWaiting;

    void Update()
    {
        if (toast && Time.unscaledTime > toastUntil) Destroy(toast.gameObject);
        var keys = Keyboard.current;
        if (keys != null && keys.tabKey.wasPressedThisFrame) NextField();
        if (!Accounts) return;
        if (gate && gate.gameObject.activeSelf && keys != null && (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame)) gateEnter?.Invoke();
        if (!accountsChanged && Time.unscaledTime < nextLook) return;
        accountsChanged = false;
        nextLook = Time.unscaledTime + 1f;
        if (dashboard.gameObject.activeSelf && Moalejii.State != Moalejii.Account.SignedIn)
        {
            Gate();
            return;
        }
        ShowSync();
        if (!dashboard.gameObject.activeSelf || Moalejii.WaitingCount == lastWaiting) return;
        lastWaiting = Moalejii.WaitingCount;
        if (modals.Count == 0 && current is Page.PatientFile or Page.Log && selected != null) Show(current);
    }

    static void NextField()
    {
        var now = EventSystem.current ? EventSystem.current.currentSelectedGameObject : null;
        var field = now ? now.GetComponent<InputField>() : null;
        if (!field) return;
        var all = field.transform.parent.GetComponentsInChildren<InputField>();
        Focus(all[(Array.IndexOf(all, field) + 1) % all.Length]);
    }

    /// <summary>What stands between the start screen and the dashboard: nothing, the PIN, the code or the sign-in.</summary>
    void Gate()
    {
        if (gate) { gate.gameObject.SetActive(false); Destroy(gate.gameObject); }
        gate = null;
        gateEnter = null;
        CloseModals();
        var state = Moalejii.State;
        if (state == Moalejii.Account.SignedIn) { ShowDashboard(); return; }
        BuildAll(); // nothing of a patient stays, not even in hidden texts
        titleScreen.gameObject.SetActive(false);
        if (state == Moalejii.Account.Locked) BuildLock(); else if (state == Moalejii.Account.NeedsCode) BuildCode(); else BuildSignIn();
    }

    /// <summary>The card of these screens: a heading, fields from the top, one green button.</summary>
    RectTransform GateCard(string title, string text, string button, out Text problem, Action enter)
    {
        gate = Rect("Gate", canvasRoot, Vector2.zero, new Vector2(1920f, 1080f));
        var card = PanelCard(gate, Vector2.zero, new Vector2(820f, 700f), 130f, out var header);
        Lbl(header, "Moalejii  ·  Knee Rehab VR", new Vector2(0, 22f), new Vector2(760f, 50f), 34, Color.white, true);
        Lbl(header, title, new Vector2(0, -28f), new Vector2(760f, 40f), 24, Color.white);
        Lbl(card, text, new Vector2(0, 150f), new Vector2(700f, 70f), 20, Muted);
        problem = Lbl(card, "", new Vector2(0, -130f), new Vector2(720f, 60f), 21, Bad, true);
        Button(card, button, new Vector2(150f, -210f), new Vector2(340f, 74f), Green, Color.white, () => gateEnter?.Invoke(), 26);
        Button(card, "BACK", new Vector2(-190f, -210f), new Vector2(240f, 74f), Off, Ink, () =>
        {
            void home() { if (gate) Destroy(gate.gameObject); gate = null; titleScreen.gameObject.SetActive(true); }
            if (Moalejii.State == Moalejii.Account.NeedsCode) Moalejii.SignOut(_ => { if (this) home(); }); else home();
        }, 24);
        LookButtons(card, new Vector2(0, -300f));
        gateEnter = enter;
        return card;
    }

    /// <summary>Runs one account call: no second click while it is on its way, the problem is shown.</summary>
    void Try(Text problem, Action<Action<string>> call, Action worked)
    {
        var enter = gateEnter;
        if (enter == null) return;
        gateEnter = null;
        problem.color = Muted;
        problem.text = T("One moment...");
        call(m =>
        {
            if (!this || !problem) return;
            gateEnter = enter;
            problem.color = Bad;
            problem.text = m ?? "";
            if (m != null) UISound.Error(); else worked();
        });
    }

    void BuildSignIn()
    {
        InputField email = null, password = null;
        Text problem = null;
        var card = GateCard("Doctor's sign-in", "The same email and password as on the Moalejii website.", "SIGN IN", out problem, () =>
        {
            if (email.text.Trim().Length == 0 || password.text.Length == 0) { problem.text = T("Enter your email and password."); return; }
            string secret = password.text;
            password.text = "";
            Try(problem, done => Moalejii.SignIn(email.text, secret, done), AfterSignIn);
        });
        email = Field(card, new Vector2(0, 65f), 560f, "Email", InputField.ContentType.EmailAddress);
        password = Field(card, new Vector2(0, -15f), 560f, "Password", InputField.ContentType.Password);
        Lbl(card, "New accounts and forgotten passwords: on the website.", new Vector2(0, -75f), new Vector2(700f, 30f), 17, Muted);
        Focus(email);
    }

    void BuildCode()
    {
        InputField code = null;
        Text problem = null;
        var card = GateCard("Two-step code", "Enter the 6 digits from your authenticator app.", "CONTINUE", out problem,
            () => Try(problem, done => { string c = code.text; code.text = ""; Moalejii.EnterCode(c, done); }, AfterSignIn));
        code = Field(card, new Vector2(0, 35f), 300f, "Code", InputField.ContentType.IntegerNumber);
        Focus(code);
    }

    void BuildLock()
    {
        InputField pin = null;
        Text problem = null;
        var card = GateCard(Moalejii.DoctorName, "Locked. Enter your PIN.", "OPEN", out problem, () => Try(problem, done => { string p = pin.text; pin.text = ""; Moalejii.Unlock(p, m =>
        {
            done(m);
            if (this && Moalejii.State == Moalejii.Account.SignedOut) { Gate(); Say(m); } // five wrong tries
        }); }, Gate));
        pin = Field(card, new Vector2(0, 35f), 300f, "PIN", InputField.ContentType.Pin);
        Button(card, "Sign in with email instead", new Vector2(0, -50f), new Vector2(420f, 50f), Off, Ink, () => Moalejii.SignOut(_ => { if (this) Gate(); }), 18);
        Focus(pin);
    }

    void AfterSignIn()
    {
        if (Moalejii.State != Moalejii.Account.SignedIn || Moalejii.HasPin) { Gate(); Say(Moalejii.ConnectProblem); return; }
        Destroy(gate.gameObject);
        InputField pin = null, again = null;
        Text problem = null;
        var card = GateCard("Choose a PIN for this computer", "It opens the program again after 30 quiet minutes or a restart, also without internet.\nWithout a PIN you sign in every time.", "SAVE PIN", out problem, () =>
        {
            if (pin.text != again.text) { problem.text = T("The two are not the same."); return; }
            Try(problem, done => Moalejii.SetPin(pin.text, done), () => { Gate(); Say(Moalejii.ConnectProblem); });
        });
        pin = Field(card, new Vector2(0, 65f), 300f, "PIN", InputField.ContentType.Pin);
        again = Field(card, new Vector2(0, -15f), 300f, "PIN again", InputField.ContentType.Pin);
        Button(card, "WITHOUT A PIN", new Vector2(-190f, -210f), new Vector2(240f, 74f), Off, Ink, () => { Gate(); Say(Moalejii.ConnectProblem); }, 20);
        Focus(pin);
    }

    // ================= sync line in the header =================

    Text syncText;
    Image syncRetry;

    void BuildSync(RectTransform header)
    {
        if (!Accounts)
        {
            if (Moalejii.ConfigProblem != null) Lbl(header, Moalejii.ConfigProblem, new Vector2(-5f, 0), new Vector2(420f, 70f), 18, Color.white, true);
            return;
        }
        syncText = Lbl(header, "", new Vector2(-15f, 0), new Vector2(400f, 80f), 18, Color.white, true, TextAnchor.MiddleRight);
        syncRetry = Button(header, "RETRY", new Vector2(260f, 0), new Vector2(110f, 50f), Off, Ink, () =>
        {
            if (Moalejii.NeedsSignIn || Moalejii.ConnectProblem != null && Moalejii.WaitingCount > 0) { SignInAgain(); return; }
            Moalejii.RetryNow();
        }, 18);
        ShowSync();
    }

    void ShowSync()
    {
        if (!syncText) return;
        syncText.text = Moalejii.SyncText + (Moalejii.NeedsSignIn ? "\n" + T("The website asks you to sign in again.") : "");
        syncRetry.gameObject.SetActive(Moalejii.NeedsSignIn || Moalejii.ConnectProblem != null || Moalejii.SyncText != T("All uploaded"));
        syncRetry.GetComponentInChildren<Text>().text = T(Moalejii.NeedsSignIn ? "SIGN IN" : "RETRY");
    }

    /// <summary>Same doctor, new website sign-in. What waits stays and is sent.</summary>
    void SignInAgain() => Moalejii.SignOut(_ => { if (this) Gate(); });

    // ================= patients =================

    void NewPatient()
    {
        if (!Accounts) { OpenForm(true); return; }
        Ask("ADD A PATIENT", "Patients are made on the website. Enter the code from there; the patient is then in your list on every device.", "MJ-...", "ADD", (code, done) =>
            Moalejii.AddPatient(code, m =>
            {
                done(m);
                if (!this || m != null) return;
                Say(T("Added."));
                Show(Page.Patients);
            }));
    }

    // ================= the patient's file from the website =================

    Moalejii.PatientFile websiteFile;
    string openingFor;
    Text fileWarning;

    static string When(string iso) => string.IsNullOrEmpty(iso) ? T("never") : DateTimeText(iso);

    string WebsiteDetails(PatientRecord p)
    {
        var l = Moalejii.Listed(p.id);
        int w = Weeks(l?.surgeryDate);
        string bmi = p.heightCm > 50f && p.weightKg > 0f ? $"   ·   BMI {p.weightKg / Mathf.Pow(p.heightCm / 100f, 2f):0.0}" : "";
        return Line("Treated leg", KneeText(p)) +
               Line("Surgery", Empty(l?.procedure) + "   ·   " + Empty(l?.surgeryDate) + (w >= 0 ? "   ·   " + T("week {0} after surgery", w) : "")) +
               Line("Phone", $"{Empty(p.phone)}   ·   {(p.heightCm > 0 ? T("{0:0} cm", p.heightCm) : "-")}   ·   {(p.weightKg > 0 ? T("{0:0.#} kg", p.weightKg) : "-")}{bmi}") +
               Line("Training", TrainingText(p)) +
               Line("Website's bend goal", p.bendGoal > 0 ? $"{p.bendGoal}°  ({T("shown only, it changes no target")})" : "-") +
               $"<color={CMuted}>{(websiteFile == null ? T("Opening the file on the website...") : websiteFile.fromCache ? T("No connection: saved copy from {0}", When(websiteFile.syncedAt)) : T("From the website. Personal details are changed there."))}</color>";
    }

    static int Weeks(string date) => DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d <= DateTime.Today ? (DateTime.Today - d.Date).Days / 7 : -1;

    static string Warning(PatientRecord p)
    {
        string plan = SideName(Moalejii.Listed(p.id)?.side);
        return p.wrongLink ? NotReady(p)
            : Moalejii.Conflict(p.id) != null ? T("Two versions of the training settings. The safer one counts until you choose: TRAINING SETTINGS.")
            : NotReady(p) ?? (plan != "" && plan != "Both" && plan != p.operatedLeg ? T("The website's plan names the other leg ({0}). Check which one is treated.", T(plan)) : "");
    }

    void RefreshFileFromWebsite()
    {
        if (!fileWarning) fileWarning = Lbl(fileChart.parent, "", new Vector2(250f, 101f), new Vector2(1000f, 34f), 19, Bad, true, TextAnchor.MiddleRight);
        fileWarning.text = Warning(selected) is { Length: > 0 } w ? "!  " + w : "";
        if (websiteFile != null || openingFor == selected.id) return;
        var p = selected;
        openingFor = p.id;
        Moalejii.Open(p.id, (file, problem) =>
        {
            openingFor = null;
            if (!this || selected != p) return;
            if (file == null)
            {
                Say(problem);
                SelectPatient(null);
                Show(Page.Patients);
                return;
            }
            websiteFile = file;
            RefreshSidebar();
            if (modals.Count == 0 && current is Page.PatientFile or Page.Website or Page.Progress or Page.Log) Show(current);
        });
    }

    RectTransform readingsTable;
    Text planText, incidentText, medicalText;
    Image medicalButton;

    void BuildWebsite(RectTransform page)
    {
        const float lw = 960f, rw = CW - lw - 20f;
        float lx = -CW / 2f + lw / 2f, rx = CW / 2f - rw / 2f;
        var left = SectionBox(page, "READINGS ON THE WEBSITE  ·  only confirmed ones count there", new Vector2(lx, 0), new Vector2(lw, CH));
        readingsTable = Rect("Table", left, new Vector2(0, -20f), new Vector2(lw - 30f, CH - 70f));
        Text box(string title, float top, float height, out RectTransform section)
        {
            section = SectionBox(page, title, new Vector2(rx, CH / 2f - top - height / 2f), new Vector2(rw, height));
            section.gameObject.AddComponent<RectMask2D>();
            return Lbl(section, "", new Vector2(0, -20f), new Vector2(rw - 40f, height - 60f), 18, Ink, false, TextAnchor.UpperLeft);
        }
        planText = box("PLAN AND NOTES", 0f, 400f, out var plan);
        Button(plan, "ADD NOTE", new Vector2(rw / 2f - 90f, 176f), new Vector2(150f, 40f), Off, Ink, () => AddNote(null), 17);
        incidentText = box("FALLS AND INCIDENTS", 415f, 180f, out _);
        medicalText = box("MEDICAL HISTORY", 610f, CH - 610f, out var medical);
        medicalButton = Button(medical, "SHOW", new Vector2(0, 0f), new Vector2(200f, 54f), Off, Ink, () =>
        {
            medicalButton.gameObject.SetActive(false);
            medicalText.text = websiteFile == null || websiteFile.fromCache && websiteFile.medical.Count == 0 ? T("Only with a connection: it is never saved on this computer.")
                : websiteFile.medical.Count == 0 ? T("Nothing entered.") : string.Join("\n", websiteFile.medical.Select(m => Line(m.Key, m.Value).TrimEnd()));
        }, 20);
    }

    static string TypeName(string t) => T(t == "rom_flexion" ? "Best bend" : t == "rom_extension" ? "Straightest" : t == "vas" ? "Pain" : (t ?? "").Replace('_', ' '));
    static string ValueText(string type, float v) => type.StartsWith("rom") ? $"{v:0.#}°" : type == "vas" ? $"{v:0}/10" : $"{v:0.##}";

    void RefreshWebsite()
    {
        medicalText.text = "";
        medicalButton.gameObject.SetActive(true);
        if (websiteFile == null) RefreshFileFromWebsite();
        var f = websiteFile;
        var rows = new List<string[]>();
        if (f != null)
            foreach (var r in Enumerable.Reverse(f.readings))
            {
                bool sure = r.state is "confirmed" or "changed";
                string value = ValueText(r.type, r.value);
                rows.Add(new[]
                {
                    DateTimeText(r.recordedAt), TypeName(r.type), LegText(SideName(r.side)), sure ? value : $"<color={CMuted}>({value})</color>",
                    T(r.source == "vr" ? "Unity / phone" : r.source ?? "-"),
                    r.state == "confirmed" ? $"<color={CGood}>✓ {T("confirmed")}</color>" : r.state == "waiting" ? $"<color={CTitle}>… {T("waiting for review")}</color>"
                    : r.state == "changed" ? $"<color={CGood}>✓ {T("changed by the doctor, was {0}", ValueText(r.type, r.original))}</color>" : $"<color={CMuted}>? {T("not confirmed")}</color>",
                });
            }
        Table(readingsTable, new[] { ("Date", 160f), ("Reading", 170f), ("Leg", 90f), ("Value", 110f), ("Source", 150f), ("State", 280f) }, rows, 42f, null,
              f == null ? "Opening the file on the website..." : f.fromCache ? "No connection: the website's readings are shown online only." : "No readings yet.");
        planText.text = Line("Plan", Empty(selected.planNotes)) + "\n" +
            (f == null ? "" : string.Join("\n", Enumerable.Reverse(f.notes).Select(n => $"<color={CTitle}>{DateTimeText(n.at)}  ·  {n.doctor}</color>{(n.about != null ? "  ·  " + T("about a session") : "")}\n{n.text}")));
        incidentText.text = f == null || f.fromCache ? T("Shown online only.") : f.incidents.Count == 0 ? T("None.")
            : string.Join("\n", f.incidents.Select(i => $"<color={CTitle}>{DateTimeText(i.Key)}</color>  {i.Value}"));
    }

    void AddNote(SessionEntry about)
    {
        var p = selected;
        Ask("ADD NOTE", about == null ? "A note about the patient, for every device of the clinic. It is not shown on the website." : "A note about this session.", "Note", "SAVE", (text, done) =>
            Moalejii.AddNote(p, about, text, m =>
            {
                done(m);
                if (!this || m != null) return;
                if (about == null) websiteFile?.notes.Add(new Moalejii.NoteText { text = text, doctor = Moalejii.DoctorName, at = DateTime.UtcNow.ToString("o") });
                Say(T("Saved."));
                if (about != null) { CloseModals(); OpenDetails(about); } else RefreshWebsite();
            }));
    }

    // ================= training settings =================

    InputField fReason;

    void BuildTraining(RectTransform page)
    {
        var title = Box("FormTitle", page, new Vector2(0, CH / 2f - 40f), new Vector2(CW, 80f), HeaderCol, 0.8f).transform;
        formTitle = Lbl(title, "", Vector2.zero, new Vector2(CW - 60f, 60f), 32, Color.white, true);
        var box = SectionBox(page, "TRAINING SETTINGS  ·  the same on every device, every change is kept", new Vector2(0, 30f), new Vector2(CW, 620f));
        Lbl(box, "Treated leg", new Vector2(-CW / 2f + 30f + 190f, 220f), new Vector2(380f, 50f), 25, Ink, false, TextAnchor.MiddleLeft);
        fLeft = Toggle(box, "Left", new Vector2(-CW / 2f + 410f + 90f, 220f), 180f, () => SetLeg("Left"));
        fRight = Toggle(box, "Right", new Vector2(-CW / 2f + 410f + 290f, 220f), 180f, () => SetLeg("Right"));
        fLimit = FormRow(box, "Safety limit (°)", 145f, 160f, InputField.ContentType.DecimalNumber, "required", 380f);
        fMax = FormRow(box, "Comfortable max bend (°)", 70f, 160f, InputField.ContentType.DecimalNumber, "90", 380f);
        fGoal = FormRow(box, "Straightening goal (°)", -5f, 160f, InputField.ContentType.DecimalNumber, "0", 380f);
        Lbl(box, "Between 40° and 110°. A target never comes within 5° of it.", new Vector2(170f, 145f), new Vector2(700f, 50f), 18, Muted, false, TextAnchor.MiddleLeft);
        Lbl(box, "Not above the safety limit. All targets are a share of it.", new Vector2(170f, 70f), new Vector2(700f, 50f), 18, Muted, false, TextAnchor.MiddleLeft);
        Lbl(box, "0° is a straight leg.", new Vector2(170f, -5f), new Vector2(700f, 50f), 18, Muted, false, TextAnchor.MiddleLeft);
        supportButton = Button(box, "", new Vector2(-CW / 2f + 230f, -85f), new Vector2(400f, 58f), Blue, Color.white, () => SetSupport(!supportChoice), 18);
        sprayButton = Button(box, "", new Vector2(-CW / 2f + 660f, -85f), new Vector2(400f, 58f), Off, Ink, () => SetSpray(!sprayChoice), 18);
        fNotes = FormRow(box, "Training notes", -165f, 1080f, InputField.ContentType.Standard, "Pain, walker, precautions...", 380f);
        fReason = FormRow(box, "Reason", -240f, 1080f, InputField.ContentType.Standard, "Required when the safety limit goes up", 380f);
        formNote = Lbl(page, "", new Vector2(0, -310f), new Vector2(CW, 34f), 22, Bad, true);
        Button(page, "BACK", new Vector2(-190f, -380f), new Vector2(240f, 70f), Off, Ink, () => Show(Page.PatientFile), 24);
        Button(page, "SAVE", new Vector2(130f, -380f), new Vector2(340f, 70f), Green, Color.white, SaveTraining, 26);
    }

    void OpenTraining()
    {
        if (Moalejii.Conflict(selected.id) != null) { ChooseVersion(); return; }
        var p = selected;
        formTitle.text = p.name + "  ·  " + (p.settingsVersion > 0 ? T("version {0}", p.settingsVersion) : T("not set yet"));
        formNote.text = "";
        string number(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        fLimit.text = p.safetyLimit > 0f ? number(p.safetyLimit) : ""; // never filled in by itself
        fMax.text = number(p.comfortableMaxAngle);
        fGoal.text = number(p.extensionGoal);
        fNotes.text = p.notes ?? "";
        fReason.text = "";
        SetLeg(p.operatedLeg);
        SetSupport(!p.noSupport);
        SetSpray(p.sprayAllowed);
        Show(Page.Form);
    }

    void SaveTraining()
    {
        var p = selected;
        float limit = ParseF(fLimit.text), max = ParseF(fMax.text), goal = ParseF(fGoal.text);
        string problem = max < 20f || max > 140f ? "Comfortable max bend must be between 20° and 140°."
            : goal < 0f || goal > 40f || fGoal.text.Trim().Length == 0 ? "Straightening goal must be between 0° and 40°." : null;
        if (problem != null) { formNote.text = T(problem); UISound.Error(); return; }
        var before = (p.operatedLeg, p.safetyLimit, p.comfortableMaxAngle, p.extensionGoal, p.noSupport, p.sprayAllowed, p.notes);
        (p.operatedLeg, p.safetyLimit, p.comfortableMaxAngle, p.extensionGoal, p.noSupport, p.sprayAllowed, p.notes) = (legChoice, limit, max, goal, !supportChoice, sprayChoice, fNotes.text.Trim());
        Moalejii.SaveSettings(p, fReason.text.Trim(), m =>
        {
            if (m != null) (p.operatedLeg, p.safetyLimit, p.comfortableMaxAngle, p.extensionGoal, p.noSupport, p.sprayAllowed, p.notes) = before;
            if (!this || selected != p) return;
            if (m != null) { formNote.text = m; UISound.Error(); return; }
            UISound.Confirm();
            SelectPatient(p);
            Show(Page.PatientFile);
        });
    }

    void ChooseVersion()
    {
        var p = selected;
        var c = Moalejii.Conflict(p.id);
        var w = Modal("TWO VERSIONS OF THE TRAINING SETTINGS", new Vector2(1150f, 640f));
        Lbl(w, "They were changed here and on another device. Until you choose, the safer value of each counts.", new Vector2(0, 235f), new Vector2(1080f, 50f), 21, Ink);
        var table = Rect("Table", w, new Vector2(0, 20f), new Vector2(1090f, 370f));
        Table(table, new[] { ("Setting", 400f), ("This computer", 330f), ("Other device", 330f) },
              c.differences.Select(d => new[] { T(d[0]), T(d[1]), T(d[2]) }).ToList(), 44f, null, "Nothing you can see is different.");
        void choose(bool server) => Moalejii.SolveConflict(p.id, server, m =>
        {
            if (!this) return;
            CloseModals();
            Say(m ?? T("Saved."));
            if (selected == p) { SelectPatient(p); Show(Page.PatientFile); }
        });
        Button(w, "BACK", new Vector2(-420f, -255f), new Vector2(200f, 64f), Off, Ink, CloseModal, 22);
        Button(w, "USE THIS COMPUTER'S", new Vector2(-60f, -255f), new Vector2(400f, 64f), Blue, Color.white, () => choose(false), 21);
        Button(w, "USE THE OTHER DEVICE'S", new Vector2(360f, -255f), new Vector2(400f, 64f), Blue, Color.white, () => choose(true), 21);
    }

    // ================= before and after a session =================

    /// <summary>The right patient, the right leg, a limit that is still right: asked before anything starts.</summary>
    void Confirmed(Action start)
    {
        if (!Accounts) { start(); return; }
        var p = selected;
        bool old = websiteFile == null || websiteFile.fromCache, agreed = !old;
        var w = Modal("IS THIS THE RIGHT PATIENT?", new Vector2(980f, 560f));
        Lbl(w, p.name, new Vector2(0, 165f), new Vector2(900f, 70f), 46, Ink, true);
        Lbl(w, (p.age > 0 ? T("Age {0}", p.age) + "   ·   " : "") + KneeText(p), new Vector2(0, 100f), new Vector2(900f, 50f), 32, Title, true);
        Lbl(w, TrainingText(p), new Vector2(0, 45f), new Vector2(900f, 40f), 22, Ink);
        string warning = Warning(p);
        Lbl(w, warning, new Vector2(0, -5f), new Vector2(900f, 56f), 19, Bad, true);
        Text problem = Lbl(w, "", new Vector2(0, -150f), new Vector2(900f, 34f), 20, Bad, true);
        if (old)
        {
            Image box = null;
            box = Toggle(w, T("Saved copy from {0}. The limit of {1:0}° is still right", When(p.syncedAt), p.SafetyLimit), new Vector2(0, -90f), 860f, () => { agreed = !agreed; Paint(box, agreed); });
            box.GetComponentInChildren<Text>().fontSize = 20;
        }
        Button(w, "NO", new Vector2(-190f, -215f), new Vector2(240f, 76f), Off, Ink, CloseModal, 26);
        Button(w, "YES, START", new Vector2(130f, -215f), new Vector2(340f, 76f), Green, Color.white, () =>
        {
            if (!agreed) { problem.text = T("Confirm the safety limit first."); UISound.Error(); return; }
            CloseModal();
            start();
        }, 28);
    }

    /// <summary>
    /// Sessions that ended without the pain question (check-up, STOP, the program closed) are asked for here, one after
    /// the other. Each is uploaded once it is answered.
    /// </summary>
    void AskPain(PatientRecord p)
    {
        var e = p.history.Find(x => x.version > 0 && !x.queued && !x.remote);
        if (e == null) { PatientStore.SendUnsent(); return; }
        var w = Modal("PAIN AFTER THE SESSION", new Vector2(1100f, 400f));
        Lbl(w, $"{p.name}  ·  {GameName(e.game)}  ·  {DateTimeText(e.date)}", new Vector2(0, 105f), new Vector2(1000f, 40f), 26, Ink, true);
        Lbl(w, "How much pain does the patient feel now?  0 = none, 10 = worst", new Vector2(0, 55f), new Vector2(1000f, 40f), 22, Muted);
        PainButtons(w, new Vector2(0, -15f), value =>
        {
            CloseModal();
            e.hasPain = value >= 0;
            e.pain = Mathf.Max(0, value);
            PatientStore.Send(p.id, e.id);
            if (selected == p) Show(current);
            AskPain(p);
        });
    }

    /// <summary>The same question in a game scene, see <see cref="PainPanel"/>.</summary>
    internal static void PainQuestion(Transform canvas, string patient, Action<int> chosen)
    {
        UseColours(PlayerPrefs.GetInt(DarkKey, 1) == 1);
        Box("Shade", canvas, Vector2.zero, new Vector2(4000f, 3000f), new Color(0f, 0f, 0f, 0.6f), 0f);
        var w = SectionBox(canvas, "PAIN AFTER THE SESSION", Vector2.zero, new Vector2(1100f, 400f));
        Lbl(w, patient ?? "", new Vector2(0, 105f), new Vector2(1000f, 40f), 26, Ink, true);
        Lbl(w, "How much pain does the patient feel now?  0 = none, 10 = worst", new Vector2(0, 55f), new Vector2(1000f, 40f), 22, Muted);
        PainButtons(w, new Vector2(0, -15f), chosen);
    }

    static void PainButtons(Transform parent, Vector2 middle, Action<int> chosen)
    {
        for (int i = 0; i <= 10; i++)
        {
            int value = i;
            Toggle(parent, i.ToString(), middle + new Vector2((i - 5) * 88f, 0), 78f, () => chosen(value));
        }
        Button(parent, "NOT ASKED", middle + new Vector2(0, -95f), new Vector2(300f, 62f), Off, Ink, () => chosen(-1), 22);
    }

    // ================= one session =================

    static string FieldName(string f) => T(f == "pain" ? "Pain" : f == "best_bend" ? "Best bend" : "Straightest");
    static string FieldValue(string f, float v) => f == "pain" ? $"{v:0}/10" : $"{v:0.#}°";

    void OpenDetails(SessionEntry e)
    {
        var p = selected;
        const float W = 1500f, H = 900f;
        var w = Modal("SESSION", new Vector2(W, H));
        Lbl(w, $"{p.name}  ·  {DateTimeText(e.date)}  ·  {GameName(e.game)}  ·  {StageText(e)}  ·  {SourceText(e)}", new Vector2(0, 385f), new Vector2(W - 60f, 40f), 24, Ink, true);
        Lbl(w, string.Join("  ·  ", new[] { e.device, e.doctor, e.tracker, e.hasCameraAngle ? T("camera at {0:0}°", e.cameraAngle) : null, e.hasSeen ? T("leg seen {0:0}% of the time", e.seenPercent) : null }.Where(x => !string.IsNullOrEmpty(x))),
            new Vector2(0, 350f), new Vector2(W - 60f, 30f), 18, Muted);

        angleGraph = new GameObject("AngleGraph", typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
        angleGraph.transform.SetParent(w, false);
        angleGraph.rectTransform.anchoredPosition = Side(new Vector2(-230f, 215f));
        angleGraph.rectTransform.sizeDelta = new Vector2(1000f, 200f);
        graphInfo = Lbl(w, "", new Vector2(-230f, 98f), new Vector2(1000f, 28f), 17, Muted);
        var graphText = graphInfo;
        var reps = Rect("Table", w, new Vector2(-230f, -150f), new Vector2(1000f, 440f));
        void showReps(List<RepResult> list) => Table(reps, new[] { ("#", 60f), ("Leg", 100f), ("Movement", 170f), ("Target", 110f), ("Reached", 130f), ("Held", 110f), ("Result", 200f) },
            list.Select(r => new[]
            {
                r.n.ToString(), LegText(r.leg), T(r.movement), $"{r.target:0}°", r.hasBest ? $"{r.best:0.#}°" : "-", T("{0:0.0} s", r.held),
                r.result == "cleared" ? $"<color={CGood}>✓ {T("cleared")}</color>" : r.result == "missed" ? "✗ " + T("missed") : $"<color={CMuted}>? {T("not measured")}</color>",
            }).ToList(), 36f, null, e.version == 0 ? "The old program did not keep each repetition." : "No repetitions.");
        bool here = Recordings.Read(e.angleFile).Length > 0;
        DrawAngles(e);
        showReps(e.reps);
        if (e.version > 0 && (!here || e.remote) && Moalejii.StateOf(e.id) == Moalejii.Sending.Saved)
        {
            graphInfo.text = T("One moment...");
            Moalejii.Details(e, (whole, problem) =>
            {
                if (!this || !graphText || graphInfo != graphText) return;
                if (whole == null) { graphInfo.text = problem; return; }
                var curve = new List<string[]> { new string[4] };
                foreach (var s in whole["curve"] as JArray ?? new JArray())
                    curve.Add(new[] { Plain((float)s[0] / 1000f), Plain(s[1]), Plain(s[2]), e.Simulated ? "0" : "1" });
                DrawAngles(e, curve);
                if (whole["reps"] is JArray r && e.reps.Count == 0) showReps(r.Select(Rep).ToList());
            });
        }

        // Numbers, way to the website, changes.
        const float RX = 520f, RW = 420f;
        var text = new System.Text.StringBuilder();
        text.Append(Line("Best bend", BendText(e) + (e.HasBend && e.avgAngle > 0f ? "   ·   " + T("average {0:0}°", e.avgAngle) : "")));
        text.Append(Line("Straightest", e.hasExtension ? $"{e.bestExtension:0.#}°" : T("not measured")));
        text.Append(Line("Pain", e.hasPain ? $"{e.pain}/10" : T("not asked")));
        if (e.planned > 0) text.Append(Line("Success", $"{SuccessText(e)}   ({e.done}/{e.planned})"));
        text.Append(Line("Safety alerts", e.safetyAlerts.ToString()));
        text.Append(Line("Length", Duration(e.durationSeconds)));
        text.Append(Line("Upload", SentText(e) + (Moalejii.WhyNotSent(e.id) is { Length: > 0 } why ? $"\n{why}" : "")));
        text.Append($"<color={CMuted}>{WebsiteText(e)}</color>\n");
        if (e.Voided) text.Append($"<color={CBad}>{T("CANCELLED: {0}", e.voidReason)}</color>\n");
        foreach (var c in e.corrections)
            text.Append(Line("Corrected", $"{FieldName(c.field)}: {(c.hasOld ? FieldValue(c.field, c.old) : T("not measured"))} → {FieldValue(c.field, c.value)}  ({c.doctor}: {c.reason})"));
        if (!string.IsNullOrEmpty(e.note)) text.Append(Line("Note", e.note));
        var side = Rect("Side", w, new Vector2(RX, 70f), new Vector2(RW, 510f));
        side.gameObject.AddComponent<RectMask2D>();
        Lbl(side, text.ToString(), Vector2.zero, new Vector2(RW, 510f), 19, Ink, false, TextAnchor.UpperLeft);

        bool open = e.version > 0 && !e.Voided;
        void button(string label, float y, bool on, Action click) => Button(w, label, new Vector2(RX, y), new Vector2(RW, 48f), Off, on ? Ink : Muted, () => { if (on) click(); else UISound.Error(); }, 18);
        button("ADD NOTE", -215f, true, () => AddNote(e));
        button("CORRECT A VALUE", -269f, open, () => AskCorrection(p, e));
        button("MOVE TO ANOTHER PATIENT", -323f, open, () => AskMove(p, e));
        button("CANCEL SESSION", -377f, open, () => AskCancel(p, e));
        Button(w, "CLOSE", new Vector2(-230f, -408f), new Vector2(300f, 54f), Blue, Color.white, CloseModal, 22);
    }

    static string Plain(JToken t) => t == null || t.Type == JTokenType.Null ? "" : ((float)t).ToString("0.###", CultureInfo.InvariantCulture);
    static RepResult Rep(JToken r) => new RepResult
    {
        n = (int?)r["n"] ?? 0, leg = (string)r["leg"], movement = (string)r["movement"], target = (float?)r["target"] ?? 0f, result = (string)r["result"],
        hasBest = r["best"]?.Type is JTokenType.Float or JTokenType.Integer, best = (float?)r["best"] ?? 0f, held = (float?)r["hold_s"] ?? 0f,
    };

    void Changed(PatientRecord p, SessionEntry e, string message)
    {
        if (!this) return;
        CloseModals();
        if (selected == p) { SelectPatient(p); Show(current); }
        Say(message ?? T("Saved."));
    }

    void AskCancel(PatientRecord p, SessionEntry e)
    {
        bool reject = e.onWebsite;
        Ask("CANCEL THIS SESSION", "It stays visible but counts nowhere any more. This cannot be undone.", "Why is it wrong?", "CANCEL SESSION", (reason, done) =>
        {
            if (reason.Length < 3) { done(T("Write the reason first.")); return; }
            Moalejii.Cancel(p, e, reason, reject, m => { if (e.Voided) Changed(p, e, m); else done(m); });
        }, w =>
        {
            if (!e.onWebsite) return;
            Image box = null;
            box = Toggle(w, "Also reject its values that still wait on the website", new Vector2(0, -50f), 700f, () => { reject = !reject; Paint(box, reject); });
            box.GetComponentInChildren<Text>().fontSize = 19;
            Paint(box, reject);
        });
    }

    void AskCorrection(PatientRecord p, SessionEntry e)
    {
        var fields = new List<string>();
        if (e.HasBend) fields.Add("best_bend");
        if (e.hasExtension) fields.Add("straightest");
        fields.Add("pain");
        string field = fields[0];
        InputField value = null;
        int changes = e.corrections.Count;
        Ask("CORRECT A VALUE", "", "Why is it corrected?", "SAVE", (reason, done) =>
        {
            if (!float.TryParse(value.text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) { done(T("Enter the right value.")); return; }
            Moalejii.Correct(p, e, field, v, reason, m => { if (e.corrections.Count > changes) Changed(p, e, m); else done(m); });
        }, w =>
        {
            var pills = new List<Image>();
            for (int i = 0; i < fields.Count; i++)
            {
                string f = fields[i];
                pills.Add(Toggle(w, FieldName(f), new Vector2(-310f + i * 200f, 95f), 185f, () => { field = f; for (int k = 0; k < pills.Count; k++) Paint(pills[k], fields[k] == f); }));
            }
            Paint(pills[0], true);
            value = Field(w, new Vector2(320f, 95f), 180f, "New value", InputField.ContentType.DecimalNumber);
            Lbl(w, "The old value stays visible.", new Vector2(0, -45f), new Vector2(820f, 30f), 18, Muted);
        });
    }

    void AskMove(PatientRecord p, SessionEntry e)
    {
        var w = Modal("MOVE TO ANOTHER PATIENT", new Vector2(1000f, 760f));
        Lbl(w, "Measured in the wrong file? It is cancelled here and put into the right one.", new Vector2(0, 300f), new Vector2(940f, 40f), 21, Ink);
        var reason = Field(w, new Vector2(0, 240f), 940f, "Why?", InputField.ContentType.Standard);
        var problem = Lbl(w, "", new Vector2(0, -265f), new Vector2(940f, 34f), 20, Bad, true);
        var others = PatientStore.All.Where(x => x != p).OrderBy(x => x.name).ToList();
        PatientRecord to = null;
        var table = Rect("Table", w, new Vector2(0, -20f), new Vector2(940f, 440f));
        Text chosen = Lbl(w, "", new Vector2(-150f, -320f), new Vector2(500f, 40f), 22, Title, true);
        Table(table, new[] { ("Patient", 420f), ("Age", 120f), ("Knee", 260f) }, others.Select(x => new[] { x.name, x.age > 0 ? x.age.ToString() : "-", KneeText(x) }).ToList(), 44f,
              others.Select(x => (UnityEngine.Events.UnityAction)(() => { to = x; chosen.text = "→ " + x.name; })).ToList(), "No other patient.");
        Button(w, "BACK", new Vector2(190f, -325f), new Vector2(160f, 60f), Off, Ink, CloseModal, 21);
        Button(w, "MOVE", new Vector2(370f, -325f), new Vector2(180f, 60f), Green, Color.white, () =>
        {
            if (to == null) { problem.text = T("Choose the right patient."); return; }
            Moalejii.Move(p, e, to.id, reason.text.Trim(), m => { if (e.Voided) Changed(p, e, m); else if (problem) problem.text = m; });
        }, 22);
    }

    // ================= account settings =================

    Text accountInfo, stationInfo;
    InputField accountPin, stationName;

    void BuildAccountSettings(RectTransform page)
    {
        var a = SectionBox(page, "ACCOUNT", new Vector2(0, CH / 2f - 90f), new Vector2(CW, 180f));
        accountInfo = Lbl(a, "", new Vector2(-350f, -15f), new Vector2(CW / 2f + 30f, 110f), 21, Ink, false, TextAnchor.MiddleLeft);
        Lbl(a, "New PIN for this computer", new Vector2(230f, 40f), new Vector2(330f, 30f), 18, Title);
        accountPin = Field(a, new Vector2(175f, -10f), 210f, "PIN", InputField.ContentType.Pin);
        Button(a, "SET", new Vector2(345f, -10f), new Vector2(100f, 54f), Green, Color.white, () => Moalejii.SetPin(accountPin.text, m =>
        {
            if (!this) return;
            accountPin.text = "";
            Say(m ?? T("PIN saved."));
        }), 20);
        Button(a, "SIGN OUT", new Vector2(590f, -10f), new Vector2(260f, 64f), Off, Ink, SignInAgain, 22);
        BuildRules(page);
        var s = SectionBox(page, "STATION  ·  live angle and water spray", new Vector2(0, -CH / 2f + 90f), new Vector2(CW, 180f));
        stationInfo = Lbl(s, "", new Vector2(-350f, -15f), new Vector2(CW / 2f + 30f, 110f), 19, Ink, false, TextAnchor.MiddleLeft);
        stationName = Field(s, new Vector2(290f, -10f), 330f, "Name, for example Room 1", InputField.ContentType.Standard);
        Button(s, "SET UP", new Vector2(590f, -10f), new Vector2(230f, 60f), Green, Color.white, () => Moalejii.SetUpStation(stationName.text, (key, m) =>
        {
            if (!this) return;
            if (key == null) { Say(m); return; }
            RefreshAccountSettings();
            var w = Modal("KEY OF THE SPRAY DEVICE", new Vector2(1000f, 380f));
            Lbl(w, "Put this key into the spray device of this station. It is shown only now; setting up again makes a new one.", new Vector2(0, 85f), new Vector2(920f, 70f), 21, Ink);
            using (new LeftToRight()) Lbl(w, key, new Vector2(0, 5f), new Vector2(940f, 60f), 22, Title, true);
            Button(w, "COPY", new Vector2(-150f, -110f), new Vector2(260f, 64f), Blue, Color.white, () => { GUIUtility.systemCopyBuffer = key; Say(T("Copied.")); }, 22);
            Button(w, "CLOSE", new Vector2(150f, -110f), new Vector2(260f, 64f), Off, Ink, CloseModal, 22);
        }), 21);
    }

    void RefreshAccountSettings()
    {
        accountInfo.text = $"<color={CTitle}>{Moalejii.DoctorName}</color>\n" + T("Patients and sessions are kept encrypted on this computer. What waits is sent after the next sign-in.");
        stationInfo.text = Moalejii.HasStation ? T("This computer is the station \"{0}\".", Moalejii.StationName) : T("Not a station: no live angle is sent. The spray goes to the single device.");
        stationName.text = Moalejii.StationName;
    }
}
