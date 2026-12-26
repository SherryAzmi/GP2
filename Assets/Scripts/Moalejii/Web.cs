using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>An answer from the website or the knee-rehab server. Status 0 = no answer (no internet, or it took too long).</summary>
internal class Answer
{
    public int status;
    public JObject body = new JObject();
    public bool Ok => status >= 200 && status < 300;
    public string Error => (string)body["error"] ?? "";
    /// <summary>What to show the doctor.</summary>
    public string Message => status == 0 ? "No internet, or the server did not answer."
        : status == 429 ? "Too many tries. Wait a few minutes."
        : status >= 500 ? "The server has a problem. Try again later."
        : (string)body["message"] ?? (Error.Length > 0 ? Error : $"Refused ({status}).");
}

/// <summary>All the program's https calls. The website's sign-in cookie is only ever in memory.</summary>
internal static class Web
{
    /// <summary>Tests put a pretend server here.</summary>
    internal static HttpMessageHandler TestServer;
    static HttpClient client;
    static string cookie;
    public static bool HasCookie => cookie != null;
    public static void ForgetCookie() => cookie = null;
    public static void Reset() { client = null; cookie = null; }

    static HttpClient Client
    {
        get
        {
            if (client != null) return client;
            HttpMessageHandler handler = TestServer;
            if (handler == null)
            {
                var h = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false };
                if (Moalejii.Config.allowTestCertificate) // only possible in the Editor and development builds, see Config
                    h.ServerCertificateCustomValidationCallback = (_, _, _, _) => true; // both addresses are this computer then
                handler = h;
            }
            return client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        }
    }

    static async Task<(Answer, HttpResponseMessage)> Send(HttpRequestMessage request, JToken body)
    {
        if (body != null) request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
        try
        {
            using (request)
            {
                var response = await Client.SendAsync(request);
                string text = await response.Content.ReadAsStringAsync();
                var answer = new Answer { status = (int)response.StatusCode };
                // Dates stay the text they are: they must match to the millisecond.
                try { answer.body = JsonConvert.DeserializeObject<JObject>(text, Plain) ?? new JObject(); }
                catch (JsonException) { if (answer.Ok) answer.status = 502; } // some other page, for example a hotel's Wi-Fi sign-in
                return (answer, response);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.IO.IOException or WebException)
        {
            var inner = e;
            while (inner.InnerException != null) inner = inner.InnerException;
            UnityEngine.Debug.Log($"[Web] no answer: {inner.GetType().Name}: {inner.Message}"); // no address, no content
            return (new Answer(), null);
        }
    }
    internal static readonly JsonSerializerSettings Plain = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };

    /// <summary>The website, as the signed-in doctor.</summary>
    public static async Task<Answer> Site(string method, string path, JToken body = null, bool withCookie = true)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), Moalejii.Config.site + path);
        if (withCookie && cookie != null) request.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (method != "GET") request.Headers.TryAddWithoutValidation("X-Requested-With", "ngar");
        var (answer, response) = await Send(request, body);
        if (withCookie && response != null && response.Headers.TryGetValues("Set-Cookie", out var all))
        {
            string mine = all.FirstOrDefault(c => c.StartsWith("__Host-mj_sid="))?.Split(';')[0];
            if (mine != null) cookie = mine.Length > "__Host-mj_sid=".Length ? mine : null;
        }
        return answer;
    }

    /// <summary>The knee-rehab server, as this device.</summary>
    public static async Task<Answer> Rehab(string method, string path, string token, string deviceId, string doctorId, JToken body = null, string stationKey = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), Moalejii.Config.rehab + path);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        request.Headers.TryAddWithoutValidation("X-Device-Id", deviceId);
        request.Headers.TryAddWithoutValidation("X-Doctor-Id", doctorId);
        request.Headers.TryAddWithoutValidation("X-App", "unity/" + UnityEngine.Application.version);
        if (stationKey != null) request.Headers.TryAddWithoutValidation("X-Station-Key", stationKey);
        return (await Send(request, body)).Item1;
    }
}
