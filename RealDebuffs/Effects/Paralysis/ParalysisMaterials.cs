namespace RealDebuffs.Effects.Framework.Materials;

/// A strand drawn as live lightning: the path you give it is the bolt's channel
public sealed class StrokeLightning : IStrokeMaterial
{
    public string Name => "stroke.lightning";
    public string[] NaturalLanguageWords { get; } = { "lightning", "bolt", "bolts", "arc", "arcs", "electric", "electricity", "thunder", "shock" };

    const int MaxSamples = 640;
    const int Stride = 3;  // the scatter is smooth, so it is built from every third sample
    const int MaxDecimated = MaxSamples / Stride + 2, TwigPoints = 7, SubPoints = 4;

    static readonly MeshBuilder Mb = new();

    // Scratch, UI thread only.
    static readonly Vector2[] Hard = new Vector2[MaxSamples];  // the visible bolt, every kink
    static readonly Vector2[] Soft = new Vector2[MaxSamples];  // meander and wander only: light follows this, not a fat zigzag
    static readonly Vector2[] NrmHard = new Vector2[MaxSamples];
    static readonly float[] OffHard = new float[MaxSamples];
    static readonly float[] OffSoft = new float[MaxSamples];
    static readonly float[] Arc = new float[MaxSamples];
    static readonly float[] Lum = new float[MaxSamples];
    static readonly float[] Wid = new float[MaxSamples];  // width multiplier: wider at a hot spot or a surge
    static readonly float[] Fade = new float[MaxSamples];  // how far the light has faded into the nearest end, 0..1
    static readonly float[] Half = new float[MaxSamples];
    static readonly uint[] Col = new uint[MaxSamples];

    static readonly Vector2[] SoftD = new Vector2[MaxDecimated];
    static readonly Vector2[] NrmD = new Vector2[MaxDecimated];
    static readonly float[] HalfD = new float[MaxDecimated];
    static readonly uint[] ColD = new uint[MaxDecimated];
    static readonly int[] IdxD = new int[MaxDecimated];

    // The scatter around the channel: widths and strengths of four stacked layers, outermost first
    static readonly float[] ScatterReach = { 1.00f, 0.56f, 0.32f, 0.17f };
    static readonly float[] ScatterAlpha = { 0.055f, 0.075f, 0.110f, 0.160f };
    static readonly float[] ScatterTone = { 0.44f, 0.52f, 0.62f, 0.74f };

