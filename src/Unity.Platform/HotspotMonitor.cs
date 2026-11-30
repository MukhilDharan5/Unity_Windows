using System.Text.Json.Nodes;
using Unity.Core;
using Windows.Networking.Connectivity;

namespace Unity.Platform;

/// <summary>Monitors Windows internet connectivity loss and offers Bluetooth phone hotspot activation.</summary>
public sealed class HotspotMonitor : IDisposable
{
    public sealed record HotspotOffer(string DeviceId, string DeviceName);

    private readonly UnityHost host;
    private readonly CancellationTokenSource life = new();
    private DateTimeOffset lastPromptAt = DateTimeOffset.MinValue;
    private bool wasOnline = true;
    private bool subscribed;

    public event Action<HotspotOffer>? HotspotPromptSuggested;

    public HotspotMonitor(UnityHost host)
    {
        this.host = host;
    }

    public void Start()
    {
        wasOnline = HasInternet();
        if (!subscribed)
        {
            try
            {
                NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
                subscribed = true;
            }
            catch { }
        }
        _ = Task.Run(MonitorLoopAsync);
    }

    public static bool HasInternet()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            return profile?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
        }
        catch { return true; }
    }

    public void CheckNow(bool? overrideOnline = null)
    {
        if (!host.Store.HotspotPromptEnabled) return;
        var online = overrideOnline ?? HasInternet();
        var transitionedOffline = wasOnline && !online;
        wasOnline = online;
        if (online) return;
        if (!transitionedOffline && (DateTimeOffset.UtcNow - lastPromptAt).TotalMinutes < 5) return;

        var candidate = FindEligiblePhone();
        if (candidate == null) return;
        lastPromptAt = DateTimeOffset.UtcNow;
        HotspotPromptSuggested?.Invoke(candidate);
    }

    public HotspotOffer? FindEligiblePhone()
    {
        foreach (var device in host.Devices())
        {
            if (!device.Links.Contains("bluetooth")) continue;
            var btSession = host.Sessions.FirstOrDefault(s => s.DeviceId == device.Id && s.Kind == "bluetooth");
            if (btSession == null) continue;
            var canRoutine = btSession.Allows("samsung_routines", true);
            var canHotspot = btSession.Allows("hotspot", true);
            if (!canRoutine && !canHotspot) continue;
            if (device.State["phone_connectivity"] is JsonObject pc && pc.Bool("hotspot_enabled"))
                continue;
            return new HotspotOffer(device.Id, device.Name);
        }
        return null;
    }

    public async Task<JsonObject> TurnOnHotspotAsync(string deviceId)
    {
        var btSession = host.Select(deviceId, "samsung_routines", "bluetooth");
        return await btSession.CommandAsync("samsung_routines", "hotspot_on");
    }

    private void OnNetworkStatusChanged(object? sender) => CheckNow();

    private async Task MonitorLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            while (await timer.WaitForNextTickAsync(life.Token))
                CheckNow();
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        life.Cancel();
        if (subscribed)
        {
            try { NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged; } catch { }
            subscribed = false;
        }
        life.Dispose();
    }
}
