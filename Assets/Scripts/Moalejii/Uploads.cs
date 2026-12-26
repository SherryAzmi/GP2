using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>One call of an upload.</summary>
internal class Step { public string method, path; public JToken body; }

/// <summary>
/// Something waiting to be saved online: a session with its curve, a correction, a new version of the settings...
/// "about" names what it belongs to; items about the same thing go strictly one after the other.
/// </summary>
internal class Upload
{
    public long order;
    public string doctorId, patientId, kind, why = "";
    public List<string> about = new List<string>();
    public List<Step> steps = new List<Step>();
    public int next;
    public Moalejii.Sending state = Moalejii.Sending.Waiting;
}

/// <summary>
/// The doctor's queue: one encrypted file per item, kept until the server has it. One refused item never stops the
/// others. See the table in cloud/API.md for what each answer means.
/// </summary>
internal class Uploads
{
    static readonly JsonSerializerSettings Json = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };
    internal static int[] WaitSeconds = { 5, 10, 20, 40, 80, 160, 300 };

    readonly string folder, doctorId;
    readonly Func<Upload, Step, Task<Answer>> send;
    readonly Action<Upload, Step, Answer> saved;
    readonly Action<Upload, Answer> conflict;
    public readonly List<Upload> items = new List<Upload>();
    /// <summary>The server does not know this device any more: nothing is sent until it is connected again.</summary>
    public bool disconnected;
    bool running, again, stopped;
    int failures;
    float retryAt;

    public Uploads(string storeFolder, string doctorId, Func<Upload, Step, Task<Answer>> send, Action<Upload, Step, Answer> saved, Action<Upload, Answer> conflict)
    {
        folder = Path.Combine(storeFolder, "queue");
        this.doctorId = doctorId; this.send = send; this.saved = saved; this.conflict = conflict;
        Directory.CreateDirectory(folder);
        var names = new SortedSet<string>(Directory.GetFiles(folder).Select(f => f.EndsWith(".bak") ? f.Substring(0, f.Length - 4) : f).Where(f => f.EndsWith(".item")));
        foreach (var file in names)
        {
            string text = Vault.Read(file, doctorId);
            var item = text == null ? null : JsonConvert.DeserializeObject<Upload>(text, Json);
            if (item == null) { Unreadable++; continue; }
            if (item.doctorId != doctorId) continue;
            if (item.state == Moalejii.Sending.Sending) item.state = Moalejii.Sending.Waiting; // the program closed while sending
            items.Add(item);
        }
        items.Sort((a, b) => a.order.CompareTo(b.order));
    }

    /// <summary>Files that no longer open. They stay where they are and the doctor is told.</summary>
    public int Unreadable { get; }

    string FileOf(Upload u) => Path.Combine(folder, u.order.ToString("D19") + ".item");
    public void Save(Upload u) => Vault.Write(FileOf(u), JsonConvert.SerializeObject(u, Json), doctorId);

    public void Add(Upload u)
    {
        u.doctorId = doctorId;
        u.order = Math.Max(DateTime.UtcNow.Ticks, items.Count > 0 ? items[items.Count - 1].order + 1 : 0);
        Save(u);
        items.Add(u);
        Go();
    }

    public void Remove(Upload u) { items.Remove(u); Vault.Delete(FileOf(u)); }
    public Upload About(string id) => items.Find(u => u.about.Contains(id));
    public IEnumerable<Upload> Of(string kind, string patientId) => items.Where(u => u.kind == kind && u.patientId == patientId);
    public void Stop() => stopped = true;

    /// <summary>The doctor's RETRY button: refused items get another try too.</summary>
    public void Retry(bool refusedToo)
    {
        failures = 0;
        retryAt = 0f;
        foreach (var u in items)
            if (refusedToo && u.state is Moalejii.Sending.Refused or Moalejii.Sending.NoAccess) { u.state = Moalejii.Sending.Waiting; u.why = ""; Save(u); }
        Go();
    }

    Upload Next()
    {
        var held = new HashSet<string>(); // things with an earlier item that is not through yet
        foreach (var u in items)
        {
            if (u.state == Moalejii.Sending.Waiting && !u.about.Any(held.Contains)) return u;
            held.UnionWith(u.about);
        }
        return null;
    }

    /// <summary>Called again and again while the program runs; does nothing when there is nothing to do.</summary>
    public void Tick() { if (!running && Time.realtimeSinceStartup >= retryAt) Go(); }

    public async void Go()
    {
        if (running) { again = true; return; }
        if (stopped || disconnected || Time.realtimeSinceStartup < retryAt) return;
        running = true;
        try
        {
            do
            {
                again = false;
                for (Upload u; !stopped && !disconnected && (u = Next()) != null;) if (!await SendOne(u)) break;
            } while (again && !stopped && retryAt <= Time.realtimeSinceStartup);
        }
        catch (Exception e)
        {
            // For example a full disk. The item is still in its file.
            Debug.LogWarning("[Uploads] " + e.Message);
            Later();
        }
        finally
        {
            running = false;
            foreach (var u in items) if (u.state == Moalejii.Sending.Sending) u.state = Moalejii.Sending.Waiting;
            Moalejii.Notify();
        }
    }

    void Later() => retryAt = Time.realtimeSinceStartup + WaitSeconds[Mathf.Min(failures++, WaitSeconds.Length - 1)];

    /// <summary>False = stop for now and try again later.</summary>
    async Task<bool> SendOne(Upload u)
    {
        u.state = Moalejii.Sending.Sending;
        Moalejii.Notify();
        while (u.next < u.steps.Count)
        {
            var step = u.steps[u.next];
            var a = await send(u, step);
            if (stopped) return false;
            if (!a.Ok)
            {
                u.why = a.Message;
                switch (a.status)
                {
                    case 400: case 404: case 413: u.state = Moalejii.Sending.Refused; break;
                    case 403: u.state = Moalejii.Sending.NoAccess; break;
                    case 409: u.state = Moalejii.Sending.Conflict; break;
                    case 401:
                        disconnected = true;
                        u.state = Moalejii.Sending.Waiting;
                        return false;
                    default:
                        u.state = Moalejii.Sending.Waiting;
                        Later();
                        return false;
                }
                Save(u);
                if (a.status == 409) conflict(u, a);
                return true;
            }
            failures = 0;
            saved(u, step, a);
            u.next++;
            if (u.next < u.steps.Count) Save(u);
        }
        Remove(u);
        Moalejii.Notify();
        return true;
    }
}
