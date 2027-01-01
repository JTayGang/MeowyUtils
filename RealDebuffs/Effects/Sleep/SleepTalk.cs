using System.Text;

namespace RealDebuffs.Effects;

/// What comes out of someone who is asleep: whatever they say turns into snoring. Only the words change, never who hears them.
public static class SleepTalk
{
    /// The chat commands that carry words to others, by every English name; the host adds the names the client's own language has for them.
    public static readonly string[] Spoken =
    [
        "/say", "/s", "/yell", "/y", "/shout", "/sh", "/party", "/p", "/alliance", "/a", "/freecompany", "/fc", "/pvpteam", "/pt", "/beginner", "/b", "/novice", "/n",
        "/emote", "/em", "/reply", "/r", "/linkshell", "/l", "/cwlinkshell", "/cwl",
        .. Enumerable.Range(1, 8).SelectMany(i => new[] { $"/linkshell{i}", $"/l{i}", $"/cwlinkshell{i}", $"/cwl{i}" }),
    ];

    /// These name the one they are meant for first.
    public static readonly string[] Whispered = ["/tell", "/t"];

    /// Where the words begin in what was typed, in bytes; -1: nothing is said (another command, or a change of channel), so it goes out as it is.
    public static int WordsAt(ReadOnlySpan<byte> typed, IReadOnlySet<string> spoken, IReadOnlySet<string> whispered)
    {
        int at = Skip(typed, 0);
        if (at >= typed.Length) return -1;
        if (typed[at] != (byte)'/') return at;
        int end = Word(typed, at);
        string command = Encoding.UTF8.GetString(typed[at..end]).ToLowerInvariant();
        bool whisper = whispered.Contains(command);
        if (!whisper && !spoken.Contains(command)) return -1;
        at = Skip(typed, end);
        if (whisper && at < typed.Length)
        {
            // <t> and its like are one word, a name is two: "Forename Surname@World"
            bool mark = typed[at] == (byte)'<';
            at = Skip(typed, Word(typed, at));
            if (!mark) at = Skip(typed, Word(typed, at));
        }
        return at < typed.Length ? at : -1;
    }

    /// One breath: "zzz..." of any length, now and then a snore. Never the same twice running.
    public static string Breath(Random random, string? last)
    {
        string now;
        do now = random.Next(5) == 0 ? "*snores*" : new string('z', random.Next(3, 15)) + "..."; while (now == last);
        return now;
    }

    static int Skip(ReadOnlySpan<byte> s, int at) { while (at < s.Length && s[at] == (byte)' ') at++; return at; }
    static int Word(ReadOnlySpan<byte> s, int at) { while (at < s.Length && s[at] != (byte)' ') at++; return at; }
}
