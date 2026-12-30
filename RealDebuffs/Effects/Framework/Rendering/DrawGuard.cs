namespace RealDebuffs.Effects.Framework;

/// A material whose Draw throws loses that primitive, not the frame; after Strikes in a row it is quarantined per owner, logged once.
internal static class DrawGuard
{
    public const int Strikes = 3;
    static readonly Dictionary<(object, DebuffKind), int> Fails = new();
    static readonly HashSet<(object, DebuffKind)> Out = new();

    /// Where a quarantine is reported; the host points it at its log.
    public static Action<string>? Log;
    /// Test hook: the harness throws from here to prove a failing material is contained.
    internal static Action<object>? Probe;
    public static int Faults, Quarantined;

    public static bool Allowed(object? material, DebuffKind owner) => material != null && (Out.Count == 0 || !Out.Contains((material, owner)));

    public static void Ok(object material, DebuffKind owner) { if (Fails.Count > 0) Fails.Remove((material, owner)); }

    public static void Fail(object material, DebuffKind owner, Exception e)
    {
        MeshBuilder.Scratch.Clear();  // a shape left half built must not be flushed by the next material
        Faults++;
        var key = (material, owner);
        Fails.TryGetValue(key, out int n);
        Fails[key] = ++n;
        if (n < Strikes) return;
        Out.Add(key); Fails.Remove(key); Quarantined = Out.Count;
        Log?.Invoke($"RealDebuffs: {material.GetType().Name} for {owner} threw {Strikes} draws in a row ({e.GetType().Name}: {e.Message}) - leaving it out for the rest of this session; everything else keeps drawing.");
    }

    public static void Reset() { Fails.Clear(); Out.Clear(); Faults = Quarantined = 0; Probe = null; }
}
