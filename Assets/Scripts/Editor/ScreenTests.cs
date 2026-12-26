using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

/// <summary>Arabic drawing and texts, and a walk through the menu with a pretend website. Pictures go to GP2_DATA/pictures.</summary>
public class ScreenTests
{
    static string Order(string s, bool page = false) => ArabicText.Order(ArabicText.Join(s), new List<int> { 0 }, true, page);
    static string Back(string s) => new string(s.Reverse().ToArray());

    [Test]
    public void ArabicIsJoinedAndOrdered()
    {
        Assert.AreEqual("\uFEE3\uFEA4\uFEE4\uFEAA", ArabicText.Join("محمد"));
        Assert.AreEqual("\uFEB3\uFEFC\uFEE1", ArabicText.Join("سلام"), "lam and alef are one drawing");
        Assert.AreEqual(Back(ArabicText.Join("محمد علي")), Order("محمد علي"));
        Assert.AreEqual("Hello 12", Order("Hello 12"));
        string knee = Back(ArabicText.Join("الركبة"));
        Assert.AreEqual("Patient " + knee + " ok", Order("Patient الركبة ok"));
        Assert.AreEqual("110° " + knee, Order("الركبة 110°"));
        Assert.AreEqual("12.5 " + knee, Order("الركبة 12.5"));
        Assert.AreEqual("(5) " + knee, Order("الركبة (5)"));
        Assert.AreEqual("Room 1 " + knee, Order("الركبة Room 1"));
        Assert.AreEqual("<color=red>" + knee + "</color>", Order("<color=red>الركبة</color>"));
        Assert.AreEqual("<b>5</b> " + knee, Order("الركبة <b>5</b>"));
        Assert.AreEqual(knee + "  ·  25 Dec", Order("الركبة  ·  25 Dec"), "parts follow the page: English");
        Assert.AreEqual("25 Dec  ·  " + knee, Order("الركبة  ·  25 Dec", true), "Arabic");
        Assert.AreEqual("80 kg  ·  5  " + knee, Order("الركبة  5  ·  80 kg", true));
    }

