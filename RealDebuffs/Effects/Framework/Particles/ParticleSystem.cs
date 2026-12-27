namespace RealDebuffs.Effects.Framework;

public readonly record struct FloatRange(float Min, float Max)
{
    public static implicit operator FloatRange((float Min, float Max) t) => new(t.Min, t.Max);
}

/// How a system moves its particles: gravity (px/s^2), drag (1/s), and a meandering sideways push (px/s^2) at WanderHz.
public readonly record struct ParticlePhysics(Vector2 Gravity = default, float Drag = 0f, float Wander = 0f, float WanderHz = 0.9f);

/// Where a new particle appears and how it moves (both asked of its seed), and its lifespan (s) and size (px) ranges.
public readonly record struct ParticleSpawn(Func<int, Vector2> Position, Func<int, Vector2> Velocity, FloatRange Life, FloatRange Size);

/// How a system is shown this frame: one role, dimmed and tinted by the effect.
public readonly record struct ParticleStyle(PrimitiveRole Role, float Brightness = 1f, Vector4? Color = null, float Sway = 0f, int Variant = 0);

/// Fixed-size pool of short-lived particles; effects own one each, the stroke shed the shared one.
public sealed class ParticleSystem
{
    public struct Particle
    {
        public Vector2 Pos, Vel, Gravity;
        public float Born, Life, Size, Brightness;
        public int Seed;
        public PrimitiveRole Role;
        public DebuffKind Owner;
        public string? Material;
        public Vector4? Color;
        public int Variant;
    }

    readonly Particle[] _pool;
    readonly ParticlePhysics _physics;
    readonly int _seedSalt;
    int _count;
    float _nextSpawnAt;

    public ParticleSystem(int capacity, int seedSalt = 0, ParticlePhysics physics = default)
    {
        _pool = new Particle[capacity];
        _seedSalt = seedSalt;
        _physics = physics;
    }

    public bool Full => _count >= _pool.Length;
    public int Count => _count;

    /// 0 at spawn/despawn, 1 in the steady middle.
    public static float FadeFor(float age01) =>
        age01 < 0.25f ? age01 / 0.25f
        : age01 > 0.7f ? Max(0f, (1f - age01) / 0.3f)
        : 1f;

    /// Adds a fully specified particle; ignored when the pool is full.
    public void Add(in Particle p)
    {
        if (_count < _pool.Length) _pool[_count++] = p;
    }

    /// Steps the system and spawns one particle whenever the random interval has elapsed.
    public void Stream(float time, float dt, FloatRange interval, in ParticleSpawn spawn)
    {
        Step(time, dt);

        if (time >= _nextSpawnAt && _count < _pool.Length)
        {
            int seed = _seedSalt + (int)(time * 977f);
            _pool[_count++] = Make(seed, time, in spawn);
            _nextSpawnAt = time + HashRange(seed + 4, interval.Min, interval.Max);
        }
    }

    /// One-shot spawn; each particle gets its own seed, so two bursts at the same time differ.
    public void Burst(int count, float time, in ParticleSpawn spawn)
    {
        for (int i = 0; i < count && _count < _pool.Length; i++)
        {
            int seed = _seedSalt + (int)(time * 977f) + i * 131 + _count;
            _pool[_count++] = Make(seed, time, in spawn);
        }
    }

    /// Retires expired particles, then moves the rest.
    public void Step(float time, float dt)
    {
        int w = 0;
        for (int i = 0; i < _count; i++)
            if (time - _pool[i].Born < _pool[i].Life)
                _pool[w++] = _pool[i];
        _count = w;

        bool shaped = _physics.Wander > 0f || _physics.Drag > 0f;
        float dragK = _physics.Drag > 0f ? Max(0f, 1f - _physics.Drag * dt) : 1f;

        for (int i = 0; i < _count; i++)
        {
            ref Particle p = ref _pool[i];
            p.Vel += p.Gravity * dt;

            if (shaped)
            {
                if (_physics.Wander > 0f)
                {
                    float ph = time * _physics.WanderHz * Tau + p.Seed * 0.61f;
                    float push = Sin(ph) * 0.65f + Sin(ph * 0.37f + p.Seed * 1.7f) * 0.35f;
                    p.Vel.X += push * _physics.Wander * dt;
                }
                p.Vel *= dragK;
            }

            p.Pos += p.Vel * dt;
        }
    }

