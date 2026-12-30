namespace RealDebuffs.Effects.Framework.Materials;

/// A strand drawn as live lightning: the path you give it is the bolt's channel
public sealed class StrokeLightning : IStrokeMaterial
{
    public string Name => "stroke.lightning";
    public string[] NaturalLanguageWords { get; } = { "lightning", "bolt", "bolts", "arc", "arcs", "electric", "electricity", "thunder", "shock" };

    const int MaxSamples = 640;
    const int TwigPoints = 7, SubPoints = 4;

    // Scratch, UI thread only.
    static readonly Vector2[] Hard = new Vector2[MaxSamples];  // the visible bolt, every kink
    static readonly Vector2[] Soft = new Vector2[MaxSamples];  // meander and wander only: light follows this, not a fat zigzag
    static readonly float[] OffHard = new float[MaxSamples];
    static readonly float[] OffSoft = new float[MaxSamples];
    static readonly float[] Arc = new float[MaxSamples];
    static readonly float[] Lum = new float[MaxSamples];
    static readonly float[] Wid = new float[MaxSamples];  // width multiplier: wider at a hot spot or a surge
    static readonly float[] Half = new float[MaxSamples];
    static readonly uint[] Col = new uint[MaxSamples];

    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        var path = s.Path;
        if (!s.Visible(in ctx, out float alpha, out float reveal)) return;

        float total = path.Length;
        if (total < 4f) return;

        if (ctx.Gpu?.Fx is not { } fx) return;

        float px = ctx.ScreenScale;
        float width = Max(4f * px, s.WidthHint);
        float depth = Saturate(s.Depth);
        float agit = Saturate(s.Agitation);
        float visible = total * reveal;
        float time = ctx.Time;

        // Far bolts are sampled coarsely: smoother, and cheaper where nobody can tell.
        float step = (8f + 6f * depth) * px;
        int n = (int)Ceiling(visible / step) + 1;
        if (n > MaxSamples) { step = visible / (MaxSamples - 1); n = MaxSamples; }
        if (n < 2) return;

        // 1. Channel: sample the strand evenly, then kink it sideways.
        var offHard = OffHard.AsSpan(0, n);
        var offSoft = OffSoft.AsSpan(0, n);
        Bolt.Crackle(offHard, offSoft, n, step, s.Seed, time + s.Phase * 0.37f, 1f + 0.8f * agit);

        float pin = 46f * px;
        for (int k = 0; k < n; k++)
        {
            float a = k == n - 1 ? visible : k * step;
            path.SampleAtArc(a, out Vector2 pos, out Vector2 tan);
            Vector2 nrm = new(-tan.Y, tan.X);
            float env = Smooth(a / pin) * Smooth((total - a) / pin);
            Arc[k] = a;
            Hard[k] = pos + nrm * (offHard[k] * env);
            Soft[k] = pos + nrm * (offSoft[k] * env);
        }

        ComputeLight(in s, n, time, total, visible, reveal, agit, px);

        // Far light is dimmer, softer and cooler.
        float near = 1f - 0.55f * depth;
        float soften = 1f + 1.0f * depth;
        float heat = 0.22f * depth;
        bool overridden = ColorOverrideActive;

        var hard = Hard.AsSpan(0, n);
        var half = Half.AsSpan(0, n);
        var col = Col.AsSpan(0, n);

