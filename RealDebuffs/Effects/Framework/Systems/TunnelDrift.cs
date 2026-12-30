namespace RealDebuffs.Effects.Framework;

/// Faux-3D flight down a tunnel: a thing's height (px, as in LayerCamera) is its offset plus distance flown, wrapped.
internal sealed class TunnelFlight
{
    public readonly float FarHeight, NearHeight;

    /// Distance flown so far, px. Advance it each frame.
    public float Travel;

    public TunnelFlight(float farHeight, float nearHeight)
    {
        FarHeight = farHeight;
        NearHeight = nearHeight;
    }

    public float Length => NearHeight - FarHeight;

    public void Advance(float dt, float speed) => Travel += speed * dt;

    /// Lays things out evenly along a tunnel of this length, each jittered within its own stretch, so it is never empty or bunched.
    public static void Spread(float[] offsets, int seed, float length)
    {
        for (int i = 0; i < offsets.Length; i++) offsets[i] = length * (i + Hash01(seed + i * 17)) / offsets.Length;
    }

    /// Where a thing at this offset is now, and which lap it is on (changes each time it comes round).
    public float HeightOf(float offset, out int lap)
    {
        float p = (offset + Travel) / Length;
        float whole = Floor(p);
        lap = (int)whole;
        return FarHeight + (p - whole) * Length;
    }

    /// 0 at the far end of the tunnel, 1 at the lens.
    public float Near(float height) => Saturate((height - FarHeight) / Length);
}

/// Particles adrift in a tunnel flight (Amnesia's vortex, Hysteria's fall): re-rolled every lap, collected each frame and
/// handed to the scene far to near, since particles draw in the order they are submitted.
internal sealed class TunnelDrift
{
    struct Thing { public float Height; public ParticlePrimitive Particle; }

    static readonly Comparison<Thing> FarToNear = (a, b) => a.Height.CompareTo(b.Height);

    readonly List<Thing> _things;

    public readonly TunnelFlight Flight;

    public TunnelDrift(float farHeight, float nearHeight, int capacity)
    {
        Flight = new(farHeight, nearHeight);
        _things = new(capacity);
    }

    public void Spread(float[] offsets, int seed) => TunnelFlight.Spread(offsets, seed, Flight.Length);

    /// Thing i of a family: its height now, how near it is (0 far end, 1 lens), and a seed that is new every lap.
    public void Ride(float[] offsets, int i, int familySeed, out float height, out float near, out int seed)
    {
        height = Flight.HeightOf(offsets[i], out int lap);
        near = Flight.Near(height);
        seed = familySeed + i * 7919 + lap * 104729;
    }

    /// In from the far end over inEnd, out past the lens from outStart.
    public static float DepthFade(float near, float inEnd, float outStart)
        => Smooth(near / inEnd) * (1f - Smooth((near - outStart) / (1f - outStart)));

    public void Clear() => _things.Clear();

    public void Add(float height, in ParticlePrimitive particle) => _things.Add(new() { Height = height, Particle = particle });

    public void Submit(EffectScene scene)
    {
        _things.Sort(FarToNear);
        foreach (var t in _things) scene.AddParticle(t.Particle);
    }
}