    /// Hands every particle to the scene as one role, owned by the effect currently emitting.
    public void Emit(EffectScene scene, float time, in ParticleStyle style)
    {
        for (int i = 0; i < _count; i++)
        {
            ref readonly Particle p = ref _pool[i];
            float age = time - p.Born;
            float t01 = age / p.Life;

            scene.AddParticle(new ParticlePrimitive
            {
                Position = p.Pos,
                Velocity = p.Vel,
                AgeRatio = t01,
                Size = p.Size,
                Brightness = p.Brightness * FadeFor(t01) * style.Brightness,
                Sway = style.Sway > 0f ? Sin(age * 3.4f + p.Seed * 0.37f) * style.Sway : 0f,
                Seed = p.Seed,
                Role = style.Role,
                ColorOverride = style.Color,
                Variant = style.Variant,
            });
        }
    }

    /// Hands every particle to the scene with the role, owner, material and colour it was added with.
    public void EmitOwned(EffectScene scene, float time)
    {
        for (int i = 0; i < _count; i++)
        {
            ref readonly Particle p = ref _pool[i];
            float t01 = (time - p.Born) / p.Life;

            scene.AddParticleForOwner(new ParticlePrimitive
            {
                Position = p.Pos,
                Velocity = p.Vel,
                AgeRatio = t01,
                Size = p.Size,
                Brightness = p.Brightness * FadeFor(t01),
                Seed = p.Seed,
                Role = p.Role,
                MaterialName = p.Material,
                ColorOverride = p.Color,
                Variant = p.Variant,
            }, p.Owner);
        }
    }

    /// Drops every particle and resets the spawn timer.
    public void Clear()
    {
        _count = 0;
        _nextSpawnAt = 0f;
    }

    Particle Make(int seed, float time, in ParticleSpawn s) => new()
    {
        Pos = s.Position(seed),
        Vel = s.Velocity(seed),
        Gravity = _physics.Gravity,
        Born = time,
        Life = HashRange(seed + 1, s.Life.Min, s.Life.Max),
        Size = HashRange(seed + 2, s.Size.Min, s.Size.Max),
        Brightness = 1f,
        Seed = seed,
    };
}

/// Owns what strokes shed and carry: particles, coats (drips, flames, snow) and impact bursts; update once per frame after effects emit.
public sealed class StrokeShed
{
    const int FreeCapacity = 2000, FlowCapacity = 600;

    struct FlowingParticle
    {
        public DebuffKind Owner;
        public int   StrokeSeed;
        public string? MaterialName;

        public float Born, Lifespan, Size, Brightness;
        public PrimitiveRole Role;
        public Vector4? ColorOverride;
        public int Variant;

        public float Arc, BaseSpeed;
        public bool  FlowToTip;

        public float WobblePhase, WobbleFreq, WobbleAmp, ObstacleSpacing, LateralOffsetFrac;
        public int   SideSign;
    }

    readonly ParticleSystem _free = new(FreeCapacity);
    readonly FlowingParticle[] _flows = new FlowingParticle[FlowCapacity];
    readonly CoatSet _coats = new();
    internal CoatSet Coats => _coats;
    int _flowCount;
    Vector2 _screen;