        // Return strokes: the same channel lights several times in quick succession before it dies.
        int stroke = (int)(time * 26f);
            float restrike = Hash01(s.Seed * 31 + stroke) < 0.22f ? 1.45f : 0.82f + 0.3f * Hash01(s.Seed * 17 + stroke);
            float core = Max(0.55f * px, width * 0.022f);
            for (int i = 0; i < n; i++)
            {
                float over = Saturate((Lum[i] - 1.0f) / 1.2f);
                float end = Smooth(Saturate(Arc[i] / (24f * px))) * Smooth(Saturate((visible - Arc[i]) / (24f * px)));
                half[i] = core * Wid[i] * (0.8f + 0.9f * over) * (0.45f + 0.55f * end);
                col[i] = Tint(ParalysisColor.Glow.Sample(0.60f + 0.12f * over - heat), alpha * near * Min(Lum[i], 1.5f) * (0.35f + 0.65f * end), overridden);
            }
            // a tight hot channel that keeps every kink, and a coarse halo (a wide glow on short segments would fold over itself at the corners)
            fx.Strand(FxStrip.Glow, hard, half, col, Max(5f * px, width * 0.18f * soften), (1.35f + 0.4f * agit) * restrike, s.Seed, minStepPx: 4f);
            DrawForks(fx, in s, n, visible, time, agit, near, heat, alpha * restrike, px, core, width, overridden);
            if (depth < 0.35f && alpha > 0.2f)   // the air around the channel scatters its light
            {
                for (int i = 0; i < n; i++) { half[i] = 0f; col[i] = Tint(ParalysisColor.Glow.Sample(0.42f - heat), alpha * near * 0.20f * Min(Lum[i], 2f), overridden); }
                fx.Strand(FxStrip.Glow, Soft.AsSpan(0, n), half, col, Max(40f * px, width * 2.6f), 0.55f * restrike, s.Seed + 1, minStepPx: 26f * px);
            }
            for (int i = 0; i < n; i++) { half[i] = 0f; col[i] = Tint(ParalysisColor.Glow.Sample(0.55f - heat), alpha * near * 0.55f * Min(Lum[i], 1.5f), overridden); }
            fx.Strand(FxStrip.Glow, Soft.AsSpan(0, n), half, col, Max(16f * px, width * 0.8f), 0.7f * restrike, s.Seed + 2, minStepPx: 16f * px);
            if (reveal < 0.999f && s.TipFlare > 0.001f)
                fx.Sprite(FxSprite.Star, Hard[n - 1], new(width * 1.6f, width * 1.6f), WithAlpha(ParalysisColor.Glow.Sample(0.75f), Saturate(s.TipFlare) * alpha), s.Seed, rotation: time * 9f, p0: 6f);
    }

    /// Lum (about 0.45 to 3) and width multiplier per sample: a steady flicker in blocks of four samples
    static void ComputeLight(in StrokePrimitive s, int n, float time, float total, float visible, float reveal, float agit, float px)
    {
        float pulseW = 60f * px;
        Span<float> at = stackalloc float[2];
        Span<float> gain = stackalloc float[2];
        for (int k = 0; k < 2; k++)
        {
            float dir = Hash01(s.Seed * 13 + k * 101 + 5) < 0.5f ? 1f : -1f;
            float speed = (700f + 700f * Hash01(s.Seed + k * 37 + 9)) * px * dir;
            float p = (Hash01(s.Seed + k * 17 + 3) + s.Phase * 0.173f + time * speed / Max(total, 1f)) % 1f;
            at[k] = (p < 0f ? p + 1f : p) * total;
            gain[k] = 0.60f + 0.40f * Hash01(s.Seed + k * 29 + 1);
        }

        float dashPeriod = s.Dash > 0f ? LightStrand.FitDash(s.Dash * px, total, false) : 0f;
        float flickerTick = time * (11f + 8f * agit) + Hash01(s.Seed + 77) * 40f;
        float head = 58f * px;
        bool travelling = reveal < 0.999f;
        float surgeAt = s.SurgeAt * total;
        float surgeW = 70f * px;

        for (int i = 0; i < n; i++)
        {
            float a = Arc[i];
            float flick = 0.5f + 0.5f * Bolt.Level(s.Seed + 301, i, 4, flickerTick, false);
            float lum = 0.52f + 0.26f * flick;
            float wid = 1f;

            for (int k = 0; k < 2; k++)
            {
                float g = (a - at[k]) / pulseW;
                if (g > -3f && g < 3f) lum += gain[k] * 0.95f * Exp(-g * g);
            }

            // The return stroke: current slamming along the channel.
            if (s.SurgeGain > 0.001f)
            {
                float g = (a - surgeAt) / surgeW;
                if (g > -3f && g < 3f)
                {
                    float sg = Exp(-g * g);
                    lum += s.SurgeGain * sg;
                    wid += 0.28f * sg * Min(s.SurgeGain, 2f);
                }
            }

            if (travelling)
            {
                float behind = visible - a;
                if (behind >= 0f) lum += 1.25f * Exp(-behind / head);
            }

            if (agit > 0.001f) lum += agit * (0.30f + 0.25f * Sin(time * 41f + a * 0.06f));

            // A hard kink flares: the channel doubles back and the camera sees more of it.
            if (i > 0 && i < n - 1)
            {
                Vector2 v1 = Hard[i] - Hard[i - 1], v2 = Hard[i + 1] - Hard[i];
                float cross = Abs(v1.X * v2.Y - v1.Y * v2.X);
                float dot = v1.X * v2.X + v1.Y * v2.Y;
                float turn = Atan2(cross, dot);  // 0 straight on, pi doubling back
                float hot = Saturate(turn / 0.9f);
                lum += 0.45f * hot;
                wid += 0.45f * hot;
            }

            if (dashPeriod > 0f)
            {
                float u = a / dashPeriod;
                u -= Floor(u);
                const float duty = 0.58f, soft = 0.10f;
                lum *= Smooth(u / soft) * (1f - Smooth((u - (duty - soft)) / soft));
            }
            Lum[i] = lum;
            Wid[i] = wid;
        }
    }

    static void DrawForks(FxBatch fx, in StrokePrimitive s, int n, float visible, float time, float agit, float near, float heat,
                          float alpha, float px, float bodyHalf, float width, bool overridden)
    {
        if (n < 8) return;
        int count = Math.Clamp((int)(visible / (150f * px)), 1, 9);
        float forkTick = time * (9f + 6f * agit) + Hash01(s.Seed + 5) * 30f;
        int tick = (int)Floor(forkTick);
        float lenScale = Math.Clamp(width / (32f * px), 0.6f, 1.4f);
        float chance = 0.40f + 0.55f * agit;

        Span<Vector2> pts = stackalloc Vector2[TwigPoints];
        Span<Vector2> sub = stackalloc Vector2[SubPoints];

        for (int i = 0; i < count; i++)
        {
            int fs = s.Seed * 31 + i * 977;
            if (Hash01(fs + tick * 131 + 5) > chance) continue;

            float u = (i + Hash01(fs + tick * 17 + 1)) / count;
            int idx = Math.Clamp((int)(u * (n - 1)), 2, n - 3);
            Vector2 root = Hard[idx];
            Vector2 d = Hard[idx + 1] - Hard[idx - 1];
            float dl2 = d.LengthSquared();
            if (dl2 < 1e-4f) continue;
            Vector2 tan = d / Sqrt(dl2);

            float side = Sign(fs + tick * 3 + 2);
            float ang = 0.40f + 0.60f * Hash01(fs + tick * 7 + 3);
            float len = (40f + 150f * Hash01(fs + tick * 11 + 4)) * px * lenScale * (0.45f + 1.0f * agit);
            Vector2 dir = Rotate(tan, side * ang);
            float strength = Min(Lum[idx], 2f) * 0.7f;

            Bolt.Twig(pts, root, dir, len, fs + 17, tick, 0.75f);
            DrawTwig(fx, pts, strength, 1f, alpha, near, heat, px, bodyHalf, overridden);

            if (agit > 0.25f && Hash01(fs + tick * 19 + 6) < 0.20f + 0.5f * agit)
            {
                Vector2 td = pts[4] - pts[2];
                float tl = td.Length();
                if (tl > 1e-3f)
                {
                    float sgn = Sign(fs + tick * 23 + 7);
                    Bolt.Twig(sub, pts[3], Rotate(td / tl, sgn * (0.5f + 0.5f * Hash01(fs + tick * 29 + 8))), len * 0.45f, fs + 41, tick, 0.8f);
                    DrawTwig(fx, sub, strength * 0.7f, 0.7f, alpha, near, heat, px, bodyHalf, overridden);
                }
            }
        }
    }

    // One twig: a tapered GPU strand with a soft luminous fringe.
    static void DrawTwig(FxBatch fx, Span<Vector2> pts, float strength, float thick, float alpha, float near, float heat, float px, float bodyHalf, bool overridden)
    {
        int count = pts.Length;
        Span<float> half = stackalloc float[count];
        Span<uint> body = stackalloc uint[count];
        for (int i = 0; i < count; i++)
        {
            float taper = 1f - i / (float)count;
            half[i] = bodyHalf * 0.55f * thick * taper;
            body[i] = Tint(ParalysisColor.Glow.Sample(0.62f - heat), Min(1f, alpha * near * taper * Min(strength, 1.4f)), overridden);
        }
        fx.Strand(FxStrip.Glow, pts, half, body, 9f * px * thick, 0.95f, (int)pts[0].X * 31 + (int)pts[0].Y, minStepPx: 2f);
    }

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    // Sparks thrown off the channel and pulled down, and short crackles that hop off it and die.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Spark,
            DensityPer100px: 0.10f,
            SpeedMin: 70f, SpeedMax: 320f,
            LifespanMin: 0.25f, LifespanMax: 0.65f,
            SizeMin: 1.0f, SizeMax: 2.4f,
            SpreadRadians: PI,
            BiasVelocity: Vector2.Zero,
            Gravity: new Vector2(0f, 700f),
            RenderMaterial: "particle.spark"),
        new(Role: PrimitiveRole.Arc,
            DensityPer100px: 0.45f,
            SpeedMin: 0f, SpeedMax: 14f,
            LifespanMin: 0.10f, LifespanMax: 0.26f,
            SizeMin: 7f, SizeMax: 15f,
            SpreadRadians: PI,
            BiasVelocity: Vector2.Zero,
            RenderMaterial: "particle.arc"),
    };

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => Hit;

    // A strike landing: a spray of sparks thrown along the surface and a few big crackles.
    static readonly ImpactEmission[] Hit =
    {
        new(Role: PrimitiveRole.Spark,
            CountMin: 3, CountMax: 7,
            SpeedMin: 260f, SpeedMax: 1100f,
            LifespanMin: 0.30f, LifespanMax: 0.80f,
            SizeMin: 1.2f, SizeMax: 2.8f,
            ConeRadians: 1.25f,
            Gravity: new Vector2(0f, 1400f),
            RenderMaterial: "particle.spark"),
        new(Role: PrimitiveRole.Arc,
            CountMin: 2, CountMax: 4,
            SpeedMin: 40f, SpeedMax: 160f,
            LifespanMin: 0.12f, LifespanMax: 0.30f,
            SizeMin: 12f, SizeMax: 26f,
            ConeRadians: 1.6f,
            RenderMaterial: "particle.arc"),
    };
}

