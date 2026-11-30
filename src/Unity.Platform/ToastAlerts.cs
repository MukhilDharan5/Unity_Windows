using System.Security;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Unity.Core;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Unity.Platform;

/// <summary>Interactive WinRT Toast Notifications with OTP extraction, Open App, Continuity, Hotspot, and exact receipts.</summary>
public sealed class ToastAlerts
{
    public const string Aumid = "Unity.Windows.Desktop";

    private readonly AppResolver resolver;
    private readonly object gate = new();
    private readonly Dictionary<string, DateTimeOffset> suppressDeviceUntil = [];
    private readonly Dictionary<string, string> recentSmsIds = [];
    private readonly Dictionary<string, Action> actionCallbacks = [];
    private readonly bool toastAvailable;

    public Func<string, string, string, Task>? SendReply { get; set; }
    public Func<string, string, string, Task>? InvokeNotificationAction { get; set; }
    public Action<string>? CopyVerificationCode { get; set; }
    public Action<string, string>? ShowFallbackBalloon { get; set; }
    public Func<string, Task>? TurnOnHotspot { get; set; }
    public Action<string>? OpenFile { get; set; }
    public Action<string>? OpenFolder { get; set; }
    public Func<string, Task>? OpenSafeUrl { get; set; }

    public ToastAlerts(AppResolver resolver)
    {
        this.resolver = resolver;
        toastAvailable = EnsureAumidRegistered();
    }

    public void MarkConnected(string deviceId)
    {
        lock (gate) suppressDeviceUntil[deviceId] = DateTimeOffset.UtcNow.AddSeconds(5);
    }

    public void HandleNotificationEvent(string deviceId, JsonObject data, IdentityStore store)
    {
        var id = data.Str("id");
        if (id.Length == 0) return;

        if (data.Bool("removed"))
        {
            RemoveToast("notif:" + deviceId + ":" + id);
            return;
        }

        var smsId = data.Str("sms_id");
        if (smsId.Length > 0)
        {
            lock (gate)
            {
                if (recentSmsIds.ContainsKey(smsId)) return;
                recentSmsIds[smsId] = id;
                if (recentSmsIds.Count > 128) recentSmsIds.Remove(recentSmsIds.First().Key);
            }
        }

        // Suppress initial connect backlog snapshots without muting genuine new alerts.
        if (data["alert"] is JsonValue av && av.TryGetValue<bool>(out var alertFlag) && !alertFlag)
            return;
        lock (gate)
        {
            if (suppressDeviceUntil.TryGetValue(deviceId, out var until) && DateTimeOffset.UtcNow < until)
            {
                if (data["received_at"] != null && data.Num("received_at") < DateTimeOffset.UtcNow.AddSeconds(-8).ToUnixTimeMilliseconds())
                    return;
            }
        }

        var title = data.Str("title", data.Str("app_name", "Phone Notification"));
        var text = data.Str("text");
        var appName = data.Str("app_name", data.Str("app"));
        var package = data.Str("package");
        var tag = ToastTag("notif:" + deviceId + ":" + id);

        var code = VerificationCodes.Extract(title, text, appName);
        if (code != null && store.AutoCopyVerificationCodes)
            CopyVerificationCode?.Invoke(code);

        var actions = new List<(string Label, string Key, Action Callback)>();
        if (code != null)
            actions.Add(($"Copy {code}", RegisterCallback(() => CopyVerificationCode?.Invoke(code)), () => { }));

        var resolvedApp = resolver.Resolve(package, appName);
        if (resolvedApp != null)
            actions.Add(($"Open {resolvedApp.Name}", RegisterCallback(() => AppResolver.Launch(resolvedApp)), () => { }));

        foreach (var act in (data["actions"] as JsonArray ?? []).OfType<JsonObject>().Take(2))
        {
            var label = act.Str("title", act.Str("label", act.Str("id")));
            var actionId = act.Str("id");
            if (label.Length == 0 || actionId.Length == 0) continue;
            actions.Add((label, RegisterCallback(() => _ = InvokeNotificationAction?.Invoke(deviceId, id, actionId)), () => { }));
        }

        var subtitle = appName.Length > 0 && !title.Contains(appName, StringComparison.OrdinalIgnoreCase)
            ? $"{appName} · {title}"
            : title;
        ShowToast(tag, "unity-notif", subtitle, text, actions.Select(a => (a.Label, a.Key)).ToArray());
    }