    public void Update(EffectScene scene, float time, float dt)
    {
        FrameProbe.Mark(FrameProbe.Phase.Shed);
        _screen = scene.ScreenSize;
        _coats.Advance(time, dt, _screen);
        _free.Step(time, dt);

        CullFlows(time);
        AdvanceFlows(scene, time, dt);

        for (int i = 0; i < scene.Strokes.Count; i++)
        {
            var s = scene.Strokes[i];
            if (s.Path.Count < 2 || s.Reveal <= 0.001f) continue;

            var route = scene.Materials.Stroke(s.Owner, s.Role);

            // A customised stroke (material or emit axis swapped) drops the effect's emission windows and sheds along its whole length.
            if (route.Swapped)
            {
                s.EmitEdgeReach = 0f;
                s.EmitEndReach = 0f;
            }

            // The emit axis forces every emission to use the chosen particle material's spec.
            if (route.EmitName is not null)
            {
                if (route.Emitter is null) continue;
                if (scene.ModifierColorFor(s.Owner) is { } modColor) s.ColorOverride = modColor;

                var specs = route.Emitter.Emissions;
                for (int e = 0; e < specs.Length; e++)
                {
                    if (specs[e].Coat is not null) _coats.Tend(scene, in s, in specs[e], route.EmitName, route.Material, time, dt);
                    else SpawnFromStroke(in s, in specs[e], route.EmitName, time, dt,
                        fibreVariant: route.Material is RealDebuffs.Effects.Framework.Materials.StrokeRope ? RealDebuffs.Effects.Framework.Materials.StrokeRope.FibreVariant(s.Seed) : 0);
                }
                continue;
            }

            if (route.Material is not { } material) continue;

            var emissions = material.Emissions;
            for (int e = 0; e < emissions.Length; e++)
            {
                if (emissions[e].Coat is not null) _coats.Tend(scene, in s, in emissions[e], null, material, time, dt);
                else SpawnFromStroke(in s, in emissions[e], forcedMaterial: null, time, dt,
                    fibreVariant: material is RealDebuffs.Effects.Framework.Materials.StrokeRope ? RealDebuffs.Effects.Framework.Materials.StrokeRope.FibreVariant(s.Seed) : 0);
            }
        }

        // Impacts are spawned after the strokes so a burst born this frame is drawn this frame.
        for (int i = 0; i < scene.Impacts.Count; i++)
            SpawnImpact(scene, scene.Impacts[i], time);

        _free.EmitOwned(scene, time);
        _coats.Emit(scene, time);
        FrameProbe.Mark(FrameProbe.Phase.Gap);
    }

    void SpawnFromStroke(in StrokePrimitive s, in StrokeEmission e, string? forcedMaterial, float time, float dt, int fibreVariant = 0)
    {
        float visibleLen = s.Path.Length * s.Reveal;
        if (visibleLen < 8f) return;

        float expected = e.DensityPer100px * visibleLen / 100f * dt;
        float reach = EndReachArc(in s, visibleLen);
        if (reach > 0f) expected *= 2f * reach / visibleLen;
        int toSpawn = (int)expected;
        if (Hash01(unchecked(s.Seed + (int)(time * 90f) + (int)e.Role * 7919)) < expected - toSpawn)
            toSpawn++;
        if (toSpawn > 24) toSpawn = 24;
        if (toSpawn <= 0) return;

        string? particleMaterial = e.RenderMaterial ?? forcedMaterial;

        bool flowToTip = false;
        if (e.Flow.HasValue)
        {
            s.Path.SampleAtArc(0f, out Vector2 basePos, out _);
            s.Path.SampleAtArc(s.Path.Length, out Vector2 tipPos, out _);
            flowToTip = tipPos.Y > basePos.Y;
        }

        // Cluster direction is computed once per call and shared by every particle this frame.
        Vector2? clusterBaseDir = null;
        if (e.ClusterWindowSeconds > 0f && e.PrimaryDirection is { } axis && axis.LengthSquared() > 1e-6f)
        {
            int bucket = (int)(time / e.ClusterWindowSeconds);
            int clusterSeed = unchecked(s.Seed * 7919 + bucket * 131 + (int)e.Role * 977);
            float gustAngle = HashRange(clusterSeed, -e.SpreadRadians, e.SpreadRadians);
            clusterBaseDir = Rotate(Vector2.Normalize(axis), gustAngle);
        }

        for (int i = 0; i < toSpawn; i++)
        {
            int seed = unchecked(s.Seed + (int)(time * 977f) + i * 131 + (int)e.Role * 7919);

            bool asFlow = e.Flow is { } flowOpts
                && Hash01(seed + 7) < flowOpts.Share;

            if (asFlow)
                SpawnFlow(in s, in e, e.Flow!.Value, particleMaterial, seed, visibleLen, flowToTip, time, fibreVariant);
            else
                SpawnFreeFly(in s, in e, particleMaterial, seed, visibleLen, time, clusterBaseDir, fibreVariant);
        }
    }