/// A small electric discharge: a kinked line of light that re-rolls ~16 times a second.
public sealed class ParticleArc : IParticleMaterial
{
    public string Name => "particle.arc";
    public string[] NaturalLanguageWords { get; } = { "crackle", "crackles", "zaps" };

    // Below this half-length (px at 1080p) an arc is drawn as three plain lines: it can't show more.
    const float LodSmall = 5f;
    // At or above this one grows side branches.
    const float BranchFrom = 16f;

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.5f || ctx.Gpu?.Fx is not { } fx) return;

        float life = LifeSize(p.AgeRatio, riseEnd: 0.18f, riseFrom: 0.35f, fallStart: 0.55f, floor: 0.12f);
        if (life <= 0f) return;
        float px = ctx.ScreenScale;
        float half = p.Size * (0.75f + 0.25f * life);
        Vector2 pos = p.DrawPos;
        Vector2 dir = new(Sin(p.Rotation), -Cos(p.Rotation));
        int tick = (int)Floor(ctx.Time * 16f + Hash01(p.Seed + 3) * 8f);

        if (half < LodSmall * px)
        {
            Vector2 side = new(-dir.Y, dir.X);
            Vector2 a = pos - dir * half;
            Vector2 b = pos + side * (Bolt.Lattice(p.Seed, 1, tick) * half * 0.5f);
            Vector2 c = pos + dir * half;
            uint glow = WithAlpha(ParalysisColor.Glow.Sample(0.45f), k * 0.30f);
            uint line = WithAlpha(ParalysisColor.Glow.Sample(0.92f), k * 0.95f);
            fx.Segment(FxStrip.Glow, a, b, 0.9f * px, 0.65f * px, line, line, 2.5f * px, 0.85f, p.Seed + tick);
            fx.Segment(FxStrip.Glow, b, c, 0.65f * px, 0.9f * px, line, line, 2.5f * px, 0.85f, p.Seed + tick + 1);
            fx.Sprite(FxSprite.Orb, pos, new(half * 1.6f, half * 1.6f), glow, p.Seed, p0: 0.18f);
            return;
        }

        bool branching = p.Variant == 1 || half >= BranchFrom * px;
        int m = half >= 12f * px ? 7 : 5;
        Span<Vector2> pts = stackalloc Vector2[7];
        Span<float> hw = stackalloc float[7];
        Span<uint> body = stackalloc uint[7];
        float amp = half * 0.30f;
        for (int j = 0; j < m; j++)
        {
            float t = j / (float)(m - 1);
            float along = (t * 2f - 1f) * half;
            float pin = Smooth(Min(t, 1f - t) / 0.22f);
            pts[j] = pos + dir * along + new Vector2(-dir.Y, dir.X) * (Bolt.Lattice(p.Seed, j, tick) * amp * pin);
            hw[j] = Max(0.45f * px, half * 0.022f);
            float ends = 0.55f + 0.45f * Smooth(Min(t, 1f - t) / 0.30f);
            body[j] = Tint(ParalysisColor.Glow.Sample(0.68f + 0.18f * t), k * 0.95f * ends, ColorOverrideActive);
        }

        float bloomReach = Max(3.5f * px, half * 0.42f);
        fx.Strand(FxStrip.Glow, pts[..m], hw[..m], body[..m], bloomReach * 1.3f, 1.45f, p.Seed + tick, minStepPx: 2f);
        uint node = Tint(ParalysisColor.Glow.Sample(0.70f), Saturate(k * 0.9f), ColorOverrideActive);
        fx.Sprite(FxSprite.Orb, pts[0], new(bloomReach * 1.2f, bloomReach * 1.2f), node, p.Seed, p0: 0.14f);
        fx.Sprite(FxSprite.Orb, pts[m - 1], new(bloomReach * 1.2f, bloomReach * 1.2f), node, p.Seed + 1, p0: 0.14f);

        if (branching)
        {
            Span<Vector2> twig = stackalloc Vector2[4];
            Span<float> twigHalf = stackalloc float[4];
            Span<uint> twigCol = stackalloc uint[4];
            int twigs = 2 + (Hash01(p.Seed + tick * 5 + 1) < 0.4f ? 1 : 0);
            for (int i = 0; i < twigs; i++)
            {
                int seed = p.Seed * 7 + i * 131;
                int at = Math.Clamp(1 + (int)(Hash01(seed + tick * 3) * (m - 2)), 1, m - 2);
                Vector2 tangent = pts[at + 1] - pts[at - 1];
                float len2 = tangent.LengthSquared();
                if (len2 < 1e-4f) continue;
                Bolt.Twig(twig, pts[at], Rotate(tangent / Sqrt(len2), ((i & 1) == 0 ? 1f : -1f) * (0.55f + 0.5f * Hash01(seed + tick * 9 + 2))),
                          half * (0.55f + 0.35f * Hash01(seed + 4)), seed + 29, tick, 0.5f);
                for (int j = 0; j < twig.Length; j++)
                {
                    float taper = 1f - j / (float)twig.Length;
                    twigHalf[j] = Max(0.45f * px, Max(0.7f * px, half * 0.055f) * 0.6f * taper);
                    twigCol[j] = Tint(ParalysisColor.Glow.Sample(0.66f), k * 0.70f * taper, ColorOverrideActive);
                }
                fx.Strand(FxStrip.Glow, twig, twigHalf, twigCol, bloomReach * 0.55f, 0.9f, seed, minStepPx: 2f);
            }
        }
    }

    // The cheap tier: three kinked segments and a glow dot. This is what a swarm of them costs.
    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    // Crackles that hop off a strand and die: short-lived, nearly still.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Arc,
            DensityPer100px: 0.5f,
            SpeedMin: 0f, SpeedMax: 12f,
            LifespanMin: 0.10f, LifespanMax: 0.28f,
            SizeMin: 7f, SizeMax: 16f,
            SpreadRadians: PI,
            BiasVelocity: Vector2.Zero),
    };
}

