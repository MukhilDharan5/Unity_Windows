using System.Text.RegularExpressions;

namespace Unity.Platform;

/// <summary>Extracts short-lived verification / OTP codes from incoming notification text.</summary>
public static partial class VerificationCodes
{
    private static readonly string[] PositiveHints =
    [
        "otp", "one-time", "one time", "verification", "verify", "passcode", "pin", "code",
        "security", "login", "sign-in", "sign in", "2fa", "mfa", "auth", "confirm", "confirmation"
    ];

    private static readonly string[] NegativeHints =
    [
        "order", "invoice", "tracking", "shipment", "total", "balance", "rs.", "inr", "usd",
        "eur", "amount", "paid", "debited", "credited", "a/c", "account", "card ending", "ext.",
        "extension", "zip", "postal", "pin code", "pincode", "port", "flight", "pnr"
    ];

    public static string? Extract(string? title, string? text, string? appName = null)
    {
        var combined = $"{title ?? ""} {text ?? ""}".Trim();
        if (combined.Length == 0 || combined.Length > 2048) return null;
        var lower = combined.ToLowerInvariant();
        if (!PositiveHints.Any(h => lower.Contains(h, StringComparison.Ordinal)))
            return null;

        // Pattern 1: explicit keyword followed cleanly by alphanumeric/numeric 4-8 char code.
        foreach (Match match in ExplicitKeywordRegex().Matches(combined))
        {
            var candidate = match.Groups["code"].Value.Trim('-');
            if (IsPlausibleCode(candidate, combined, match.Index))
                return candidate.Replace("-", "");
        }

        // Pattern 2: G-123456 or numeric 4-8 digits adjacent to verification phrasing.
        foreach (Match match in DigitCodeRegex().Matches(combined))
        {
            var candidate = match.Groups["code"].Value;
            if (IsPlausibleCode(candidate, combined, match.Index))
                return candidate;
        }
        return null;
    }

    private static bool IsPlausibleCode(string candidate, string fullText, int index)
    {
        var clean = candidate.Replace("-", "");
        if (clean.Length is < 4 or > 8) return false;
        if (!clean.Any(char.IsDigit)) return false;
        // Reject phone fragments or currency amounts right before the match.
        var beforeStart = Math.Max(0, index - 20);
        var contextBefore = fullText[beforeStart..index].ToLowerInvariant();
        if (contextBefore.Contains('$') || contextBefore.Contains('€') || contextBefore.Contains('₹') ||
            contextBefore.Contains('£') || contextBefore.Contains("rs ") || contextBefore.Contains("inr "))
            return false;
        if (NegativeHints.Any(h => contextBefore.EndsWith(h, StringComparison.Ordinal) || contextBefore.Contains(h + " ", StringComparison.Ordinal)))
            return false;
        // Reject standalone common calendar years (1900..2099) unless accompanied by "G-" or dashed format.
        if (!candidate.Contains('-') && clean.Length == 4 && int.TryParse(clean, out var yr) && yr is >= 1950 and <= 2099)
        {
            var around = fullText[Math.Max(0, index - 8)..Math.Min(fullText.Length, index + candidate.Length + 8)].ToLowerInvariant();
            if (!around.Contains("code") && !around.Contains("otp") && !around.Contains("pin")) return false;
        }
        return true;
    }

    [GeneratedRegex(@"(?:code|otp|pin|passcode|password)\s*(?:is|:|=|-)?\s*(?<code>(?>G-\d{6}|\d{3}-\d{3}|\d{4,8}|[A-Z0-9]{6,8}))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ExplicitKeywordRegex();

    [GeneratedRegex(@"\b(?:G-)?(?<code>\d{4,8})\b", RegexOptions.Compiled)]
    private static partial Regex DigitCodeRegex();
}