    public void Draw(ImDrawListPtr dl, in StrokePrimitive s, in MaterialContext ctx)
    {
        var path = s.Path;
        if (!s.Visible(in ctx, out float alpha, out float reveal)) return;

        float total = path.Length;
        if (total < 4f) return;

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
        MeshBuilder.MiterNormals(Hard.AsSpan(0, n), NrmHard.AsSpan(0, n));

        ComputeLight(in s, n, time, total, visible, reveal, agit, px);

        // Far light is dimmer, softer and cooler.
        float near = 1f - 0.55f * depth;
        float soften = 1f + 1.0f * depth;
        float heat = 0.22f * depth;
        bool overridden = ColorOverrideActive;

        var hard = Hard.AsSpan(0, n);
        var nh = NrmHard.AsSpan(0, n);
        var half = Half.AsSpan(0, n);
        var col = Col.AsSpan(0, n);

        Mb.Clear();

        // 2. Scatter: the lit air.
        float reach = Max(10f * px, width * 0.95f * soften);
        float cap = Max(reach * 0.9f, 24f * px);
        int m = 0;
        for (int i = 0; i < n; i += Stride) IdxD[m++] = i;
        if (IdxD[m - 1] != n - 1) IdxD[m++] = n - 1;
        for (int j = 0; j < m; j++)
        {
            int i = IdxD[j];
            SoftD[j] = Soft[i];
        }
        for (int i = 0; i < n; i++)
            Fade[i] = Smooth(Arc[i] / cap) * Smooth((visible - Arc[i]) / cap);
        MeshBuilder.MiterNormals(SoftD.AsSpan(0, m), NrmD.AsSpan(0, m));

        for (int layer = 0; layer < ScatterReach.Length; layer++)
        {
            float tone = ScatterTone[layer] - heat;
            for (int j = 0; j < m; j++)
            {
                int i = IdxD[j];
                float e = Fade[i];
                HalfD[j] = reach * ScatterReach[layer] * (0.25f + 0.75f * e) * (0.85f + 0.15f * Wid[i]);
                ColD[j] = Tint(StormColor.Glow.Sample(tone), alpha * ScatterAlpha[layer] * near * e * Min(Lum[i], 2.2f), overridden);
            }
            Mb.Tent(SoftD.AsSpan(0, m), NrmD.AsSpan(0, m), HalfD.AsSpan(0, m), ColD.AsSpan(0, m));
        }

        // 3. Glow: a soft ribbon on the real channel, so the kinks light the air right around them.
        float glowHalf = Max(0.9f * px, width * 0.07f);
        float glowFeather = Max(3f * px, width * 0.16f * soften);
        for (int i = 0; i < n; i++)
        {
            half[i] = glowHalf * Wid[i];
            col[i] = Tint(StormColor.Glow.Sample(0.66f + 0.08f * Min(Lum[i], 2f) - heat), alpha * 0.34f * near * Fade[i] * Min(Lum[i], 1.8f), overridden);
        }
        Mb.Ribbon(hard, nh, half, col, glowFeather);

        float bodyHalf = Max(0.9f * px, width * 0.040f);

        // 4. Forks: twigs off the channel (and twigs off those) that flicker on a faster clock than the bolt.
        DrawForks(in s, n, visible, time, agit, near, heat, alpha, px, bodyHalf, width, overridden);

        // 5. Body: pale yellow, going white where the light is over-exposed.
        for (int i = 0; i < n; i++)
        {
            float over = Saturate((Lum[i] - 1.0f) / 1.2f);
            half[i] = bodyHalf * Wid[i] * (0.9f + 0.5f * over);
            col[i] = Tint(StormColor.Glow.Sample(0.84f + 0.14f * over - heat), alpha * 0.95f * near * Min(Lum[i], 1.4f), overridden);
        }
        Mb.Ribbon(hard, nh, half, col, 1.0f * px);

        // 6. Core: the white-hot line down the middle, a hairline on a quiet bolt that swells as the light blows out.
        if (alpha * near > 0.12f)
        {
            float coreHalf = Max(0.55f * px, width * 0.018f);
            for (int i = 0; i < n; i++)
            {
                float over = Saturate((Lum[i] - 0.9f) / 1.3f);
                half[i] = coreHalf * Wid[i] * (0.75f + 1.15f * over);
                float k = Saturate((Lum[i] - 0.35f) / 0.9f);
                col[i] = Tint(StormColor.Glow.Sample(1.00f), alpha * near * (0.45f + 0.55f * k), overridden);
            }
            Mb.Ribbon(hard, nh, half, col, 0.8f * px);
        }

        Mb.Flush(dl, MeshDraw.WhiteUv(ctx.Time));

        // The leader: a bright pip at the head while the bolt is still travelling.
        if (reveal < 0.999f && s.TipFlare > 0.001f)
            DrawTip(dl, Hard[n - 1], width, Saturate(s.TipFlare) * alpha, ctx);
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

    static void DrawForks(in StrokePrimitive s, int n, float visible, float time, float agit, float near, float heat,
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
            DrawTwig(pts, strength, 1f, alpha, near, heat, px, bodyHalf, overridden);

            if (agit > 0.25f && Hash01(fs + tick * 19 + 6) < 0.20f + 0.5f * agit)
            {
                Vector2 td = pts[4] - pts[2];
                float tl = td.Length();
                if (tl > 1e-3f)
                {
                    float sgn = Sign(fs + tick * 23 + 7);
                    Bolt.Twig(sub, pts[3], Rotate(td / tl, sgn * (0.5f + 0.5f * Hash01(fs + tick * 29 + 8))), len * 0.45f, fs + 41, tick, 0.8f);
                    DrawTwig(sub, strength * 0.7f, 0.7f, alpha, near, heat, px, bodyHalf, overridden);
                }
            }
        }
    }

    // One twig: a soft bloom, a body that thins toward the tip, and a white hairline where it is bright.
    static void DrawTwig(Span<Vector2> pts, float strength, float thick, float alpha, float near, float heat, float px, float bodyHalf, bool overridden)
    {
        int cnt = pts.Length;
        Span<Vector2> nrm = stackalloc Vector2[cnt];
        Span<float> half = stackalloc float[cnt];
        Span<float> reach = stackalloc float[cnt];
        Span<uint> body = stackalloc uint[cnt];
        Span<uint> bloom = stackalloc uint[cnt];
        MeshBuilder.MiterNormals(pts, nrm);

        for (int j = 0; j < cnt; j++)
        {
            float taper = 1f - j / (float)cnt;
            float k = alpha * near * taper * Min(strength, 1.4f);
            half[j] = Max(0.5f * px, bodyHalf * 0.60f * thick * taper);
            reach[j] = 8f * px * thick * (0.4f + 0.6f * taper);
            body[j] = Tint(StormColor.Glow.Sample(0.88f - heat), 0.80f * k, overridden);
            bloom[j] = Tint(StormColor.Glow.Sample(0.56f - heat), 0.24f * k, overridden);
        }
        Mb.Tent(pts, nrm, reach, bloom);
        Mb.Ribbon(pts, nrm, half, body, 0.8f * px);

        if (strength > 0.9f)
        {
            for (int j = 0; j < cnt; j++)
            {
                half[j] *= 0.42f;
                body[j] = Tint(StormColor.Glow.Sample(1f), alpha * near * (1f - j / (float)cnt) * 0.7f, overridden);
            }
            Mb.Ribbon(pts, nrm, half, body, 0.6f * px);
        }
    }

