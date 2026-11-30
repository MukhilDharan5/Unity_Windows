using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Unity.Core;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Unity.Platform;

/// <summary>Phone-native players in Windows Now Playing, without local audio.</summary>
public sealed class PhoneMediaPublisher : IDisposable
{
    private sealed class Entry : IDisposable
    {
        public MediaPlayer Player = new();
        public SystemMediaTransportControls Controls;
        public JsonObject State = new();
        public string Artwork = "";
        public InMemoryRandomAccessStream? Cover;
        public Entry() { Player.CommandManager.IsEnabled = false; Controls = Player.SystemMediaTransportControls; Controls.IsEnabled = true; }
        public void Dispose() { Controls.IsEnabled = false; Controls.DisplayUpdater.ClearAll(); Player.Dispose(); Cover?.Dispose(); }
    }
    private readonly UnityHost host;
    private readonly object gate = new();
    private readonly Dictionary<(string Device, string Session), Entry> entries = [];
    private bool disposed;
    public PhoneMediaPublisher(UnityHost host)
    {
        Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID("org.unityconnect.Windows"));
        this.host = host; host.Changed += Update;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    private void Update()
    {
        lock (gate)
        {
            if (disposed) return;
            var live = new HashSet<(string, string)>();
            foreach (var device in host.Devices().Where(d => d.Links.Length > 0 && host.Sessions.Any(s => s.DeviceId == d.Id && s.Allows("media"))))
            foreach (var state in (device.State["media"]?["players"] as JsonArray ?? new()).OfType<JsonObject>())
            {
                if (state.Str("origin") != "phone" || !Wire.IsHex(state.Str("session"), 32)) continue;
                var key = (device.Id, state.Str("session")); live.Add(key);
                try
                {
                    if (!entries.TryGetValue(key, out var entry))
                    {
                        entry = new(); entries[key] = entry;
                        entry.Controls.ButtonPressed += (sender, args) =>
                        {
                            var action = args.Button switch { SystemMediaTransportControlsButton.Play => "play", SystemMediaTransportControlsButton.Pause => "pause", SystemMediaTransportControlsButton.Next => "next", SystemMediaTransportControlsButton.Previous => "previous", _ => "" };
                            if (action.Length > 0) _ = ControlAsync(key, action);
                        };
                        entry.Controls.PlaybackPositionChangeRequested += (sender, args) => _ = ControlAsync(key, "seek", (long)args.RequestedPlaybackPosition.TotalMilliseconds);
                    }
                    entry.State = (JsonObject)state.DeepClone(); var controls = entry.Controls;
                    var actions = (state["actions"] as JsonArray ?? new()).Select(x => x!.GetValue<string>()).ToHashSet();
                    controls.IsPlayEnabled = actions.Contains("play"); controls.IsPauseEnabled = actions.Contains("pause");
                    controls.IsNextEnabled = actions.Contains("next"); controls.IsPreviousEnabled = actions.Contains("previous");
                    controls.PlaybackStatus = state.Bool("playing") ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
                    var display = controls.DisplayUpdater; display.Type = MediaPlaybackType.Music;
                    display.MusicProperties.Title = state.Str("title"); display.MusicProperties.Artist = state.Str("artist"); display.MusicProperties.AlbumTitle = state.Str("album");
                    var coverId = state["artwork"] is JsonObject art ? state.Str("artwork_id") + ":" + art.Num("width") + ":" + art.Num("height") + ":" + art.Str("data").Length : "";
                    if (entry.Artwork != coverId)
                    {
                        entry.Artwork = coverId; display.Thumbnail = null; entry.Cover?.Dispose(); entry.Cover = null;
                        if (state["artwork"] is JsonObject artwork)
                        {
                            var bytes = MediaArtwork.Decode(artwork); var stream = new InMemoryRandomAccessStream();
                            stream.WriteAsync(bytes.AsBuffer()).AsTask().GetAwaiter().GetResult(); stream.Seek(0);
                            entry.Cover = stream; display.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
                        }
                    }
                    display.Update();
                    var duration = TimeSpan.FromMilliseconds(state.Num("duration"));
                    controls.UpdateTimelineProperties(new() { StartTime = TimeSpan.Zero, EndTime = duration, MinSeekTime = TimeSpan.Zero,
                        MaxSeekTime = actions.Contains("seek") ? duration : TimeSpan.Zero, Position = TimeSpan.FromMilliseconds(Math.Clamp(state.Num("position"), 0, (long)duration.TotalMilliseconds)) });
                }
                catch (Exception e) { host.Report("Phone Now Playing: " + e.Message); if (entries.Remove(key, out var failed)) failed.Dispose(); }
            }
            foreach (var key in entries.Keys.Where(k => !live.Contains(k)).ToArray()) { entries[key].Dispose(); entries.Remove(key); }
        }
    }
    private async Task ControlAsync((string Device, string Session) key, string action, long position = 0)
    {
        try
        {
            JsonObject data;
            lock (gate)
            {
                if (disposed || !entries.TryGetValue(key, out var entry)) return;
                if ((entry.State["actions"] as JsonArray)?.Any(a => a?.GetValue<string>() == action) != true) return;
                data = Wire.Object(("session", key.Session));
                if (action == "seek") { Wire.Require(position >= 0 && position <= entry.State.Num("duration"), "Invalid phone seek"); data["position"] = position; data["track_id"] = entry.State.Str("track_id"); }
            }
            await host.Select(key.Device, "media").CommandAsync("media", action, data);
        }
        catch (Exception e) { host.Report("Phone media control: " + e.Message); }
    }
    public void Dispose()
    {
        host.Changed -= Update;
        lock (gate) { disposed = true; foreach (var entry in entries.Values) entry.Dispose(); entries.Clear(); }
    }
}
