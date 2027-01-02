namespace RealDebuffs.Effects.Framework.Materials;

/// Blind on the screen: a sheet of cloth, moved as cloth (ClothSheet). It drops in front of the eyes bunched and billowing, is drawn out to both sides and hauled tight over brow and nose, stirs with every breath
/// and sways when the head turns; in the end the knot gives, one side before the other, and it slides off.
/// Measured in screen heights: x from the middle of the screen, y down from its top, z toward the viewer.
internal sealed class Drape
{
    const int Cols = 42, Rows = 24;
    const float Falls = 0.80f, Pulled = 0.72f, Tight = 0.50f;      // seconds: until it hangs, when it begins to be pulled, and how long that takes
    const float Beyond = 0.24f, Gathered = 0.50f;                  // how far out of sight it is held, and how much of its height is left there
    /// Seconds from the knot giving until it is out of sight.
    public const float Gone = 1.5f;

    readonly ClothSheet _net = new(Cols, Rows);
    readonly Vector3[] _px = new Vector3[Cols * Rows];
    float _aspect, _age, _left, _length, _taut, _lurch, _nextLurch, _lurchAt, _hang; int _seed, _lurches;
    Vector3 _was; bool _looked; Vector2 _turn;

    public Drape()
    {
        _net.Even = true; _net.Hold = Held; _net.Press = Against;
        _net.Air = at => new(_turn.X + 0.10f * Sin(_age * 1.3f + at.X * 2.1f + _seed), _turn.Y, 0.60f * Sin(_age * 1.9f + at.X * 3.3f) * Sin(_age * 1.07f + at.Y * 4f) - 0.25f * Abs(_turn.X));
        _net.Pull = i =>
        {
            // breath: in and out below the nose, where it lies loose
            if (_left >= 0f || _taut < 0.5f) return Vector3.Zero;
            Vector3 p = _net.At[i]; float near = Exp(-p.X * p.X * 9f - (p.Y - 0.80f) * (p.Y - 0.80f) * 14f);
            return near < 0.02f ? Vector3.Zero : new Vector3(0f, -1.6f, -9f) * (near * Breath(_age));
        };
    }

    /// Slow in, quicker out.
    static float Breath(float t) { float u = t / 3.7f - Floor(t / 3.7f); return u < 0.58f ? -0.55f * Sin(PI * u / 0.58f) : Sin(PI * (u - 0.58f) / 0.42f); }

    public void Begin(int seed, Vector2 size, bool thick)
    {
        _seed = seed & 1023; _aspect = size.X / Max(size.Y, 1f); _age = 0f; _left = -1f; _taut = 0f; _lurch = 0f; _lurches = 0; _nextLurch = 5f + 4f * Hash01(seed + 3); _looked = false; _turn = default; _hang = thick ? 0.045f : 0f;
        _length = 1.10f + _hang;
        float wide = _aspect + 2f * Beyond - 0.03f;
        _net.Gravity = new(0f, 3.4f, 0f); _net.Catch = 5f; _net.Loss = 0.9f;
        _net.Lay(wide, _length, (u, v) => Top(u, 0f) + new Vector3(0.02f * Sin(v * 9f + u * 5f), v * _length * 0.93f, 0.05f * v * Sin(u * 17f + _seed)));
        for (int c = 0; c < Cols; c++) _net.Free[c] = 0f;
    }

    float Side(int i) => Sign(Hash01(_seed + 11) - 0.5f) * i;

    /// Where the upper edge is held: in two hands at first, and pleated between them; then drawn out flat.
    Vector3 Top(float u, float age)
    {
        float x = u * 2f - 1f, one = x * Side(1);
        float down = Smooth(Saturate((age - 0.09f * (1f + one)) / Falls)), out_ = Smooth(Saturate((age - Pulled) / Tight));
        float half = _aspect * 0.5f + Beyond, spread = Lerp(0.80f, 1f, out_), far = Saturate((Abs(x) * half - _aspect * 0.5f) / Beyond);
        float sag = 0.10f * (1f - x * x) * (1f - out_), y = Lerp(-1.42f, -0.20f, down) + sag + out_ * far * far * (0.45f - 0.5f * Gathered * _length + 0.20f);
        float pleat = (1f - out_) * (0.060f * Sin(u * 31f + _seed) + 0.040f * Sin(u * 13f + 2f * _seed));
        return new(x * half * spread, y, pleat + 0.10f * (1f - down) + Lerp(0f, Min(Head(x * half, 0f), 0.36f), out_));
    }