    /// Resolves and spawns what the impacted stroke's material throws (overrides and "made of X" apply).
    void SpawnImpact(EffectScene scene, in ImpactPrimitive hit, float time)
    {
        if (hit.Strength <= 0.001f) return;

        Vector2 dir = hit.Direction.LengthSquared() > 1e-6f
            ? Vector2.Normalize(hit.Direction)
            : new Vector2(0f, -1f);

        var route = scene.Materials.Stroke(hit.Owner, hit.StrokeRole);
        int fibreVariant = route.Material is RealDebuffs.Effects.Framework.Materials.StrokeRope
            ? RealDebuffs.Effects.Framework.Materials.StrokeRope.FibreVariant(hit.Seed)
            : 0;

        if (route.EmitName is { } emitName)
        {
            if (route.Emitter is null) return;

            var tinted = hit;
            if (scene.ModifierColorFor(hit.Owner) is { } modColor) tinted.ColorOverride = modColor;

            // A particle material declares only a trickle, so derive a burst from its own speeds, lifespans and sizes.
            var specs = route.Emitter.Emissions;
            for (int e = 0; e < specs.Length; e++)
            {
                ref readonly var t = ref specs[e];
                var burst = new ImpactEmission(
                    t.Role,
                    CountMin: 3, CountMax: 3 + Math.Clamp((int)(t.DensityPer100px * 2f), 1, 10),
                    t.SpeedMin, t.SpeedMax, t.LifespanMin, t.LifespanMax, t.SizeMin, t.SizeMax,
                    ConeRadians: Max(t.SpreadRadians, 0.7f),
                    Gravity: t.Gravity,
                    RenderMaterial: t.RenderMaterial ?? emitName);
                SpawnBurst(in tinted, dir, in burst, e, time, fibreVariant);
            }
            return;
        }

        if (route.Material is not { } material) return;

        var impacts = material.ImpactEmissions;
        for (int e = 0; e < impacts.Length; e++)
            SpawnBurst(in hit, dir, in impacts[e], e, time, fibreVariant);
    }

    void SpawnBurst(in ImpactPrimitive hit, Vector2 dir, in ImpactEmission e, int salt, float time, int fibreVariant)
    {
        float k = Saturate(hit.Strength);

        int seed0 = unchecked(hit.Seed + (int)e.Role * 7919 + salt * 4421);
        float countF = HashRange(seed0, e.CountMin, e.CountMax + 0.999f);
        int count = Math.Max(1, (int)(countF * (0.35f + 0.65f * k)));

        float brightness = hit.Brightness > 0f ? hit.Brightness : 1f;

        for (int i = 0; i < count; i++)
        {
            if (_free.Full) return;

            int seed = unchecked(seed0 + i * 131);
            Vector2 d = Rotate(dir, HashRange(seed + 1, -e.ConeRadians, e.ConeRadians));
            float speed = HashRange(seed + 2, e.SpeedMin, e.SpeedMax) * (0.55f + 0.45f * k);

            Vector2 jitter = new(HashRange(seed + 5, -3f, 3f), HashRange(seed + 6, -3f, 3f));

            _free.Add(new ParticleSystem.Particle
            {
                Pos = hit.Position + jitter,
                Vel = d * speed,
                Gravity = e.Gravity,
                Born = time,
                Life = HashRange(seed + 3, e.LifespanMin, e.LifespanMax),
                Size = HashRange(seed + 4, e.SizeMin, e.SizeMax),
                Brightness = brightness,
                Seed = seed,
                Role = e.Role,
                Material = e.RenderMaterial,
                Owner = hit.Owner,
                Color = hit.ColorOverride,
                Variant = fibreVariant,
            });
        }
    }

