using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Posing;

/// Shows the character held in one of the postures for as long as it is asked for, every frame (BodyPoser.Preview). Unmirrored, and as near as may be to how it is written down.
internal sealed class PosePreview(BodyPoser poser)
{
    readonly Dictionary<(string, int), int> _choices = [];

    public string Status => poser.Status;

    public void Show(string list, int index)
    {
        bool pin = list == "Pins"; Posture way = pin ? Posture.Pins[index].Way : list == "Hung" ? Posture.Hung[index] : Posture.All[index];
        if (!_choices.TryGetValue((list, index), out int choice)) _choices[(list, index)] = choice = Calmest(pin ? index : -1);
        int mask = pin ? Posture.Pins[index].Held : 15;
        if (!pin) foreach (int m in (ReadOnlySpan<int>)[15, 3, 12, 5, 1, 4]) if (way.Suits(m)) { mask = m; break; }
        poser.Preview(way, way.Style == HoldStyle.PinToGround ? HoldTake.Pin : list == "Hung" ? HoldTake.Hang : HoldTake.Lift, mask, choice);
    }

    /// The choice that varies a posture least (Posture.Vary): one that gives this pin, or any that has no arm reaching out by itself.
    static int Calmest(int pin)
    {
        int best = 0; float least = float.MaxValue;
        for (int c = pin >= Posture.FirstMired ? Posture.Mired : 0, end = c + 40000; c < end; c++)
        {
            if (Posture.Mirrored(c)) continue;
            float off = 0f; for (int k = 1; k <= 7; k++) { float v = HashRange(c * 31 + k, -1f, 1f); off += v * v; }
            if (off >= least || (pin >= 0 ? Posture.PinOf(c) != pin : Posture.Reaching(c) != 0)) continue;
            least = off; best = c;
        }
        return best;
    }
}