/// A soft burst of light with a white-hot heart and an exponential-looking falloff
public sealed class ParticleFlare : IParticleMaterial
{
    public string Name => "particle.flare";
    public string[] NaturalLanguageWords { get; } = { "flash", "flashes", "glare" };

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 1f) return;

        float life = Smooth(p.AgeRatio / 0.10f) * (1f - Smooth((p.AgeRatio - 0.25f) / 0.75f));
        k *= life;
        if (k <= 0.004f) return;

        float r = p.Size;
        if (ctx.Gpu?.Fx is not { } fx) return;

            fx.Sprite(FxSprite.Star, p.DrawPos, new(r * 1.7f, r * 1.7f), WithAlpha(ParalysisColor.Glow.Sample(0.72f), Saturate(k)), p.Seed, rotation: Hash01(p.Seed) * Tau, p0: Hash01(p.Seed + 1) > 0.5f ? 6f : 4f);
            return;
}

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    // Used as an emitter it just glows where it was dropped.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Flash,
            DensityPer100px: 0.12f,
            SpeedMin: 0f, SpeedMax: 6f,
            LifespanMin: 0.25f, LifespanMax: 0.5f,
            SizeMin: 18f, SizeMax: 36f,
            SpreadRadians: PI,
            BiasVelocity: Vector2.Zero),
    };
}

