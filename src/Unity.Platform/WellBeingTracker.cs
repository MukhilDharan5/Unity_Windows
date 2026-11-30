using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Platform;

/// <summary>Tracks Windows foreground screen-time intervals per day and merges combined PC + Phone intervals.</summary>
public sealed class WellBeingTracker : IDisposable
{
    public sealed record UsageInterval(long StartMs, long EndMs, string App, string Name);
    public sealed record AppUsage(string App, string Name, long DurationMs);
    public sealed record CombinedBreakdown(
        string Date,
        long CombinedMs,
        long DesktopTotalMs,
        long PhoneTotalMs,
        long OverlapMs,
        AppUsage[] DesktopApps,
        AppUsage[] PhoneApps);

    private readonly string dir;
    private readonly object gate = new();
    private readonly CancellationTokenSource life = new();
    private Task? samplerTask;
    private List<UsageInterval> intervals = [];
    private string currentDate;
    private string activeApp = "";
    private string activeName = "";
    private long activeStartMs;
    private DateTimeOffset lastFlush = DateTimeOffset.UtcNow;

    public WellBeingTracker(string root)
    {
        dir = Path.Combine(Path.GetFullPath(root), "wellbeing");
        Directory.CreateDirectory(dir);
        currentDate = TodayKey();
        LoadDayLocked(currentDate);
    }

    public void Start() => samplerTask ??= Task.Run(SampleLoopAsync);

    public void RecordInterval(long startMs, long endMs, string app, string name)
    {
        if (endMs <= startMs || string.IsNullOrWhiteSpace(app)) return;
        lock (gate)
        {
            RollDayLocked(DateTimeOffset.FromUnixTimeMilliseconds(endMs));
            intervals.Add(new UsageInterval(startMs, endMs, app, name));
            if (intervals.Count > 4096) intervals.RemoveRange(0, intervals.Count - 4096);
            SaveDayLocked();
        }
    }

