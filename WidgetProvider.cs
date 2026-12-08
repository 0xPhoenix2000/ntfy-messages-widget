using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using Timer = System.Threading.Timer;

namespace NtfyWidget;

[ComVisible(true)]
[ComDefaultInterface(typeof(IWidgetProvider))]
[Guid("A6D41E8C-2B7F-4C93-8E15-5F0B9D3C7A42")] // must match the CLSID in Package\AppxManifest.xml
public sealed class WidgetProvider : IWidgetProvider
{
    static Timer? refreshTimer;
    static NtfySnapshot? last;
    static string? lastError;
    static int refreshing;
    static readonly object Gate = new();

    public WidgetProvider()
    {
        lock (Gate)
            refreshTimer ??= new Timer(_ => _ = RefreshAllAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(60));
    }

    public void CreateWidget(WidgetContext ctx)
    {
        Log.Write("CreateWidget " + ctx.Size);
        Push(ctx.Id, ctx.Size);
        _ = RefreshAllAsync();
    }

    public void DeleteWidget(string widgetId, string customState)
    {
        Log.Write("DeleteWidget");
        if (!WidgetManager.GetDefault().GetWidgetInfos().Any(w => w.WidgetContext.Id != widgetId))
            Program.Exit.Set();
    }

    public void OnActionInvoked(WidgetActionInvokedArgs args)
    {
        if (args.Verb == "refresh") _ = RefreshAllAsync();
        else if (args.Verb == "settings")
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--settings") { UseShellExecute = false });
    }

    public void OnWidgetContextChanged(WidgetContextChangedArgs args) =>
        Push(args.WidgetContext.Id, args.WidgetContext.Size);

    public void Activate(WidgetContext ctx) => _ = RefreshAllAsync(); // board opened
    public void Deactivate(string widgetId) { }

    // Fetches the latest messages and updates every pinned widget of this app.
    // Also called by the settings window after you save.
    public static async Task RefreshAllAsync()
    {
        if (Interlocked.Exchange(ref refreshing, 1) == 1) return;
        try
        {
            var settings = Settings.Load();
            if (!settings.IsConfigured) { last = null; lastError = null; }
            else
            {
                last = await NtfyClient.FetchAsync(settings);
                lastError = null;
            }
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
            Log.Write("fetch ERROR " + ex.Message);
        }
        finally { Interlocked.Exchange(ref refreshing, 0); }
        PushAll();
        Media.Prune();
    }

    // Redraws every pinned widget from what is already fetched (also called when a preview is ready).
    static void PushAll()
    {
        try
        {
            foreach (var w in WidgetManager.GetDefault().GetWidgetInfos())
                Push(w.WidgetContext.Id, w.WidgetContext.Size);
        }
        catch (Exception ex) { Log.Write("GetWidgetInfos failed: " + ex.Message); }
    }

    const int MaxPreviews = 6;   // pictures per card, to keep the card light

    static void Push(string id, WidgetSize size)
    {
        try
        {
            WidgetManager.GetDefault().UpdateWidget(new WidgetUpdateRequestOptions(id)
            {
                Template = Settings.Load().IsConfigured ? Templates.Messages : Templates.SetUp,
                Data = BuildData(size),
            });
        }
        catch (Exception ex) { Log.Write("UpdateWidget failed: " + ex.Message); }
    }