    void SpawnFreeFly(in StrokePrimitive s, in StrokeEmission e,
                                     string? particleMaterial, int seed, float visibleLen,
                                     float time, Vector2? clusterBaseDir, int fibreVariant)
    {
        if (_free.Full) return;

        float arc = PickArc(in s, visibleLen, seed);
        s.Path.SampleAtArc(arc, out Vector2 pos, out Vector2 tan);
        if (!WithinEmitReach(in s, pos)) return;

        Vector2 baseDir;
        float directionSpread;

        if (clusterBaseDir is { } gust)
        {
            baseDir = gust;
            directionSpread = e.ClusterConeRadians;
        }
        else
        {
            baseDir = e.PrimaryDirection is { } pd && pd.LengthSquared() > 1e-6f
                ? Vector2.Normalize(pd)
                : new Vector2(-tan.Y, tan.X);
            directionSpread = e.SpreadRadians;
        }

        float spread = HashRange(seed + 1, -directionSpread, directionSpread);
        Vector2 dir = Rotate(baseDir, spread);

        float speed = HashRange(seed + 2, e.SpeedMin, e.SpeedMax);

        _free.Add(new ParticleSystem.Particle
        {
            Pos = pos,
            Vel = dir * speed + e.BiasVelocity,
            Gravity = e.Gravity,
            Born = time,
            Life = HashRange(seed + 3, e.LifespanMin, e.LifespanMax),
            Size = HashRange(seed + 4, e.SizeMin, e.SizeMax),
            Brightness = s.Brightness,
            Seed = seed,
            Role = e.Role,
            Material = particleMaterial,
            Owner = s.Owner,
            Color = s.ColorOverride,
            Variant = e.Role == PrimitiveRole.Fibre ? fibreVariant : 0,
        });
    }

    /// False if debris is limited to the screen edge (EmitEdgeReach) and this point is further in or off-screen.
    bool WithinEmitReach(in StrokePrimitive s, Vector2 p)
    {
        if (s.EmitEdgeReach <= 0f || _screen.X <= 0f) return true;

        float edge = Min(Min(p.X, _screen.X - p.X), Min(p.Y, _screen.Y - p.Y));
        return edge >= 0f && edge <= s.EmitEdgeReach * PixelScale(_screen);
    }

    /// The EmitEndReach window in arc px, or 0 if unrestricted (unset, or the windows cover the whole strand).
    float EndReachArc(in StrokePrimitive s, float visibleLen)
    {
        if (s.EmitEndReach <= 0f) return 0f;
        float reach = s.EmitEndReach * PixelScale(_screen);
        return 2f * reach >= visibleLen ? 0f : reach;
    }

    /// Where along the strand to spawn: anywhere, or only in the stretches by its two ends (EmitEndReach).
    float PickArc(in StrokePrimitive s, float visibleLen, int seed)
    {
        float u = Hash01(seed);
        float reach = EndReachArc(in s, visibleLen);
        if (reach <= 0f) return visibleLen * u;

        float t = u * 2f * reach;
        return t < reach ? t : visibleLen - reach + (t - reach);
    }

