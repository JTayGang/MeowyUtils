namespace RealDebuffs.Effects.Framework.Anatomy;

/// A line of points that follows a guide the way muscle does: late, soft, and without ever overshooting into a shake. Each point is a critically damped
/// follower, solved exactly, so it is steady at any frame rate and whatever the guide does; nothing it does feeds back into it. A point may also be
/// carried along with its guide (Glue), which is how what is wrapped on a moving limb stays on it.
public sealed class Sinew
{
    public readonly int Count;
    /// Where the points are.
    public readonly Vector3[] Pos;
    readonly Vector3[] _x, _v, _last, _borne;

    public Sinew(int count)
    {
        if (count < 3) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
        Pos = new Vector3[count]; _x = new Vector3[count]; _v = new Vector3[count]; _last = new Vector3[count]; _borne = new Vector3[count];
    }

    /// Puts every point on the guide, at rest.
    public void Place(ReadOnlySpan<Vector3> guide)
    {
        for (int i = 0; i < Count; i++) { Pos[i] = _x[i] = _last[i] = guide[i]; _v[i] = _borne[i] = default; }
    }

    /// rate: how closely it follows, 1/s, at the root and at the tip. glue 0..1: how far the points from glueFrom on are carried with the guide.
    /// jumped: the guide is another one than last time, and is eased into. The first point is always on the guide.
    public void Step(ReadOnlySpan<Vector3> guide, float dt, float rateRoot, float rateTip, float glue = 0f, int glueFrom = 0, bool jumped = false, float floorY = float.NegativeInfinity)
    {
        if (!(dt > 1e-6f)) return;
        for (int i = 0; i < Count; i++)
        {
            Vector3 g = guide[i];
            if (!TentaclePoseMath.IsFinite(g)) continue;
            if (jumped) { _v[i] += _borne[i]; _borne[i] = default; }
            else
            {
                float k = glue * Saturate((i - glueFrom + 5f) / 5f);
                Vector3 by = (g - _last[i]) * k;
                _x[i] += by; _borne[i] = by / dt;
            }
            _last[i] = g;
            float w = Lerp(rateRoot, rateTip, i / (Count - 1f)), fall = Exp(-w * dt);
            Vector3 e = _x[i] - g, j = _v[i] + e * w;
            _x[i] = g + (e + j * dt) * fall;
            _v[i] = (_v[i] - j * (w * dt)) * fall;
            Pos[i] = _x[i];
            if (i > 0 && Pos[i].Y < floorY) Pos[i].Y = floorY;
        }
        _x[0] = Pos[0] = guide[0]; _v[0] = default;
    }
}