    /// The face it is pulled against: round, with a brow and the bridge of a nose.
    float Head(float x, float y)
    {
        float s = 2f * x / _aspect, dy = y - 0.93f, b = y - 0.10f;
        return 0.34f * s * s - 0.15f * Exp(-x * x * 42f - dy * dy * 14f) - 0.045f * Exp(-b * b * 90f - x * x * 1.6f);
    }

    bool Against(ref Vector3 at)
    {
        if (_taut < 0.05f || _left >= 0f) return false;
        float most = Head(at.X, at.Y) + 0.5f * (1f - _taut); if (at.Z <= most) return false;
        at.Z = most; return true;
    }

    void Held(float h)
    {
        bool top = _left < 0.16f;
        for (int c = 0; c < Cols; c++)
        {
            _net.Free[c] = top ? 0f : 1f;
            if (top) _net.At[c] = Top(c / (Cols - 1f), _age);
        }
        for (int s = 0; s < 2; s++)
        {
            // the two ends, gathered together as they are pulled back round the head
            int way = s == 0 ? -1 : 1, col = s == 0 ? 0 : Cols - 1; bool first = way * Side(1) < 0f;
            bool holds = _age > Pulled && _left < (first ? 0f : 0.20f);
            float pull = 1f - Exp(-h * Lerp(5f, 30f, _taut));
            for (int r = 1; r < Rows; r++)
            {
                int i = _net.Index(col, r); _net.Free[i] = holds ? 0f : 1f; if (!holds) continue;
                float v = r / (Rows - 1f), y = 0.45f + 0.5f * _hang + (v - 0.5f) * _length * Gathered;
                float x = way * (_aspect * 0.5f + Beyond + 0.035f * _lurch * (first ? 1f : 0.55f));
                _net.At[i] = Vector3.Lerp(_net.At[i], new(x, y - 0.02f * _lurch, 0.34f + 0.03f * Sin(r * 2.1f + _seed)), pull);
            }
        }
    }

    /// left: seconds since it was let go, or below 0.
    public void Update(WorldView? w, float age, float dt, float left)
    {
        _age = age; _left = left; _taut = left >= 0f ? 0f : Smooth(Saturate((age - Pulled - 0.12f) / (Tight + 0.15f)));
        // the cloth lags behind a head that turns
        Vector2 turn = default;
        if (w is { HasCamera: true })
        {
            if (_looked && dt > 1e-4f) { Vector3 d = (w.Forward - _was) / dt; turn = new(Math.Clamp(-Vector3.Dot(d, w.Right) * 0.9f, -2.2f, 2.2f), Math.Clamp(Vector3.Dot(d, w.Up) * 0.7f, -1.5f, 1.5f)); }
            _was = w.Forward; _looked = true;
        }
        _turn = Vector2.Lerp(_turn, turn, 1f - Exp(-dt * 9f));
        // as it is knotted two tugs; and now and then it is drawn tighter, and works loose again
        float knot = age - Pulled - Tight, tug = knot > 0f ? Exp(-knot * 4.2f) * Max(Sin(knot * 11f), 0f) * 1.7f : 0f;
        if (age > _nextLurch) { _lurchAt = age; _lurches++; _nextLurch = age + 6f + 6f * Hash01(_seed + _lurches * 71); }
        float since = age - _lurchAt; if (_lurches > 0) tug = Max(tug, Smooth(Saturate(since / 0.22f)) * Exp(-Max(since - 0.3f, 0f) * 1.1f));
        _lurch = tug;
        _net.Crush = Lerp(0.07f, 0.16f, _taut); _net.Loss = Lerp(0.8f, 1.5f, _taut); _net.Catch = left >= 0f ? 2.6f : 5f; _net.Gravity.Y = left >= 0f ? 5.0f : Lerp(3.4f, 1.3f, _taut);
        _net.Step(dt);
    }

    public void Draw(FxBatch fx, float alpha, float dense, uint tint, bool tinted)
    {
        float h = fx.Screen.Y, half = fx.Screen.X * 0.5f;
        for (int i = 0; i < _px.Length; i++) { Vector3 p = _net.Drawn(i); _px[i] = new(half + p.X * h, p.Y * h, p.Z * h); }
        if (fx.Cloth(_px, _net.Slack, Cols, Rows, new(_net.Wide, _net.Long), true, 1f, dense, 0f, tint, tinted, _seed, _taut)) fx.Veil(alpha);
    }

    internal ClothSheet Net => _net;
}