/// The shape language of electricity, shared by stroke.lightning and particle.arc.
internal static class Bolt
{
    /// One random lattice value in -1..1, fixed for a given (seed, cell, tick).
    public static float Lattice(int seed, int cell, int tick)
    {
        unchecked
        {
            return Hash01(seed * 747796405 + cell * 1597334677 + tick * (int)0x9E3779B1 + 0x2545F491) * 2f - 1f;
        }
    }

    /// Linear-interpolated lattice noise at sample index k
    public static float Level(int seed, int k, int m, float tt, bool smooth)
    {
        int cell = k / m;
        float f = (k - cell * m) / (float)m;
        int t0 = (int)Floor(tt);

        float v0 = Lerp(Lattice(seed, cell, t0), Lattice(seed, cell + 1, t0), f);
        if (!smooth) return v0;

        float v1 = Lerp(Lattice(seed, cell, t0 + 1), Lattice(seed, cell + 1, t0 + 1), f);
        return Lerp(v0, v1, Smooth(tt - t0));
    }

    /// Lateral kink in px along each sample's normal: a slow meander plus a drifting wander.
    public static void Crackle(Span<float> hard, Span<float> soft, int n, float stepPx, int seed, float time, float violence)
    {
        float a_1 = 2.0f * stepPx * (0.7f + 0.3f * violence);
        float a0 = 1.2f * stepPx * violence;
        float a1 = 0.95f * stepPx * violence;
        float a2 = 0.50f * stepPx * violence;

        // Tick clocks are offset per seed so a crowd of bolts never re-rolls in step.
        float ph = Hash01(seed + 11) * 50f;
        float tm = time * 0.7f + ph * 0.6f;
        float t0 = time * 2.2f + ph;
        float t1 = time * 7.0f + ph * 1.7f;
        float t2 = time * (17f + 9f * Max(0f, violence - 1f)) + ph * 2.3f;

        for (int k = 0; k < n; k++)
        {
            float w = a_1 * Level(seed + 53, k, 28, tm, true) + a0 * Level(seed, k, 12, t0, true);
            soft[k] = w;
            hard[k] = w + a1 * Level(seed + 101, k, 4, t1, true) + a2 * Level(seed + 211, k, 2, t2, false);
        }
    }