    void SpawnFlow(in StrokePrimitive s, in StrokeEmission e, in StrokeFlowOptions f,
                                  string? particleMaterial, int seed, float visibleLen, bool flowToTip, float time, int fibreVariant)
    {
        if (_flowCount >= FlowCapacity) return;

        float arc = PickArc(in s, visibleLen, seed);
        if (s.EmitEdgeReach > 0f)
        {
            s.Path.SampleAtArc(arc, out Vector2 at, out _);
            if (!WithinEmitReach(in s, at)) return;
        }

        _flows[_flowCount++] = new()
        {
            Owner = s.Owner,
            StrokeSeed = s.Seed,
            MaterialName = particleMaterial,

            Born = time,
            Lifespan = HashRange(seed + 1, e.LifespanMin, e.LifespanMax),
            Size = HashRange(seed + 2, e.SizeMin, e.SizeMax),
            Brightness = s.Brightness,
            Role = e.Role,
            ColorOverride = s.ColorOverride,
            Variant = e.Role == PrimitiveRole.Fibre ? fibreVariant : 0,

            Arc = arc,
            BaseSpeed = HashRange(seed + 3, f.SpeedMin, f.SpeedMax),
            FlowToTip = flowToTip,

            WobblePhase = HashRange(seed + 4, 0f, Tau),
            WobbleFreq = f.WobbleFrequencyHz,
            WobbleAmp = f.WobbleAmplitude,
            ObstacleSpacing = f.ObstacleSpacingPx,
            LateralOffsetFrac = f.LateralOffsetFrac,
            SideSign = Hash01(seed + 5) < 0.5f ? -1 : 1,
        };
    }

    void CullFlows(float time)
    {
        int w = 0;
        for (int i = 0; i < _flowCount; i++)
        {
            if (time - _flows[i].Born < _flows[i].Lifespan)
                _flows[w++] = _flows[i];
        }
        _flowCount = w;
    }

    void AdvanceFlows(EffectScene scene, float time, float dt)
    {
        float shortSide = _screen.X > 0f ? Min(_screen.X, _screen.Y) : 1080f;
        for (int i = 0; i < _flowCount; i++)
        {
            ref var d = ref _flows[i];

            var stroke = FindStroke(scene, d.Owner, d.StrokeSeed);
            if (stroke is null) continue;

            var s = stroke.Value;
            var path = s.Path;
            float totalLen = path.Length * s.Reveal;
            if (totalLen < 1f) continue;

            float obstaclePhase = d.Arc / Max(1f, d.ObstacleSpacing) * Tau;
            float speedFactor = 0.6f + 0.4f * Cos(obstaclePhase);
            float currentSpeed = d.BaseSpeed * speedFactor;
            d.Arc += (d.FlowToTip ? 1f : -1f) * currentSpeed * dt;

            if (d.Arc < 0f) d.Arc = 0f;
            if (d.Arc > totalLen) d.Arc = totalLen;

            path.SampleAtArc(d.Arc, out Vector2 pos, out Vector2 tan);
            Vector2 perp = new(-tan.Y, tan.X);

            // Ride the strand's actual surface: a tapered material knows how thick it is here, a plain one uses its WidthHint.
            float halfWidth = scene.Materials.Stroke(s.Owner, s.Role).Material is { } strokeMaterial
                ? strokeMaterial.RadiusAt(in s, d.Arc, shortSide)
                : Max(1f, s.WidthHint * 0.5f);
            float wobble = Sin(time * d.WobbleFreq * Tau + d.WobblePhase) * d.WobbleAmp;
            float lateral = (d.LateralOffsetFrac * halfWidth + wobble) * d.SideSign;
            Vector2 finalPos = pos + perp * lateral;

            float age = time - d.Born;
            float ageT = Saturate(age / d.Lifespan);

            scene.AddParticleForOwner(new ParticlePrimitive
            {
                Position = finalPos,
                Velocity = tan * (d.FlowToTip ? currentSpeed : -currentSpeed),
                AgeRatio = ageT,
                Size = d.Size,
                Brightness = d.Brightness * ParticleSystem.FadeFor(ageT),
                Seed = d.StrokeSeed + i * 7919,
                HasHost = true, HostSeed = d.StrokeSeed,
                Role = d.Role,
                MaterialName = d.MaterialName,
                ColorOverride = d.ColorOverride,
                Variant = d.Variant,
            }, d.Owner);
        }
    }

    static StrokePrimitive? FindStroke(EffectScene scene, DebuffKind owner, int seed)
    {
        for (int i = 0; i < scene.Strokes.Count; i++)
        {
            var s = scene.Strokes[i];
            if (s.Owner == owner && s.Seed == seed)
                return s;
        }
        return null;
    }
}