    static void DrawTip(ImDrawListPtr dl, Vector2 tip, float width, float k, in MaterialContext ctx)
    {
        if (k <= 0.004f) return;
        Span<float> rr = stackalloc float[2] { width * 0.30f, width * 1.0f };
        Span<uint> cc = stackalloc uint[2]
        {
            WithAlpha(StormColor.Glow.Sample(0.70f), 0.45f * k),
            WithAlpha(StormColor.Glow.Sample(0.40f), 0f),
        };
        MeshDraw.Radial(dl, tip, MeshDraw.WhiteUv(ctx.Time), WithAlpha(StormColor.Glow.Sample(1f), 0.95f * k),
                        10, rr, cc, 0f, 1f, 0, 0f);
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

    static readonly MeshBuilder Mb = new();

    // Below this half-length (px at 1080p) an arc is drawn as three plain lines: it can't show more.
    const float LodSmall = 5f;
    // At or above this one grows side branches.
    const float BranchFrom = 16f;

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 1f) return;

        // A strike is sudden: up in a blink, out over the second half.
        float life = Smooth(p.AgeRatio / 0.15f) * (1f - Smooth((p.AgeRatio - 0.5f) / 0.5f));
        k *= life;
        if (k <= 0.004f) return;

        float px = ctx.ScreenScale;
        float half = p.Size * (0.75f + 0.25f * life);
        Vector2 pos = p.DrawPos;
        Vector2 dir = new(Sin(p.Rotation), -Cos(p.Rotation));
        int tick = (int)Floor(ctx.Time * 16f + Hash01(p.Seed + 3) * 8f);
        bool overridden = ColorOverrideActive;

        if (half < LodSmall * px)
        {
            DrawSmall(dl, pos, dir, half, k, p.Seed, tick);
            return;
        }

        bool branching = p.Variant == 1 || half >= BranchFrom * px;
        int m = half >= 12f * px ? 7 : 5;

        Span<Vector2> pts = stackalloc Vector2[7];
        Span<Vector2> nrm = stackalloc Vector2[7];
        Span<float> hw = stackalloc float[7];
        Span<float> reach = stackalloc float[7];
        Span<uint> body = stackalloc uint[7];
        Span<uint> core = stackalloc uint[7];
        Span<uint> bloom = stackalloc uint[7];

        Vector2 side = new(-dir.Y, dir.X);
        float amp = half * 0.30f;
        for (int j = 0; j < m; j++)
        {
            float t = j / (float)(m - 1);  // 0..1 along the arc
            float along = (t * 2f - 1f) * half;
            float pin = Smooth(Min(t, 1f - t) / 0.22f);
            pts[j] = pos + dir * along + side * (Bolt.Lattice(p.Seed, j, tick) * amp * pin);
        }
        MeshBuilder.MiterNormals(pts[..m], nrm[..m]);

        float bodyHalf = Max(0.7f * px, half * 0.055f);
        float coreHalf = Max(0.45f * px, half * 0.022f);
        float bloomReach = Max(3.5f * px, half * 0.42f);
        for (int j = 0; j < m; j++)
        {
            float t = j / (float)(m - 1);
            float ends = 0.55f + 0.45f * Smooth(Min(t, 1f - t) / 0.30f);
            hw[j] = bodyHalf;
            reach[j] = bloomReach;
            bloom[j] = Tint(StormColor.Glow.Sample(0.50f), k * 0.28f * ends, overridden);
            body[j] = Tint(StormColor.Glow.Sample(0.84f), k * 0.95f * ends, overridden);
            core[j] = Tint(StormColor.Glow.Sample(1.00f), k * 0.90f * ends, overridden);
        }

        Mb.Clear();
        Mb.Tent(pts[..m], nrm[..m], reach[..m], bloom[..m]);

