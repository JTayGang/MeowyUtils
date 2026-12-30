namespace RealDebuffs.Effects.Framework.Materials;

/// The player's own drenching: water that sluices down the glass in douses, runs in rivulets and stands in drops (PSDrench, Flood.hlsl).
/// It is drawn over everything in the world, and bends that, the flood included.
internal sealed class Drench
{
    struct Douse { public float Born, Strength, Seed; }
    readonly Douse[] _douses = new Douse[2];     // the latest two: one may still be running off as the next comes
    float _next, _age;
    int _count;

    float Rand(int k, float lo, float hi) => HashRange(unchecked(_seed * 31 + _count * 7919 + k), lo, hi);
    int _seed;

    /// How many have come, and when the last did.
    internal int Douses => _count;

    public void Update(in CastFrame f)
    {
        if (f.Fresh) { Array.Clear(_douses); _count = 0; _next = 0.10f; _seed = f.Seed; }
        _age = f.Age;
        if (f.Leave > 0.01f || f.Age < _next) return;
        // a bucketful to begin with, another on its heels, then now and again
        _douses[_count & 1] = new() { Born = f.Age, Strength = _count == 0 ? 1f : _count == 1 ? 0.8f : Rand(1, 0.45f, 0.8f), Seed = Rand(2, 0f, 1f) };
        _count++;
        _next = f.Age + (_count == 1 ? 1.5f : Rand(3, 4.5f, 8.5f));
    }

    public void Render(FxBatch fx, float alpha, float leave, int seed, Vector3 thin, float opacity, float viscosity)
    {
        float wet = Smooth(Saturate(_age / 1.2f)) * (1f - Smooth(0.15f, 0.95f, leave));
        if (wet * alpha < 0.004f) return;
        Vector4 Of(in Douse d) => new(d.Strength > 0f ? _age - d.Born : -1f, d.Strength, d.Seed, 0f);
        bool was = fx.Over;
        fx.Over = true;
        fx.Drench(alpha, wet, _age, (seed & 255) * 0.173f, thin, opacity, viscosity, Of(_douses[0]), Of(_douses[1]));
        fx.Over = was;
    }
}