/// One layer of flame tongues: ember variant, cycle seconds, tongues per site, size range (px at 1080p), start delay.
internal readonly record struct FlameLayer(int Variant, float Period, int PerSite, float SizeLo, float SizeHi, float Delay = 0f)
{
    // Variants understood by particle.ember.
    public const int Body = 0, Back = 1, Front = 2, Bed = 3;
}

internal static class Flames
{
    /// Stateless tongues at a site; each cycles birth to fade on its own phase, so nothing is stored.
    public static void Tongues(EffectScene scene, in FlameLayer layer, Vector2 at, int siteSeed, float time, float sizeMul,
                               Vector2 spread, float lean, float rise, float brightness, Vector4? color, string? material = null)
    {
        for (int t = 0; t < layer.PerSite; t++)
        {
            float cyc = time / (layer.Period * HashRange(siteSeed + 3, 0.85f, 1.15f))
                      + Hash01(siteSeed + 4 + t * 7) + t / (float)layer.PerSite;
            float life = cyc - Floor(cyc);
            int seed = siteSeed * 31 + (int)Floor(cyc) * 7 + t * 13;

            float size = HashRange(seed + 1, layer.SizeLo, layer.SizeHi) * sizeMul;
            scene.AddParticle(new ParticlePrimitive
            {
                Position = at + new Vector2(HashRange(seed + 2, -1f, 1f) * spread.X, HashRange(seed + 5, -1f, 1f) * spread.Y - size * rise),
                Velocity = new(HashRange(seed + 3, -12f, 12f) + lean, -30f),
                AgeRatio = life, Size = size, Brightness = ParticleSystem.FadeFor(life) * brightness,
                Seed = seed, Role = PrimitiveRole.Ember, Variant = layer.Variant, ColorOverride = color, MaterialName = material,
            });
        }
    }
}

/// Cinders and smoke carried off a fire. The effect says where they leave from.
internal sealed class FireDrift
{
    readonly ParticleSystem _cinders, _smoke;
    readonly Func<int, Vector2> _cinderPos, _smokePos, _cinderVel, _smokeVel;

    /// px scale, set each frame.
    public float Px = 1f;

    /// Upward cinder speed range (px/s at 1080p) and spawn-rate multipliers.
    public Vector2 CinderSpeed = new(90f, 300f);
    public float CinderRate = 1f, SmokeRate = 1f;

    public FireDrift(int salt, int cinderMax, int smokeMax, Func<int, Vector2> cinderPos, Func<int, Vector2> smokePos)
    {
        _cinders = new(cinderMax, salt, new(new(0f, -26f), Drag: 0.30f, Wander: 240f, WanderHz: 0.85f));
        _smoke = new(smokeMax, salt + 0x10, new(Drag: 0.06f, Wander: 26f, WanderHz: 0.35f));
        _cinderPos = cinderPos;
        _smokePos = smokePos;
        _cinderVel = seed => new Vector2(HashRange(seed + 10, -55f, 55f), -HashRange(seed + 11, CinderSpeed.X, CinderSpeed.Y)) * Px;
        _smokeVel = seed => new Vector2(HashRange(seed + 10, -14f, 14f), -HashRange(seed + 11, 30f, 70f)) * Px;
    }

    public void Clear() { _cinders.Clear(); _smoke.Clear(); }

    public void BurstCinders(int count, float time)
        => _cinders.Burst(count, time, new ParticleSpawn(_cinderPos, _cinderVel, (1.1f, 2.6f), (1.9f * Px, 4.2f * Px)));

    public void EmitSmoke(EffectScene scene, float time, float dt, float shortSide, float alpha, float fire, Vector4? color)
    {
        float k = SmokeRate * Max(0.2f, fire);
        _smoke.Stream(time, dt, (0.18f / k, 0.38f / k), new ParticleSpawn(_smokePos, _smokeVel, (3.0f, 5.0f), (0.055f * shortSide, 0.105f * shortSide)));
        if (fire <= 0.01f) { _smoke.Clear(); return; }
        _smoke.Emit(scene, time, new ParticleStyle(PrimitiveRole.Smoke, Min(1f, alpha * fire), color, Sway: 6f * Px));
    }