    public CombinedBreakdown ComputeCombined(JsonObject? phoneWellbeing)
    {
        List<UsageInterval> desktopSnapshot;
        string dateKey;
        lock (gate)
        {
            FlushActiveLocked(DateTimeOffset.UtcNow);
            dateKey = currentDate;
            desktopSnapshot = [.. intervals];
        }

        var desktopMerged = MergeIntervals(desktopSnapshot.Select(i => (i.StartMs, i.EndMs)));
        var desktopTotal = SumSpans(desktopMerged);

        var desktopByApp = desktopSnapshot
            .GroupBy(i => i.App, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AppUsage(g.Key, g.Select(x => x.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? g.Key, SumSpans(MergeIntervals(g.Select(x => (x.StartMs, x.EndMs))))))
            .OrderByDescending(a => a.DurationMs)
            .ToArray();

        var phoneIntervals = new List<(long Start, long End)>();
        var phoneApps = new List<AppUsage>();
        long reportedPhoneTotal = 0;
        if (phoneWellbeing != null)
        {
            reportedPhoneTotal = phoneWellbeing.Num("total_ms", phoneWellbeing.Num("screen_time_ms", 0));
            foreach (var node in (phoneWellbeing["apps"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var pkg = node.Str("package");
                var name = node.Str("name", pkg);
                var ms = node.Num("screen_time_ms", node.Num("total_ms", 0));
                if (ms > 0) phoneApps.Add(new AppUsage(pkg, name, ms));
                foreach (var iv in (node["intervals"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var s = iv.Num("start_ms", -1);
                    var e = iv.Num("end_ms", -1);
                    if (s >= 0 && e > s) phoneIntervals.Add((s, e));
                }
            }
            foreach (var iv in (phoneWellbeing["intervals"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var s = iv.Num("start_ms", -1);
                var e = iv.Num("end_ms", -1);
                if (s >= 0 && e > s) phoneIntervals.Add((s, e));
            }
        }

        var phoneMerged = MergeIntervals(phoneIntervals);
        var phoneIntervalTotal = phoneMerged.Count > 0 ? SumSpans(phoneMerged) : reportedPhoneTotal;
        long overlap = ComputeOverlap(desktopMerged, phoneMerged);
        long combined = phoneMerged.Count > 0
            ? SumSpans(MergeIntervals(desktopMerged.Concat(phoneMerged)))
            : Math.Max(desktopTotal, desktopTotal + phoneIntervalTotal);

        return new CombinedBreakdown(
            dateKey,
            combined,
            desktopTotal,
            phoneIntervalTotal,
            overlap,
            desktopByApp,
            phoneApps.OrderByDescending(a => a.DurationMs).ToArray());
    }

    public JsonObject BuildSummaryPayload(JsonObject? phoneWellbeing)
    {
        var b = ComputeCombined(phoneWellbeing);
        return Wire.Object(
            ("date", b.Date),
            ("desktop_total_ms", b.DesktopTotalMs),
            ("combined_total_ms", b.CombinedMs),
            ("overlap_ms", b.OverlapMs),
            ("apps", new JsonArray(b.DesktopApps.Take(32).Select(a => (JsonNode)Wire.Object(
                ("app", a.App),
                ("name", a.Name),
                ("screen_time_ms", a.DurationMs))).ToArray())));
    }

    private async Task SampleLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(life.Token))
            {
                var now = DateTimeOffset.UtcNow;
                var nowMs = now.ToUnixTimeMilliseconds();
                var idle = IsUserIdle() || IsWorkstationLocked();
                var (app, name) = idle ? ("", "") : ForegroundApp();
                lock (gate)
                {
                    RollDayLocked(now);
                    if (app != activeApp)
                    {
                        FlushActiveLocked(now);
                        activeApp = app;
                        activeName = name;
                        activeStartMs = app.Length > 0 ? nowMs : 0;
                    }
                    else if (activeApp.Length > 0 && (now - lastFlush).TotalSeconds >= 60)
                    {
                        FlushActiveLocked(now);
                        activeStartMs = nowMs;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void FlushActiveLocked(DateTimeOffset now)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        if (activeApp.Length > 0 && activeStartMs > 0 && nowMs > activeStartMs)
        {
            intervals.Add(new UsageInterval(activeStartMs, nowMs, activeApp, activeName));
            if (intervals.Count > 4096) intervals.RemoveRange(0, intervals.Count - 4096);
            activeStartMs = nowMs;
            lastFlush = now;
            SaveDayLocked();
        }
    }

    private void RollDayLocked(DateTimeOffset now)
    {
        var key = now.LocalDateTime.ToString("yyyy-MM-dd");
        if (key == currentDate) return;
        currentDate = key;
        intervals.Clear();
        LoadDayLocked(currentDate);
    }

    private void LoadDayLocked(string date)
    {
        var file = Path.Combine(dir, date + ".json");
        if (!File.Exists(file)) return;
        try
        {
            var loaded = JsonSerializer.Deserialize<List<UsageInterval>>(File.ReadAllBytes(file));
            if (loaded != null) intervals = loaded.Where(i => i.EndMs > i.StartMs).Take(4096).ToList();
        }
        catch { }
    }

    private void SaveDayLocked()
    {
        try
        {
            var file = Path.Combine(dir, currentDate + ".json");
            File.WriteAllBytes(file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(intervals));
            File.Move(file + ".tmp", file, true);
        }
        catch { }
    }

    private static string TodayKey() => DateTime.Now.ToString("yyyy-MM-dd");

    public static List<(long Start, long End)> MergeIntervals(IEnumerable<(long Start, long End)> raw)
    {
        var ordered = raw.Where(x => x.End > x.Start).OrderBy(x => x.Start).ToList();
        var merged = new List<(long Start, long End)>();
        foreach (var item in ordered)
        {
            if (merged.Count == 0 || item.Start > merged[^1].End) merged.Add(item);
            else if (item.End > merged[^1].End) merged[^1] = (merged[^1].Start, item.End);
        }
        return merged;
    }

    public static long SumSpans(IEnumerable<(long Start, long End)> spans) => spans.Sum(s => s.End - s.Start);

    public static long ComputeOverlap(List<(long Start, long End)> a, List<(long Start, long End)> b)
    {
        long total = 0;
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            var start = Math.Max(a[i].Start, b[j].Start);
            var end = Math.Min(a[i].End, b[j].End);
            if (end > start) total += end - start;
            if (a[i].End < b[j].End) i++;
            else j++;
        }
        return total;
    }

    public static (string App, string Name) ForegroundApp()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return ("", "");
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return ("", "");
            using var proc = Process.GetProcessById((int)pid);
            var name = proc.ProcessName;
            var title = new StringBuilder(256);
            var len = GetWindowText(hwnd, title, title.Capacity);
            var friendly = name;
            try
            {
                var path = proc.MainModule?.FileName;
                if (!string.IsNullOrEmpty(path))
                {
                    var desc = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(desc)) friendly = desc.Trim();
                }
            }
            catch { }
            if (friendly == name && len > 0) friendly = name;
            return (name.ToLowerInvariant(), friendly);
        }
        catch { return ("", ""); }
    }

    private static bool IsUserIdle()
    {
        var lii = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref lii)) return false;
        var idleMs = (uint)Environment.TickCount - lii.Time;
        return idleMs > 120_000;
    }

    private static bool IsWorkstationLocked()
    {
        var desk = OpenInputDesktop(0, false, 0x0001);
        if (desk == IntPtr.Zero) return true;
        CloseDesktop(desk);
        return false;
    }

    [StructLayout(LayoutKind.Sequential)] private struct LastInputInfo { public uint Size; public uint Time; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo plii);
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr hDesktop);

    public void Dispose()
    {
        lock (gate) FlushActiveLocked(DateTimeOffset.UtcNow);
        life.Cancel();
        try { samplerTask?.Wait(1000); } catch { }
        life.Dispose();
    }
}
