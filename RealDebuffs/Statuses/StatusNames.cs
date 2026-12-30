using System.Text.RegularExpressions;

namespace RealDebuffs;

/// Status title comparison: strip markup, collapse whitespace, lowercase (Key); Clean has a per-frame fast path.
public static class StatusNames
{
    private static readonly Regex Markup = new(
        @"\[color=[0-9a-z]+\]|\[/color\]|\[glow=[0-9a-z]+\]|\[/glow\]|\[i\]|\[/i\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    /// Readable form: tags removed, whitespace tidied, original casing kept.
    public static string Clean(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";

        // Fast path: no markup char or whitespace means both regexes and Trim would be no-ops.
        bool maybe = false;
        for (int i = 0; i < title.Length; i++)
        {
            char c = title[i];
            if (c == '[' || char.IsWhiteSpace(c)) { maybe = true; break; }
        }
        if (!maybe) return title;

        return Spaces.Replace(Markup.Replace(title, ""), " ").Trim();
    }

    /// Comparison form: Clean plus lowercasing. Empty never matches.
    public static string Key(string? title) => Clean(title).ToLowerInvariant();
}