    [Test]
    public void EveryTextHasArabic()
    {
        var missing = new SortedSet<string>();
        string dir = Path.Combine(Application.dataPath, "Scripts");
        foreach (var f in new[] { "Menu/MainMenu.cs", "Menu/AccountScreens.cs", "Moalejii/Moalejii.cs", "Moalejii/Web.cs" })
            foreach (var line in File.ReadAllLines(Path.Combine(dir, f)))
            {
                if (line.TrimStart().StartsWith("//") || Regex.IsMatch(line, "Debug\\.Log|AppendLine\\(\"|UIStyle\\.|new GameObject|\"GP2|\"yyyy|\\?\\? \"Dr")) continue;
                foreach (Match m in Regex.Matches(line, "(?<!\\$)\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    string t = Regex.Unescape(m.Groups[1].Value);
                    bool sentence = Regex.IsMatch(t, "^[A-Z{+][^<>&=;]*[a-zA-Z][^<>&=;]* [^<>&;]*$") || Regex.IsMatch(t, "^[A-Z][A-Z]+$");
                    if (sentence && !Words.Knows(t)) missing.Add(t);
                }
            }
        foreach (var t in new[] { "Dr ", "Bearer ", "GET", "POST", "PUT", "Unity PC", "Wrong patient", "Chosen by the doctor between two versions." }) missing.Remove(t);
        Assert.IsEmpty(string.Join("\n", missing));
    }

    // ================= pictures =================

    static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

    static void Picture(string name, int w = 1920, int h = 1080)
    {
        var canvas = UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).First(c => c.isRootCanvas && c.name is "MenuCanvas" or "PainPanel");
        var cam = new GameObject("PictureCamera").AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        cam.orthographic = true;
        cam.cullingMask = 1 << canvas.gameObject.layer;
        var target = new RenderTexture(w, h, 24);
        cam.targetTexture = target;
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = cam;
        canvas.planeDistance = 10f;
        Canvas.ForceUpdateCanvases();
        cam.Render();
        var old = RenderTexture.active;
        RenderTexture.active = target;
        var t = new Texture2D(w, h, TextureFormat.RGB24, false);
        t.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        RenderTexture.active = old;
        string dir = Path.Combine(Path.GetDirectoryName(DataFolder.Path + "/x"), "pictures");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), t.EncodeToPNG());
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        UnityEngine.Object.DestroyImmediate(cam.gameObject);
        target.Release();
        Overflow(canvas, name);
    }

    /// <summary>Texts that are higher than their box by more than a line's margin.</summary>
    static readonly List<string> tooBig = new List<string>();
    static void Overflow(Canvas canvas, string where)
    {
        foreach (var t in canvas.GetComponentsInChildren<Text>())
        {
            if (t.text.Length == 0 || ArabicText.Has(t.text) || t.GetComponentInParent<RectMask2D>()) continue; // Unity measures Arabic unjoined
            var box = t.rectTransform.rect.size;
            if (t.preferredHeight > Mathf.Max(box.y * 1.35f, t.fontSize * 1.7f)) tooBig.Add($"{where}: {t.text.Replace("\n", " / ")} ({t.preferredHeight:0} in {box.y:0})");
        }
    }

    static void Click(string label)
    {
        string text = Words.T(label);
        var b = UnityEngine.Object.FindObjectsByType<Button>(FindObjectsSortMode.None).LastOrDefault(x => x.isActiveAndEnabled && x.GetComponentInChildren<Text>()?.text == text);
        Assert.IsNotNull(b, "no button " + text);
        b.onClick.Invoke();
    }
    static void Row(string text)
    {
        var t = UnityEngine.Object.FindObjectsByType<Text>(FindObjectsSortMode.None).First(x => x.isActiveAndEnabled && x.text.Contains(text) && x.GetComponentInParent<Button>());
        t.GetComponentInParent<Button>().onClick.Invoke();
    }
    static InputField[] Fields(string card) => GameObject.Find(card).GetComponentsInChildren<InputField>();
    static bool Shown(string part) => UnityEngine.Object.FindObjectsByType<Text>(FindObjectsSortMode.None).Any(x => x.isActiveAndEnabled && x.text.Contains(part));

    [UnityTest, Timeout(280000)]
    public IEnumerator WalkThroughTheMenu()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GP2_DATA"))) Assert.Ignore("Set GP2_DATA to an empty folder first.");
        LogAssert.ignoreFailingMessages = true;
        EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity");
        yield return new EnterPlayMode();
        LogAssert.ignoreFailingMessages = true;
        int oldDark = PlayerPrefs.GetInt("GP2.Dark", 1);
        bool oldArabic = Words.Arabic;
        string settings = Path.Combine(DataFolder.Path, "moalejii.json");
        File.WriteAllText(settings, "{\"site\":\"https://site.test\",\"rehab\":\"https://rehab.test\"}");
        tooBig.Clear();
        var server = Clinic();
        Moalejii.ResetForTests();
        Web.TestServer = server;
        SessionConfig.PatientId = null;
        Words.Arabic = false;
        PlayerPrefs.SetInt("GP2.Dark", 1);
        try
        {
            yield return Load();
            Picture("01-start");
            Click("PATIENT");
            yield return Frames(3);
            Picture("02-signin");
            Fields("Gate")[0].text = "doc@x.test"; Fields("Gate")[1].text = "wrong";
            Click("SIGN IN");
            yield return Frames(20);
            Assert.IsTrue(Shown("The email or password is wrong."));
            Assert.AreEqual("", Fields("Gate")[1].text, "the password does not stay in the field");
            Fields("Gate")[1].text = "right";
            Click("SIGN IN");
            yield return Frames(30);
            Picture("03-pin");
            Fields("Gate")[0].text = "8351"; Fields("Gate")[1].text = "8351";
            Click("SAVE PIN");
            yield return Frames(40);
            foreach (var p in PatientStore.All.Take(1).ToList()) Sessions(p);
            foreach (bool arabic in new[] { false, true })
            {
                string l = arabic ? "ar" : "en";
                if (arabic) { Click("عربي"); Click("Light"); yield return Frames(5); }
                Click("Home"); yield return Frames(3); Picture(l + "-10-home");
                Click("Patients"); yield return Frames(3); Picture(l + "-11-patients");
                if (!arabic) { Assert.AreEqual(3, PatientStore.All.Count); Row("محمد"); } else Click("Patient file");
                yield return Frames(20);
                Click("Patient file"); yield return Frames(3); Picture(l + "-12-file");
                Assert.IsFalse(Shown("Penicillin"), "the medical history only when asked for");
                Click("Website file"); yield return Frames(3); Click("SHOW"); yield return Frames(3); Picture(l + "-13-website");
                Assert.IsTrue(Shown("Penicillin"));
                Click("Patient file"); Click("TRAINING SETTINGS"); yield return Frames(3); Picture(l + "-14-training");
                Click("Progress"); yield return Frames(3); Picture(l + "-15-progress");
                Click("Session log"); yield return Frames(3); Picture(l + "-16-log");
                Row("70°"); yield return Frames(4); Picture(l + "-17-session");
                Click("CORRECT A VALUE"); yield return Frames(3); Picture(l + "-18-correct"); Click("BACK");
                Click("CANCEL SESSION"); yield return Frames(3); Picture(l + "-19-cancel"); Click("BACK");
                Click("MOVE TO ANOTHER PATIENT"); yield return Frames(3); Picture(l + "-20-move"); Click("BACK"); yield return Frames(2); Click("CLOSE");
                Click("Start session"); yield return Frames(3); Picture(l + "-21-start");
                Click("START  BEACH WAVES"); yield return Frames(3); Picture(l + "-22-confirm", arabic ? 1366 : 1920, arabic ? 768 : 1080); Click("NO");
                Click("Settings"); yield return Frames(3); Picture(l + "-23-settings", arabic ? 1366 : 1920, arabic ? 768 : 1080);
            }
            Click("+  ADD BY CODE"); yield return Frames(3); Picture("ar-24-add"); Click("BACK");

            // Pain is asked for sessions that ended without it; locked means nothing is left on the screen.
            var again = PatientStore.All[0];
            again.history.Add(new SessionEntry { id = Guid.NewGuid().ToString(), version = 1, game = "CheckUp", origin = "Camera", movement = "Bend", leg = "Left", treatedLeg = "Left", hasBend = true, bestAngle = 60f, date = DateTime.UtcNow.ToString("o"), started = DateTime.UtcNow.ToString("o") });
            SessionConfig.PatientId = again.id;
            int sent = server.Count("POST", "/v1/sessions");
            yield return Load();
            Picture("ar-25-pain");
            Assert.AreEqual(sent, server.Count("POST", "/v1/sessions"), "waits for the answer");
            Click("4"); yield return Frames(40);
            Assert.AreEqual(4, again.history.Last().pain);
            Assert.AreEqual(sent + 1, server.Count("POST", "/v1/sessions"));
            Click("LOCK"); yield return Frames(3);
            Picture("ar-26-lock");
            Assert.IsFalse(UnityEngine.Object.FindObjectsByType<Text>(FindObjectsInactive.Include, FindObjectsSortMode.None).Any(t => t.text.Contains("محمد")), "no patient's name is left");
            Debug.Log("[PlayTest] too big: " + string.Join(" ## ", tooBig));
            Assert.IsEmpty(tooBig);
        }
        finally
        {
            Moalejii.ResetForTests();
            Web.TestServer = null;
            Words.Arabic = oldArabic;
            PlayerPrefs.SetInt("GP2.Dark", oldDark);
            PlayerPrefs.Save();
            SessionConfig.PatientId = null;
            File.Delete(settings);
        }
        yield return new ExitPlayMode();
    }

    static IEnumerator Load()
    {
        UnityEngine.SceneManagement.SceneManager.LoadScene("MainMenu");
        yield return Frames(5);
    }

    static void Sessions(PatientRecord p)
    {
        p.operatedLeg = "Left"; p.safetyLimit = p.savedLimit = 100f; p.comfortableMaxAngle = 80f; p.settingsVersion = 2;
        for (int i = 0; i < 6; i++)
        {
            var e = new SessionEntry
            {
                id = Guid.NewGuid().ToString(), version = 1, queued = true, date = DateTime.UtcNow.AddDays(i - 6).ToString("o"), started = DateTime.UtcNow.AddDays(i - 6).AddMinutes(-5).ToString("o"),
                game = i == 2 ? "Football" : i == 4 ? "CheckUp" : "Beach", stage = 1, origin = i == 3 ? "Simulator" : "Camera", movement = "Alternate", leg = "Left", treatedLeg = "Left", durationSeconds = 290f, planned = 6, done = 6, measured = 6,
                percent = 83, score = 500, passed = i == 5, hasBend = true, bestAngle = 65f + i, avgAngle = 60f, hasExtension = i > 2, bestExtension = 8f, hasPain = i % 2 == 0, pain = 3, settings = "test",
            };
            for (int n = 1; n <= 6; n++) e.reps.Add(new RepResult { n = n, leg = "Left", movement = n % 2 == 0 ? "Straighten" : "Bend", target = 40 + n, hasBest = n != 3, best = 50 + n, held = 1.5f, result = n == 3 ? "not_measured" : n == 5 ? "missed" : "cleared" });
            if (i == 1) p.VoidSession(e, "wrong leg");
            if (i == 5) e.corrections.Add(new Correction { field = "best_bend", hasOld = true, old = 74f, value = 70f, reason = "read wrong", doctor = "Dr Doc a" });
            p.history.Add(e);
        }
        p.Recount();
        PatientStore.Save();
    }

    static MoalejiiTests.Pretend Clinic()
    {
        const string p1 = MoalejiiTests.P1, p2 = MoalejiiTests.P2, p3 = "33333333-3333-4333-8333-333333333333";
        JObject listed(string id, string first, string last, string side, double? bend) => new JObject { ["id"] = id, ["first_name"] = first, ["last_name"] = last, ["dob"] = "1970-05-01", ["procedure_type"] = "ACL reconstruction", ["side"] = side, ["surgery_date"] = "2026-11-01", ["last_rom"] = bend };
        var server = new MoalejiiTests.Pretend();
        JObject metric(string type, double v, string at, string source) => new JObject { ["patient_id"] = p1, ["type"] = type, ["value"] = v, ["side"] = type == "vas" ? null : "left", ["recorded_at"] = at, ["source"] = source };
        server.special = (method, path, body) =>
        {
            if (path == "/api/physio/patients") return (200, new JObject { ["patients"] = new JArray(listed(p1, "محمد", "عبد الله", "right", 71), listed(p2, "Mona", "Odeh", "left", null), listed(p3, "ليلى", "حداد", "bilateral", 95.5)) });
            if (path == "/api/physio/vr") return (200, new JObject { ["items"] = new JArray(metric("rom_flexion", 70, "2026-12-25T10:00:00.000Z", "vr"), metric("vas", 3, "2026-12-25T10:00:00.000Z", "vr")) });
            if (method == "GET" && path.StartsWith("/api/physio/patients/")) return (200, new JObject
            {
                ["rehab"] = new JObject { ["rehab_id"] = path.Split('/').Last() }, ["user"] = new JObject { ["phone"] = "0790000000" },
                ["patient"] = new JObject { ["height_cm"] = 170, ["weight_kg"] = 80, ["patient_code"] = "MJ-1", ["medical"] = new JObject { ["allergies"] = "Penicillin", ["smoker"] = false } },
                ["summary"] = new JObject { ["plan"] = new JObject { ["notes"] = "زيادة الثني تدريجياً ثم المشي دون مسند", ["rom_goal"] = 120, ["procedure_type"] = "ACL reconstruction" } },
                ["metrics"] = new JArray(metric("rom_flexion", 65, "2026-12-20T10:00:00.000Z", "manual"), metric("rom_extension", 6, "2026-12-20T10:00:00.000Z", "manual")),
                ["incidents"] = new JArray(new JObject { ["occurred_at"] = "2026-12-10T10:00:00.000Z", ["type"] = "fall", ["severity"] = "mild", ["description"] = "In the kitchen" }),
            });
            return null;
        };
        server.file["notes"] = new JArray(new JObject { ["about"] = null, ["text"] = "Knee a little swollen today", ["doctor_name"] = "Dr Sara", ["at"] = "2026-12-24T10:00:00.000Z" });
        return server;
    }
}
