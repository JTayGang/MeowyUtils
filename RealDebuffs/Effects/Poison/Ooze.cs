namespace RealDebuffs.Effects.Framework.Materials;

internal static class SlimeColor
{
    /// What it is when the player has chosen nothing: a sour, yellowish green.
    public static readonly uint Body = Pack(0.52f, 0.86f, 0.13f);
}

/// The slime on the glass: it has come in round the edges, drips from the top, hangs in ropes across the corners, and lands in blobs that slide down and go. RegionOoze draws it.
/// All of it is rods in pixels (FxBatch.Ooze), a closed form of the cast's age but for what an event throws on.
internal sealed class Ooze : IRegionState
{
    const int Drips = 13, Blobs = 5, Curtain = 7, Ropes = 2, Links = 5, Spray = 7;
    readonly List<Vector4> _rods = new(2 * FxBatch.MostOoze);
    public ReadOnlySpan<Vector4> Rods => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_rods);
    public float Close, Age; public int Seed;
    /// Tar rather than slime; and how fast it all goes, 1 for slime.
    public bool Tar; public float Pace = 1f;
    float _splatAt, _curtainAt; int _splat, _curtain;
    Vector2 _size; float _u;

    public void Begin(int seed) { Seed = seed; _splatAt = _curtainAt = -99f; }
    /// A great blob of it hits the glass; or a row of long drips comes down at one side.
    public void Splat(float age, int seed) { _splatAt = age * Pace; _splat = seed; }
    public void Pour(float age, int seed) { _curtainAt = age * Pace; _curtain = seed; }

    void Rod(Vector2 a, float ra, Vector2 b, float rb)
    {
        if (_rods.Count >= 2 * FxBatch.MostOoze || Max(ra, rb) < 0.6f * _u) return;
        _rods.Add(new(a, Max(ra, 0f), 0f)); _rods.Add(new(b, Max(rb, 0f), 0f));
    }

    /// It sticks, gives, and sticks again: how far of its way something sliding down the glass has come, u 0..1.
    static float Creep(float u, int n, int seed) { float x = u * n, k = Floor(x), hold = HashRange(seed + (int)k * 7, 0.25f, 0.60f); return (k + Smooth(Saturate((x - k - hold) / (1f - hold)))) / n; }

    /// strength: how much of it is there, 0..1; stir: how much the character is struggling in it.
    public void Update(in CastFrame f, float strength, float close)
    {
        _rods.Clear(); _size = f.Size; _u = f.Size.Y / 1080f; Age = f.Age * Pace; Close = close;
        for (int i = 0; i < Drips; i++)
        {
            // in columns, thickest toward the sides
            int s = Seed + 400 + i * 137; float c = (i + HashRange(s, 0.15f, 0.85f)) / Drips * 2f - 1f; c = Sign(c) * Pow(Abs(c), 0.62f);
            float every = HashRange(s + 1, 7f, 13f), t = Age - HashRange(s + 2, 0.3f, 4f); if (t < 0f) continue;
            int lap = (int)Floor(t / every), k = s + lap * 911; float u = t / every - lap;
            Drip(0.5f + 0.5f * c + HashRange(k + 3, -0.02f, 0.02f), Lerp(0.07f, 0.34f, Hash01(k + 4) * (0.35f + 0.65f * Abs(c))), HashRange(k + 5, 11f, 22f) * (0.75f + 0.35f * Abs(c)), u, k, strength);
        }
        float pour = Age - _curtainAt;
        if (pour is >= 0f and < 6.5f)
            for (int i = 0; i < Curtain; i++)
            {
                int s = _curtain + i * 59; float u = Saturate((pour - 0.9f * Hash01(s)) / HashRange(s + 1, 4.2f, 5.4f)), at = (i + Hash01(s + 2)) / Curtain * 0.30f; if (u is <= 0f or >= 1f) continue;
                Drip((_curtain & 1) == 0 ? 0.03f + at : 0.97f - at, HashRange(s + 3, 0.28f, 0.66f), HashRange(s + 4, 15f, 27f), u, s, strength);
            }
        for (int i = 0; i < Blobs; i++)
        {
            int s = Seed + 2600 + i * 211; float every = HashRange(s, 9f, 15f), t = Age - 1f - every * Hash01(s + 1); if (t < 0f) continue;
            int lap = (int)Floor(t / every), k = s + lap * 1013; float turn = Hash01(k + 2) * Tau;
            // toward the edges: the middle is for playing in
            Vector2 at = new(0.5f + Cos(turn) * HashRange(k + 3, 0.31f, 0.46f), 0.40f + Sin(turn) * HashRange(k + 4, 0.26f, 0.36f));
            Blob(at * _size, HashRange(k + 5, 17f, 40f), HashRange(k + 6, 60f, 260f), t - lap * every, every * 0.92f, k, strength);
        }
        float hit = Age - _splatAt;
        if (hit is >= 0f and < 5f)
        {
            Vector2 at = new Vector2((_splat & 1) == 0 ? HashRange(_splat + 1, 0.16f, 0.30f) : HashRange(_splat + 1, 0.70f, 0.84f), HashRange(_splat + 2, 0.24f, 0.44f)) * _size;
            Blob(at, 88f, 420f, hit, 5f, _splat, strength);
            for (int i = 0; i < Spray; i++)
            {
                int s = _splat + 40 + i * 17; float dir = (i + HashRange(s, 0.1f, 0.9f)) / Spray * Tau, far = HashRange(s + 1, 95f, 190f) * _u * (1f - Exp(-hit * 16f));
                Blob(at + new Vector2(Cos(dir), 0.85f * Sin(dir)) * far, HashRange(s + 2, 9f, 25f), HashRange(s + 3, 20f, 150f), hit, HashRange(s + 4, 2.4f, 4.6f), s, strength, drawn: at);
            }
        }
        // ropes of it hung across the upper corners, that sag, and sway a little
        for (int i = 0; i < 2 * Ropes; i++)
        {
            int s = Seed + 5200 + i * 83; bool left = i % 2 == 0; float grown = Smooth(Saturate((Age - 0.8f - 0.7f * i) / 2.4f)) * strength; if (grown <= 0f) continue;
            float reach = HashRange(s, 150f, 330f) * (1f + 0.35f * (i / 2)) * _u, t = Age;
            Vector2 a = new(reach, 8f * _u), b = new(4f * _u, reach * HashRange(s + 1, 0.6f, 1.05f)), low = (a + b) * 0.5f + new Vector2(8f * Sin(0.5f * t + s % 7) * _u, (HashRange(s + 2, 26f, 70f) + 9f * Sin(0.8f * t + s % 5)) * _u);
            Vector2 P(float k) { Vector2 p = Vector2.Lerp(Vector2.Lerp(a, low, k), Vector2.Lerp(low, b, k), k); return left ? p : new(_size.X - p.X, p.Y); }
            float R(float k) => (Lerp(4.2f, 15f, Pow(Abs(2f * k - 1f), 1.8f)) + 3.5f * Exp(-Pow((k - (0.5f + 0.3f * Sin(0.31f * t + s % 9))) / 0.09f, 2f))) * grown * _u;
            for (int k = 0; k < Links; k++) Rod(P(k / (float)Links), R(k / (float)Links), P((k + 1f) / Links), R((k + 1f) / Links));
        }
    }

    /// One that lets itself down from the top on a neck that thins, lets its bead go, and draws back up. x, reach: parts of the screen; bead: px at 1080.
    void Drip(float x, float reach, float bead, float u, int seed, float strength)
    {
        float r = bead * _u * strength, down = Creep(Saturate(u / 0.72f), 3, seed) * reach * _size.Y, off = Saturate((u - 0.76f) / 0.24f), back = 1f - Smooth(Saturate((u - 0.76f) / 0.20f));
        float sway = 7f * Sin(u * 9f + seed % 7) * _u; Vector2 top = new(x * _size.X, -20f * _u), at = top + new Vector2(sway * Saturate(down / (90f * _u)), 20f * _u + down * back);
        Rod(top, r * 1.25f, Vector2.Lerp(top, at, 0.55f), r * Lerp(0.95f, 0.42f, Smooth(Saturate(u / 0.72f))));
        Rod(Vector2.Lerp(top, at, 0.55f), r * Lerp(0.95f, 0.42f, Smooth(Saturate(u / 0.72f))), at, off > 0f ? r * 0.5f * back : r * Lerp(0.7f, 1f, Saturate(u / 0.5f)));
        if (off <= 0f) return;
        float fall = down + (0.06f * off + 1.1f * off * off) * _size.Y; Vector2 drop = new(at.X, fall);
        Rod(drop - new Vector2(0f, r * (0.8f + 2.6f * off)), r * 0.30f, drop, r * 0.86f);
    }

    /// One that lands, spreads, wobbles, and slides down leaving a trail that dries up behind it. drawn: what it is still joined to by a string as it flies off.
    void Blob(Vector2 at, float radius, float slide, float t, float life, int seed, float strength, Vector2? drawn = null)
    {
        if (t >= life) return;
        float land = 1f - Exp(-t * 24f), wobble = Exp(-t * 4.5f) * Cos(t * 15f), gone = Smooth(Saturate((t - life + 1.6f) / 1.6f)), r = radius * _u * land * (1f + 0.22f * wobble) * (1f - gone) * strength;
        float way = slide * _u * Creep(Saturate(t / life), 4, seed); Vector2 now = at + new Vector2(6f * Sin(t * 1.1f + seed % 5) * _u * Saturate(t - 0.5f), way);
        Vector2 wide = new(r * 0.38f * (1f + 0.5f * wobble), 0f);
        Rod(now - wide, r * 0.80f, now + wide + new Vector2(0f, r * 0.10f), r * 0.86f);
        if (way > r * 0.5f) Rod(Vector2.Lerp(at, now, Smooth(Saturate(t / life * 1.3f - 0.25f))), r * 0.26f, now, r * 0.60f);
        if (drawn is { } from && t < 0.8f) { float thin = r * 0.42f * (1f - Smooth(t / 0.8f)); Rod(from, thin * 1.6f, at, thin); }
    }
}

/// Draws the slime on the glass; any other region is a plain wash of its tint. Everything about it is Slime.hlsl's; without the Fx layer there is none.
internal sealed class RegionOoze : RegionMaterial<Ooze>
{
    public override string Name => "region.ooze";

    protected override void Draw(Ooze s, in RegionPrimitive r, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { } fx) return;
        bool tinted = r.ColorOverride.HasValue; uint tint = r.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : s.Tar ? TarColor.Body : SlimeColor.Body;
        fx.Ooze(s.Rods, s.Close, Saturate(r.Alpha * ctx.Alpha), s.Age, tint, tinted, s.Seed, s.Tar);
    }

    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}