    public void EmitCinders(EffectScene scene, float time, float dt, float alpha, float fire, Vector4? color)
    {
        float k = CinderRate * Max(0.15f, fire);
        _cinders.Stream(time, dt, (0.06f / k, 0.16f / k), new ParticleSpawn(_cinderPos, _cinderVel, (1.3f, 2.8f), (1.7f * Px, 3.6f * Px)));
        if (fire <= 0.01f) { _cinders.Clear(); return; }
        _cinders.Emit(scene, time, new ParticleStyle(PrimitiveRole.Cinder, Min(1f, alpha * fire), color));
    }
}

/// Motes filling the camera's frustum: far ones small and sharp, near ones big soft discs; they rise and sway.
internal sealed class MoteField
{
    struct Mote { public float Fx, Fy, Z, Speed, Sway, Phase, Size; public int Seed; }

    readonly Mote[] _m;
    readonly float _near, _far, _speedLo, _speedHi, _swayLo, _swayHi, _sizeLo, _sizeHi;

    public MoteField(int count, float near, float far, (float lo, float hi) speed, (float lo, float hi) sway, (float lo, float hi) size)
    {
        _m = new Mote[count];
        _near = near; _far = far;
        (_speedLo, _speedHi) = speed; (_swayLo, _swayHi) = sway; (_sizeLo, _sizeHi) = size;
    }

    public void Seed(int seed)
    {
        for (int i = 0; i < _m.Length; i++)
        {
            int s = seed + i * 6151 + 11;
            _m[i] = new()
            {
                Fx = HashRange(s + 2, -1.12f, 1.12f),
                Fy = HashRange(s + 3, -1.12f, 1.12f),
                Z = Lerp(_far, _near, Pow(Hash01(s + 1), 1.5f)),
                Speed = HashRange(s + 4, _speedLo, _speedHi),
                Sway = HashRange(s + 5, _swayLo, _swayHi),
                Phase = Hash01(s + 6) * Tau,
                Size = HashRange(s + 7, _sizeLo, _sizeHi),
                Seed = s,
            };
        }
    }

    /// dist = camera distance px; level scales brightness; blurDim dims near motes; twinkle (0..1) flickers.
    public void Emit(EffectScene scene, in LayerCamera cam, float dist, Vector2 size, float px, float age,
                     float level, float blurDim, float twinkle, Vector4? color)
    {
        if (level <= 0.002f) return;
        float halfH = size.Y * 0.5f, halfW = size.X * 0.5f;

        foreach (var m in _m)
        {
            float z = m.Z * px;
            float s = dist / Max(dist * 0.12f, dist - z);

            // Rise at a world speed (near ones cross faster), wrapped in screen fractions.
            float fy = m.Fy - m.Speed * px * s * age / halfH;
            fy = Wrap(fy + 1.12f, 2.24f) - 1.12f;
            float fx = m.Fx + (m.Sway * px * s / halfW) * 0.5f * Sin(age * 0.43f + m.Phase);

            Vector2 at = cam.Project(fx * halfW / s, fy * halfH / s, z, out float scale);
            if (at.X < -80f || at.Y < -80f || at.X > size.X + 80f || at.Y > size.Y + 80f) continue;

            float blur = Smooth(150f, _near, m.Z);
            float far = Smooth(_far, 0f, m.Z);
            float flicker = 1f - twinkle + twinkle * Hash01(m.Seed * 13 + (int)(age * 11f + m.Phase * 3f));

            scene.AddParticle(new ParticlePrimitive
            {
                Position = at, Size = m.Size * px * scale * (1f + 3.4f * blur), AgeRatio = 0.5f,
                Brightness = level * flicker * (0.35f + 0.65f * far) * (1f - blurDim * blur),
                Seed = m.Seed, Role = PrimitiveRole.Mote, ColorOverride = color,
            });
        }
    }
}
