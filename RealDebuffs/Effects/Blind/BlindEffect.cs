namespace RealDebuffs.Effects
{
    using RealDebuffs.Effects.Framework.Materials;

    /// Blind: a length of dark cloth drops over the eyes and is hauled tight and tied (Drape). On the screen only: it asks for the world to feel the camera turn.
    public sealed class BlindEffect : SceneEffect, IUsesWorld
    {
        public override bool HasWorldHalf => false;
        public override bool CoversInterface => true;

        public override IReadOnlyList<SwappableSlot> Slots { get; } =
        [
            Slot.Region(RegionKind.FlatFill, "Blindfold", "region.blindfold", hero: true),
        ];

        const uint Black = 0xFF000000u;
        readonly BlindState _state = new();
        float _from, _let = -1f; int _again; bool _thick;

        /// The knot gives and the cloth slides off.
        public override float FadeOutSeconds => 1.9f;
        protected override float MaxStep => 0.05f;

        public override string? HardcoreNote => "The cloth is thick: next to nothing shows through it, and all you see is the sliver below. That lasts in combat too.";

        public BlindEffect() : base(DebuffKind.Blind, "Blind", "A length of dark cloth drops over your eyes, billows, and is hauled tight and tied: only shapes show through it, and a sliver of the world below. It moves with your breath and when you look around.",
            PaintOrder.Blind, "Blind", envelope: true) { }

        protected override void Emit(EffectScene scene, in CastFrame f)
        {
            bool anew = f.Fresh || !f.Leaving && _let >= 0f;      // applied again after the knot gave: another is put on
            if (anew) { _from = f.Age; _again = f.Fresh ? 0 : _again + 1; _let = -1f; _thick = scene.Hardcore; }
            if (f.Leaving && _let < 0f) _let = f.Time;
            int seed = unchecked(f.Seed + _again * 7907); float age = f.Age - _from, left = _let < 0f ? -1f : f.Time - _let;
            // alpha falls evenly all the while it leaves, and cloth does not turn to glass: that is taken back out, but for the last of it
            float strength = f.Leave < 0.999f ? Saturate(f.Alpha / (1f - f.Leave) * 4f) * (1f - Smooth(Saturate((f.Leave - 0.78f) / 0.20f))) : 0f;
            float over = Smooth(Saturate((age - 0.25f) / 0.7f)) * (left < 0f ? 1f : 1f - Smooth(Saturate(left / 1.1f)));
            if (scene.Gpu.Fx == null || !scene.Materials.IsDefault(Kind, RegionKind.FlatFill))
            {
                scene.Wash(f.Size, Black, (scene.Hardcore ? 0.90f : 0.62f) * strength * over, f.Color);
                scene.RequestVignette(Black, 0.24f, strength * over, priority: 100, f.Color);
            }
            else
            {
                var s = _state;
                if (anew || f.Resized) s.Drape.Begin(seed, f.Size, _thick);
                if (f.Resized && !anew) for (int i = 0; i < 20; i++) s.Drape.Update(null, age * (i + 1f) / 20f, 0.05f, left);
                s.Drape.Update(scene.World, age, f.Dt, left);
                s.Dense += ((scene.Hardcore ? 1f : 0f) - s.Dense) * (anew ? 1f : 1f - Exp(-f.Dt * 4f));
                scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Tint = BlindState.Wool, Alpha = strength, ColorOverride = f.Color, State = s });
                scene.RequestVignette(Black, 0.20f, 0.45f * strength * over, priority: 100, f.Color);
            }
        }
    }
}

namespace RealDebuffs.Effects.Framework.Materials
{
    internal sealed class BlindState : IRegionState
    {
        /// Near-black wool with a trace of blue.
        public static readonly uint Wool = Pack(0.34f, 0.325f, 0.375f);
        public readonly Drape Drape = new();
        /// How little the cloth lets through, 0..1.
        public float Dense;
    }

    /// Draws a BlindState; any other region is a plain wash of its tint.
    internal sealed class RegionBlindfold : RegionMaterial<BlindState>
    {
        public override string Name => "region.blindfold";
        protected override void Draw(BlindState s, in RegionPrimitive r, in MaterialContext ctx)
        {
            if (ctx.Gpu?.Fx is not { } fx) return;
            float a = Saturate(r.Alpha * ctx.Alpha); bool tinted = r.ColorOverride != null; uint tint = r.ColorOverride is { } c ? Pack(c.X * 0.6f, c.Y * 0.6f, c.Z * 0.6f) : r.Tint;
            s.Drape.Draw(fx, a, s.Dense, tint, tinted);
        }
        protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
    }
}
