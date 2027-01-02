using System.Text;
using System.Text.RegularExpressions;

namespace RealDebuffs.Effects.Framework;

/// Whether the game's own English words for an action or an item say that it is there to restore HP. An attack never is, whatever else it does; nor is what only heals on the side ("Additional Effect"), such as a tank's defences; nor are shields and stronger healing.
public static partial class HealingWords
{
    [GeneratedRegex(@"\bcure potency\s*:|\brestor(e|es|ed|ing)\b[^.:]{0,70}\b(HP|health)\b|\b(HP|health)\b[^.:]{0,20}\bwill be restored|\babsorbs?\b[^.:]{0,45}\bdamage dealt as (\w+ )?HP\b|\babsorbed as (\w+ )?HP\b|\bconverts?\b[^.:]{0,60}\bdamage dealt into HP\b|\bhealing over time\b|\b(grants?|adds|effect:) regen\b|\bHP regeneration\b", RegexOptions.IgnoreCase)]
    private static partial Regex Healing();

    /// An attack, or a shield first of all.
    [GeneratedRegex(@"^(deals|delivers)\b|\bdamage potency\s*:|^[^.]*\bcreating a barrier\b", RegexOptions.IgnoreCase)]
    private static partial Regex Other();

    /// macro: a description in Lumina's macro form, as it reads for someone of this job and level.
    public static bool IsHeal(string macro, uint job, int level)
    {
        string text = Read(macro, job, level); int side = text.IndexOf("Additional Effect", StringComparison.OrdinalIgnoreCase);
        return !Other().IsMatch(text) && Healing().IsMatch(side < 0 ? text : text[..side]);
    }

    /// The plain words. Of an <if([condition],yes,no)> only the half that holds for this job (gnum68) and level (gnum72); both where it asks for anything else.
    public static string Read(string macro, uint job, int level)
    {
        var to = new StringBuilder(macro.Length); int at = 0;
        Words(macro, ref at, to, job, level, false);
        return Regex.Replace(to.ToString(), @"\s+", " ").Trim();
    }

    static void Words(string s, ref int at, StringBuilder to, uint job, int level, bool nested)
    {
        while (at < s.Length)
        {
            char c = s[at];
            if (c == '\\' && at + 1 < s.Length) { to.Append(s[at + 1]); at += 2; }
            else if (nested && (c == ',' || c == ')' && at + 1 < s.Length && s[at + 1] == '>')) return;
            else if (c == '<') Tag(s, ref at, to, job, level);
            else { to.Append(c); at++; }
        }
    }

    static void Tag(string s, ref int at, StringBuilder to, uint job, int level)
    {
        if (string.CompareOrdinal(s, at, "<if(", 0, 4) != 0)
        {
            // a colour, a line break or a name out of another sheet: a gap
            int deep = 0; while (at < s.Length) { char c = s[at++]; if (c == '\\') at++; else if (c == '<') deep++; else if (c == '>' && --deep == 0) break; }
            to.Append(' '); return;
        }
        at += 4; int from = at, open = 0;
        while (at < s.Length && (open > 0 || s[at] != ',')) { if (s[at] == '[') open++; else if (s[at] == ']') open--; at++; }
        bool? holds = Holds(s[from..at], job, level);
        StringBuilder yes = new(), no = new();
        if (at < s.Length) at++;
        Words(s, ref at, yes, job, level, true);
        if (at < s.Length && s[at] == ',') { at++; Words(s, ref at, no, job, level, true); }
        while (at < s.Length && s[at++] != '>') { }
        if (holds != false) to.Append(yes);
        if (holds == null) to.Append(' ');
        if (holds != true) to.Append(no);
    }

    static bool? Holds(string condition, uint job, int level)
    {
        var m = Regex.Match(condition, @"^\[gnum(68|72)(==|>=)(\d+)\]$");
        if (!m.Success) return null;
        long have = m.Groups[1].Value == "68" ? job : level, than = long.Parse(m.Groups[3].Value);
        return m.Groups[2].Value == "==" ? have == than : have >= than;
    }
}
