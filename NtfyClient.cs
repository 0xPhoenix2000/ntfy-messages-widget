using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NtfyWidget;

// Link = page opened when the message is clicked; MediaUrl/MediaKind = attachment to preview ("image", "video" or "").
record NtfyMessage(string Id, DateTimeOffset Time, string Topic, string Title, string Text, int Priority, List<string> Tags,
    string Link = "", string MediaUrl = "", string MediaKind = "");
record NtfySnapshot(string Server, List<NtfyMessage> Messages, DateTimeOffset UpdatedAt);

// Reads the cached messages of one or more ntfy topics with the JSON polling API:
//   GET {server}/{topic1,topic2}/json?poll=1&since=all
// which returns one JSON object per line. Authentication, when needed, is HTTP Basic
// (user name + password) or Bearer (an access token, "tk_..."). See https://docs.ntfy.sh/subscribe/api/
static partial class NtfyClient
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    [GeneratedRegex("^[-_A-Za-z0-9]{1,64}$")]
    private static partial Regex TopicName();

    // "ntfy.example.com" or "https://ntfy.example.com/app" -> "https://ntfy.example.com"
    public static bool TryParseServerUrl(string input, out string baseUrl, out string error)
    {
        baseUrl = error = "";
        input = input.Trim();
        if (!input.Contains("://")) input = "https://" + input;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            error = "The server address isn't a valid web address.";
            return false;
        }
        var path = uri.AbsolutePath.TrimEnd('/');
        int app = path.IndexOf("/app", StringComparison.OrdinalIgnoreCase); // web app page
        if (app >= 0) path = path[..app];
        baseUrl = uri.GetLeftPart(UriPartial.Authority) + path;
        return true;
    }

    public static string? CheckTopics(List<string> topics)
    {
        if (topics.Count == 0) return "Enter at least one topic.";
        var bad = topics.FirstOrDefault(t => !TopicName().IsMatch(t));
        return bad == null ? null
            : $"\"{bad}\" isn't a valid topic name (letters, digits, - and _, up to 64 characters).";
    }

    public static async Task<NtfySnapshot> FetchAsync(Settings s)
    {
        if (!TryParseServerUrl(s.ServerUrl, out var baseUrl, out var error)) throw new Exception(error);
        var topics = s.TopicList();
        if (CheckTopics(topics) is { } topicError) throw new Exception(topicError);

        var url = $"{baseUrl}/{string.Join(",", topics)}/json?poll=1&since=all";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        switch (s.Auth)
        {
            case AuthMode.Password:
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(s.Username.Trim() + ":" + s.Secret)));
                break;
            case AuthMode.Token:
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.Secret.Trim());
                break;
        }

        using var resp = await Http.SendAsync(req);
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new Exception(s.Auth == AuthMode.None
                ? $"This server needs a login to read these topics (HTTP {(int)resp.StatusCode}). Choose user name and password, or an access token."
                : $"ntfy refused the login (HTTP {(int)resp.StatusCode}). Check it, and that this user may read every topic listed.");
        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            throw new Exception("The ntfy server says too many requests (HTTP 429). It will be tried again later.");
        if (!resp.IsSuccessStatusCode)
            throw new Exception($"The ntfy server answered HTTP {(int)resp.StatusCode}. Check the server address.");

        var body = await resp.Content.ReadAsStringAsync();
        var messages = new List<NtfyMessage>();
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { throw new Exception("The address answered, but not like an ntfy server. Check the server address."); }
            using (doc)
            {
                var m = doc.RootElement;
                if (Str(m, "event") != "message") continue;
                var text = Str(m, "message");
                if (text.Length == 0 && m.TryGetProperty("attachment", out var att))
                    text = "📎 " + Str(att, "name");
                var tags = m.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array
                    ? tg.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                    : new List<string>();
                // Where a click goes: the message's click URL, else its first "view" action,
                // else its attachment, else the topic in ntfy's web app. Only http(s) is accepted.
                var link = WebUrl(Str(m, "click"));
                if (link == "" && m.TryGetProperty("actions", out var acts) && acts.ValueKind == JsonValueKind.Array)
                    link = acts.EnumerateArray().Where(a => Str(a, "action") == "view")
                        .Select(a => WebUrl(Str(a, "url"))).FirstOrDefault(u => u != "") ?? "";
                string mediaUrl = "", mediaKind = "";
                if (m.TryGetProperty("attachment", out var at))
                {
                    mediaUrl = WebUrl(Str(at, "url"));
                    mediaKind = MediaKindOf(Str(at, "type"), Str(at, "name"), mediaUrl);
                    if (mediaKind == "") mediaUrl = "";
                    if (link == "") link = WebUrl(Str(at, "url"));
                }
                if (link == "") link = $"{baseUrl}/{Str(m, "topic")}";
                messages.Add(new NtfyMessage(
                    Str(m, "id"),
                    DateTimeOffset.FromUnixTimeSeconds(m.TryGetProperty("time", out var t) && t.TryGetInt64(out var ts) ? ts : 0),
                    Str(m, "topic"),
                    Str(m, "title"),
                    text,
                    m.TryGetProperty("priority", out var p) && p.TryGetInt32(out var pr) ? pr : 3,
                    tags, link, mediaUrl, mediaKind));
            }
        }

        var latest = messages.OrderByDescending(m => m.Time)
            .Take(Math.Clamp(s.MessageCount, Settings.MinCount, Settings.MaxCount)).ToList();
        return new NtfySnapshot(new Uri(baseUrl).Host, latest, DateTimeOffset.Now);
    }

    static string WebUrl(string u) =>
        Uri.TryCreate(u.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http")
            ? uri.AbsoluteUri : "";

    static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".heic" };
    static readonly string[] VideoExt = { ".mp4", ".m4v", ".mov", ".webm", ".mkv", ".avi", ".ogv" };

    static string MediaKindOf(string type, string name, string url)
    {
        if (type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return "image";
        if (type.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) return "video";
        foreach (var n in new[] { name, url })
        {
            var ext = Path.GetExtension(n.Split('?')[0]).ToLowerInvariant();
            if (ImageExt.Contains(ext)) return "image";
            if (VideoExt.Contains(ext)) return "video";
        }
        return "";
    }

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
