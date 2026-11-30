using System.Text.Json.Nodes;
using Microsoft.Win32;
using Unity.Core;

namespace Unity.Platform;

/// <summary>Bidirectional App Continuity between Windows and Android across session lock and incoming events.</summary>
public sealed class ContinuityService : IDisposable
{
    public sealed record PendingOffer(string Id, string DeviceId, string Package, string Name, string Title, string Url, AppResolver.ResolvedApp? Resolved, DateTimeOffset Expires);

    private readonly UnityHost host;
    private readonly AppResolver resolver;
    private readonly FirefoxBridge? firefox;
    private readonly object gate = new();
    private readonly Dictionary<string, DateTimeOffset> seenIds = [];
    private string lastActiveApp = "";
    private string lastActiveName = "";
    private bool hooked;

    public event Action<PendingOffer>? OfferReceived;

    public ContinuityService(UnityHost host, AppResolver resolver, FirefoxBridge? firefox = null)
    {
        this.host = host;
        this.resolver = resolver;
        this.firefox = firefox;
        this.host.Received += OnHostReceived;
    }

    public void Start()
    {
        if (hooked) return;
        try
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            hooked = true;
        }
        catch { }
    }

    public void CaptureForegroundBeforeLock()
    {
        if (!host.Store.ContinuityEnabled) return;
        var (app, name) = WellBeingTracker.ForegroundApp();
        if (!string.IsNullOrWhiteSpace(app))
        {
            lock (gate) { lastActiveApp = app; lastActiveName = name; }
        }
    }

    public async Task OnDesktopLockedAsync()
    {
        if (!host.Store.ContinuityEnabled) return;
        string app, name;
        lock (gate)
        {
            app = lastActiveApp;
            name = lastActiveName;
        }
        if (string.IsNullOrEmpty(app))
        {
            (app, name) = WellBeingTracker.ForegroundApp();
        }
        if (string.IsNullOrWhiteSpace(app) || app is "lockapp" or "logonui" or "unity.desktop") return;

        string activeUrl = "";
        if (app.Contains("firefox", StringComparison.OrdinalIgnoreCase) && firefox != null)
        {
            activeUrl = TryGetActiveFirefoxUrl();
        }

        var payload = Wire.Object(
            ("version", 1),
            ("origin", "desktop"),
            ("id", Wire.Id()),
            ("package", MapDesktopPackageHint(app)),
            ("name", name),
            ("title", name),
            ("url", activeUrl));

        foreach (var session in host.Sessions.Where(s => s.Allows("continuity")))
        {
            try { await session.SendEventAsync("continuity", payload); }
            catch { }
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
            _ = Task.Run(OnDesktopLockedAsync);
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
            CaptureForegroundBeforeLock();
    }

    private void OnHostReceived(string deviceId, string feature, JsonObject data)
    {
        if (feature != "continuity" || !host.Store.ContinuityEnabled) return;
        var id = data.Str("id");
        if (string.IsNullOrEmpty(id)) return;
        var now = DateTimeOffset.UtcNow;
        lock (gate)
        {
            foreach (var expired in seenIds.Where(kv => kv.Value < now).Select(kv => kv.Key).ToArray())
                seenIds.Remove(expired);
            if (seenIds.ContainsKey(id)) return;
            seenIds[id] = now.AddSeconds(60);
        }

        var package = data.Str("package");
        var name = data.Str("name", package);
        var title = data.Str("title");
        var url = data.Str("url");
        var resolved = resolver.Resolve(package, name, url);
        var offer = new PendingOffer(id, deviceId, package, name, title, url, resolved, now.AddSeconds(60));
        OfferReceived?.Invoke(offer);
    }

    private string TryGetActiveFirefoxUrl()
    {
        try
        {
            var status = firefox!.Status();
            foreach (var profile in (status["profiles"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var summary = profile["summary"] as JsonObject;
                var activeId = summary.Str("activeId");
                foreach (var ctx in (summary?["contexts"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    if (ctx.Str("id") == activeId && Wire.SafeUrl(ctx.Str("url")))
                        return ctx.Str("url");
                }
            }
        }
        catch { }
        return "";
    }

    private static string MapDesktopPackageHint(string processName) => processName.ToLowerInvariant() switch
    {
        "firefox" => "org.mozilla.firefox",
        "chrome" => "com.android.chrome",
        "msedge" => "com.microsoft.emmx",
        "spotify" => "com.spotify.music",
        "discord" => "com.discord",
        "slack" => "com.slack",
        "telegram" => "org.telegram.messenger",
        "whatsapp.root" or "whatsapp" => "com.whatsapp",
        "vlc" => "org.videolan.vlc",
        _ => processName.ToLowerInvariant()
    };

    public void Dispose()
    {
        host.Received -= OnHostReceived;
        if (hooked)
        {
            try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
            hooked = false;
        }
    }
}
