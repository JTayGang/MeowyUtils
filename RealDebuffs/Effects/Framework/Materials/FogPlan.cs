using System.Runtime.InteropServices;

namespace RealDebuffs.Effects.Framework.Materials;

/// Shares the fog atlas out over the frame's billows before any is drawn: the large ones are subdivided as far as the space allows.
internal static class FogPlan
{
    static int[] _index = new int[64];
    static float[] _size = new float[64];
    static byte[] _grid = new byte[64];

    /// The detailed atlas is scoped to the built-in Amnesia and Charm fog materials.
    public static bool UsesAtlas(DebuffKind owner) => owner is DebuffKind.Amnesia or DebuffKind.Charm;

    public static void Assign(EffectScene scene, in MaterialContext ctx)
    {
        var particles = CollectionsMarshal.AsSpan(scene.Particles);
        if (_index.Length < particles.Length)
        {
            int n = Math.Max(particles.Length, _index.Length * 2);
            Array.Resize(ref _index, n); Array.Resize(ref _size, n); Array.Resize(ref _grid, n);
        }

        bool ready = scene.Gpu is { Ready: true, FogReady: true };
        int count = 0;
        for (int i = 0; i < particles.Length; i++)
        {
            ref var p = ref particles[i];
            p.FogSubdivision = 0;
            if (!ready || !UsesAtlas(p.Owner) || (p.Role != PrimitiveRole.Mist && p.MaterialName is null)
                || scene.Materials.Particle(in p) is not ParticlePuff puff
                || !puff.TryGetFogQuadPx(in p, in ctx, out float quadPx)) continue;
            _index[count] = i;
            _size[count++] = quadPx;
        }

        if (count == 0) return;
        GpuBatch.PlanFogSubdivisions(_size.AsSpan(0, count), _grid.AsSpan(0, count));
        // only the chosen subdivision is written back; billows are still drawn in their own order
        for (int i = 0; i < count; i++) particles[_index[i]].FogSubdivision = _grid[i];
    }
}
