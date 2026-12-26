using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// Start menu for the therapist's screen (mouse + keyboard), in the same style as the therapist setup panel:
/// sand-trimmed card, blue header, navy sections with yellow section titles, dark input fields.
///
/// First a title screen with START, then a clinic-style dashboard with a sidebar:
///   Home          - overview: patients, sessions this week, training time, recent sessions of everyone.
///   Patients      - searchable patient table; "+ New patient" in the header.
///   Patient file  - details (surgery, therapist, phone, height/weight...), key numbers, knee-bend chart, last sessions.
///   Start session - one card per game with its five stages (passed / open / locked).
///   Progress      - charts: knee bend over time, score over time, left vs right leg.
///   Session log   - every session with duration, leg, best / average bend, success, score and safety alerts.
///   Settings      - therapist name, training rules, where the data is saved.
/// Builds itself at runtime; the scene only needs a camera and this component.
/// With accounts (moalejii.json) the sign-in, the website's file and the other account screens are in AccountScreens.cs.
/// English and Arabic (the whole page is mirrored), dark and light.
/// </summary>
public partial class MainMenu : MonoBehaviour
{
    enum Page { Home, Patients, PatientFile, Website, Form, Start, Progress, Log, Settings }

    // The website's colours, light and dark.
    static Color Dim, CardCol, Edge, HeaderCol, Section, Row, FieldCol, Off, Blue, Gold, Title, Green, Muted, Locked, SeaLine, PitchLine, OtherLine, Ink, Bad, Soft;
    static string CTitle, CGood, CBad, CMuted; // the same in rich text
    static bool dark = true;

    static void UseColours(bool useDark)
    {
        dark = useDark;
        Color c(string onDark, string onLight) => ColorUtility.TryParseHtmlString(dark ? onDark : onLight, out var x) ? x : Color.magenta;
        Dim = c("#0D1C1F", "#E6F6F5"); CardCol = c("#112C30", "#F4FBFA"); Edge = c("#2B474B", "#CDE1DE"); HeaderCol = c("#0A636A", "#0B7A80");
        Section = c("#16292D", "#FFFFFF"); Row = c("#1E3438", "#E6F2F0"); FieldCol = c("#0D1C1F", "#F4FBFA"); Off = c("#294347", "#D3E6E3"); Locked = c("#223A3E", "#DDE9E7");
        Blue = c("#0B7A80", "#0B7A80"); Green = c("#1B7A5A", "#12664A"); Gold = c("#FFD166", "#8A6100"); Title = c("#8FE0E1", "#0A636A");
        Ink = c("#E6F3F1", "#12343B"); Muted = c("#9DB8B7", "#4A656B"); Bad = c("#FF8794", "#C02D41"); Soft = c("#FFFFFF1A", "#12343B1F");
        SeaLine = c("#4FC4C8", "#0B7A80"); PitchLine = c("#FF9A7D", "#B8431F"); OtherLine = c("#C3B1FF", "#6B4FC0");
        CTitle = dark ? "#8FE0E1" : "#0A636A"; CGood = dark ? "#93E6C4" : "#12664A"; CBad = dark ? "#FF8794" : "#C02D41"; CMuted = dark ? "#9DB8B7" : "#4A656B";
    }

    static string T(string english) => Words.T(english);
    static string T(string english, params object[] values) => Words.T(english, values);
    const string TherapistKey = "GP2.TherapistName";

    const float CW = 1530f, CH = 885f; // content area
    static readonly Vector2 ContentCenter = new Vector2(155f, -57f);

    RectTransform canvasRoot, titleScreen, dashboard;
    readonly Dictionary<Page, RectTransform> pages = new Dictionary<Page, RectTransform>();
    readonly Dictionary<Page, Image> navButtons = new Dictionary<Page, Image>();
    RectTransform noPatient;
    PatientRecord selected;
    Page current;

    Text headerSub, sideName, sideInfo;

    void Start()
    {
        if (!FindFirstObjectByType<EventSystem>())
        {
            var es = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            es.GetComponent<InputSystemUIInputModule>().AssignDefaultActions();
        }
        SessionConfig.Active = false;
        bool recovered = PatientStore.RecoverDraft();
        UseColours(PlayerPrefs.GetInt(DarkKey, 1) == 1);
        BuildAll();
        if (Accounts) { StartWithAccounts(); return; }

        // Coming back from a session: straight to that patient's file.
        var back = SessionConfig.PatientId != null ? PatientStore.Get(SessionConfig.PatientId) : null;
        if (back != null)
        {
            ShowDashboard();
            SelectPatient(back);
            Show(Page.PatientFile);
        }
        else
        {
            if (recovered) Debug.Log("[Menu] A session cut off by a crash was put back into the history.");
            titleScreen.gameObject.SetActive(true);
            dashboard.gameObject.SetActive(false);
        }
    }

    // ================= Navigation =================

    RectTransform checkUpBox;
    Text checkUpNote;

    /// <summary>What must be decided before any session with this patient, or null when all is set.</summary>
    static string NotReady(PatientRecord p) =>
        p.wrongLink ? T("The website links this patient to another patient's knee sessions. Nothing can start until that is corrected.")
        : p.operatedLeg != "Left" && p.operatedLeg != "Right" ? T(Accounts ? "Choose the treated leg first (TRAINING SETTINGS)." : "Choose the treated leg first (EDIT PROFILE).")
        : p.safetyLimit <= 0f ? T(Accounts ? "Set this patient's safety limit first (TRAINING SETTINGS)." : "Set this patient's safety limit first (EDIT PROFILE).") : null;

    void Choose(bool doctor)
    {
        SessionConfig.DoctorWearsHeadset = doctor;
        if (Accounts) Gate(); else AskPin();
    }

    // ---------------- Optional PIN ----------------
    // Keeps patients and visitors out of the dashboard. It does not encrypt the files on this PC.
    const string PinKey = "GP2.Pin";
    RectTransform pinBox;
    InputField pinEntry;