    /// Fills a bent twig of out.Length points leaving root along dir (unit)
    public static void Twig(Span<Vector2> outPts, Vector2 root, Vector2 dir, float length, int seed, int tick, float bend)
    {
        int n = outPts.Length;
        outPts[0] = root;
        float seg = length / Max(1, n - 1);
        float ang = 0f;
        for (int j = 1; j < n; j++)
        {
            ang += Lattice(seed, j, tick) * bend;
            float c = Cos(ang), s = Sin(ang);
            Vector2 d = new(dir.X * c - dir.Y * s, dir.X * s + dir.Y * c);
            outPts[j] = outPts[j - 1] + d * (seg * (0.75f + 0.5f * Hash01(seed + j * 53 + tick)));
        }
    }
}

/// Electricity: rust to burnt orange, amber and a pale yellow-white core (the vanilla paralysis spark).
internal static class ParalysisColor
{
    /// Light, dim to hot: 0 = deep rust, 0.3 = burnt orange, 0.55 = vivid orange, 0.78 = amber, 1 = pale yellow-white.
    public static readonly Palette Glow = new(
        (0.00f, 0.34f, 0.080f, 0.010f),
        (0.30f, 0.78f, 0.300f, 0.020f),
        (0.55f, 1.00f, 0.560f, 0.070f),
        (0.78f, 1.00f, 0.800f, 0.200f),
        (1.00f, 1.00f, 0.975f, 0.760f));

