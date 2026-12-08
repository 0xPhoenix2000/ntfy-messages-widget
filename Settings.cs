using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NtfyWidget;

enum AuthMode { None, Password, Token }

// Saved in the package's own local app data, shared by the widget and the settings window.
// The password or token is encrypted with Windows DPAPI: only your Windows account can read it.
class Settings
{
    public string ServerUrl { get; set; } = "https://ntfy.sh";
    public string Topics { get; set; } = "";
    public int MessageCount { get; set; } = 5;
    public AuthMode Auth { get; set; } = AuthMode.None;
    public string Username { get; set; } = "";
    public string ProtectedSecret { get; set; } = ""; // password or access token

    public const int MinCount = 1, MaxCount = 20;

    [JsonIgnore]
    public bool IsConfigured => ServerUrl.Trim().Length > 0 && TopicList().Count > 0 &&
        (Auth == AuthMode.None || ProtectedSecret.Length > 0);

    public List<string> TopicList() => Topics
        .Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.Ordinal).ToList();

    [JsonIgnore] // only ProtectedSecret (encrypted) is ever written to disk
    public string Secret
    {
        get
        {
            if (ProtectedSecret.Length == 0) return "";
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(ProtectedSecret), Entropy, DataProtectionScope.CurrentUser));
            }
            catch { return ""; }
        }
        set => ProtectedSecret = value.Length == 0 ? "" : Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
    }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NtfyWidget.Secret");

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NtfyWidget", "settings.json");

    public static Settings Load()
    {
        try
        {
            var raw = File.ReadAllText(FilePath);
            var s = JsonSerializer.Deserialize<Settings>(raw) ?? new Settings();
            // Older versions also wrote the secret in clear text: rewrite the file without it.
            if (raw.Contains("\"Secret\"") || raw.Contains("\"IsConfigured\""))
                try { s.Save(); } catch { }
            return s;
        }
        catch { return new Settings(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

static class Log
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NtfyWidget", "widget.log");

    public static void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine);
        }
        catch { }
    }
}
