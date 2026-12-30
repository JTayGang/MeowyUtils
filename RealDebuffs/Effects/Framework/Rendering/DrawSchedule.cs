using System.Runtime.InteropServices;

namespace RealDebuffs.Effects.Framework;

/// The painter's order of one frame's particles and coats, decided once before anything is drawn:
/// below the veil, then each stroke's own (drawn right after it), then the free ones. Emission order is kept within each run.
internal sealed class DrawSchedule
{
    int[] _order = new int[2048];             // particle indices, grouped by run
    int[] _run = new int[2048];               // per particle: its run
    int[] _start = new int[64];               // run r is _order[_start[r] .. _start[r + 1])
    int[] _coatHost = new int[16];
    IParticleMaterial?[] _material = new IParticleMaterial?[2048];
    readonly Dictionary<(DebuffKind, int), int> _strokeBySeed = new();
    int _strokes;

    public ReadOnlySpan<int> BelowVeil => Run(0);
    public ReadOnlySpan<int> Hosted(int stroke) => Run(1 + stroke);
    public ReadOnlySpan<int> Free => Run(1 + _strokes);
    public IParticleMaterial? Material(int particle) => _material[particle];
    /// The stroke a coat is drawn after, or -1 when its host is not on screen.
    public int CoatHost(int coat) => _coatHost[coat];

    ReadOnlySpan<int> Run(int r) => _order.AsSpan(_start[r], _start[r + 1] - _start[r]);

    public void Build(EffectScene scene)
    {
        var particles = CollectionsMarshal.AsSpan(scene.Particles);
        var strokes = CollectionsMarshal.AsSpan(scene.Strokes);
        _strokes = strokes.Length;
        if (_order.Length < particles.Length)
        {
            int n = Math.Max(particles.Length, _order.Length * 2);
            _order = new int[n]; _run = new int[n]; _material = new IParticleMaterial?[n];
        }
        if (_start.Length < strokes.Length + 4) _start = new int[Math.Max(strokes.Length + 4, _start.Length * 2)];
        if (_coatHost.Length < scene.Coats.Count) _coatHost = new int[Math.Max(scene.Coats.Count, _coatHost.Length * 2)];

        _strokeBySeed.Clear();
        for (int i = 0; i < strokes.Length; i++) _strokeBySeed[(strokes[i].Owner, strokes[i].Seed)] = i;  // the last stroke with an owner and seed wins
        for (int c = 0; c < scene.Coats.Count; c++)
            _coatHost[c] = _strokeBySeed.TryGetValue((scene.Coats[c].Owner, scene.Coats[c].HostSeed), out int h) ? h : -1;

        int runs = strokes.Length + 2;
        Array.Clear(_start, 0, runs + 2);
        for (int j = 0; j < particles.Length; j++)
        {
            ref readonly var p = ref particles[j];
            var mat = _material[j] = scene.Materials.Particle(in p);
            int run = p.BelowVeil ? 0
                    : p.HasHost && mat is { DrawsWithHost: true } && _strokeBySeed.TryGetValue((p.Owner, p.HostSeed), out int h) ? 1 + h
                    : runs - 1;
            _run[j] = run;
            _start[run + 2]++;
        }
        // counting sort: after this pass _start[r + 1] is where run r begins, and filling advances it to where run r + 1 begins
        for (int r = 2; r < runs + 2; r++) _start[r] += _start[r - 1];
        for (int j = 0; j < particles.Length; j++) _order[_start[_run[j] + 1]++] = j;
    }
}