    static string Hash(string pin)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return System.Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes("gp2:" + pin)));
    }

    void AskPin()
    {
        if (PlayerPrefs.GetString(PinKey, "").Length == 0) { ShowDashboard(); return; }
        if (!pinBox)
        {
            pinBox = SectionBox(titleScreen, "THERAPIST PIN", Vector2.zero, new Vector2(620f, 320f));
            pinBox.GetComponent<Image>().color = CardCol;
            pinBox.GetComponent<Image>().raycastTarget = true;
            pinEntry = Field(pinBox, new Vector2(0, 40f), 300f, "PIN", InputField.ContentType.Pin);
            Button(pinBox, "OPEN", new Vector2(130f, -80f), new Vector2(220f, 66f), Green, Color.white, CheckPin, 26);
            Button(pinBox, "CANCEL", new Vector2(-130f, -80f), new Vector2(220f, 66f), Off, Ink,
                   () => pinBox.gameObject.SetActive(false), 26);
        }
        pinEntry.text = "";
        pinBox.gameObject.SetActive(true);
        pinBox.SetAsLastSibling();
        pinEntry.ActivateInputField();
    }

    void CheckPin()
    {
        if (Hash(pinEntry.text) != PlayerPrefs.GetString(PinKey, "")) { pinEntry.text = ""; UISound.Error(); return; }
        pinBox.gameObject.SetActive(false);
        ShowDashboard();
    }

    InputField newPin;
    Text pinState;

    void SavePin()
    {
        string pin = newPin.text.Trim();
        if (pin.Length > 0 && pin.Length < 4) { pinState.text = T("Use at least 4 digits."); UISound.Error(); return; }
        if (pin.Length == 0) PlayerPrefs.DeleteKey(PinKey); else PlayerPrefs.SetString(PinKey, Hash(pin));
        PlayerPrefs.Save();
        newPin.text = "";
        pinState.text = T(pin.Length == 0 ? "PIN removed." : "PIN saved. It is asked at the START screen.");
        UISound.Confirm();
    }

    void ShowDashboard()
    {
        titleScreen.gameObject.SetActive(false);
        dashboard.gameObject.SetActive(true);
        RefreshHeader();
        Show(Page.Home);
    }

    static bool NeedsPatient(Page p) => p == Page.PatientFile || p == Page.Website || p == Page.Start || p == Page.Progress || p == Page.Log;

    void Show(Page page)
    {
        current = page;
        bool blocked = NeedsPatient(page) && selected == null;
        foreach (var kv in pages) kv.Value.gameObject.SetActive(!blocked && kv.Key == page);
        noPatient.gameObject.SetActive(blocked);
        foreach (var kv in navButtons)
        {
            bool on = kv.Key == page || (page == Page.Form && kv.Key == Page.PatientFile);
            kv.Value.color = on ? Blue : Off;
            var t = kv.Value.GetComponentInChildren<Text>();
            t.color = on ? Color.white : Muted;
            t.font = on ? BoldFont : PlainFont;
        }
        if (blocked) return;
        switch (page)
        {
            case Page.Home: RefreshHome(); break;
            case Page.Patients: RefreshPatients(); break;
            case Page.PatientFile: RefreshFile(); break;
            case Page.Website: RefreshWebsite(); break;
            case Page.Form: break;
            case Page.Start: RefreshStart(); break;
            case Page.Progress: RefreshProgress(); break;
            case Page.Log: RefreshLog(); break;
            case Page.Settings: RefreshSettings(); break;
        }
    }

    void SelectPatient(PatientRecord p)
    {
        if (selected != p) websiteFile = null;
        selected = p;
        if (p != null)
        {
            beachCard.chosen = p.beach.Unlocked(movement);
            footballCard.chosen = p.football.unlockedStage;
        }
        RefreshSidebar();
    }

    void RefreshHeader()
    {
        headerSub.text = Today() + (Therapist.Length > 0 ? "   ·   " + Therapist : "");
    }

    void RefreshSidebar()
    {
        if (selected == null)
        {
            sideName.text = T("None selected");
            sideInfo.text = T("Choose one in Patients");
            return;
        }
        sideName.text = selected.name;
        var bits = new List<string>();
        if (selected.age > 0) bits.Add(T("Age {0}", selected.age));
        bits.Add(KneeText(selected));
        int w = WeeksOf(selected);
        if (w >= 0) bits.Add(T("week {0} after surgery", w));
        sideInfo.text = string.Join("  ·  ", bits);
    }

    // ================= Canvas, title, frame =================

    void BuildCanvas()
    {
        var root = new GameObject("MenuCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        root.transform.SetParent(transform, false);
        root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        canvasRoot = (RectTransform)root.transform;
        var bg = Box("Background", canvasRoot, Vector2.zero, Vector2.zero, Dim, 0f).rectTransform;
        bg.anchorMin = Vector2.zero; bg.anchorMax = Vector2.one; bg.offsetMin = bg.offsetMax = Vector2.zero;
    }

    /// <summary>A card in the therapist-panel style: sand trim, navy body, blue header bar.</summary>
    RectTransform PanelCard(Transform parent, Vector2 pos, Vector2 size, float headerH, out RectTransform header)
    {
        Box("Edge", parent, pos, size + new Vector2(14f, 14f), Edge, 1f).raycastTarget = false;
        var card = Box("Card", parent, pos, size, CardCol, 1f).rectTransform;
        header = Box("Header", card, new Vector2(0, size.y / 2f - 14f - headerH / 2f), new Vector2(size.x - 28f, headerH), HeaderCol, 0.8f).rectTransform;
        return card;
    }

    void BuildTitle()
    {
        titleScreen = Rect("TitleScreen", canvasRoot, Vector2.zero, new Vector2(1920f, 1080f));
        var card = PanelCard(titleScreen, new Vector2(0, 20f), new Vector2(1100f, 700f), 200f, out var header);
        Lbl(header, "KNEE REHAB VR", new Vector2(0, 30f), new Vector2(1000f, 100f), 84, Color.white, true);
        Lbl(header, "Virtual reality knee rehabilitation  ·  therapist dashboard", new Vector2(0, -50f), new Vector2(1000f, 40f), 28, new Color(1f, 1f, 1f, 0.85f));

        var games = Box("Games", card, new Vector2(0, 40f), new Vector2(980f, 150f), Section, 0.8f).transform;
        Lbl(games, "TRAINING GAMES", new Vector2(-340f, 45f), new Vector2(260f, 30f), 22, Title, true, TextAnchor.MiddleLeft);
        Lbl(games, "BEACH WAVES", new Vector2(-230f, -5f), new Vector2(420f, 44f), 34, SeaLine, true);
        Lbl(games, "Seated  ·  bend and straighten", new Vector2(-230f, -42f), new Vector2(420f, 30f), 21, Muted);
        Lbl(games, "PENALTY PRACTICE", new Vector2(230f, -5f), new Vector2(420f, 44f), 34, PitchLine, true);
        Lbl(games, "Standing  ·  wind up and kick", new Vector2(230f, -42f), new Vector2(420f, 30f), 21, Muted);

        // The first choice of every run: who puts on the headset (only one is connected to this PC).
        Lbl(card, "WHO WILL WEAR THE HEADSET?", new Vector2(0, -75f), new Vector2(900f, 40f), 30, Title, true);
        Button(card, "PATIENT", new Vector2(-250f, -165f), new Vector2(460f, 110f), Green, Color.white, () => Choose(false), 48);
        Button(card, "DOCTOR", new Vector2(250f, -165f), new Vector2(460f, 110f), Blue, Color.white, () => Choose(true), 48);
        Lbl(card, "training games", new Vector2(-250f, -240f), new Vector2(460f, 30f), 20, Muted);
        Lbl(card, "AR check-up of the knee", new Vector2(250f, -240f), new Vector2(460f, 30f), 20, Muted);
        LookButtons(card, new Vector2(400f, -305f));
        Lbl(card, Today(),
             new Vector2(-250f, -305f), new Vector2(500f, 34f), 22, Muted);
    }

    void BuildDashboard()
    {
        dashboard = Rect("Dashboard", canvasRoot, Vector2.zero, new Vector2(1920f, 1080f));
        var card = PanelCard(dashboard, Vector2.zero, new Vector2(1866f, 1026f), 100f, out var header);
        Lbl(header, Accounts ? "Moalejii  ·  Knee Rehab VR" : "Knee Rehab VR   ·   therapist dashboard", new Vector2(-560f, 18f), new Vector2(660f, 50f), 32, Color.white, true, TextAnchor.MiddleLeft);
        headerSub = Lbl(header, "", new Vector2(-560f, -26f), new Vector2(660f, 30f), 20, new Color(1f, 1f, 1f, 0.85f), false, TextAnchor.MiddleLeft);
        Button(header, Accounts ? "+  ADD BY CODE" : "+  NEW PATIENT", new Vector2(780f, 0f), new Vector2(270f, 64f), Green, Color.white, NewPatient, 24);
        LookButtons(header, new Vector2(420f, 0f));
        BuildSync(header);
        Button(header, "EXIT", new Vector2(575f, 0f), new Vector2(110f, 64f), new Color(0f, 0f, 0f, 0.3f), Color.white, () =>
        {
            dashboard.gameObject.SetActive(false);
            titleScreen.gameObject.SetActive(true);
        }, 22);

        BuildSidebar(card);

        foreach (Page p in System.Enum.GetValues(typeof(Page)))
            pages[p] = Rect(p.ToString(), card, ContentCenter, new Vector2(CW, CH));

        noPatient = SectionBox(card, "NO PATIENT SELECTED", ContentCenter, new Vector2(CW, 300f));
        Lbl(noPatient, "This page shows one patient's information. Choose a patient first.", new Vector2(0, 10f), new Vector2(CW - 100f, 40f), 28, Muted);
        Button(noPatient, "OPEN PATIENTS", new Vector2(0, -70f), new Vector2(340f, 70f), Blue, Color.white, () => Show(Page.Patients), 28);

        BuildHome(pages[Page.Home]);
        BuildPatients(pages[Page.Patients]);
        BuildFile(pages[Page.PatientFile]);
        if (Accounts) BuildWebsite(pages[Page.Website]);
        if (Accounts) BuildTraining(pages[Page.Form]); else BuildForm(pages[Page.Form]);
        BuildStart(pages[Page.Start]);
        BuildProgress(pages[Page.Progress]);
        BuildLog(pages[Page.Log]);
        BuildSettings(pages[Page.Settings]);
        RefreshSidebar();
    }

    void BuildSidebar(RectTransform card)
    {
        var side = SectionBox(card, "MENU", new Vector2(-770f, -57f), new Vector2(290f, CH));
        var items = new List<(Page page, string label)>
        {
            (Page.Home, "Home"), (Page.Patients, "Patients"), (Page.PatientFile, "Patient file"),
            (Page.Start, "Start session"), (Page.Progress, "Progress"), (Page.Log, "Session log"), (Page.Settings, "Settings"),
        };
        if (Accounts) items.Insert(3, (Page.Website, "Website file"));
        float y = CH / 2f - 95f;
        foreach (var item in items)
        {
            var page = item.page;
            var img = Box("Nav_" + item.label, side, new Vector2(0, y), new Vector2(250f, 62f), Off, 1f);
            var b = img.gameObject.AddComponent<UnityEngine.UI.Button>();
            b.targetGraphic = img;
            Tint(b);
            b.onClick.AddListener(() => Show(page));
            UISound.Attach(b);
            Lbl(img.transform, item.label, new Vector2(10f, 0), new Vector2(210f, 62f), 26, Muted, false, TextAnchor.MiddleLeft);
            navButtons[page] = img;
            y -= 67f;
        }

        if (Accounts) Button(side, "LOCK", new Vector2(0, y + 2f), new Vector2(250f, 50f), FieldCol, Muted, () => { Moalejii.Lock(); Gate(); }, 20);

        var cur = Box("Current", side, new Vector2(0, -CH / 2f + 105f), new Vector2(256f, 170f), FieldCol, 0.8f).transform;
        Lbl(cur, "CURRENT PATIENT", new Vector2(0, 58f), new Vector2(230f, 28f), 18, Title, true, TextAnchor.MiddleLeft);
        sideName = Lbl(cur, "", new Vector2(0, 18f), new Vector2(230f, 40f), 28, Ink, true, TextAnchor.MiddleLeft);
        sideInfo = Lbl(cur, "", new Vector2(0, -36f), new Vector2(230f, 70f), 18, Muted, false, TextAnchor.UpperLeft);
    }

    // ================= Home =================

    Text homeWelcome, homeSummary;
    Text[] homeKpis;
    RectTransform homeTable;
    UnityEngine.UI.Button continueButton;
    Text continueLabel;

    void BuildHome(RectTransform page)
    {
        var welcome = SectionBox(page, "WELCOME", new Vector2(0, CH / 2f - 85f), new Vector2(CW, 170f));
        homeWelcome = Lbl(welcome, "", new Vector2(-260f, 22f), new Vector2(960f, 50f), 38, Ink, true, TextAnchor.MiddleLeft);
        homeSummary = Lbl(welcome, "", new Vector2(-260f, -30f), new Vector2(960f, 36f), 24, Muted, false, TextAnchor.MiddleLeft);
        Button(welcome, "OPEN PATIENTS", new Vector2(330f, 0f), new Vector2(260f, 66f), Blue, Color.white, () => Show(Page.Patients), 24);
        var cb = Button(welcome, "CONTINUE", new Vector2(615f, 0f), new Vector2(290f, 66f), Green, Color.white, null, 21);
        continueButton = cb.GetComponent<UnityEngine.UI.Button>();
        continueLabel = cb.GetComponentInChildren<Text>();

        homeKpis = KpiRow(page, CH / 2f - 255f, new[] { "Patients", "Sessions this week", "Training time this week", "Stages passed this week" });

        var recent = SectionBox(page, "RECENT SESSIONS  ·  ALL PATIENTS", new Vector2(0, -CH / 2f + 265f), new Vector2(CW, 530f));
        homeTable = Rect("Table", recent, new Vector2(0, -20f), new Vector2(CW - 40f, 460f));
    }

    void RefreshHome()
    {
        RefreshHeader();
        int hour = System.DateTime.Now.Hour;
        homeWelcome.text = T(hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening") + (Therapist.Length > 0 ? ", " + Therapist : "");

        var all = new List<(PatientRecord p, SessionEntry e)>();
        foreach (var p in PatientStore.All) foreach (var e in p.history) all.Add((p, e));
        int counted = all.FindAll(x => Counts(x.e)).Count; // cancelled and simulator sessions are listed, not counted
        all.Sort((a, b) => string.CompareOrdinal(b.e.date, a.e.date));
        var weekAgo = System.DateTime.UtcNow.AddDays(-7);
        int week = 0, today = 0, passed = 0;
        float minutes = 0f;
        foreach (var x in all)
        {
            if (!Counts(x.e) || !System.DateTime.TryParse(x.e.date, null, DateTimeStyles.RoundtripKind, out var d)) continue;
            if (d >= weekAgo)
            {
                week++;
                minutes += x.e.durationSeconds / 60f;
                if (x.e.passed) passed++;
            }
            if (d.ToLocalTime().Date == System.DateTime.Today) today++;
        }
        int n = PatientStore.All.Count;
        homeSummary.text = n == 0 ? NoPatients() : T("Patients: {0}   ·   sessions today: {1}   ·   in total: {2}", n, today, counted);
        homeKpis[0].text = n.ToString();
        homeKpis[1].text = week.ToString();
        homeKpis[2].text = T("{0:0} min", minutes);
        homeKpis[3].text = passed.ToString();

        // Continue with the most recently seen patient.
        PatientRecord last = null;
        foreach (var p in PatientStore.All)
            if (last == null || string.CompareOrdinal(LastVisit(p) ?? "", LastVisit(last) ?? "") > 0) last = p;
        continueButton.gameObject.SetActive(last != null);
        continueButton.onClick.RemoveAllListeners();
        if (last != null)
        {
            continueLabel.text = T("CONTINUE: {0}", Short(last.name, 10));
            var captured = last;
            continueButton.onClick.AddListener(() => { SelectPatient(captured); Show(Page.PatientFile); });
        }

        var rows = new List<string[]>();
        var clicks = new List<UnityEngine.Events.UnityAction>();
        for (int i = 0; i < Mathf.Min(9, all.Count); i++)
        {
            var (p, e) = all[i];
            rows.Add(new[] { DateTimeText(e.date), p.name, GameName(e.game), StageText(e), LegText(e.leg),
                             Duration(e.durationSeconds), BendText(e), SuccessText(e) });
            var captured = p;
            clicks.Add(() => { SelectPatient(captured); Show(Page.PatientFile); });
        }
        Table(homeTable, new[] { ("Date", 200f), ("Patient", 260f), ("Game", 200f), ("Stage", 100f), ("Leg", 110f), ("Time", 150f), ("Best bend", 150f), ("Success", 320f) },
              rows, 44f, clicks, "No sessions yet. Start one from a patient's file.");
    }

    // ================= Patients =================

    InputField search;
    RectTransform patientTable;

    void BuildPatients(RectTransform page)
    {
        var top = SectionBox(page, "FIND A PATIENT", new Vector2(0, CH / 2f - 70f), new Vector2(CW, 140f));
        search = Field(top, new Vector2(-180f, -14f), 1050f, "Type a name to search", InputField.ContentType.Standard);
        search.onValueChanged.AddListener(_ => RefreshPatients());
        Button(top, Accounts ? "REFRESH FROM WEBSITE" : "+  NEW PATIENT", new Vector2(560f, -14f), new Vector2(300f, 62f), Accounts ? Off : Green, Accounts ? Ink : Color.white,
               () => { if (Accounts) Moalejii.RefreshPatients(m => { Say(m); if (current == Page.Patients) RefreshPatients(); }); else NewPatient(); }, 21);

        var list = SectionBox(page, "ALL PATIENTS  ·  click a row to open the patient file", new Vector2(0, -85f), new Vector2(CW, 715f));
        patientTable = Rect("Table", list, new Vector2(0, -20f), new Vector2(CW - 40f, 650f));
    }

    void RefreshPatients()
    {
        string q = (search.text ?? "").Trim().ToLowerInvariant();
        var patients = new List<PatientRecord>(PatientStore.All);
        patients.Sort((a, b) => string.CompareOrdinal(LastVisit(b) ?? "", LastVisit(a) ?? ""));
        var rows = new List<string[]>();
        var clicks = new List<UnityEngine.Events.UnityAction>();
        foreach (var p in patients)
        {
            if (q.Length > 0 && !p.name.ToLowerInvariant().Contains(q)) continue;
            int w = WeeksOf(p);
            rows.Add(new[]
            {
                p.name, p.age > 0 ? p.age.ToString() : "-", LegText(p.operatedLeg), Accounts ? Surgery(p) : Empty(p.surgeryType), w >= 0 ? T("week {0}", w) : "-",
                Accounts ? LastBend(p) : Empty(p.therapist), p.history.FindAll(Counts).Count.ToString(), ShortDate(LastVisit(p)), $"{BeachStages(p)} / {p.football.unlockedStage}",
            });
            var captured = p;
            clicks.Add(() => { SelectPatient(captured); Show(Page.PatientFile); });
        }
        Table(patientTable, new[] { ("Name", 250f), ("Age", 80f), ("Knee", 100f), ("Surgery", 240f), ("Since surgery", 170f),
                                    (Accounts ? "Last bend (website)" : "Therapist", 230f), ("Sessions", 120f), ("Last visit", 140f), ("Stages", 160f) },
              rows, 52f, clicks, PatientStore.All.Count == 0 ? NoPatients() : "No patient matches the search.");
    }

    // ================= Patient file =================

    Text fileName, fileDetails;
    Text[] fileKpis;
    RectTransform fileChart, fileTable;

    void BuildFile(RectTransform page)
    {
        var details = SectionBox(page, "PATIENT DETAILS", new Vector2(-CW / 4f - 5f, CH / 2f - 170f), new Vector2(CW / 2f - 10f, 340f));
        fileName = Lbl(details, "", new Vector2(0, 100f), new Vector2(CW / 2f - 60f, 50f), 38, Ink, true, TextAnchor.MiddleLeft);
        fileDetails = Lbl(details, "", new Vector2(0, -15f), new Vector2(CW / 2f - 60f, 190f), Accounts ? 20 : 22, Ink, false, TextAnchor.UpperLeft);
        fileDetails.supportRichText = true;
        fileDetails.lineSpacing = Accounts ? 1f : 1.15f;
        Button(details, Accounts ? "TRAINING SETTINGS" : "EDIT PROFILE", new Vector2(-170f, -135f), new Vector2(260f, 56f), Off, Ink, () => OpenForm(false), 22);
        Button(details, "START SESSION", new Vector2(110f, -135f), new Vector2(280f, 56f), Green, Color.white, () => Show(Page.Start), 24);

        var kpis = SectionBox(page, "KEY NUMBERS", new Vector2(CW / 4f + 5f, CH / 2f - 170f), new Vector2(CW / 2f - 10f, 340f));
        fileKpis = new Text[6];
        string[] labels = { "Sessions", "Training time", "Best knee bend", "Avg bend (last session)", "Beach: bend / straighten", "Football stage" };
        for (int i = 0; i < 6; i++)
        {
            float x = -245f + (i % 3) * 245f, y = 50f - (i / 3) * 135f;
            var k = Box("Kpi", kpis, new Vector2(x, y), new Vector2(230f, 120f), FieldCol, 0.6f).transform;
            Lbl(k, labels[i], new Vector2(0, 30f), new Vector2(218f, 30f), 16, Muted, false, TextAnchor.MiddleLeft);
            fileKpis[i] = Lbl(k, "", new Vector2(0, -14f), new Vector2(210f, 54f), 34, Ink, true, TextAnchor.MiddleLeft);
            fileKpis[i].supportRichText = true;
        }

        var chart = SectionBox(page, "KNEE BEND OVER TIME  ·  best angle per session", new Vector2(0, -25f), new Vector2(CW, 250f));
        fileChart = Rect("Chart", chart, new Vector2(0, -15f), new Vector2(CW - 60f, 200f));

        var last = SectionBox(page, "LAST SESSIONS", new Vector2(0, -CH / 2f + 145f), new Vector2(CW, 290f));
        fileTable = Rect("Table", last, new Vector2(0, -20f), new Vector2(CW - 40f, 230f));
    }

    void RefreshFile()
    {
        var p = selected;
        fileName.text = p.age > 0 ? $"{p.name}   <size=26><color={CMuted}>{T("Age {0}", p.age)}</color></size>" : p.name;
        fileName.supportRichText = true;
        int w = WeeksOf(p);
        string bmi = p.heightCm > 50f && p.weightKg > 0f ? $"   ·   BMI {p.weightKg / Mathf.Pow(p.heightCm / 100f, 2f):0.0}" : "";
        fileDetails.text = Accounts ? WebsiteDetails(p) :
            Line("Knee", $"{KneeText(p)}   ·   {Empty(p.surgeryType, T("not set"))}") +
            Line("Surgery", Empty(p.surgeryDate, T("not set")) + (w >= 0 ? "   ·   " + T("week {0} after surgery", w) : "")) +
            Line("Therapist", $"{Empty(p.therapist)}   ·   {Empty(p.phone)}") +
            Line("Height / weight", p.heightCm <= 0 && p.weightKg <= 0 ? T("not set")
                : $"{(p.heightCm > 0 ? $"{p.heightCm:0} cm" : "-")}   ·   {(p.weightKg > 0 ? $"{p.weightKg:0.#} kg" : "-")}{bmi}") +
            Line("Training", TrainingText(p)) + Line("Notes", Empty(p.notes));

        var h = p.history;
        var bends = Bends(p);
        float best = 0f, first = bends.Count > 0 ? bends[0].bestAngle : 0f;
        foreach (var e in bends) best = Mathf.Max(best, e.bestAngle);
        fileKpis[0].text = h.FindAll(Counts).Count.ToString();
        fileKpis[1].text = T("{0:0} min", Minutes(p));
        fileKpis[2].text = bends.Count == 0 ? "-" : $"{best:0}°" + (bends.Count > 1 && best > first + 0.5f ? $" <size=20><color={CGood}>+{best - first:0}°</color></size>" : "");
        fileKpis[3].text = bends.Count == 0 || bends[bends.Count - 1].avgAngle <= 0f ? "-" : $"{bends[bends.Count - 1].avgAngle:0}°";
        fileKpis[4].text = $"{BeachStages(p)} / {Stages.Count}";
        fileKpis[5].text = $"{p.football.unlockedStage} / {Stages.Count}";

        var beach = new List<float>();
        var foot = new List<float>();
        var other = new List<float>();
        var labels = new List<string>();
        foreach (var e in h)
        {
            beach.Add(e.game == "Beach" && Counts(e) && e.HasBend ? e.bestAngle : -1f);
            foot.Add(e.game == "Football" && Counts(e) && e.HasBend ? e.bestAngle : -1f);
            other.Add(e.game != "Beach" && e.game != "Football" && Counts(e) && e.HasBend ? e.bestAngle : -1f);
            labels.Add(ShortDate(e.date));
        }
        LineChart(fileChart, new[] { ("Beach waves", SeaLine, beach), ("Penalty practice", PitchLine, foot), ("Check-up / phone", OtherLine, other) }, labels, "°", 0f, -1f,
                  "No sessions yet. The chart fills in after the first session.");

        var rows = new List<string[]>();
        for (int i = h.Count - 1; i >= Mathf.Max(0, h.Count - 4); i--)
        {
            var e = h[i];
            rows.Add(new[] { DateTimeText(e.date), GameName(e.game), StageText(e), LegText(e.leg), Duration(e.durationSeconds),
                             $"{BendText(e)} / {(e.HasBend && e.avgAngle > 0 ? $"{e.avgAngle:0}°" : "-")}", SuccessText(e), Accounts ? SentText(e) : e.score.ToString() });
        }
        Table(fileTable, new[] { ("Date", 210f), ("Game", 220f), ("Stage", 100f), ("Leg", 100f), ("Time", 150f), ("Best / avg bend", 220f), ("Success", 240f), (Accounts ? "Upload" : "Score", 140f) },
              rows, 44f, null, "No sessions yet.");
        if (Accounts) RefreshFileFromWebsite();
    }

    // ================= New / edit patient =================

    Text formTitle, formNote, formSave;
    InputField fName, fAge, fPhone, fHeight, fWeight, fSurgery, fDate, fTherapist, fMax, fNotes;
    Image fLeft, fRight;
    string legChoice = "Right";
    bool formIsNew;

    void BuildForm(RectTransform page)
    {
        var title = Box("FormTitle", page, new Vector2(0, CH / 2f - 40f), new Vector2(CW, 80f), HeaderCol, 0.8f).transform;
        formTitle = Lbl(title, "NEW PATIENT", Vector2.zero, new Vector2(CW - 60f, 60f), 36, Color.white, true);

        // Two sections side by side (five rows each), like the therapist panel, then training below.
        float colW = CW / 2f - 10f, lx = -CW / 4f - 5f, rx = CW / 4f + 5f;
        var personal = SectionBox(page, "PERSONAL", new Vector2(lx, 142f), new Vector2(colW, 420f));
        fName = FormRow(personal, "Name", 130f, 420f, InputField.ContentType.Standard, "Patient's full name");
        fAge = FormRow(personal, "Age", 60f, 140f, InputField.ContentType.IntegerNumber, "-");
        fPhone = FormRow(personal, "Phone", -10f, 420f, InputField.ContentType.Standard, "Phone number");
        fHeight = FormRow(personal, "Height (cm)", -80f, 140f, InputField.ContentType.DecimalNumber, "-");
        fWeight = FormRow(personal, "Weight (kg)", -150f, 140f, InputField.ContentType.DecimalNumber, "-");

        var surgery = SectionBox(page, "SURGERY", new Vector2(rx, 142f), new Vector2(colW, 420f));
        Lbl(surgery, "Operated knee", new Vector2(-colW / 2f + 30f + 125f, 130f), new Vector2(250f, 50f), 26, Ink, false, TextAnchor.MiddleLeft);
        fLeft = Toggle(surgery, "Left", new Vector2(-colW / 2f + 300f + 75f, 130f), 150f, () => SetLeg("Left"));
        fRight = Toggle(surgery, "Right", new Vector2(-colW / 2f + 300f + 240f, 130f), 150f, () => SetLeg("Right"));
        fSurgery = FormRow(surgery, "Surgery type", 60f, 420f, InputField.ContentType.Standard, "ACL reconstruction, knee replacement...");
        fDate = FormRow(surgery, "Surgery date", -10f, 420f, InputField.ContentType.Standard, "2026-10-02  (year-month-day)");
        fTherapist = FormRow(surgery, "Therapist", -80f, 420f, InputField.ContentType.Standard, "Therapist's name");
        Lbl(surgery, "The weeks since surgery are worked out from the date.", new Vector2(0, -150f), new Vector2(colW - 60f, 30f), 19, Muted);

        var training = SectionBox(page, "TRAINING", new Vector2(0, -183f), new Vector2(CW, 200f));
        fMax = FormRow(training, "Comfortable max bend (°)", 25f, 140f, InputField.ContentType.DecimalNumber, "90", 380f);
        Lbl(training, "Safety limit (°)", new Vector2(-65f, 25f), new Vector2(220f, 50f), 26, Ink, false, TextAnchor.MiddleLeft);
        fLimit = Field(training, new Vector2(110f, 25f), 120f, "required", InputField.ContentType.DecimalNumber);
        Lbl(training, "Straightening goal (°)", new Vector2(345f, 25f), new Vector2(290f, 50f), 26, Ink, false, TextAnchor.MiddleLeft);
        fGoal = Field(training, new Vector2(570f, 25f), 120f, "0", InputField.ContentType.DecimalNumber);
        fNotes = FormRow(training, "Notes", -50f, 1080f, InputField.ContentType.Standard, "Pain, walker, precautions...", 380f);

        formNote = Lbl(page, "", new Vector2(0, -310f), new Vector2(CW, 34f), 24, Bad, true);
        Button(page, "CANCEL", new Vector2(-200f, -380f), new Vector2(240f, 70f), Off, Ink, () => Show(formIsNew ? Page.Patients : Page.PatientFile), 26);
        sprayButton = Button(page, "", new Vector2(-560f, -380f), new Vector2(340f, 70f), Off, Ink, () => SetSpray(!sprayChoice), 20);
        supportButton = Button(page, "", new Vector2(-560f, -308f), new Vector2(340f, 58f), Blue, Color.white, () => SetSupport(!supportChoice), 19);
        deleteButton = Button(page, "DELETE PATIENT", new Vector2(600f, -380f), new Vector2(260f, 70f), Off, Ink, DeletePatient, 22);
        formSave = Button(page, "CREATE PATIENT", new Vector2(110f, -380f), new Vector2(340f, 70f), Green, Color.white, SubmitForm, 28).GetComponentInChildren<Text>();
    }

    /// <summary>A caption on the left of a section and an input field after it.</summary>
    InputField FormRow(Transform section, string label, float y, float width, InputField.ContentType type, string placeholder, float labelW = 270f)
    {
        float left = -((RectTransform)section).sizeDelta.x / 2f + 30f;
        Lbl(section, label, new Vector2(left + labelW / 2f, y), new Vector2(labelW, 50f), 26, Ink, false, TextAnchor.MiddleLeft);
        return Field(section, new Vector2(left + labelW + width / 2f, y), width, placeholder, type);
    }

    void OpenForm(bool isNew)
    {
        if (!isNew && selected == null) { Show(Page.Patients); return; }
        if (Accounts) { OpenTraining(); return; }
        formIsNew = isNew;
        formTitle.text = isNew ? T("NEW PATIENT") : T("EDIT PROFILE") + "  ·  " + selected.name;
        formSave.text = T(isNew ? "CREATE PATIENT" : "SAVE CHANGES");
        formNote.text = "";
        var p = isNew ? null : selected;
        fName.text = p?.name ?? "";
        fAge.text = p != null && p.age > 0 ? p.age.ToString() : "";
        fPhone.text = p?.phone ?? "";
        fHeight.text = p != null && p.heightCm > 0 ? p.heightCm.ToString("0", CultureInfo.InvariantCulture) : "";
        fWeight.text = p != null && p.weightKg > 0 ? p.weightKg.ToString("0.#", CultureInfo.InvariantCulture) : "";
        fSurgery.text = p?.surgeryType ?? "";
        fDate.text = p?.surgeryDate ?? "";
        fTherapist.text = p != null ? p.therapist : PlayerPrefs.GetString(TherapistKey, "");
        fMax.text = p != null ? p.comfortableMaxAngle.ToString("0", CultureInfo.InvariantCulture) : "90";
        fNotes.text = p?.notes ?? "";
        // Never filled in by itself: the limit is the doctor's decision for this patient.
        fLimit.text = p != null && p.safetyLimit > 0f ? p.SafetyLimit.ToString("0", CultureInfo.InvariantCulture) : "";
        fGoal.text = (p != null ? p.extensionGoal : 0f).ToString("0", CultureInfo.InvariantCulture);
        deleteArmed = false;
        SetSpray(p != null && p.sprayAllowed);
        deleteButton.gameObject.SetActive(!isNew);
        SetLeg(p != null ? p.operatedLeg : "");
        SetSupport(p == null || !p.noSupport);
        Show(Page.Form);
        fName.Select();
        fName.ActivateInputField();
    }

    InputField fLimit, fGoal;
    Image sprayButton;
    bool sprayChoice;

    Image supportButton;
    bool supportChoice = true;

    void SetSupport(bool value)
    {
        supportChoice = value;
        supportButton.color = value ? Blue : Off;
        supportButton.GetComponentInChildren<Text>().color = value ? Color.white : Ink;
        supportButton.GetComponentInChildren<Text>().text = T(value ? "STANDS WITH A SUPPORT: YES" : "STANDS WITH A SUPPORT: NO");
    }

    void SetSpray(bool value)
    {
        sprayChoice = value;
        sprayButton.color = value ? Blue : Off;
        sprayButton.GetComponentInChildren<Text>().color = value ? Color.white : Ink;
        sprayButton.GetComponentInChildren<Text>().text = T(value ? "WATER SPRAY: ON (wound healed)" : "WATER SPRAY: OFF");
    }
    Image deleteButton;
    bool deleteArmed;

    // Two clicks: the first only asks.
    void DeletePatient()
    {
        if (!deleteArmed)
        {
            deleteArmed = true;
            formNote.text = T("Click DELETE again to remove {0} and all their history.", selected.name);
            return;
        }
        PatientStore.Delete(selected);
        if (SessionConfig.PatientId == selected.id) SessionConfig.PatientId = null;
        SelectPatient(null);
        Show(Page.Patients);
    }

    void SetLeg(string leg)
    {
        legChoice = leg;
        Paint(fLeft, leg == "Left");
        Paint(fRight, leg == "Right");
    }

    void SubmitForm()
    {
        float max = ParseF(fMax.text), height = ParseF(fHeight.text), weight = ParseF(fWeight.text);
        int.TryParse(fAge.text, out int age);
        float limit = ParseF(fLimit.text), goal = ParseF(fGoal.text);
        string error = string.IsNullOrWhiteSpace(fName.text) ? "Enter the patient's name."
                     : legChoice != "Left" && legChoice != "Right" ? "Choose the operated knee."
                     : limit < 40f || limit > 110f ? "Set this patient's safety limit, between 40° and 110°."
                     : goal < 0f || goal > 40f ? "Straightening goal must be between 0° and 40°."
                     : max < 20f || max > 140f ? "Comfortable max bend must be between 20° and 140°."
                     : age < 0 || age > 120 ? "Check the age."
                     : (height != 0f && (height < 50f || height > 250f)) ? "Height should be in centimetres (50–250)."
                     : (weight != 0f && (weight < 15f || weight > 300f)) ? "Weight should be in kilograms (15–300)."
                     : null;
        if (error != null)
        {
            formNote.text = T(error);
            UISound.Error();
            return;
        }
        var p = formIsNew ? PatientStore.Create(fName.text.Trim()) : selected;
        p.name = fName.text.Trim();
        p.age = age;
        p.phone = fPhone.text.Trim();
        p.heightCm = height;
        p.weightKg = weight;
        p.surgeryType = fSurgery.text.Trim();
        p.surgeryDate = fDate.text.Trim();
        p.therapist = fTherapist.text.Trim();
        p.comfortableMaxAngle = max;
        p.safetyLimit = limit;
        p.extensionGoal = goal;
        p.sprayAllowed = sprayChoice;
        p.noSupport = !supportChoice;
        p.notes = fNotes.text.Trim();
        p.operatedLeg = legChoice;
        PatientStore.Save();
        UISound.Confirm();
        SelectPatient(p);
        Show(Page.PatientFile);
    }

    // ================= Start session =================

    class Card
    {
        public TrainingGame game;
        public Image[] dots = new Image[Stages.Count];
        public Text[] labels = new Text[Stages.Count];
        public Outline[] rings = new Outline[Stages.Count];
        public Text stageName, stageInfo, stats, note;
        public int chosen = 1;
    }
    Card beachCard, footballCard;
    Image bendBtn, straightenBtn, alternateBtn;
    WaveGameManager.Movement movement = WaveGameManager.Movement.Bend;
    Text startTitle;

    void BuildStart(RectTransform page)
    {
        var title = Box("StartTitle", page, new Vector2(0, CH / 2f - 40f), new Vector2(CW, 80f), HeaderCol, 0.8f).transform;
        startTitle = Lbl(title, "", Vector2.zero, new Vector2(CW - 60f, 60f), 34, Color.white, true);
        beachCard = GameCard(page, TrainingGame.Beach, new Vector2(-CW / 4f - 5f, -45f));
        footballCard = GameCard(page, TrainingGame.Football, new Vector2(CW / 4f + 5f, -45f));
    }

    Card GameCard(RectTransform page, TrainingGame game, Vector2 pos)
    {
        using var _ = new DarkCard(); // the sea and the pitch are dark in both looks
        var c = new Card { game = game };
        bool beach = game == TrainingGame.Beach;
        var pal = UIStyle.For(beach ? UIStyle.Theme.Sea : UIStyle.Theme.Football);
        var size = new Vector2(CW / 2f - 24f, 760f);
        Box("Edge", page, pos, size + new Vector2(12f, 12f), pal.edge, 1f).raycastTarget = false;
        var card = Box(game + "Card", page, pos, size, pal.panel, 1f).transform;
        var head = Box("Header", card, new Vector2(0, size.y / 2f - 66f), new Vector2(size.x - 28f, 108f), pal.header, 0.8f).transform;
        Lbl(head, pal.title, new Vector2(0, 16f), new Vector2(size.x - 60f, 56f), 44, Color.white, true);
        Lbl(head, beach ? "Seated  ·  bend and straighten the knee to escape the waves" : "Standing  ·  wind up and kick into the lit target",
             new Vector2(0, -28f), new Vector2(size.x - 60f, 30f), 21, new Color(1f, 1f, 1f, 0.85f));

        var how = Box("How", card, new Vector2(0, 175f), new Vector2(size.x - 50f, 110f), Section, 0.6f).transform;
        Lbl(how, "HOW IT WORKS", new Vector2(-size.x / 2f + 145f, 38f), new Vector2(200f, 28f), 18, Gold, true, TextAnchor.MiddleLeft);
        Lbl(how, beach
                ? "A wave runs up the beach. Bend (or lift) the knee to the target and hold it until the water drains back. Trains knee flexion and extension while seated."
                : "A target lights up in the goal. Pull the heel back to the target, hold it, then straighten the leg fully to kick. Trains flexion, full extension and standing balance.",
             new Vector2(0, -14f), new Vector2(size.x - 90f, 76f), 17, Color.white, false, TextAnchor.UpperLeft);

        Lbl(card, "STAGE", new Vector2(0, 92f), new Vector2(300f, 28f), 18, Gold, true);
        Box("Path", card, new Vector2(0, 35f), new Vector2(520f, 8f), new Color(1f, 1f, 1f, 0.15f), 0.2f).raycastTarget = false;
        for (int i = 0; i < Stages.Count; i++)
        {
            int stage = i + 1;
            var dot = Box("Stage" + stage, card, new Vector2(-260f + i * 130f, 35f), new Vector2(84f, 84f), Locked, 2.5f);
            var b = dot.gameObject.AddComponent<UnityEngine.UI.Button>();
            b.targetGraphic = dot;
            Tint(b);
            b.onClick.AddListener(() => ChooseStage(c, stage));
            UISound.Attach(b, true);
            var ring = dot.gameObject.AddComponent<Outline>();
            ring.effectColor = Color.white;
            ring.effectDistance = new Vector2(5f, -5f);
            c.rings[i] = ring;
            c.dots[i] = dot;
            c.labels[i] = Lbl(dot.transform, stage.ToString(), Vector2.zero, new Vector2(84f, 84f), 38, Color.white, true);
        }
        c.stageName = Lbl(card, "", new Vector2(0, -38f), new Vector2(size.x - 60f, 46f), 34, Color.white, true);
        c.stageInfo = Lbl(card, "", new Vector2(0, -76f), new Vector2(size.x - 60f, 30f), 21, pal.soft);
        c.note = Lbl(card, "", new Vector2(0, -108f), new Vector2(size.x - 60f, 28f), 19, Gold);

        if (beach)
        {
            Lbl(card, "MOVEMENT", new Vector2(0, -145f), new Vector2(300f, 26f), 18, Gold, true);
            bendBtn = Toggle(card, "Bend", new Vector2(-210f, -188f), 200f, () => SetMovement(WaveGameManager.Movement.Bend));
            straightenBtn = Toggle(card, "Straighten", new Vector2(0f, -188f), 200f, () => SetMovement(WaveGameManager.Movement.Straighten));
            alternateBtn = Toggle(card, "Alternate", new Vector2(210f, -188f), 200f, () => SetMovement(WaveGameManager.Movement.Alternate));
            SetMovement(WaveGameManager.Movement.Bend);
        }
        else
            Lbl(card, "Wind-up targets are a share of the patient's comfortable max bend.\nKeyboard test: S = bend the knee, W = kick.",
                 new Vector2(0, -170f), new Vector2(size.x - 80f, 60f), 20, Muted);

        c.stats = Lbl(card, "", new Vector2(0, -240f), new Vector2(size.x - 60f, 30f), 20, Muted);
        Button(card, beach ? "START  BEACH WAVES" : "START  PENALTIES", new Vector2(0, -305f), new Vector2(520f, 80f), Green, Color.white, () => Launch(c), 34);
        if (beach)
            Lbl(card, "Opens the setup panel for this stage. Every value can still be changed there.",
                 new Vector2(0, -360f), new Vector2(size.x - 60f, 24f), 17, Muted);
        return c;
    }

    void RefreshStart()
    {
        startTitle.text = $"{selected.name}  ·  {KneeText(selected)}  ·  " + T("comfortable max {0:0}°", selected.comfortableMaxAngle);
        RefreshCard(beachCard);
        RefreshCard(footballCard);

        if (!checkUpBox)
        {
            var page = pages[Page.Start];
            checkUpBox = SectionBox(page, "THE DOCTOR WEARS THE HEADSET", new Vector2(0, -45f), new Vector2(CW, 760f));
            checkUpBox.GetComponent<Image>().color = CardCol;
            checkUpBox.GetComponent<Image>().raycastTarget = true;
            Lbl(checkUpBox, "AR check-up: you see the real room with the patient's live knee angle, a graph and a bone overlay.\nHold the right trigger to move the overlay onto the knee. The patient moves the leg; there is no game.\nEnd with STOP & SAVE or Esc. To play the games, press EXIT and choose PATIENT.",
                new Vector2(0, 130f), new Vector2(CW - 100f, 150f), 26, Ink);
            Lbl(checkUpBox, "WHAT DO YOU MEASURE?", new Vector2(0, 20f), new Vector2(600f, 30f), 22, Title, true);
            var options = new[] { (WaveGameManager.Movement.Bend, "Bend"), (WaveGameManager.Movement.Straighten, "Straightening"), (WaveGameManager.Movement.Alternate, "Both") };
            var pills = new Image[options.Length];
            void Choose(int index)
            {
                SessionConfig.CheckUpMeasures = options[index].Item1;
                for (int i = 0; i < pills.Length; i++) Paint(pills[i], i == index);
            }
            for (int i = 0; i < options.Length; i++)
            {
                int index = i;
                pills[i] = Toggle(checkUpBox, options[i].Item2, new Vector2(-250f + i * 250f, -35f), 230f, () => Choose(index));
            }
            Choose(System.Array.FindIndex(options, o => o.Item1 == SessionConfig.CheckUpMeasures));
            checkUpNote = Lbl(checkUpBox, "", new Vector2(0, -230f), new Vector2(CW - 100f, 40f), 24, Bad, true);
            Button(checkUpBox, "START  AR CHECK-UP", new Vector2(0, -150f), new Vector2(560f, 100f), Green, Color.white, () =>
            {
                if (NotReady(selected) is string problem) { checkUpNote.text = problem; UISound.Error(); return; }
                var p = selected;
                Confirmed(() => { UISound.Confirm(); SessionConfig.LaunchCheckUp(p); });
            }, 36);
        }
        checkUpBox.gameObject.SetActive(SessionConfig.DoctorWearsHeadset);
        checkUpBox.SetAsLastSibling();
    }

    void RefreshCard(Card c)
    {
        using var _ = new DarkCard();
        var prog = selected.Progress(c.game);
        int unlocked = Open(c);
        for (int i = 0; i < Stages.Count; i++)
        {
            int stage = i + 1;
            bool passed = stage < unlocked, open = stage <= unlocked;
            c.dots[i].color = passed ? Green : open ? Gold : Locked;
            c.labels[i].color = open ? (passed ? Color.white : new Color(0.15f, 0.1f, 0f)) : new Color(1f, 1f, 1f, 0.3f);
            c.rings[i].enabled = stage == c.chosen;
        }
        c.stageName.text = T(Stages.Name(c.chosen));
        c.stageInfo.text = StageInfo(c.game, c.chosen);
        c.stats.text = T("Sessions {0}   ·   best score {1}   ·   best success {2}%", prog.sessions, prog.bestScore, prog.bestPercent);
        c.note.text = unlocked < Stages.Count
            ? T("Pass Stage {0} with {1:0}% to unlock Stage {2}", unlocked, Stages.PassFraction * 100f, unlocked + 1)
            : T("All stages unlocked");
    }

    /// <summary>Highest open stage; on the beach, bending and straightening open theirs separately.</summary>
    int Open(Card c) => c.game == TrainingGame.Beach ? selected.beach.Unlocked(movement) : selected.football.unlockedStage;

    void ChooseStage(Card c, int stage)
    {
        if (stage > Open(c))
        {
            UISound.Error();
            c.note.text = T("Stage {0} is locked: pass Stage {1} with {2:0}% first", stage, stage - 1, Stages.PassFraction * 100f);
            return;
        }
        c.chosen = stage;
        RefreshCard(c);
    }

    void SetMovement(WaveGameManager.Movement m)
    {
        movement = m;
        using (new DarkCard())
        {
            Paint(bendBtn, m == WaveGameManager.Movement.Bend);
            Paint(straightenBtn, m == WaveGameManager.Movement.Straighten);
            Paint(alternateBtn, m == WaveGameManager.Movement.Alternate);
        }
        if (selected == null || beachCard == null) return;
        beachCard.chosen = Open(beachCard);
        RefreshCard(beachCard);
    }

    void Launch(Card c)
    {
        if (NotReady(selected) is string problem) { c.note.text = problem; UISound.Error(); return; }
        var p = selected;
        Confirmed(() => { UISound.Confirm(); SessionConfig.Launch(p, c.game, c.chosen, movement); });
    }

    // ================= Progress =================

    Text[] progressKpis;
    RectTransform angleChart, scoreChart, legChart;
    Text legNote;

    void BuildProgress(RectTransform page)
    {
        progressKpis = KpiRow(page, CH / 2f - 60f, new[] { "First session best bend", "Best bend so far", "Improvement", "Success: first → latest" });
        var a = SectionBox(page, "KNEE BEND AND STRAIGHTENING OVER TIME  ·  straightest: closer to 0° is better", new Vector2(0, 100f), new Vector2(CW, 380f));
        angleChart = Rect("Chart", a, new Vector2(0, -15f), new Vector2(CW - 60f, 320f));
        var s = SectionBox(page, "SCORE OVER TIME", new Vector2(-CW / 4f - 5f, -268f), new Vector2(CW / 2f - 10f, 345f));
        scoreChart = Rect("Chart", s, new Vector2(0, -15f), new Vector2(CW / 2f - 60f, 285f));
        var l = SectionBox(page, "LEFT VS RIGHT LEG  ·  best bend", new Vector2(CW / 4f + 5f, -268f), new Vector2(CW / 2f - 10f, 345f));
        legChart = Rect("Chart", l, new Vector2(0, 0f), new Vector2(CW / 2f - 60f, 250f));
        legNote = Lbl(l, "", new Vector2(0, -152f), new Vector2(CW / 2f - 60f, 26f), 17, Muted);
    }

    void RefreshProgress()
    {
        var h = selected.history;
        var labels = new List<string>();
        var beachA = new List<float>(); var footA = new List<float>();
        var otherA = new List<float>();
        var beachS = new List<float>(); var footS = new List<float>();
        var left = new List<float>(); var right = new List<float>();
        foreach (var e in h)
        {
            labels.Add(ShortDate(e.date));
            bool b = e.game == "Beach";
            bool counts = Counts(e), bend = counts && e.HasBend, foot = e.game == "Football";
            beachA.Add(b && bend ? e.bestAngle : -1f); footA.Add(foot && bend ? e.bestAngle : -1f); otherA.Add(!b && !foot && bend ? e.bestAngle : -1f);
            beachS.Add(b && counts ? e.score : -1f); footS.Add(foot && counts ? e.score : -1f);
            float l = counts ? e.bestLeft : 0f, r = counts ? e.bestRight : 0f;
            if (l <= 0f && r <= 0f && bend) { string leg = string.IsNullOrEmpty(e.leg) ? selected.operatedLeg : e.leg; if (leg == "Left") l = e.bestAngle; else if (leg == "Right") r = e.bestAngle; } // older records
            left.Add(l > 0f ? l : -1f); right.Add(r > 0f ? r : -1f);
        }
        var straight = new List<float>();
        foreach (var e in h) straight.Add(Counts(e) && e.hasExtension ? e.bestExtension : -1f);
        LineChart(angleChart, new[] { ("Beach bend", SeaLine, beachA), ("Penalty bend", PitchLine, footA), ("Check-up / phone", OtherLine, otherA), ("Straightest", Gold, straight) }, labels, "°", 0f, -1f, "No sessions yet.");
        LineChart(scoreChart, new[] { ("Beach waves", SeaLine, beachS), ("Penalty practice", PitchLine, footS) }, labels, "", 0f, -1f, "No sessions yet.");
        LineChart(legChart, new[] { ("Left leg", Gold, left), ("Right leg", Bad, right) }, labels, "°", 0f, -1f, "No sessions yet.");
        legNote.text = T(selected.operatedLeg != "Left" && selected.operatedLeg != "Right" ? "treated leg not chosen" : selected.IsLeftLeg ? "Treated: left knee. Train 'Both' in Beach Waves to compare with the healthy leg."
                                            : "Treated: right knee. Train 'Both' in Beach Waves to compare with the healthy leg.");

        var bends = Bends(selected);
        if (bends.Count == 0)
        {
            foreach (var k in progressKpis) k.text = "-";
            return;
        }
        float first = bends[0].bestAngle, best = 0f;
        foreach (var e in bends) best = Mathf.Max(best, e.bestAngle);
        progressKpis[0].text = $"{first:0}°";
        progressKpis[1].text = $"{best:0}°";
        progressKpis[2].text = best > first + 0.5f ? $"<color={CGood}>+{best - first:0}°</color>" : "0°";
        var games = bends.FindAll(e => e.HasPercent); // a check-up or a phone reading has no success
        progressKpis[3].text = games.Count == 0 ? "-" : $"{games[0].percent}% → {games[games.Count - 1].percent}%";
    }

    // ================= Session log =================

    Text logTitle;
    RectTransform logTable;

    void BuildLog(RectTransform page)
    {
        var title = Box("LogTitle", page, new Vector2(0, CH / 2f - 40f), new Vector2(CW, 80f), HeaderCol, 0.8f).transform;
        logTitle = Lbl(title, "", new Vector2(-240f, 0f), new Vector2(CW - 540f, 70f), 28, Color.white, true, TextAnchor.MiddleLeft);
        Button(title, "REPORT", new Vector2(CW / 2f - 370f, 0f), new Vector2(220f, 56f), Off, Ink, PrintReport, 22);
        Button(title, "EXPORT CSV", new Vector2(CW / 2f - 130f, 0f), new Vector2(220f, 56f), Green, Color.white, ExportSessions, 22);
        var sec = SectionBox(page, "EVERY SESSION  ·  click a row for pain and notes  ·  newest first", new Vector2(0, -50f), new Vector2(CW, 780f));
        logTable = Rect("Table", sec, new Vector2(0, -20f), new Vector2(CW - 40f, 715f));
    }

    void RefreshLog()
    {
        var h = selected.history;
        logTitle.text = selected.name + "  ·  " + T("sessions: {0}  ·  {1:0} min in total", h.FindAll(Counts).Count, Minutes(selected));
        var rows = new List<string[]>();
        var clicks = new List<UnityEngine.Events.UnityAction>();
        CloseSession();
        for (int i = h.Count - 1; i >= 0; i--)
        {
            var e = h[i];
            rows.Add(new[]
            {
                DateTimeText(e.date), GameName(e.game), StageText(e), LegText(e.leg), Duration(e.durationSeconds),
                BendText(e), e.HasBend && e.avgAngle > 0 ? $"{e.avgAngle:0}°" : "-", SuccessText(e), Accounts ? SentText(e) : e.score.ToString(),
                e.safetyAlerts > 0 ? $"<color={CBad}>{e.safetyAlerts}</color>" : "0",
                e.hasExtension ? $"{e.bestExtension:0}°" : "-", e.hasPain ? $"{e.pain}/10" : "-",
            });
            var entry = e;
            clicks.Add(() => { if (Accounts) OpenDetails(entry); else OpenSession(entry); });
        }
        Table(logTable, new[] { ("Date", 200f), ("Game", 180f), ("Stage", 112f), ("Leg", 90f), ("Time", 135f), ("Best bend", 130f),
                                ("Avg bend", 120f), ("Success", 250f), (Accounts ? "Upload" : "Score", 150f), ("Safety alerts", 130f),
                                ("Straight", 130f), ("Pain", 90f) },
              rows, 44f, clicks, "No sessions yet.");
    }

    /// <summary>The selected patient's sessions as a spreadsheet file in Documents/KneeRehabReports.</summary>
    void ExportSessions()
    {
        if (selected == null) return;
        var c = CultureInfo.InvariantCulture;
        string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("patient_id,date_utc,game,stage,leg,duration_s,done,planned,stopped_early,eased,success_percent,score," +
                      "best_bend_deg,avg_bend_deg,straightest_deg,safety_alerts,balance_pauses,pain_0_10,settings,note,source,measured,treated_leg,cancelled_because");
        foreach (var e in selected.history)
            sb.AppendLine(string.Join(",", selected.id, e.date, e.game, e.stage.ToString(c), e.leg, e.durationSeconds.ToString("0", c),
                e.done.ToString(c), e.planned.ToString(c), e.stoppedEarly ? "1" : "0", e.easier ? "1" : "0", e.HasPercent ? e.percent.ToString(c) : "",
                e.score.ToString(c), e.HasBend ? e.bestAngle.ToString("0.0", c) : "", e.HasBend && e.avgAngle > 0f ? e.avgAngle.ToString("0.0", c) : "",
                e.hasExtension ? e.bestExtension.ToString("0.0", c) : "", e.safetyAlerts.ToString(c), e.balancePauses.ToString(c),
                e.hasPain ? e.pain.ToString(c) : "", Q(e.settings), Q(e.note),
                e.version > 0 ? e.origin : "unknown", e.version > 0 ? e.measured.ToString(c) : "", e.treatedLeg, Q(e.voidReason)));
        try
        {
            string folder = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "KneeRehabReports");
            System.IO.Directory.CreateDirectory(folder);
            string file = System.IO.Path.Combine(folder, $"sessions_{selected.id}_{System.DateTime.Now:yyyyMMdd_HHmmss}.csv");
            System.IO.File.WriteAllText(file, sb.ToString(), new System.Text.UTF8Encoding(true));
            logTitle.text = SavedAt(file);
            Debug.Log("[Export] " + file);
            UISound.Confirm();
        }
        catch (System.Exception ex)
        {
            logTitle.text = T("Could not save the file: {0}", ex.Message);
            UISound.Error();
        }
    }

    /// <summary>A one-page summary opened in the browser, for printing or saving as PDF.</summary>
    void PrintReport()
    {
        if (selected == null) return;
        var p = selected;
        string H(string s) => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        var sb = new System.Text.StringBuilder();
        sb.Append($"<!doctype html><html dir='{(Words.Arabic ? "rtl" : "ltr")}'><meta charset='utf-8'><title>{T("Knee rehab report")}</title>");
        sb.Append("<style>body{font-family:Segoe UI,Arial;margin:24px}table{border-collapse:collapse;width:100%;font-size:13px}")
          .Append("td,th{border:1px solid #999;padding:4px 8px;text-align:start}</style>");
        sb.Append($"<h1>{H(p.name)}</h1><p>{H(KneeText(p))} &middot; {H(Accounts ? Surgery(p) : Empty(p.surgeryType))} &middot; {T("Surgery")} {H(Empty(SurgeryDate(p)))}");
        if (WeeksOf(p) >= 0) sb.Append($" ({T("week {0} after surgery", WeeksOf(p))})");
        sb.Append($"<br>{T("Therapist")}: {H(Empty(Accounts ? Moalejii.DoctorName : p.therapist))} &middot; {H(TrainingText(p))}</p>");
        sb.Append("<table><tr>");
        foreach (var c in new[] { "Date", "Game", "Stage", "Done", "Success", "Best bend", "Straight", "Safety alerts", "Pain", "Note" }) sb.Append($"<th>{T(c)}</th>");
        sb.Append("</tr>");
        foreach (var e in p.history)
            sb.Append($"<tr><td>{DateTimeText(e.date)}</td><td>{GameName(e.game)}</td><td>{e.stage}</td>")
              .Append($"<td>{(e.planned > 0 ? $"{e.done}/{e.planned}" : "-")}{(e.stoppedEarly ? " " + T("stopped") : "")}</td>")
              .Append($"<td>{(e.Voided ? T("cancelled") + ": " + H(e.voidReason) : $"{PercentText(e)}{(e.easier ? " " + T("eased") : "")}{(e.Simulated ? " " + T("simulator, practice") : "")}")}</td><td>{BendText(e)}</td>")
              .Append($"<td>{(e.hasExtension ? $"{e.bestExtension:0}&deg;" : "-")}</td><td>{e.safetyAlerts}</td>")
              .Append($"<td>{(e.hasPain ? e.pain.ToString() : "-")}</td><td>{H(e.note)}</td></tr>");
        sb.Append("</table><p>" + T("Angles are camera estimates, not goniometer measurements.") + "</p>");
        try
        {
            string folder = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "KneeRehabReports");
            System.IO.Directory.CreateDirectory(folder);
            string file = System.IO.Path.Combine(folder, $"report_{p.id}_{System.DateTime.Now:yyyyMMdd_HHmmss}.html");
            System.IO.File.WriteAllText(file, sb.ToString(), new System.Text.UTF8Encoding(true));
            logTitle.text = SavedAt(file);
            Application.OpenURL(new System.Uri(file).AbsoluteUri);
            UISound.Confirm();
        }
        catch (System.Exception ex)
        {
            logTitle.text = T("Could not save the file: {0}", ex.Message);
            UISound.Error();
        }
    }

    // ---------------- One session: pain, note, delete ----------------

    RectTransform sessionEditor;
    InputField noteField;
    SessionEntry editing;
    readonly Image[] painButtons = new Image[11];
    Text editorInfo;
    int painChoice = -1;
    bool removeArmed;

    void OpenSession(SessionEntry e)
    {
        if (!sessionEditor) BuildSessionEditor();
        editing = e;
        removeArmed = false;
        painChoice = e.hasPain ? e.pain : -1;
        PaintPain();
        noteField.text = e.note ?? "";
        DrawAngles(e);
        editorInfo.text = $"{DateTimeText(e.date)}  ·  {GameName(e.game)}  ·  {StageText(e)}  ·  {SourceText(e)}\n" +
                          (e.Voided ? T("CANCELLED: {0}", e.voidReason) : e.settings);
        sessionEditor.gameObject.SetActive(true);
        sessionEditor.SetAsLastSibling();
    }

    void CloseSession()
    {
        if (sessionEditor) sessionEditor.gameObject.SetActive(false);
    }

    RawImage angleGraph;
    Text graphInfo;
    Texture2D angleTexture;

    /// <summary>The whole session's knee angle (blue) and target (yellow), 0 to 140 degrees.</summary>
    void DrawAngles(SessionEntry e, List<string[]> curve = null)
    {
        const int W = 1000, H = 200;
        if (!angleTexture) angleTexture = new Texture2D(W, H, TextureFormat.RGBA32, false);
        var pixels = new Color32[W * H];
        var back = new Color32(2, 15, 31, 255);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = back;
        for (int d = 0; d <= 120; d += 30) // grid every 30 degrees
        {
            int y = Mathf.RoundToInt(d / 140f * (H - 1));
            for (int x = 0; x < W; x += 3) pixels[y * W + x] = new Color32(70, 90, 115, 255);
        }

        var rows = new List<string[]>();
        if (curve != null) rows = curve; else foreach (var line in Recordings.Read(e.angleFile)) rows.Add(line.Split(','));

        bool camera = false;
        float low = float.MaxValue, high = float.MinValue;
        int count = rows.Count - 1;
        for (int i = 0; i < count; i++)
        {
            var r = rows[i + 1];
            if (r.Length < 4) continue;
            int x = count <= 1 ? 0 : Mathf.RoundToInt((float)i / (count - 1) * (W - 1));
            camera |= r[3] == "1";
            if (r[2].Length > 0) Dot(pixels, W, H, x, ParseF(r[2]), new Color32(255, 217, 64, 255));
            if (r[1].Length == 0) continue;
            float angle = ParseF(r[1]);
            low = Mathf.Min(low, angle);
            high = Mathf.Max(high, angle);
            Dot(pixels, W, H, x, angle, new Color32(90, 210, 255, 255));
        }
        angleTexture.SetPixels32(pixels);
        angleTexture.Apply(false);
        angleGraph.texture = angleTexture;
        graphInfo.text = high < low ? T("No angle recording for this session.")
            : T("knee angle {0:0}° to {1:0}°  ·  {2}  ·  lines every 30°  ·  yellow = target", low, high, Duration(ParseF(rows[rows.Count - 1][0]))) +
              (camera ? "" : "  ·  " + T("SIMULATOR, not the camera"));
    }

    static void Dot(Color32[] pixels, int w, int h, int x, float degrees, Color32 colour)
    {
        int y = Mathf.Clamp(Mathf.RoundToInt(degrees / 140f * (h - 1)), 0, h - 2);
        for (int dx = 0; dx < 2 && x + dx < w; dx++)
        {
            pixels[y * w + x + dx] = colour;
            pixels[(y + 1) * w + x + dx] = colour;
        }
    }

    void PaintPain()
    {
        for (int i = 0; i < painButtons.Length; i++) Paint(painButtons[i], i == painChoice);
    }

    void BuildSessionEditor()
    {
        sessionEditor = SectionBox(pages[Page.Log], "SESSION  ·  knee angle, pain and note", new Vector2(0, -40f), new Vector2(1100f, 720f));
        sessionEditor.GetComponent<Image>().color = CardCol;
        sessionEditor.GetComponent<Image>().raycastTarget = true; // block the table behind
        editorInfo = Lbl(sessionEditor, "", new Vector2(0, 270f), new Vector2(1040f, 80f), 22, Ink);
        var graph = new GameObject("AngleGraph", typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
        graph.transform.SetParent(sessionEditor, false);
        graph.rectTransform.anchoredPosition = new Vector2(0, 115f);
        graph.rectTransform.sizeDelta = new Vector2(1000f, 200f);
        angleGraph = graph;
        graphInfo = Lbl(sessionEditor, "", new Vector2(0, -2f), new Vector2(1000f, 26f), 18, Muted);
        Lbl(sessionEditor, "Pain (0 = none, 10 = worst)", new Vector2(0, -45f), new Vector2(600f, 30f), 22, Title);
        for (int i = 0; i <= 10; i++)
        {
            int value = i;
            painButtons[i] = Toggle(sessionEditor, i.ToString(), new Vector2(-440f + i * 88f, -95f), 78f, () => { painChoice = value; PaintPain(); });
        }
        noteField = Field(sessionEditor, new Vector2(0, -180f), 1000f, "Therapist's note", InputField.ContentType.Standard);
        Button(sessionEditor, "SAVE", new Vector2(300f, -285f), new Vector2(240f, 66f), Green, Color.white, () =>
        {
            if (removeArmed || editing.Voided) return;
            editing.hasPain = painChoice >= 0;
            editing.pain = Mathf.Max(0, painChoice);
            editing.note = noteField.text.Trim();
            PatientStore.Save();
            CloudSync.Push(selected);
            UISound.Confirm();
            RefreshLog();
        }, 26);
        Button(sessionEditor, "CLOSE", new Vector2(0f, -285f), new Vector2(240f, 66f), Off, Ink, CloseSession, 26);
        Button(sessionEditor, "CANCEL SESSION", new Vector2(-320f, -285f), new Vector2(280f, 66f), Off, Ink, () =>
        {
            // A measurement is never erased: it stays visible, crossed out of every total, with the reason.
            if (editing.Voided) return;
            if (!removeArmed)
            {
                removeArmed = true;
                noteField.text = "";
                editorInfo.text = T("Why is this session wrong? Write the reason in the note line, then click CANCEL SESSION again.");
                return;
            }
            string reason = noteField.text.Trim();
            if (reason.Length < 3) { editorInfo.text = T("Write the reason first."); UISound.Error(); return; }
            selected.VoidSession(editing, reason);
            CloudSync.Push(selected);
            PatientStore.Save();
            RefreshLog();
        }, 22);
    }

    // ================= Settings =================

    InputField therapistField;
    Text settingsInfo;

    void BuildSettings(RectTransform page)
    {
        if (Accounts) { BuildAccountSettings(page); return; }
        var t = SectionBox(page, "THERAPIST", new Vector2(0, CH / 2f - 90f), new Vector2(CW, 180f));
        therapistField = FormRow(t, "Your name (shown in the header)", -10f, 500f, InputField.ContentType.Standard, "Therapist name", 420f);
        Button(t, "SAVE", new Vector2(560f, -10f), new Vector2(200f, 62f), Green, Color.white, () =>
        {
            PlayerPrefs.SetString(TherapistKey, therapistField.text.Trim());
            PlayerPrefs.Save();
            UISound.Confirm();
            RefreshHeader();
        }, 26);

        BuildRules(page);

        var data = SectionBox(page, "DATA", new Vector2(0, -CH / 2f + 90f), new Vector2(CW, 180f));
        settingsInfo = Lbl(data, "", new Vector2(-250f, -15f), new Vector2(CW - 560f, 110f), 21, Ink, false, TextAnchor.UpperLeft);
        Lbl(data, "Dashboard PIN (empty = none)", new Vector2(530f, 45f), new Vector2(400f, 30f), 19, Title);
        newPin = Field(data, new Vector2(450f, 0f), 220f, "new PIN", InputField.ContentType.Pin);
        Button(data, "SET", new Vector2(660f, 0f), new Vector2(140f, 54f), Green, Color.white, SavePin, 22);
        pinState = Lbl(data, "", new Vector2(530f, -45f), new Vector2(440f, 30f), 17, Muted);
    }

    void BuildRules(RectTransform page)
    {
        var rules = SectionBox(page, "TRAINING RULES", new Vector2(0, -55f), new Vector2(CW, 390f));
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(T("Each game has {0} stages. A new patient starts at Stage 1.", Stages.Count));
        sb.AppendLine(T("A stage is passed with at least {0:0}% of the treated leg's waves or goals, measured by the camera ({1:0}% of them at least) and with no safety alert.", Stages.PassFraction * 100f, SafetyRules.MinMeasured * 100f));
        sb.AppendLine(T("Knee-bend targets are a share of each patient's comfortable max bend and stay {0:0}° below the patient's safety limit. Bending and straightening open their stages separately.", SafetyRules.LimitMargin));
        sb.AppendLine();
        for (int s = 1; s <= Stages.Count; s++)
            sb.AppendLine($"<color={CTitle}>{T(Stages.Name(s))}</color>    {T("Beach")}: {StageInfo(TrainingGame.Beach, s)}     {T("Football")}: {StageInfo(TrainingGame.Football, s)}");
        var r = Lbl(rules, sb.ToString(), new Vector2(0, -30f), new Vector2(CW - 60f, 330f), 20, Ink, false, TextAnchor.UpperLeft);
        r.supportRichText = true;
    }

    void RefreshSettings()
    {
        if (Accounts) { RefreshAccountSettings(); return; }
        therapistField.text = PlayerPrefs.GetString(TherapistKey, "");
        int sessions = 0;
        foreach (var p in PatientStore.All) sessions += p.history.Count;
        settingsInfo.text = T("Patient records are saved on this computer in:") + "\n" + System.IO.Path.Combine(DataFolder.Path, "patients.json") + "\n" +
                            T("Patients: {0}  ·  sessions: {1}.  Each game also writes a detailed CSV log per session.", PatientStore.All.Count, sessions);
    }

    // ================= Charts and tables =================

    /// <summary>
    /// Line chart: one line per series, points at each session (values below 0 are "not in this series" and skipped;
    /// the line joins the remaining points). Grid with axis labels, legend at the top right.
    /// </summary>
    void LineChart(RectTransform area, (string name, Color color, List<float> values)[] series, List<string> xLabels,
                   string unit, float yMin, float yMax, string emptyText)
    {
        Clear(area);
        using var _ = new LeftToRight(); // time always runs from left to right
        float w = area.sizeDelta.x, h = area.sizeDelta.y;
        float left = -w / 2f + 60f, right = w / 2f - 20f, bottom = -h / 2f + 34f, top = h / 2f - 30f;

        bool any = false;
        float max = 0f;
        foreach (var s in series) foreach (var v in s.values) if (v >= 0f) { any = true; max = Mathf.Max(max, v); }
        if (yMax <= yMin) yMax = Nice(Mathf.Max(max * 1.1f, unit == "°" ? 40f : 100f));

        for (int i = 0; i <= 4; i++)
        {
            float v = Mathf.Lerp(yMin, yMax, i / 4f), y = Mathf.Lerp(bottom, top, i / 4f);
            Box("Grid", area, new Vector2((left + right) / 2f, y), new Vector2(right - left, 2f), Soft, 0f).raycastTarget = false;
            Lbl(area, $"{v:0}{unit}", new Vector2(left - 34f, y), new Vector2(64f, 22f), 16, Muted, false, TextAnchor.MiddleRight);
        }

        // Legend
        float lx = right;
        for (int s = series.Length - 1; s >= 0; s--)
        {
            Lbl(area, series[s].name, new Vector2(lx - 90f, top + 18f), new Vector2(180f, 24f), 17, Ink, false, TextAnchor.MiddleLeft);
            Box("Key", area, new Vector2(lx - 196f, top + 18f), new Vector2(24f, 6f), series[s].color, 0.2f).raycastTarget = false;
            lx -= 230f;
        }

        if (!any)
        {
            Lbl(area, emptyText, new Vector2((left + right) / 2f, Mathf.Lerp(bottom, top, 0.62f)), new Vector2(right - left, 40f), 24, Muted);
            return;
        }

        int n = xLabels.Count;
        float X(int i) => n <= 1 ? (left + right) / 2f : Mathf.Lerp(left + 20f, right - 20f, (float)i / (n - 1));
        float Y(float v) => Mathf.Lerp(bottom, top, Mathf.InverseLerp(yMin, yMax, v));

        int step = Mathf.Max(1, Mathf.CeilToInt(n / 10f));
        for (int i = 0; i < n; i += step)
            Lbl(area, xLabels[i], new Vector2(X(i), bottom - 18f), new Vector2(90f, 22f), 15, Muted);

        foreach (var s in series)
        {
            Vector2? prev = null;
            for (int i = 0; i < s.values.Count; i++)
            {
                if (s.values[i] < 0f) continue;
                var pt = new Vector2(X(i), Y(s.values[i]));
                if (prev.HasValue) Segment(area, prev.Value, pt, s.color);
                prev = pt;
            }
            for (int i = 0; i < s.values.Count; i++)
            {
                if (s.values[i] < 0f) continue;
                var pt = new Vector2(X(i), Y(s.values[i]));
                Box("Dot", area, pt, new Vector2(14f, 14f), s.color, 2f).raycastTarget = false;
                if (n <= 14) Lbl(area, $"{s.values[i]:0}", pt + new Vector2(0, 17f), new Vector2(60f, 20f), 14, Ink);
            }
        }
    }

    static float Nice(float v)
    {
        // Maximums that split into 4 round steps.
        float[] steps = { 20, 40, 80, 120, 160, 200, 400, 800, 1200, 1600, 2000, 4000, 8000, 12000, 20000 };
        foreach (var s in steps) if (v <= s) return s;
        return Mathf.Ceil(v / 1000f) * 1000f;
    }

    static void Segment(RectTransform area, Vector2 a, Vector2 b, Color color)
    {
        var d = b - a;
        var img = UIStyle.Box("Line", area, (a + b) / 2f, new Vector2(d.magnitude, 4f), color, 0f);
        img.rectTransform.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
    }

    /// <summary>Header row plus striped rows (scrolls when there are many). Rows are clickable when actions are given.</summary>
    void Table(RectTransform area, (string title, float width)[] cols, List<string[]> rows, float rowH,
               List<UnityEngine.Events.UnityAction> onClick, string emptyText)
    {
        Clear(area);
        float w = area.sizeDelta.x, h = area.sizeDelta.y;
        float total = 0f;
        foreach (var c in cols) total += c.width;
        float scale = (w - 20f) / total;

        var head = Box("Head", area, new Vector2(0, h / 2f - 22f), new Vector2(w, 44f), FieldCol, 0.5f).transform;
        float x = -w / 2f + 18f;
        foreach (var c in cols)
        {
            Lbl(head, T(c.title).ToUpperInvariant(), new Vector2(x + c.width * scale / 2f, 0), new Vector2(c.width * scale - 8f, 40f), 17, Title, true, TextAnchor.MiddleLeft);
            x += c.width * scale;
        }

        var view = Box("Rows", area, new Vector2(0, -24f), new Vector2(w, h - 48f), new Color(0, 0, 0, 0.001f), 0f).rectTransform;
        view.gameObject.AddComponent<RectMask2D>();
        float contentH = Mathf.Max(rows.Count * (rowH + 4f) + 4f, 1f);
        var content = Rect("Content", view, Vector2.zero, new Vector2(w, contentH));
        content.anchorMin = content.anchorMax = content.pivot = new Vector2(0.5f, 1f);
        content.anchoredPosition = Vector2.zero;
        // Scroll only when the rows don't fit (a short list would otherwise be pushed down).
        if (contentH > h - 48f)
        {
            var scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30f;
        }

        if (rows.Count == 0)
        {
            Lbl(view, emptyText, new Vector2(0, 0), new Vector2(w - 40f, 40f), 22, Muted);
            return;
        }
        for (int r = 0; r < rows.Count; r++)
        {
            var row = Box("Row", content, new Vector2(0, contentH / 2f - r * (rowH + 4f) - rowH / 2f - 4f), new Vector2(w, rowH), r % 2 == 0 ? Row : Section, 0.4f);
            if (onClick != null)
            {
                var b = row.gameObject.AddComponent<UnityEngine.UI.Button>();
                b.targetGraphic = row;
                Tint(b);
                b.onClick.AddListener(onClick[r]);
                UISound.Attach(b);
            }
            x = -w / 2f + 18f;
            for (int c = 0; c < cols.Length && c < rows[r].Length; c++)
            {
                var t = Lbl(row.transform, rows[r][c], new Vector2(x + cols[c].width * scale / 2f, 0), new Vector2(cols[c].width * scale - 8f, rowH), 20,
                             Ink, c == 0 && onClick != null, TextAnchor.MiddleLeft);
                t.supportRichText = true;
                t.horizontalOverflow = HorizontalWrapMode.Wrap;
                t.verticalOverflow = VerticalWrapMode.Truncate;
                x += cols[c].width * scale;
            }
        }
    }

    Text[] KpiRow(RectTransform page, float y, string[] labels)
    {
        var values = new Text[labels.Length];
        float w = (CW - 20f * (labels.Length - 1)) / labels.Length;
        for (int i = 0; i < labels.Length; i++)
        {
            float x = -CW / 2f + w / 2f + i * (w + 20f);
            Box("KpiEdge", page, new Vector2(x, y), new Vector2(w + 6f, 126f), new Color(Edge.r, Edge.g, Edge.b, 0.5f), 0.8f).raycastTarget = false;
            var k = Box("Kpi", page, new Vector2(x, y), new Vector2(w, 120f), Section, 0.8f).transform;
            Lbl(k, T(labels[i]).ToUpperInvariant(), new Vector2(0, 32f), new Vector2(w - 30f, 28f), 17, Title, true, TextAnchor.MiddleLeft);
            values[i] = Lbl(k, "-", new Vector2(0, -14f), new Vector2(w - 30f, 56f), 40, Ink, true, TextAnchor.MiddleLeft);
            values[i].supportRichText = true;
        }
        return values;
    }

    // ================= Small helpers =================

    static void Clear(RectTransform t)
    {
        for (int i = t.childCount - 1; i >= 0; i--) Destroy(t.GetChild(i).gameObject);
    }

    static float ParseF(string s)
    {
        float.TryParse((s ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float v);
        return v;
    }

    static string Empty(string s, string fallback = "-") => string.IsNullOrWhiteSpace(s) ? fallback : s;
    static string Short(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + ".";
    static string GameName(string g) => T(g == "Beach" ? "Beach waves" : g == "Football" ? "Penalty practice" : g == "CheckUp" ? "AR check-up" : g == "Phone" ? "Phone" : g);

    /// <summary>Sessions that count: not cancelled and not practice with the simulator.</summary>
    static bool Counts(SessionEntry e) => !e.Voided && !e.Simulated;
    static List<SessionEntry> Bends(PatientRecord p) => p.history.FindAll(e => Counts(e) && e.HasBend);
    static string BendText(SessionEntry e) => e.HasBend ? $"{e.bestAngle:0}°" : T("not measured");
    static string BeachStages(PatientRecord p) =>
        $"{p.beach.Unlocked(WaveGameManager.Movement.Bend)}|{p.beach.Unlocked(WaveGameManager.Movement.Straighten)}";
    static string SourceText(SessionEntry e) => T(e.version == 0 ? "source unknown" : e.origin == nameof(AngleOrigin.Camera) ? "camera"
        : e.origin == nameof(AngleOrigin.Mixed) ? "camera and simulator mixed: not a measurement" : "simulator: not a measurement");

    static string PercentText(SessionEntry e) => e.HasPercent ? $"{e.percent}%" : "-";

    static string SuccessText(SessionEntry e) =>
        e.Voided ? $"<color={CBad}>{T("cancelled")}</color>" :
        e.Simulated ? $"<color={CMuted}>{T("simulator, practice")}</color>" :
        e.game == "CheckUp" || e.game == "Phone" ? T("measurement") :
        e.stoppedEarly ? $"<color={CBad}>{T("stopped {0}/{1}", e.done, e.planned)}</color>" :
        e.easier ? $"<color={CTitle}>{PercentText(e)}</color>  {T("eased")}" :
        e.passed ? $"<color={CGood}>{e.percent}%  {T("passed")}</color>" : $"<color={CTitle}>{PercentText(e)}</color>  {T("practice")}";

    static string Duration(float seconds)
    {
        if (seconds <= 0f) return "-";
        int m = Mathf.FloorToInt(seconds / 60f), s = Mathf.RoundToInt(seconds % 60f);
        return m > 0 ? T("{0} min {1:00} s", m, s) : T("{0} s", s);
    }

    static string ShortDate(string iso) =>
        System.DateTime.TryParse(iso, null, DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime().ToString(Words.Arabic ? "dd/MM" : "d MMM", CultureInfo.InvariantCulture) : "-";

    static string DateTimeText(string iso) =>
        System.DateTime.TryParse(iso, null, DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime().ToString(Words.Arabic ? "dd/MM  HH:mm" : "d MMM  HH:mm", CultureInfo.InvariantCulture) : "-";

    // ---------------- Widgets (therapist-panel style) ----------------

    static Image Box(string name, Transform parent, Vector2 pos, Vector2 size, Color color, float corner)
    {
        var img = UIStyle.Box(name, parent, Side(pos), size, color, corner);
        img.raycastTarget = true;
        return img;
    }

    /// <summary>Navy group box with a small yellow title in its top-left corner, like the therapist panel sections.</summary>
    static RectTransform SectionBox(Transform parent, string title, Vector2 pos, Vector2 size)
    {
        var box = Box("Section_" + title, parent, pos, size, Section, 0.8f).rectTransform;
        box.GetComponent<Image>().raycastTarget = false;
        Lbl(box, title, new Vector2(-size.x / 2f + 20f + (size.x - 40f) / 2f, size.y / 2f - 24f), new Vector2(size.x - 40f, 30f), 21, Title, true, TextAnchor.MiddleLeft);
        return box;
    }

    static Text Lbl(Transform parent, string text, Vector2 pos, Vector2 size, int fontSize, Color color, bool bold = false, TextAnchor anchor = TextAnchor.MiddleCenter)
    {
        var t = UIStyle.Label("Text", parent, Side(pos), size, fontSize, Side(anchor), color, FontStyle.Normal, T(text));
        t.font = bold ? BoldFont : PlainFont;
        if (!dark && color != Color.white) t.GetComponent<Shadow>().enabled = false;
        return t;
    }

    static InputField Field(Transform parent, Vector2 pos, float width, string placeholder, InputField.ContentType type)
    {
        var box = Box("Field", parent, pos, new Vector2(width, 54f), FieldCol, 0.6f);
        var outline = box.gameObject.AddComponent<Outline>();
        outline.effectColor = Edge;
        outline.effectDistance = new Vector2(2f, -2f);
        var text = Lbl(box.transform, "", Vector2.zero, new Vector2(width - 28f, 54f), 24, Ink, true, TextAnchor.MiddleLeft);
        text.supportRichText = false;
        var ph = Lbl(box.transform, placeholder, Vector2.zero, new Vector2(width - 28f, 54f), 20, new Color(Muted.r, Muted.g, Muted.b, 0.75f), false, TextAnchor.MiddleLeft);
        var input = box.gameObject.AddComponent<InputField>();
        input.targetGraphic = box;
        input.textComponent = text;
        input.placeholder = ph;
        input.contentType = type;
        input.caretColor = Gold;
        input.customCaretColor = true;
        input.caretWidth = 3;
        input.selectionColor = new Color(0.25f, 0.65f, 1f, 0.5f);
        return input;
    }

    static Image Toggle(Transform parent, string label, Vector2 pos, float width, UnityEngine.Events.UnityAction onClick)
    {
        var img = Box("Toggle_" + label, parent, pos, new Vector2(width, 54f), Off, 1.1f);
        var b = img.gameObject.AddComponent<UnityEngine.UI.Button>();
        b.targetGraphic = img;
        Tint(b);
        b.onClick.AddListener(onClick);
        UISound.Attach(b, true);
        Lbl(img.transform, label, Vector2.zero, new Vector2(width, 54f), 25, Muted);
        return img;
    }

    static Image Button(Transform parent, string label, Vector2 pos, Vector2 size, Color color, Color textColor, UnityEngine.Events.UnityAction onClick, int fontSize = 28)
    {
        var img = Box("Button_" + label, parent, pos, size, color, 1.4f);
        var b = img.gameObject.AddComponent<UnityEngine.UI.Button>();
        b.targetGraphic = img;
        Tint(b);
        if (onClick != null) b.onClick.AddListener(onClick);
        UISound.Attach(b);
        Lbl(img.transform, label, Vector2.zero, size, fontSize, textColor, true);
        return img;
    }

    static void Paint(Image pill, bool on)
    {
        if (!pill) return;
        pill.color = on ? Blue : Off;
        var t = pill.GetComponentInChildren<Text>();
        t.font = on ? BoldFont : PlainFont;
        t.color = on ? Color.white : Muted;
    }

    static void Tint(UnityEngine.UI.Button b)
    {
        var c = b.colors;
        c.highlightedColor = dark ? new Color(1.2f, 1.2f, 1.2f, 1f) : new Color(0.93f, 0.93f, 0.93f, 1f);
        c.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
        c.selectedColor = Color.white;
        c.colorMultiplier = dark ? 1.1f : 1f; // more would turn the light pills white
        c.fadeDuration = 0.08f;
        b.colors = c;
    }

    /// <summary>Gentle breathing scale for the big START button.</summary>
    class Pulse : MonoBehaviour
    {
        void Update() => transform.localScale = Vector3.one * (1f + 0.03f * Mathf.Sin(Time.unscaledTime * 3.5f));
    }
}