    static string BuildData(WidgetSize size)
    {
        var s = last;
        var settings = Settings.Load();
        int max = Math.Min(settings.MessageCount, size switch { WidgetSize.Small => 2, WidgetSize.Medium => 4, _ => Settings.MaxCount });
        var all = s?.Messages ?? new List<NtfyMessage>();

        int previews = 0;
        var rows = all.Take(max).Select(m => new
        {
            link = m.Link,
            image = size != WidgetSize.Small && m.MediaUrl != "" && previews < MaxPreviews
                && Media.Preview(m.MediaUrl, m.MediaKind, settings, PushAll) is { } img && ++previews > 0 ? img : "",
            media = m.MediaKind == "video" ? "▶ Video – click to play" : "",
            topic = m.Topic,
            title = m.Title,
            text = m.Text,
            ago = Ago(m.Time),
            // ntfy priorities: 5 = max/urgent, 4 = high, 3 = default, 2 = low, 1 = min
            color = m.Priority >= 5 ? "Attention" : m.Priority == 4 ? "Warning" : "Default",
            subtle = m.Priority <= 2,
        }).ToList();

        string status = s == null
            ? (lastError == null ? "Loading…" : "")
            : all.Count == 0 ? "No messages yet" : "";

        return JsonSerializer.Serialize(new
        {
            title = "ntfy" + (s == null ? "" : " · " + s.Server),
            messages = rows,
            status,
            more = all.Count > max ? $"+{all.Count - max} more (larger size shows more)" : "",
            footer = s == null ? "" : "Updated " + s.UpdatedAt.ToLocalTime().ToString("HH:mm"),
            error = lastError ?? "",
        });
    }

    static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.Now - t;
        if (d.TotalMinutes < 1) return "now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h";
        if (d.TotalDays < 7) return t.ToLocalTime().ToString("ddd HH:mm");
        return t.ToLocalTime().ToString("d MMM");
    }
}

// Adaptive Card templates the Widgets board fills with the data above.
static class Templates
{
    public const string SetUp = """
    {
      "type": "AdaptiveCard",
      "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
      "version": "1.5",
      "body": [
        { "type": "TextBlock", "text": "Ntfy Messages", "weight": "Bolder", "size": "Medium" },
        { "type": "TextBlock", "text": "Not set up yet. Open Settings to choose your ntfy server and topics.", "wrap": true }
      ],
      "actions": [ { "type": "Action.Execute", "title": "Settings", "verb": "settings" } ]
    }
    """;

    public const string Messages = """
    {
      "type": "AdaptiveCard",
      "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
      "version": "1.5",
      "body": [
        { "type": "TextBlock", "text": "${title}", "weight": "Bolder", "wrap": false },
        { "type": "TextBlock", "text": "${status}", "isSubtle": true, "$when": "${status != ''}" },
        {
          "type": "Container",
          "$data": "${messages}",
          "separator": true,
          "spacing": "Small",
          "selectAction": { "type": "Action.OpenUrl", "url": "${link}", "tooltip": "${link}" },
          "items": [
            {
              "type": "ColumnSet",
              "columns": [
                { "type": "Column", "width": "stretch", "items": [ { "type": "TextBlock", "text": "${topic}", "color": "Accent", "weight": "Bolder", "size": "Small", "wrap": false } ] },
                { "type": "Column", "width": "auto", "items": [ { "type": "TextBlock", "text": "${ago}", "isSubtle": true, "size": "Small" } ] }
              ]
            },
            { "type": "TextBlock", "text": "${title}", "weight": "Bolder", "color": "${color}", "wrap": true, "maxLines": 1, "spacing": "None", "$when": "${title != ''}" },
            { "type": "TextBlock", "text": "${text}", "color": "${color}", "isSubtle": "${subtle}", "wrap": true, "maxLines": 3, "spacing": "None" },
            { "type": "Image", "url": "${image}", "altText": "${title}", "horizontalAlignment": "Left", "spacing": "Small", "$when": "${image != ''}" },
            { "type": "TextBlock", "text": "${media}", "isSubtle": true, "size": "Small", "spacing": "None", "$when": "${media != ''}" }
          ]
        },
        { "type": "TextBlock", "text": "${more}", "isSubtle": true, "size": "Small", "$when": "${more != ''}" },
        { "type": "TextBlock", "text": "${error}", "color": "Attention", "size": "Small", "wrap": true, "$when": "${error != ''}" },
        { "type": "TextBlock", "text": "${footer}", "isSubtle": true, "size": "Small" }
      ],
      "actions": [
        { "type": "Action.Execute", "title": "Refresh", "verb": "refresh" },
        { "type": "Action.Execute", "title": "Settings", "verb": "settings" }
      ]
    }
    """;
}