        if (branching)
        {
            // Two or three twigs off the middle, re-rolled with the rest.
            Span<Vector2> tw = stackalloc Vector2[4];
            Span<Vector2> tn = stackalloc Vector2[4];
            Span<float> th = stackalloc float[4];
            Span<float> tr = stackalloc float[4];
            Span<uint> tb = stackalloc uint[4];
            Span<uint> tbl = stackalloc uint[4];
            int twigs = 2 + (Hash01(p.Seed + tick * 5 + 1) < 0.4f ? 1 : 0);
            for (int i = 0; i < twigs; i++)
            {
                int fs = p.Seed * 7 + i * 131;
                int at = 1 + (int)(Hash01(fs + tick * 3) * (m - 2));
                at = Math.Clamp(at, 1, m - 2);
                Vector2 d = pts[at + 1] - pts[at - 1];
                float dl2 = d.LengthSquared();
                if (dl2 < 1e-4f) continue;
                Vector2 tan = d / Sqrt(dl2);
                float sgn = (i & 1) == 0 ? 1f : -1f;
                float ang = 0.55f + 0.5f * Hash01(fs + tick * 9 + 2);
                Bolt.Twig(tw, pts[at], Rotate(tan, sgn * ang), half * (0.55f + 0.35f * Hash01(fs + 4)), fs + 29, tick, 0.5f);
                MeshBuilder.MiterNormals(tw, tn);
                for (int j = 0; j < 4; j++)
                {
                    float taper = 1f - j / 4f;
                    th[j] = Max(0.45f * px, bodyHalf * 0.6f * taper);
                    tr[j] = bloomReach * 0.55f * taper;
                    tb[j] = Tint(StormColor.Glow.Sample(0.66f), k * 0.70f * taper, overridden);
                    tbl[j] = Tint(StormColor.Glow.Sample(0.34f), k * 0.22f * taper, overridden);
                }
                Mb.Tent(tw, tn, tr, tbl);
                Mb.Ribbon(tw, tn, th, tb, 0.7f * px);
            }
        }

        for (int j = 0; j < m; j++) hw[j] = bodyHalf;
        Mb.Ribbon(pts[..m], nrm[..m], hw[..m], body[..m], 0.9f * px);
        for (int j = 0; j < m; j++) hw[j] = coreHalf;
        Mb.Ribbon(pts[..m], nrm[..m], hw[..m], core[..m], 0.7f * px);
        Mb.Flush(dl, MeshDraw.WhiteUv(ctx.Time));

        // A hot pip where the arc touches down at either end.
        uint pip = WithAlpha(StormColor.Glow.Sample(1f), k * 0.80f);
        float pr = Max(0.9f * px, half * 0.07f);
        dl.AddCircleFilled(pts[0], pr, pip);
        dl.AddCircleFilled(pts[m - 1], pr, pip);
    }

    // The cheap tier: three kinked segments and a glow dot. This is what a swarm of them costs.
    static void DrawSmall(ImDrawListPtr dl, Vector2 pos, Vector2 dir, float half, float k, int seed, int tick)
    {
        Vector2 side = new(-dir.Y, dir.X);
        Vector2 a = pos - dir * half;
        Vector2 b = pos + side * (Bolt.Lattice(seed, 1, tick) * half * 0.5f);
        Vector2 c = pos + dir * half;
        uint glow = WithAlpha(StormColor.Glow.Sample(0.45f), k * 0.30f);
        uint line = WithAlpha(StormColor.Glow.Sample(0.92f), k * 0.95f);
        dl.AddCircleFilled(pos, half * 1.6f, glow);
        dl.AddLine(a, b, line, 1.2f);
        dl.AddLine(b, c, line, 1.2f);
    }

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

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 1f) return;

        float life = Smooth(p.AgeRatio / 0.10f) * (1f - Smooth((p.AgeRatio - 0.25f) / 0.75f));
        k *= life;
        if (k <= 0.004f) return;

        float r = p.Size;
        Span<float> rr = stackalloc float[3] { r * 0.14f, r * 0.42f, r };
        Span<uint> cc = stackalloc uint[3]
        {
            WithAlpha(StormColor.Glow.Sample(0.92f), 0.60f * k),
            WithAlpha(StormColor.Glow.Sample(0.62f), 0.22f * k),
            WithAlpha(StormColor.Glow.Sample(0.45f), 0f),
        };
        MeshDraw.Radial(dl, p.DrawPos, MeshDraw.WhiteUv(ctx.Time), WithAlpha(StormColor.Glow.Sample(1.00f), 0.95f * k),
                        18, rr, cc, 0f, 1f, 0, 0f);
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
