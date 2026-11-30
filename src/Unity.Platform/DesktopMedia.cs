using System.Text.Json.Nodes;
using Unity.Core;
using Windows.Media.Control;
using NAudio.CoreAudioApi;

namespace Unity.Platform;

public sealed class DesktopMedia : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> sessions = [];
    private readonly Dictionary<string, string> tracks = [];
    private sealed class Cover { public JsonObject? Image, Inline; public DateTimeOffset Retry; public Task? Loading; }
    private readonly Dictionary<string, Cover> covers = [];
    private readonly SemaphoreSlim gate = new(1);
    private readonly MMDeviceEnumerator enumerator = new();
    private string? outputDevice;
    private string outputToken = Wire.Id();
    public async Task<JsonObject> PlayersAsync()
    {
        await gate.WaitAsync();
        try
        {
            manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var live = manager.GetSessions().Take(16).ToArray();
            foreach (var old in sessions.Where(x => !live.Contains(x.Value)).Select(x => x.Key).ToArray())
            { sessions.Remove(old); covers.Remove(old); foreach (var key in tracks.Keys.Where(k => k.StartsWith(old + ":")).ToArray()) tracks.Remove(key); }
            var players = new JsonArray();
            foreach (var s in live)
            {
                var id = sessions.FirstOrDefault(x => x.Value.Equals(s)).Key;
                if (s.SourceAppUserModelId.StartsWith("org.unityconnect.", StringComparison.OrdinalIgnoreCase) ||
                    s.SourceAppUserModelId.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                    s.SourceAppUserModelId.Equals(Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase) ||
                    s.SourceAppUserModelId.EndsWith("\\Unity.exe", StringComparison.OrdinalIgnoreCase) || s.SourceAppUserModelId == "Unity") continue;
                if (id == null) { id = Wire.Id(); sessions[id] = s; }
                var props = await s.TryGetMediaPropertiesAsync(); var info = s.GetPlaybackInfo(); var timeline = s.GetTimelineProperties();
                var signature = TrackSignature(props);
                var trackKey = id + ":" + signature;
                if (!tracks.TryGetValue(trackKey, out var track)) { foreach (var k in tracks.Keys.Where(x => x.StartsWith(id + ":")).ToArray()) tracks.Remove(k); tracks[trackKey] = track = Wire.Id(); covers.Remove(id); }
                if (!covers.TryGetValue(id, out var cover)) covers[id] = cover = new();
                if (props.Thumbnail != null && cover.Loading?.IsCompleted != false && cover.Retry <= DateTimeOffset.UtcNow)
                {
                    var thumbnail = props.Thumbnail;
                    // Do not hold up metadata or the playback clock for a slow cover provider.
                    cover.Retry = DateTimeOffset.UtcNow.AddSeconds(3);
                    cover.Loading = Task.Run(async () =>
                    {
                        try
                        {
                            var image = await NativeArtwork.LoadAsync(thumbnail); if (image == null) return;
                            var inline = NativeArtwork.Encode(Convert.FromBase64String(image.Str("data")), 128, 2048);
                            await gate.WaitAsync();
                            try { if (covers.GetValueOrDefault(id) == cover) { cover.Image = image; cover.Inline = inline; cover.Retry = DateTimeOffset.UtcNow.AddSeconds(60); } }
                            finally { gate.Release(); }
                        }
                        catch { /* Unavailable covers retry; media controls stay available. */ }
                    });
                }
                var actions = new JsonArray(); var controls = info.Controls;
                if (controls.IsPlayEnabled) actions.Add("play"); if (controls.IsPauseEnabled) actions.Add("pause");
                if (controls.IsNextEnabled) actions.Add("next"); if (controls.IsPreviousEnabled) actions.Add("previous");
                if (controls.IsPlaybackPositionEnabled) actions.Add("seek");
                var playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                var duration = Math.Clamp((long)timeline.EndTime.TotalMilliseconds, 0, 86400000);
                var position = timeline.Position.TotalMilliseconds;
                var rate = info.PlaybackRate ?? 1;
                if (playing && double.IsFinite(rate) && timeline.LastUpdatedTime > DateTimeOffset.UnixEpoch)
                    position += Math.Max(0, (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalMilliseconds) * rate;
                static string Bound(string text) { while (System.Text.Encoding.UTF8.GetByteCount(text) > 512) text = text[..^1]; return text; }
                var app = Bound(s.SourceAppUserModelId);
                var player = Wire.Object(("origin", "desktop"), ("session", id), ("track_id", track), ("title", Bound(props.Title)), ("artist", Bound(props.Artist)),
                    ("album", Bound(props.AlbumTitle)), ("app_name", app), ("package", app), ("playing", playing),
                    ("active", true), ("duration", duration), ("position", (long)Math.Clamp(position, 0, duration > 0 ? duration : 86400000)),
                    ("actions", actions), ("artwork", cover.Image?.DeepClone()), ("inline_artwork", cover.Inline?.DeepClone()));
                if (cover.Image != null) player["artwork_id"] = cover.Image.Str("id");
                players.Add(player);
            }
            return Wire.Object(("origin", "desktop"), ("players", players));
        }
        finally { gate.Release(); }
    }
    public async Task<JsonObject> ControlAsync(string action, JsonObject data)
    {
        if (action == "refresh") return MediaArtwork.Snapshot(await PlayersAsync());
        await gate.WaitAsync();
        try
        {
            Wire.Require(sessions.TryGetValue(data.Str("session"), out var s) && manager!.GetSessions().Contains(s), "The selected Windows player ended; refresh players");
            bool ok;
            switch (action)
            {
                case "play": ok = await s!.TryPlayAsync(); break;
                case "pause": ok = await s!.TryPauseAsync(); break;
                case "next": ok = await s!.TrySkipNextAsync(); break;
                case "previous": ok = await s!.TrySkipPreviousAsync(); break;
                case "seek": ok = await SeekAsync(s!, data); break;
                default: throw new NotSupportedException("Unsupported media control");
            }
            Wire.Require(ok, "The Windows media app rejected this control"); return Wire.Object(("state", "submitted_to_desktop_player"));
        }
        finally { gate.Release(); }
    }
    private static string TrackSignature(GlobalSystemMediaTransportControlsSessionMediaProperties properties) =>
        properties.Title + "\n" + properties.Artist + "\n" + properties.AlbumTitle;

    private async Task<bool> SeekAsync(GlobalSystemMediaTransportControlsSession session, JsonObject data)
    {
        async Task<bool> SameTrackAsync()
        {
            var signature = TrackSignature(await session.TryGetMediaPropertiesAsync());
            return tracks.GetValueOrDefault(data.Str("session") + ":" + signature) == data.Str("track_id");
        }

        Wire.Require(data.Str("track_id").Length > 0 && await SameTrackAsync(), "The Windows track changed; refresh before seeking");
        var timeline = session.GetTimelineProperties();
        var before = session.GetPlaybackInfo();
        var playing = before.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var requested = data.Num("position", -1);
        Wire.Require(requested is >= 0 and <= 86400000 && requested <= timeline.EndTime.TotalMilliseconds, "Invalid playback position");
        var earliest = Math.Max(timeline.StartTime.Ticks, timeline.MinSeekTime.Ticks);
        var latest = timeline.MaxSeekTime > TimeSpan.Zero ? Math.Min(timeline.EndTime.Ticks, timeline.MaxSeekTime.Ticks) : timeline.EndTime.Ticks;
        Wire.Require(earliest <= latest && before.Controls.IsPlaybackPositionEnabled, "This Windows player cannot seek right now");
        var position = Math.Clamp(TimeSpan.FromMilliseconds(requested).Ticks, earliest, latest);

        if (!await session.TryChangePlaybackPositionAsync(position))
        {
            // A few media apps only accept a position change while paused.
            if (!playing || !before.Controls.IsPauseEnabled || !await SameTrackAsync() || !await session.TryPauseAsync()) return false;
            var resumed = false;
            var sought = false;
            try
            {
                await Task.Delay(200);
                if (await SameTrackAsync()) sought = await session.TryChangePlaybackPositionAsync(position);
            }
            finally { if (await SameTrackAsync()) resumed = await session.TryPlayAsync(); }
            return sought && resumed;
        }

        if (!playing || timeline.EndTime.Ticks - position <= TimeSpan.TicksPerSecond) return true;
        await Task.Delay(450);
        var after = session.GetPlaybackInfo();
        var reached = Math.Abs((session.GetTimelineProperties().Position - TimeSpan.FromTicks(position)).TotalMilliseconds) <= 1500;
        if (after.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused && reached && after.Controls.IsPlayEnabled && await SameTrackAsync())
            return await session.TryPlayAsync();
        return true;
    }
    private readonly object volumeGate = new();
    public JsonObject Volume(string action = "refresh", JsonObject? data = null)
    {
        lock (volumeGate)
        {
            try
            {
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (outputDevice != device.ID) { outputDevice = device.ID; outputToken = Wire.Id(); }
                var endpoint = device.AudioEndpointVolume;
                if (action != "refresh")
                {
                    Wire.Require(data != null && data.Str("source") == "desktop" && data.Str("output") == outputToken, "Windows output changed; refresh volume");
                    if (action == "volume") { var n = data!.Num("volume", -1); Wire.Require(n is >= 0 and <= 100, "Invalid volume"); endpoint.MasterVolumeLevelScalar = n / 100f; }
                    else if (action == "mute")
                    {
                        Wire.Require(!AudioStream.IsRouting, "Stop streaming Windows audio to change its mute setting");
                        endpoint.Mute = data!.Bool("muted");
                    }
                    else throw new NotSupportedException("Unsupported volume control");
                }
                return Wire.Object(("origin", "desktop"), ("available", true), ("output", outputToken), ("name", device.FriendlyName),
                    ("volume", (int)Math.Round(endpoint.MasterVolumeLevelScalar * 100)), ("muted", endpoint.Mute), ("error", ""));
            }
            catch (Exception e) when (action == "refresh") { return Wire.Object(("origin", "desktop"), ("available", false), ("volume", 0), ("muted", false), ("name", "Windows output"), ("error", e.Message[..Math.Min(512, e.Message.Length)])); }
        }
    }
    public void Dispose() { enumerator.Dispose(); }
}
