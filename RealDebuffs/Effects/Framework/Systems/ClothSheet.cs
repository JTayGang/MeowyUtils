namespace RealDebuffs.Effects.Framework;

/// A piece of cloth: a net of points that hardly stretches, buckles as soon as it is pushed together, and catches the air. Any unit will do (screen heights, yalms).
/// Whoever owns it holds some of the points (Free 0) and moves those in Hold; Press keeps it out of what it lies against.
internal sealed class ClothSheet
{
    public readonly int Cols, Rows;
    /// Row after row. Slack: how far it is pushed together there, 0..1, for the creases that are too fine for the net.
    public readonly Vector3[] At, Speed;
    public readonly float[] Free, Slack;
    /// Its size when it lies flat.
    public float Wide { get; private set; }
    public float Long { get; private set; }

    public Vector3 Gravity;
    /// How much of its speed it loses in a second; and how hard the air (moving as Air says) pushes on its face.
    public float Loss = 0.6f, Catch = 6f;
    /// How much it minds being pushed together, and being bent: 0..1.
    public float Crush = 0.10f, Stiff = 0.05f;
    public Func<Vector3, Vector3>? Air;
    /// More that pulls at a point.
    public Func<int, Vector3>? Pull;
    /// At every small step, with its length: moves what is held; and, after it has given way, corrects a point that got into something (true: it lies against it, and drags).
    public Action<float>? Hold;
    public delegate bool Presser(ref Vector3 at);
    public Presser? Press;

    readonly Vector3[] _was;
    const float Small = 1f / 165f;
    const int Most = 10, Passes = 2;

    /// Moved in steps of one length whatever the frame rate, so that it behaves the same at any; Drawn then gives where it is between two of them. Not for what hangs on something that moves, which it would trail behind.
    public bool Even;
    float _owed;
    public Vector3 Drawn(int i) => Even ? Vector3.Lerp(_was[i], At[i], _owed / Small) : At[i];

    public ClothSheet(int cols, int rows)
    {
        Cols = cols; Rows = rows; int n = cols * rows;
        At = new Vector3[n]; Speed = new Vector3[n]; _was = new Vector3[n]; Free = new float[n]; Slack = new float[n];
    }

    public int Index(int col, int row) => row * Cols + col;

    /// Lays it out anew, at rest. place: from how far along (0..1) and down (0..1).
    public void Lay(float wide, float length, Func<float, float, Vector3> place)
    {
        Wide = wide; Long = length; _owed = 0f;
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Cols; c++) { int i = Index(c, r); At[i] = _was[i] = place(c / (Cols - 1f), r / (Rows - 1f)); Speed[i] = Vector3.Zero; Free[i] = 1f; Slack[i] = 0f; }
    }

    /// Carries all of it along, as when the character is moved elsewhere at once.
    public void Shift(Vector3 by) { for (int i = 0; i < At.Length; i++) { At[i] += by; _was[i] += by; } }

    public void Step(float dt)
    {
        if (dt <= 0f) return;
        int n = Math.Clamp((int)Ceiling(dt / Small), 1, Most);
        if (Even) { _owed = Min(_owed + dt, Small * Most); n = (int)(_owed / Small); _owed -= n * Small; if (n == 0) return; }
        float h = Even ? Small : dt / n, keep = Exp(-Loss * h), across = Wide / (Cols - 1), down = Long / (Rows - 1), slant = Sqrt(across * across + down * down);
        for (int k = 0; k < n; k++)
        {
            for (int r = 0; r < Rows; r++)
                for (int c = 0; c < Cols; c++)
                {
                    int i = Index(c, r); _was[i] = At[i]; if (Free[i] <= 0f) continue;
                    Vector3 a = Gravity; if (Pull != null) a += Pull(i);
                    Vector3 v = Speed[i] + a * h;
                    if (Catch > 0f)
                    {
                        Vector3 face = Vector3.Cross(At[Index(Math.Min(c + 1, Cols - 1), r)] - At[Index(Math.Max(c - 1, 0), r)], At[Index(c, Math.Min(r + 1, Rows - 1))] - At[Index(c, Math.Max(r - 1, 0))]);
                        float l = face.Length(); if (l > 1e-9f) { face /= l; v += face * (Vector3.Dot((Air?.Invoke(At[i]) ?? Vector3.Zero) - v, face) * (1f - Exp(-Catch * h))); }
                    }
                    Speed[i] = v * keep; At[i] += Speed[i] * h;
                }
            Hold?.Invoke(h);
            for (int p = 0; p < Passes; p++)
            {
                // there and back, so that it gives way to both sides alike; and in the same order at every step, or what is stretched too far would flicker between two answers
                bool back = (p & 1) != 0;
                for (int q = 0; q < At.Length; q++)
                {
                    int i = back ? At.Length - 1 - q : q, r = i / Cols, c = i - r * Cols;
                    if (c + 1 < Cols) Tie(i, i + 1, across, 1f, Crush);
                    if (r + 1 < Rows) Tie(i, i + Cols, down, 1f, Crush);
                    if (c + 1 < Cols && r + 1 < Rows) { Tie(i, i + Cols + 1, slant, 0.35f, 0.25f * Crush); Tie(i + 1, i + Cols, slant, 0.35f, 0.25f * Crush); }
                    if (c + 2 < Cols) Tie(i, i + 2, 2f * across, 0f, Stiff);
                    if (r + 2 < Rows) Tie(i, i + 2 * Cols, 2f * down, 0f, Stiff);
                }
            }
            for (int i = 0; i < At.Length; i++)
            {
                bool lies = Free[i] > 0f && Press != null && Press(ref At[i]);
                Speed[i] = (At[i] - _was[i]) / h * (lies ? 0.90f : 1f);
            }
        }
        for (int i = 0; i < At.Length; i++)
        {
            int r = i / Cols, c = i - r * Cols; float s = 0f;
            s = Max(s, 1f - Vector3.Distance(At[Index(Math.Min(c + 1, Cols - 1), r)], At[Index(Math.Max(c - 1, 0), r)]) / (across * (c > 0 && c < Cols - 1 ? 2f : 1f)));
            s = Max(s, 1f - Vector3.Distance(At[Index(c, Math.Min(r + 1, Rows - 1))], At[Index(c, Math.Max(r - 1, 0))]) / (down * (r > 0 && r < Rows - 1 ? 2f : 1f)));
            Slack[i] += (Saturate(s) - Slack[i]) * (1f - Exp(-dt * 14f));
        }
    }

    /// Brings two points toward their distance: fully by `pulled` when they are too far apart, by `pushed` when too near.
    void Tie(int a, int b, float rest, float pulled, float pushed)
    {
        float wa = Free[a], wb = Free[b], w = wa + wb; if (w <= 0f) return;
        Vector3 d = At[b] - At[a]; float l = d.Length(); if (l < 1e-7f) return;
        float by = (l - rest) / l * (l > rest ? pulled : pushed); if (by == 0f) return;
        d *= by / w; At[a] += d * wa; At[b] -= d * wb;
    }
}