    /// Edge tint for the screen's vignette: very dark umber.
    public static readonly uint Vignette = Pack(0.030f, 0.014f, 0.002f);

    /// The white-hot flash a strike lands with (yellow-tinged, so it stays chromatic under a colour override).
    public static readonly uint Flash = Pack(1.00f, 0.96f, 0.80f);
}

internal sealed class ParalysisMaterials : IMaterialPack
{
    public IEnumerable<IMaterial> Materials { get; } = new IMaterial[]
    {
        // A charged cloud deck: dark umber lit to amber by flashes the effect drives via Brightness.
        new ParticlePuff("particle.thunderhead", new[] { "thunderhead", "thundercloud", "stormcloud", "storm" },
            new ParticlePuff.Look(
                Warm: Pack(0.95f, 0.62f, 0.24f), Cool: Pack(0.075f, 0.055f, 0.045f), CoolSpan: 0.60f,
                GrowFrom: 0.60f, GrowBy: 0.50f, FadeIn: 0.30f, FadeOutAt: 0.55f,
                Alpha: 0.36f, Squash: 0.55f, Irregular: 0.35f, MinSize: 2f,
                Highlight: Pack(1.00f, 0.86f, 0.56f), Thin: 0.12f),
            new StrokeEmission(Role: PrimitiveRole.Haze,
                DensityPer100px: 0.35f,
                SpeedMin: 4f, SpeedMax: 12f,
                LifespanMin: 2.4f, LifespanMax: 4.4f,
                SizeMin: 16f, SizeMax: 30f,
                SpreadRadians: 1.4f,
                BiasVelocity: new Vector2(0f, -6f),
                PrimaryDirection: new Vector2(0f, -1f))),
        new StrokeGlow("stroke.corona", ParalysisColor.Glow, "corona", "flare", "flares"),
        new ParticleMote("particle.static", ParalysisColor.Glow, false, "static", "plasma", "ions"),
    };
}
