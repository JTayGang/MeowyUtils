namespace RealDebuffs.Effects.Framework.Anatomy;

/// How someone held down fights it: a few wrenches one after another, each sudden, strained against and given up, then a slump and a while to get
/// their breath. Every one is another size, way and length, and nothing goes back to where it started: the body comes to rest wherever it slumped.
/// Hips, chest and the twist between them hang on springs of their own, each slower than the last, so all overshoot and settle and none together;
/// the chest goes along with the hips by its share, for the head to stay about where it is.
/// X: to the body's left, Y: up off the ground, Z: along the ground; in body sizes, at full strength.
/// Mired it is another thing: one long heave up and away, rocking to work loose and trembling at the top, until what it is stuck in draws it back down.
public sealed class Writhe
{
    public Vector3 Hips { get; private set; }
    public Vector3 Chest => _chest + Hips * _share;
    /// Radians: the shoulders wrung round against the hips, + the left one forward.
    public float Twist { get; private set; }
    /// 0..1: how hard it is straining just now.
    public float Effort { get; private set; }
    /// In the middle of an effort, not of getting its breath.
    public bool Straining => _straining;

    Vector3 _chest, _hipsTo, _chestTo, _hipsV, _chestV;
    float _share, _next, _time, _side = 1f, _twistTo, _twistV;
    int _count, _left;
    bool _straining, _fresh = true, _mired;

    public void Reset() { Hips = _chest = _hipsTo = _chestTo = _hipsV = _chestV = default; Effort = Twist = _twistTo = _twistV = _next = _time = 0f; _count = _left = 0; _side = 1f; _straining = false; _fresh = true; }

    /// strength 0..1. share: how much of the hips' way the chest goes along.
    public void Step(float dt, int seed, float strength, float share, bool mired = false)
    {
        _mired = mired;
        for (float left = Math.Clamp(dt, 0f, 0.1f); left > 1e-5f; left -= 1f / 120f) Tick(MathF.Min(left, 1f / 120f), seed, Saturate(strength), share);
    }

    void Tick(float dt, int seed, float strength, float share)
    {
        _time += dt; _share = share;
        if (_time >= _next) { int s = seed * 977 + 31 * ++_count; if (_mired) Heave(s, strength); else Decide(s, strength); }
        Effort += ((_straining ? 1f : 0f) - Effort) * (1f - Exp(-dt * (_straining ? 11f : 3.5f)));
        // panting: quick and deep after an effort, and never quite still
        float breath = Sin(_time * 3.7f + 0.8f * Sin(_time * 0.9f)), tremble = Effort * Sin(_time * 21f + 2f * Sin(_time * 5.3f));
        Vector3 hips = _hipsTo + new Vector3(0.002f * tremble + 0.008f * Sin(_time * 1.3f + seed), 0f, 0.004f * Sin(_time * 0.9f));
        Vector3 chest = _chestTo + new Vector3(0.002f * tremble, 0.006f * (1f + breath), 0f);
        if (_mired) hips.X += 0.085f * strength * (0.35f + 0.65f * Effort) * Sin(_time * 2.9f + 1.4f * Sin(_time * 0.7f + seed));
        // muscle throws it, weight lets it down: straining it is stiff and quick, slumping slack and slow to settle
        Vector3 v = _hipsV, c = _chestV;
        float w = _mired ? _straining ? 4.4f : 6.4f : _straining ? 10f : 5.8f, wc = _mired ? _straining ? 3.2f : 5.6f : _straining ? 9f : 5.4f;
        v += ((hips - Hips) * (w * w) - v * (2f * (_straining ? 0.62f : 0.42f) * w)) * dt; Hips += v * dt; _hipsV = v;
        c += ((chest - _chest) * (wc * wc) - c * (2f * (_straining ? 0.55f : 0.45f) * wc)) * dt; _chest += c * dt; _chestV = c;
        float wt = _mired ? 3.4f : _straining ? 8.5f : 4.6f; _twistV += ((_twistTo - Twist) * (wt * wt) - _twistV * (2f * 0.5f * wt)) * dt; Twist += _twistV * dt;
    }

    void Heave(int s, float strength)
    {
        float R(int k, float lo, float hi) => HashRange(s + k * 7, lo, hi);
        _straining = !_straining;
        if (_straining)
        {
            _side = Hash01(s + 1) < 0.7f ? -_side : _side;
            float hard = R(2, 0.6f, 1f) * strength;
            _hipsTo = new Vector3(_side * R(3, 0.040f, 0.100f), R(4, 0.045f, 0.095f), R(5, -0.020f, 0.030f)) * hard;
            _chestTo = new Vector3(_side * R(6, -0.030f, 0.010f), R(7, 0.015f, 0.045f), R(8, -0.010f, 0.020f)) * hard;
            _twistTo = _side * R(17, -0.35f, 0.45f) * hard;
            _next = _time + R(10, 1.1f, 2.5f);
        }
        else
        {
            _hipsTo = new Vector3(_side * R(12, -0.030f, 0.025f), 0f, R(13, -0.012f, 0.012f)) * strength;
            _chestTo = new Vector3(R(14, -0.012f, 0.012f), 0f, R(15, -0.010f, 0.010f)) * strength;
            _twistTo = R(18, -0.15f, 0.15f) * strength;
            _next = _time + R(16, 0.5f, 1.8f);
        }
    }

    void Decide(int s, float strength)
    {
        float R(int k, float lo, float hi) => HashRange(s + k * 7, lo, hi);
        if (_fresh) { _fresh = false; _left = 2 + (int)(Hash01(s + 3) * 3f); }
        if (_left > 0)
        {
            // mostly to the other side, now and then the same way again and harder
            _side = Hash01(s + 1) < 0.76f ? -_side : _side; _left--; _straining = true;
            float hard = R(2, 0.55f, 1f); hard *= strength;
            _hipsTo = new Vector3(_side * 0.125f * hard, R(3, 0.004f, 0.030f) * hard, R(4, -0.018f, 0.018f) * hard);
            // the shoulders twist against the hips or are thrown after them
            float with = Hash01(s + 5) < 0.62f ? -1f : 0.7f;
            _chestTo = new Vector3(_side * (with < 0f ? -0.35f : 0.8f) * R(6, 0.015f, 0.035f) * hard, R(7, 0.004f, 0.045f) * hard, R(8, -0.020f, 0.020f) * hard);
            _twistTo = _side * with * R(17, 0.35f, 0.75f) * hard;
            _next = _time + (Hash01(s + 9) < 0.28f ? R(10, 0.75f, 1.25f) : R(10, 0.24f, 0.58f));
        }
        else
        {
            _straining = false; _left = 1 + (int)(Hash01(s + 11) * 4.6f);
            _hipsTo = new Vector3(_side * R(12, -0.015f, 0.055f), 0f, R(13, -0.012f, 0.012f)) * strength;
            _chestTo = new Vector3(R(14, -0.014f, 0.014f), 0f, R(15, -0.010f, 0.010f)) * strength;
            _twistTo = R(18, -0.22f, 0.22f) * strength;
            _next = _time + R(16, 0.7f, 2.1f) * Lerp(1.5f, 1f, strength);
        }
    }
}
