namespace RealDebuffs.Effects.Framework;

/// The way out of a hold that stops the character: shortly after it has them they get a few seconds to tap their way free. Free, whatever has them lets go;
/// if not, it keeps them for another while and they may try again. Every try is easier than the one before, down to a tap a second; it never lets go by itself. Plain arithmetic; the host says who is held and hands in the taps, EscapePopup shows it.
public sealed class EscapeTrial
{
    /// Seconds from being caught to the first try; that a try lasts; and that it keeps them after one that failed. The last Ready of either wait say that a try is coming.
    public const float First = 1.6f, Lasts = 4f, Extension = 10f, Ready = 1.1f;
    /// Taps a second, kept up for the whole of it, that each try takes, and every one after those as the last; and how much slips back in a second.
    static readonly float[] Pace = [7f, 5.8f, 4.6f, 3.5f, 2.5f, 1.7f, 1f];
    public const float Slips = 0.08f;
    /// What a tap is worth in this try.
    float PerTap => (1f + Slips * Lasts) / (Lasts * Pace[Math.Min(_failed, Pace.Length - 1)]);
    /// Seconds the outcome stays to be seen.
    public const float Shows = 35f / 30f;

    float _wait = First, _left, _shown, _vigour;
    int _failed;      // tries, since this hold began
    bool _held;

    /// Taps count now.
    public bool Open { get; private set; }
    /// Whatever holds them is to let go: true until nothing has them any more.
    public bool Freed { get; private set; }
    /// How far they have got, and how much of the time is left, 0..1.
    public float Progress { get; private set; }
    public float TimeLeft => Max(0f, _left / Lasts);
    /// Seconds since it was announced that a try is coming, since the try began, and since it was decided; -1 when it is not the time for that.
    public float ReadyAge => _held && !Open && !Freed && _shown <= 0f && _wait < Ready ? Ready - _wait : -1f;
    public float Age { get; private set; }
    public float OutcomeAge => _shown > 0f ? Shows - _shown : -1f;
    /// How it went: whether they tapped themselves free.
    public bool Won { get; private set; }
    /// How hard they fight the hold, 0..1, for the body (BodyHold.Effort): only by their own taps during a try, the quicker the harder, and dying down when they stop.
    public float Effort => Open ? _vigour : 0f;

    /// Once a frame. captive: something has them fast that lets go only for this. ours: it is this plugin that stops them, and not the game itself; until then all of it waits.
    public void Update(float dt, bool captive, bool ours, int taps)
    {
        _shown = Max(0f, _shown - dt); Age += dt; _held = captive;
        if (!captive) { _wait = First; _failed = 0; Open = Freed = false; if (_shown <= 0f) Progress = 0f; _vigour = 0f; return; }
        if (!ours && !Open) _wait = Max(_wait, Ready);      // it is announced anew
        if (!ours || Freed) return;
        if (!Open)
        {
            if ((_wait -= dt) > 0f) return;
            Open = true; _left = Lasts; Progress = _vigour = _shown = Age = 0f;
            return;     // a tap from before it was there is none
        }
        _vigour = Saturate(_vigour * Exp(-dt * 1.6f) + 0.24f * taps);
        Progress = Saturate(Progress + taps * PerTap - Slips * dt);
        _left -= dt;
        bool won = Progress >= 1f - 1e-4f;
        if (!won && _left > 0f) return;
        Open = false; _shown = Shows;
        if (!won) { _failed++; _wait = Extension; }
        Won = won; Freed = won;
    }
}
