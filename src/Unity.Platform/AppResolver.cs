using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Unity.Core;

namespace Unity.Platform;

/// <summary>Resolves Android app package/name hints to installed Windows Start Menu shortcuts, executables, or PWAs.</summary>
public sealed class AppResolver
{
    public sealed record ResolvedApp(string Key, string Name, string TargetPath, string Arguments, bool IsUwpOrShell);

    private static readonly Dictionary<string, (string[] Aliases, string? SafeUrl)> KnownMappings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["com.spotify.music"] = (["Spotify"], "https://open.spotify.com"),
        ["org.mozilla.firefox"] = (["Firefox", "Mozilla Firefox"], null),
        ["com.android.chrome"] = (["Google Chrome", "Chrome"], null),
        ["com.microsoft.emmx"] = (["Microsoft Edge", "Edge"], null),
        ["com.discord"] = (["Discord"], "https://discord.com/app"),
        ["com.slack"] = (["Slack"], null),
        ["com.whatsapp"] = (["WhatsApp"], "https://web.whatsapp.com"),
        ["org.telegram.messenger"] = (["Telegram", "Telegram Desktop"], null),
        ["com.google.android.youtube"] = (["YouTube"], "https://www.youtube.com"),
        ["com.google.android.apps.docs"] = (["Google Docs", "Docs"], "https://docs.google.com"),
        ["com.google.android.apps.maps"] = (["Google Maps", "Maps"], "https://maps.google.com"),
        ["com.microsoft.teams"] = (["Microsoft Teams", "Teams"], "https://teams.microsoft.com"),
        ["us.zoom.videomeetings"] = (["Zoom", "Zoom Workplace"], null),
        ["com.valvesoftware.android.steam.community"] = (["Steam"], null),
        ["md.obsidian"] = (["Obsidian"], null),
        ["com.notion.id"] = (["Notion"], "https://www.notion.so"),
        ["com.reddit.frontpage"] = (["Reddit"], "https://www.reddit.com"),
        ["com.github.android"] = (["GitHub", "GitHub Desktop"], "https://github.com"),
        ["com.google.android.gm"] = (["Gmail", "Outlook", "Mail"], "https://mail.google.com"),
        ["org.videolan.vlc"] = (["VLC", "VLC media player"], null),
    };

    private readonly object gate = new();
    private DateTimeOffset refreshedAt = DateTimeOffset.MinValue;
    private List<ResolvedApp> catalog = [];

    public IReadOnlyList<ResolvedApp> Catalog()
    {
        lock (gate)
        {
            if ((DateTimeOffset.UtcNow - refreshedAt).TotalMinutes < 5 && catalog.Count > 0)
                return catalog;
            catalog = ScanInstalledApps();
            refreshedAt = DateTimeOffset.UtcNow;
            return catalog;
        }
    }

    public ResolvedApp? Resolve(string? package, string? appName, string? fallbackUrl = null)
    {
        var items = Catalog();
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(appName)) candidates.Add(Normalize(appName));
        if (!string.IsNullOrWhiteSpace(package))
        {
            if (KnownMappings.TryGetValue(package.Trim(), out var mapped))
            {
                foreach (var alias in mapped.Aliases) candidates.Add(Normalize(alias));
            }
            var parts = package.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0) candidates.Add(Normalize(parts[^1]));
            if (parts.Length >= 2) candidates.Add(Normalize(parts[^2] + " " + parts[^1]));
        }

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase).Where(c => c.Length >= 2))
        {
            var exact = items.FirstOrDefault(i => Normalize(i.Name).Equals(candidate, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var prefix = items.FirstOrDefault(i => Normalize(i.Name).StartsWith(candidate, StringComparison.OrdinalIgnoreCase));
            if (prefix != null) return prefix;
        }

        if (!string.IsNullOrWhiteSpace(fallbackUrl) && Wire.SafeUrl(fallbackUrl))
            return new ResolvedApp("url:" + fallbackUrl, appName ?? fallbackUrl, fallbackUrl, "", true);

        if (!string.IsNullOrWhiteSpace(package) && KnownMappings.TryGetValue(package.Trim(), out var web) && web.SafeUrl != null)
            return new ResolvedApp("web:" + package, appName ?? web.Aliases[0], web.SafeUrl, "", true);

        return null;
    }

    public static bool Launch(ResolvedApp app)
    {
        try
        {
            if (app.IsUwpOrShell && Wire.SafeUrl(app.TargetPath))
            {
                Process.Start(new ProcessStartInfo(app.TargetPath) { UseShellExecute = true });
                return true;
            }
            if (!File.Exists(app.TargetPath)) return false;
            Process.Start(new ProcessStartInfo(app.TargetPath, app.Arguments) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private static List<ResolvedApp> ScanInstalledApps()
    {
        var results = new Dictionary<string, ResolvedApp>(StringComparer.OrdinalIgnoreCase);
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        };
        foreach (var root in folders)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name) || name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    results.TryAdd(name, new ResolvedApp(file, name, file, "", false));
                }
            }
            catch { }
        }

        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
                if (key == null) continue;
                foreach (var subName in key.GetSubKeyNames())
                {
                    using var sub = key.OpenSubKey(subName);
                    var raw = sub?.GetValue("") as string;
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var path = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                    if (!File.Exists(path)) continue;
                    var friendly = Path.GetFileNameWithoutExtension(subName);
                    results.TryAdd(friendly, new ResolvedApp(path, friendly, path, "", false));
                }
            }
            catch { }
        }
        return [.. results.Values];
    }

    private static string Normalize(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return Regex.Replace(sb.ToString().Trim(), @"\s+", " ");
    }
}