    public void ShowContinuityOffer(ContinuityService.PendingOffer offer)
    {
        var label = offer.Resolved?.Name ?? offer.Name;
        var title = $"Continue {label}?";
        var body = offer.Title.Length > 0 && offer.Title != label ? offer.Title : $"Opened recently on your phone";
        var actions = new List<(string Label, string Key)>();
        actions.Add(("Continue", RegisterCallback(() =>
        {
            if (offer.Resolved != null) AppResolver.Launch(offer.Resolved);
            else if (Wire.SafeUrl(offer.Url)) _ = OpenSafeUrl?.Invoke(offer.Url);
        })));
        actions.Add(("Dismiss", RegisterCallback(() => { })));
        ShowToast(ToastTag("continuity:" + offer.Id), "unity-continuity", title, body, [.. actions]);
    }

    public void ShowHotspotOffer(HotspotMonitor.HotspotOffer offer)
    {
        var actions = new[]
        {
            ("Turn On Hotspot", RegisterCallback(() => _ = TurnOnHotspot?.Invoke(offer.DeviceId))),
            ("Dismiss", RegisterCallback(() => { }))
        };
        ShowToast(ToastTag("hotspot:" + offer.DeviceId), "unity-hotspot",
            "Windows lost internet access",
            $"Turn on {offer.DeviceName}'s hotspot over Bluetooth?",
            actions);
    }

    public void ShowReceivedFileReceipt(string path)
    {
        var name = Path.GetFileName(path);
        var folder = Path.GetDirectoryName(path) ?? path;
        ShowToast(ToastTag("file:" + Wire.Id()), "unity-receipt", "File received from phone", name,
            ("Open file", RegisterCallback(() => OpenFile?.Invoke(path))),
            ("Open folder", RegisterCallback(() => OpenFolder?.Invoke(folder))));
    }

    public void ShowReceivedUrlReceipt(string url)
    {
        ShowToast(ToastTag("url:" + Wire.Id()), "unity-receipt", "Link from phone", url,
            ("Open link", RegisterCallback(() => _ = OpenSafeUrl?.Invoke(url))));
    }

    public void ShowToast(string tag, string group, string title, string body, params (string Label, string ArgKey)[] buttons)
    {
        if (!toastAvailable)
        {
            ShowFallbackBalloon?.Invoke(title, body);
            return;
        }
        try
        {
            var escapedTitle = SecurityElement.Escape(title) ?? "";
            var escapedBody = SecurityElement.Escape(body) ?? "";
            var actionsXml = buttons.Length == 0
                ? ""
                : "<actions>" + string.Join("", buttons.Take(4).Select(b =>
                    $"<action content=\"{SecurityElement.Escape(b.Label)}\" arguments=\"{SecurityElement.Escape(b.ArgKey)}\" activationType=\"foreground\"/>")) + "</actions>";
            var xml = $"<toast><visual><binding template=\"ToastGeneric\"><text>{escapedTitle}</text><text>{escapedBody}</text></binding></visual>{actionsXml}</toast>";
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            var toast = new ToastNotification(doc) { Tag = tag, Group = group };
            toast.Activated += (_, args) =>
            {
                if (args is ToastActivatedEventArgs act && !string.IsNullOrEmpty(act.Arguments))
                    InvokeRegistered(act.Arguments);
            };
            ToastNotificationManager.CreateToastNotifier(Aumid).Show(toast);
        }
        catch
        {
            ShowFallbackBalloon?.Invoke(title, body);
        }
    }

    public void RemoveToast(string logicalId)
    {
        if (!toastAvailable) return;
        try { ToastNotificationManager.History.Remove(ToastTag(logicalId), "unity-notif", Aumid); }
        catch { }
    }

    public void InvokeRegistered(string key)
    {
        Action? cb;
        lock (gate) actionCallbacks.Remove(key, out cb);
        cb?.Invoke();
    }

    private string RegisterCallback(Action action)
    {
        var key = "act:" + Guid.NewGuid().ToString("N")[..16];
        lock (gate)
        {
            if (actionCallbacks.Count > 256) actionCallbacks.Clear();
            actionCallbacks[key] = action;
        }
        return key;
    }

    private static string ToastTag(string raw) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)))[..16];

    private static bool EnsureAumidRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{Aumid}");
            key.SetValue("DisplayName", "Unity");
            key.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
            var exeDir = AppContext.BaseDirectory;
            var iconPath = Path.Combine(exeDir, "Assets", "Unity.ico");
            if (File.Exists(iconPath)) key.SetValue("IconUri", iconPath);
            // Verify ToastNotifier creation actually works in current user session.
            _ = ToastNotificationManager.CreateToastNotifier(Aumid);
            return true;
        }
        catch { return false; }
    }
}
