using System;
using System.Collections.Generic;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// Check results print as PASS/FAIL/INFO. INFO lines are measurements with no pass bar: read them, they are the evidence.
static class T
{
    public static int Pass, Fail;
    public static void Check(string name, bool ok, string detail = "")
    {
        if (ok) Pass++; else Fail++;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  [" + detail + "]" : "")}");
    }
    public static void Info(string name, string detail) => Console.WriteLine($"  INFO  {name}  [{detail}]");
    public static void Section(string s) => Console.WriteLine("\n" + s);
}

static class PureTests
{
    static float Deg(float rad) => rad * 180f / MathF.PI;

    /// Angle between two rotations, radians.
    static float AngleBetween(Quaternion a, Quaternion b)
    {
        float d = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return 2f * MathF.Acos(Math.Clamp(d, 0f, 1f));
    }

    public static void Run()
    {
        Conventions();
        Strand();
        Rig();
        Solver();
        Skinning();
    }

    // ---- A. conventions the solver depends on ---------------------------------------------------------------------

    static void Conventions()
    {
        T.Section("A. Conventions");
        var rng = new Random(7);
        Vector3 R() => Vector3.Normalize(new Vector3((float)rng.NextDouble() - .5f, (float)rng.NextDouble() - .5f, (float)rng.NextDouble() - .5f));
        float worst = 0f;
        for (int i = 0; i < 200; i++)
        {
            var a = Quaternion.CreateFromAxisAngle(R(), (float)rng.NextDouble() * 6f);
            var b = Quaternion.CreateFromAxisAngle(R(), (float)rng.NextDouble() * 6f);
            Vector3 v = R();
            Vector3 viaProduct = Vector3.Transform(v, a * b);
            Vector3 viaSteps = Vector3.Transform(Vector3.Transform(v, b), a);
            worst = MathF.Max(worst, Vector3.Distance(viaProduct, viaSteps));
        }
        T.Check("a * b applies b first, then a (the order the solver composes with)", worst < 1e-5f, $"worst {worst:E1}");

        worst = 0f;
        for (int i = 0; i < 500; i++)
        {
            Vector3 a = R(), b = i % 50 == 0 ? -a : R();
            if (i % 50 == 1) b = Vector3.Normalize(-a + R() * 1e-4f);
            Vector3 got = Vector3.Transform(a, TentacleBoneSolver.Swing(a, b));
            worst = MathF.Max(worst, Vector3.Distance(got, b));
        }
        T.Check("Swing(a, b) maps a onto b, including opposed vectors", worst < 1e-3f, $"worst {worst:E1}");
    }

    // ---- B. the 3D strand -----------------------------------------------------------------------------------------

    static float MaxLinkError(VerletStrand3 s)
    {
        float rest = s.Length / (s.Count - 1), worst = 0f;
        for (int i = 1; i < s.Count; i++) worst = MathF.Max(worst, MathF.Abs(Vector3.Distance(s.Pos[i], s.Pos[i - 1]) - rest) / rest);
        return worst;
    }

    static void Strand()
    {
        T.Section("B. VerletStrand3");
        var s = new VerletStrand3(18) { Length = 3f, ShapeStiffness = 0f, Drag = 1f, Iterations = 8, BendStiffness = 0.3f };
        s.Reset(new Vector3(0, 5, 0));
        for (int i = 0; i < 18; i++) { s.Pos[i] = s.Prev[i] = new Vector3(i * 3f / 17f, 5, 0); }
        s.Place(s.Pos);
        s.SetEnds(new Vector3(0, 5, 0), Vector3.Zero);
        s.PinEnd = false;
        for (int f = 0; f < 180; f++) s.Step(1f / 60f);
        T.Check("pinned root holds still", Vector3.Distance(s.Pos[0], new Vector3(0, 5, 0)) < 1e-5f);
        T.Check("link lengths hold under gravity", MaxLinkError(s) < 0.02f, $"worst {MaxLinkError(s) * 100:F2}%");
        T.Check("it hangs: tip well below root", s.Pos[17].Y < 5f - 2f, $"tip y {s.Pos[17].Y:F2}");

        // a 1 s stall must not launch it
        var big = new VerletStrand3(18) { Length = 3f, Iterations = 8, Drag = 5f };
        for (int i = 0; i < 18; i++) { big.Pos[i] = big.Prev[i] = new Vector3(i * 3f / 17f, 5, 0); }
        big.Place(big.Pos); big.SetEnds(new Vector3(0, 5, 0), default); big.PinEnd = false;
        big.Step(1f);
        bool finite = true; foreach (var p in big.Pos) finite &= float.IsFinite(p.X + p.Y + p.Z);
        T.Check("a 1 s stall stays finite and bounded", finite && MaxLinkError(big) < 0.05f, $"link err {MaxLinkError(big) * 100:F1}%");

        // the floor
        var fl = new VerletStrand3(18) { Length = 3f, Iterations = 8, Drag = 2f, FloorY = 0f };
        for (int i = 0; i < 18; i++) { fl.Pos[i] = fl.Prev[i] = new Vector3(i * 3f / 17f, 1.5f, 0); }
        fl.Place(fl.Pos); fl.SetEnds(new Vector3(0, 1.5f, 0), default); fl.PinEnd = false;
        float lowest = float.MaxValue;
        for (int f = 0; f < 600; f++) { fl.Step(1f / 60f); foreach (var p in fl.Pos) lowest = MathF.Min(lowest, p.Y); }
        T.Check("nothing goes through the floor", lowest >= -1e-4f, $"lowest {lowest:F5}");
        T.Check("the strand reaches the floor and rests on it", fl.Pos[17].Y < 0.02f, $"tip y {fl.Pos[17].Y:F4}");
        T.Check("links still hold on the floor", MaxLinkError(fl) < 0.03f, $"worst {MaxLinkError(fl) * 100:F2}%");
    }

    // ---- C. the rig -----------------------------------------------------------------------------------------------

    static void Rig()
    {
        T.Section("C. TentacleRig3D");
        Vector3 root = new(10f, 2f, -4f);
        float L = 1.5f;

        int seedsOk = 0; float worstLen = 0, worstReach = 0, lowest = float.MaxValue, maxSpeed = 0;
        bool allFinite = true, rootExact = true, sawReach = false, sawGrip = false, sawRelease = false;
        int gripSeeds = 0;
        float worstGripErr = 0, worstTurn = 0; string worstAt = ""; var turns = new List<float>();
        Span<Vector3> even = stackalloc Vector3[16];
        Span<Vector3> etan = stackalloc Vector3[16];
        for (int seed = 1; seed <= 8; seed++)
        {
            var rig = new TentacleRig3D { Length = L, FloorY = root.Y, AllowGrip = true };
            rig.Restart(seed, root, Vector3.UnitZ, 0f);
            bool gripped = false;
            Vector3 prevTip = rig.Tip;
            for (int f = 1; f <= 60 * 60; f++)
            {
                float time = f / 60f;
                rig.Step(1f / 60f, time, root, Vector3.UnitZ);
                var s = rig.Strand;
                foreach (var p in s.Pos) { allFinite &= float.IsFinite(p.X + p.Y + p.Z); lowest = MathF.Min(lowest, p.Y - root.Y); }
                rootExact &= Vector3.Distance(s.Pos[0], root) < 1e-4f;
                worstReach = MathF.Max(worstReach, Vector3.Distance(rig.Tip, root) / L);
                worstLen = MathF.Max(worstLen, MaxLinkError(s));
                maxSpeed = MathF.Max(maxSpeed, Vector3.Distance(rig.Tip, prevTip) * 60f);
                prevTip = rig.Tip;
                if (f % 6 == 0 && rig.Reveal > 0.99f)
                {
                    rig.SampleEven(even, 1f);
                    TentacleBoneSolver.Tangents(even, etan);
                    float frameTurn = 0f; int at = 0;
                    for (int i = 1; i < 16; i++) { float a = MathF.Acos(Math.Clamp(Vector3.Dot(etan[i - 1], etan[i]), -1f, 1f)); if (a > frameTurn) { frameTurn = a; at = i; } }
                    turns.Add(frameTurn);
                    if (frameTurn > worstTurn) { worstTurn = frameTurn; worstAt = $"seed {seed}, t={time:F1}s, bone {at}, mode {rig.CurrentMode}"; }
                }
                if (rig.CurrentMode == TentacleRig3D.Mode.Reach) sawReach = true;
                if (rig.CurrentMode == TentacleRig3D.Mode.Release) sawRelease = true;
                if (rig.CurrentMode == TentacleRig3D.Mode.Grip)
                {
                    sawGrip = true; gripped = true;
                    if (time - 0.6f > 0) { }
                }
            }
            if (gripped) gripSeeds++;
            seedsOk++;
        }
        T.Check("60 s x 8 seeds: every node stays finite", allFinite);
        T.Check("the root never leaves its anchor", rootExact);
        T.Check("the tip never goes beyond the tentacle's length", worstReach <= 1.001f, $"furthest {worstReach:F3} x length");
        T.Check("links hold while it moves (60 fps)", worstLen < 0.04f, $"worst {worstLen * 100:F2}%");
        T.Check("it stays above the floor", lowest >= -1e-3f, $"lowest {lowest:F4} yalms");
        T.Check("it reaches, grips and lets go", sawReach && sawGrip && sawRelease, $"{gripSeeds}/8 seeds gripped");
        turns.Sort(); float p50 = turns[turns.Count / 2], p99 = turns[(int)(turns.Count * 0.99)];
        T.Info("turn between adjacent bones, per frame's worst", $"median {Deg(p50):F1} deg, p99 {Deg(p99):F1} deg, max {Deg(worstTurn):F1} deg at {worstAt}");
        T.Info("fastest tip speed", $"{maxSpeed:F2} yalms/s on a {L} yalm tentacle ({maxSpeed / L:F2} lengths/s)");

        // gripping lands on the ground and the pin holds the tip there
        {
            var rig = new TentacleRig3D { Length = L, FloorY = root.Y };
            // a tilted plane: y = root.y + 0.15 * (x - root.x)
            rig.SampleGround = p => new Vector3(p.X, root.Y + 0.15f * (p.X - root.X), p.Z);
            rig.Restart(3, root, Vector3.UnitZ, 0f);
            float worst = 0f; int gripFrames = 0, settledFrames = 0, episodes = 0; bool onPlane = true;
            var prevMode = TentacleRig3D.Mode.Wander; float episodeStart = 0f;
            for (int f = 1; f <= 60 * 40; f++)
            {
                float time = f / 60f;
                rig.Step(1f / 60f, time, root, Vector3.UnitZ);
                if (rig.CurrentMode == TentacleRig3D.Mode.Grip)
                {
                    if (prevMode != TentacleRig3D.Mode.Grip) { episodeStart = time; episodes++; }   // each grip settles on its own clock
                    gripFrames++;
                    Vector3 g = rig.GripPoint;
                    onPlane &= MathF.Abs(g.Y - (root.Y + 0.15f * (g.X - root.X))) < 1e-4f;
                    if (time - episodeStart > 0.5f) { settledFrames++; worst = MathF.Max(worst, Vector3.Distance(rig.Tip, g)); }  // the pin takes 0.45 s to settle
                }
                prevMode = rig.CurrentMode;
            }
            T.Check("the grip point is on the sampled ground (tilted plane)", gripFrames > 0 && onPlane, $"{episodes} grips, {gripFrames} frames");
            T.Check("once settled, the pinned tip stays on the grip point", settledFrames > 20 && worst < 0.01f * L, $"{settledFrames} settled frames, worst {worst:F5} yalms");
        }

        // no ground sample available: it wanders, never grips
        {
            var rig = new TentacleRig3D { Length = L, FloorY = root.Y, AllowGrip = true, SampleGround = _ => null };
            rig.Restart(2, root, Vector3.UnitZ, 0f);
            bool left = false;
            for (int f = 1; f <= 60 * 40; f++) { rig.Step(1f / 60f, f / 60f, root, Vector3.UnitZ); left |= rig.CurrentMode != TentacleRig3D.Mode.Wander; }
            T.Check("with no ground to grip it keeps wandering", !left);
        }
        {
            var rig = new TentacleRig3D { Length = L, FloorY = root.Y, AllowGrip = false };
            rig.Restart(2, root, Vector3.UnitZ, 0f);
            bool left = false;
            for (int f = 1; f <= 60 * 40; f++) { rig.Step(1f / 60f, f / 60f, root, Vector3.UnitZ); left |= rig.CurrentMode != TentacleRig3D.Mode.Wander; }
            T.Check("grip switched off: it only wanders", !left);
        }

        // determinism, and frame-rate independence
        {
            Vector3 Run(float dt, int seed)
            {
                var rig = new TentacleRig3D { Length = L, FloorY = root.Y, AllowGrip = false };
                rig.Restart(seed, root, Vector3.UnitZ, 0f);
                int n = (int)MathF.Round(10f / dt);
                for (int f = 1; f <= n; f++) rig.Step(dt, f * dt, root, Vector3.UnitZ);
                return rig.Tip;
            }
            T.Check("same seed, same result", Run(1f / 60f, 5) == Run(1f / 60f, 5));
            float worst = 0f;
            for (int seed = 1; seed <= 4; seed++)
                worst = MathF.Max(worst, Vector3.Distance(Run(1f / 30f, seed), Run(1f / 144f, seed)) / L);
            T.Check("10 s at 30 fps and 144 fps ends in nearly the same place", worst < 0.25f, $"worst {worst:F3} x length");
        }

        // the anchor can move (the actor follows the player): the root tracks it, the tip follows within reach
        {
            var rig = new TentacleRig3D { Length = L, FloorY = root.Y, AllowGrip = false };
            rig.Restart(4, root, Vector3.UnitZ, 0f);
            Vector3 r = root; float worst = 0f; bool finite = true;
            for (int f = 1; f <= 60 * 8; f++)
            {
                r = root + new Vector3(0.6f * f / 60f, 0, 0.3f * f / 60f);
                rig.Step(1f / 60f, f / 60f, r, Vector3.UnitZ);
                worst = MathF.Max(worst, Vector3.Distance(rig.Tip, r) / L);
                finite &= float.IsFinite(rig.Tip.X + rig.Tip.Y + rig.Tip.Z);
            }
            T.Check("a moving anchor: root follows, tip stays within reach", finite && Vector3.Distance(rig.Strand.Pos[0], r) < 1e-4f && worst <= 1.001f);
        }

        // reveal grows from 0 to 1 and is monotonic
        {
            var rig = new TentacleRig3D { Length = L, FloorY = root.Y, AllowGrip = false, Grow = 1.3f };
            rig.Restart(1, root, Vector3.UnitZ, 0f);
            float prev = 0f; bool mono = true;
            for (int f = 1; f <= 120; f++) { rig.Step(1f / 60f, f / 60f, root, Vector3.UnitZ); mono &= rig.Reveal >= prev - 1e-6f; prev = rig.Reveal; }
            T.Check("reveal rises monotonically to 1", mono && prev > 0.99f, $"end {prev:F3}");
        }

        // SampleEven: even spacing in arc length, root first, reveal respected
        {
            var rig = new TentacleRig3D { Length = L, FloorY = root.Y, AllowGrip = false };
            rig.Restart(6, root, Vector3.UnitZ, 0f);
            for (int f = 1; f <= 300; f++) rig.Step(1f / 60f, f / 60f, root, Vector3.UnitZ);
            Span<Vector3> pts = stackalloc Vector3[16];
            rig.SampleEven(pts, 1f);
            float mn = float.MaxValue, mx = 0f;
            for (int i = 1; i < 16; i++) { float d = Vector3.Distance(pts[i], pts[i - 1]); mn = MathF.Min(mn, d); mx = MathF.Max(mx, d); }
            T.Check("16 even samples: first is the root, spacing even in arc length (chords)", Vector3.Distance(pts[0], root) < 1e-4f && mx / mn < 1.15f, $"chord spread {mx / mn:F3}");
            Span<Vector3> half = stackalloc Vector3[16];
            rig.SampleEven(half, 0.5f);
            float full = 0, h = 0; for (int i = 1; i < 16; i++) { full += Vector3.Distance(pts[i], pts[i - 1]); h += Vector3.Distance(half[i], half[i - 1]); }
            T.Check("reveal 0.5 spans half the length", MathF.Abs(h / full - 0.5f) < 0.03f, $"{h / full:F3}");
        }
    }

    // ---- D. the bone solver ---------------------------------------------------------------------------------------

    /// A rest chain: n bones along an axis (straight) or bent through an arc, each with local axes turned by a convention.
    public sealed class Chain
    {
        public Vector3[] Pos = new Vector3[16]; public Quaternion[] Rot = new Quaternion[16]; public Vector3[] Scale = new Vector3[16];
        public string Name = "";
        public int AlongLocal;
    }

    public static Chain MakeChain(string name, Vector3 axis, int alongLocal, float rollRad, float bendRadPerBone, float spacing, Vector3 origin)
    {
        var c = new Chain { Name = name, AlongLocal = alongLocal };
        axis = Vector3.Normalize(axis);
        Vector3 perp = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        Vector3 bendAxis = Vector3.Cross(axis, perp);   // the arc bends toward perp
        Vector3 cur = origin; Vector3 dir = axis;
        Quaternion step = Quaternion.CreateFromAxisAngle(bendAxis, bendRadPerBone);
        // local-frame convention: the chosen local axis is turned onto the chain direction, then rolled about it.
        Vector3 localAxis = alongLocal == 0 ? Vector3.UnitX : alongLocal == 1 ? Vector3.UnitY : Vector3.UnitZ;
        for (int i = 0; i < 16; i++)
        {
            c.Pos[i] = cur;
            c.Rot[i] = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(dir, rollRad) * TentacleBoneSolver.Swing(localAxis, dir));
            c.Scale[i] = Vector3.One;
            cur += dir * spacing;
            dir = Vector3.Normalize(Vector3.Transform(dir, step));
        }
        return c;
    }

    public static List<Chain> Conventions_() => new()
    {
        MakeChain("+X chain, local X along", Vector3.UnitX, 0, 0.0f, 0f, 0.1f, new Vector3(0.2f, 1.0f, -0.3f)),
        MakeChain("+Y chain, local Y along, rolled 40deg", Vector3.UnitY, 1, 0.7f, 0f, 0.1f, new Vector3(0f, 0f, 0f)),
        MakeChain("-Z chain, local Z along, rolled 130deg", -Vector3.UnitZ, 2, 2.3f, 0f, 0.1f, new Vector3(1f, 0f, 1f)),
        MakeChain("oblique chain, local X along", new Vector3(1, 1, 1), 0, 1.1f, 0f, 0.1f, new Vector3(0, 0.5f, 0)),
        MakeChain("curved rest (4deg/bone), local Y along", Vector3.UnitZ, 1, 0.3f, 0.07f, 0.1f, new Vector3(0, 0, 0)),
        MakeChain("curved rest (7deg/bone), local Z along", new Vector3(0.3f, 0.2f, 1f), 2, -0.9f, 0.12f, 0.1f, new Vector3(0, 0, 0)),
    };

    /// The analytic centerline of a named shape at parameter t in [0,1]; bone i sits at t = i/15.
    public static Vector3 CenterAt(string kind, float length, Vector3 origin, Vector3 dir, float t)
    {
        dir = Vector3.Normalize(dir);
        Vector3 a = Vector3.Normalize(Vector3.Cross(dir, Vector3.UnitY + new Vector3(0.01f, 0, 0.02f)));
        Vector3 b = Vector3.Cross(dir, a);
        switch (kind)
        {
            case "straight": return origin + dir * (length * t);
            case "arc90": { float ang = t * MathF.PI * 0.5f, R = length / (MathF.PI * 0.5f); return origin + dir * (R * MathF.Sin(ang)) + a * (R * (1 - MathF.Cos(ang))); }
            case "s-curve": return origin + dir * (length * t * 0.92f) + a * (0.18f * length * MathF.Sin(t * MathF.Tau));
            case "helix": { float ang = t * MathF.Tau * 1.5f; float r = 0.16f * length; return origin + dir * (length * 0.6f * t) + a * (r * MathF.Sin(ang)) + b * (r * (1 - MathF.Cos(ang))); }
            case "tip curl": { // straight for 70%, then curls through ~300 degrees in the last 30%
                float u = MathF.Max(0, (t - 0.7f) / 0.3f); float ang = u * 5.2f; float R = 0.30f * length / 5.2f;
                Vector3 baseP = origin + dir * (length * MathF.Min(t, 0.7f) * 0.98f);
                return u <= 0 ? baseP : origin + dir * (length * 0.7f * 0.98f) + dir * (R * MathF.Sin(ang)) + a * (R * (1 - MathF.Cos(ang))); }
            default: throw new ArgumentException(kind);
        }
    }

    public static Vector3[] Centerline(string kind, float length, Vector3 origin, Vector3 dir)
    {
        var p = new Vector3[16];
        for (int i = 0; i < 16; i++) p[i] = CenterAt(kind, length, origin, dir, i / 15f);
        return p;
    }

    internal static float[] Taper(float revealed = 1f)
    {
        var r = new float[16];
        for (int i = 0; i < 16; i++) r[i] = TentacleProfile.Taper(revealed * i / 15f);
        return r;
    }

    static void Solver()
    {
        T.Section("D. TentacleBoneSolver");
        var chains = Conventions_();
        var solver = new TentacleBoneSolver();

        // rest is reproduced exactly
        float worstRot = 0, worstPos = 0, worstScale = 0; bool allConsistent = true;
        foreach (var c in chains)
        {
            T.Check($"rest accepted: {c.Name}", solver.SetRest(c.Pos, c.Rot, c.Scale));
            allConsistent &= solver.AlongAxisConsistent;
            bool axisRight = true; for (int i = 0; i < 16; i++) axisRight &= solver.AlongAxes[i] == c.AlongLocal;
            T.Check($"  detects local axis {"XYZ"[c.AlongLocal]} as along-chain", axisRight);
            var op = new Vector3[16]; var oq = new Quaternion[16]; var os = new Vector3[16];
            var ones = new float[16]; Array.Fill(ones, 1f);
            solver.Solve(c.Pos, ones, 0f, default, op, oq, os);
            for (int i = 0; i < 16; i++)
            {
                worstRot = MathF.Max(worstRot, AngleBetween(oq[i], c.Rot[i]));
                worstPos = MathF.Max(worstPos, Vector3.Distance(op[i], c.Pos[i]));
                worstScale = MathF.Max(worstScale, Vector3.Distance(os[i], c.Scale[i]));
            }
        }
        T.Check("centerline == rest chain reproduces the rest pose (6 rest conventions)", worstRot < 1e-3f && worstPos < 1e-6f && worstScale < 1e-6f,
            $"rot {Deg(worstRot):F4} deg, pos {worstPos:E1}, scale {worstScale:E1}");

        // every bone's rotation takes its rest tangent to the new tangent, on every shape, and the along-axis scale is untouched
        string[] shapes = { "straight", "arc90", "s-curve", "helix", "tip curl" };
        float worstTan = 0; bool alongUntouched = true, taperOk = true, finite = true;
        var rad = Taper();
        foreach (var c in chains)
        {
            solver.SetRest(c.Pos, c.Rot, c.Scale);
            foreach (var shape in shapes)
            {
                var center = Centerline(shape, 1.5f, c.Pos[0], new Vector3(0.3f, 0.8f, 0.5f));
                var op = new Vector3[16]; var oq = new Quaternion[16]; var os = new Vector3[16];
                solver.Solve(center, rad, 0.4f, default, op, oq, os);
                var nt = new Vector3[16]; TentacleBoneSolver.Tangents(center, nt);
                for (int i = 0; i < 16; i++)
                {
                    finite &= float.IsFinite(oq[i].X + oq[i].Y + oq[i].Z + oq[i].W) && float.IsFinite(os[i].X + os[i].Y + os[i].Z);
                    // the bone's own along-chain axis must point down the new tangent
                    int al = solver.AlongAxes[i];
                    Vector3 axis = al == 0 ? Vector3.UnitX : al == 1 ? Vector3.UnitY : Vector3.UnitZ;
                    Vector3 got = Vector3.Transform(axis, oq[i]);
                    float rest = Vector3.Dot(Vector3.Transform(axis, solver.RestRotation(i)), solver.RestTangent(i));
                    Vector3 want = rest >= 0 ? nt[i] : -nt[i];
                    // For a straight rest chain the along axis sits exactly on the tangent; for a curved one it follows the same offset.
                    if (solver.RestCurvature < 1e-3f) worstTan = MathF.Max(worstTan, MathF.Acos(Math.Clamp(Vector3.Dot(got, want), -1f, 1f)));
                    float aS = al == 0 ? os[i].X : al == 1 ? os[i].Y : os[i].Z;
                    alongUntouched &= MathF.Abs(aS - 1f) < 1e-6f;
                    float c1 = al == 0 ? os[i].Y : os[i].X;
                    taperOk &= MathF.Abs(c1 - MathF.Max(0.02f, rad[i])) < 1e-5f;
                }
            }
        }
        T.Check("no NaN/Inf from any rest x shape", finite);
        T.Check("each bone's along-axis points down the new tangent (straight-rest chains)", worstTan < 0.02f, $"worst {Deg(worstTan):F3} deg");
        T.Check("taper scales only the two cross-section axes, never the along axis", alongUntouched && taperOk);

        // unit quaternions
        solver.SetRest(chains[0].Pos, chains[0].Rot, chains[0].Scale);
        var cl = Centerline("helix", 1.5f, chains[0].Pos[0], Vector3.UnitZ);
        var p2 = new Vector3[16]; var q2 = new Quaternion[16]; var s2 = new Vector3[16];
        solver.Solve(cl, rad, 0f, default, p2, q2, s2);
        bool unit = true; foreach (var q in q2) unit &= MathF.Abs(q.Length() - 1f) < 1e-4f;
        T.Check("output rotations are unit quaternions", unit);

        // degenerate rest is refused rather than producing garbage
        var flat = new Vector3[16]; var qs = new Quaternion[16]; var ss = new Vector3[16];
        Array.Fill(qs, Quaternion.Identity); Array.Fill(ss, Vector3.One);
        T.Check("a rest chain with coincident bones is refused", !new TentacleBoneSolver().SetRest(flat, qs, ss));
        var nan = (Vector3[])chains[0].Pos.Clone(); nan[5] = new Vector3(float.NaN, 0, 0);
        T.Check("a non-finite rest bone is refused", !new TentacleBoneSolver().SetRest(nan, chains[0].Rot, chains[0].Scale));
    }

    // ---- E. skin a synthetic tube with the solver's output --------------------------------------------------------

    internal sealed class Tube
    {
        public Vector3[] Rest = Array.Empty<Vector3>();
        public int[] B0 = Array.Empty<int>(); public float[] W1 = Array.Empty<float>();
        public int Stations, PerRing;
        public float StationS(int st) => st / (float)StationsPerSeg - 0.5f;
        public const int StationsPerSeg = 6;
    }

    internal static Tube BuildTube(Chain c, float radius)
    {
        const int ring = 14;
        int stations = 16 * Tube.StationsPerSeg + Tube.StationsPerSeg + 1;   // s from -0.5 to 15.5
        var t = new Tube { Stations = stations, PerRing = ring };
        var rest = new List<Vector3>(); var b0 = new List<int>(); var w1 = new List<float>();
        var tan = new Vector3[16]; TentacleBoneSolver.Tangents(c.Pos, tan);
        Vector3 up = Vector3.Normalize(Vector3.Cross(tan[0], MathF.Abs(tan[0].Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        for (int st = 0; st < stations; st++)
        {
            float s = t.StationS(st);
            float sc = Math.Clamp(s, 0f, 15f);
            int i0 = Math.Min(14, (int)MathF.Floor(sc)); float f = sc - i0;
            Vector3 center = Vector3.Lerp(c.Pos[i0], c.Pos[i0 + 1], f);
            if (s < 0) center = c.Pos[0] + tan[0] * (s * Vector3.Distance(c.Pos[0], c.Pos[1]));
            if (s > 15) center = c.Pos[15] + tan[15] * ((s - 15) * Vector3.Distance(c.Pos[14], c.Pos[15]));
            Vector3 T_ = Vector3.Normalize(Vector3.Lerp(tan[i0], tan[i0 + 1], f));
            up = Vector3.Normalize(up - T_ * Vector3.Dot(up, T_));    // parallel-ish transport: re-orthogonalise
            Vector3 side = Vector3.Cross(T_, up);
            for (int k = 0; k < ring; k++)
            {
                float a = k * MathF.Tau / ring;
                rest.Add(center + (up * MathF.Cos(a) + side * MathF.Sin(a)) * radius);
                b0.Add(i0); w1.Add(s < 0 ? 0f : s > 15 ? 1f : f);   // s>15 -> bone 14 weight 0, bone 15 weight 1 (i0=14,f=1)
            }
        }
        t.Rest = rest.ToArray(); t.B0 = b0.ToArray(); t.W1 = w1.ToArray();
        return t;
    }

    /// Linear-blend skinning exactly as the game does it: new bone transform times the inverse of the rest one.
    internal static Vector3[] Skin(Tube t, Chain c, ReadOnlySpan<Vector3> np, ReadOnlySpan<Quaternion> nq, ReadOnlySpan<Vector3> ns)
    {
        var o = new Vector3[t.Rest.Length];
        for (int v = 0; v < o.Length; v++)
        {
            Vector3 acc = default;
            for (int k = 0; k < 2; k++)
            {
                int b = t.B0[v] + k; float w = k == 0 ? 1f - t.W1[v] : t.W1[v];
                if (w <= 0f) continue;
                Vector3 local = Vector3.Transform(t.Rest[v] - c.Pos[b], Quaternion.Inverse(c.Rot[b]));
                local = new Vector3(local.X / c.Scale[b].X, local.Y / c.Scale[b].Y, local.Z / c.Scale[b].Z);
                Vector3 scaled = new(local.X * ns[b].X, local.Y * ns[b].Y, local.Z * ns[b].Z);
                acc += w * (np[b] + Vector3.Transform(scaled, nq[b]));
            }
            o[v] = acc;
        }
        return o;
    }

    static void Skinning()
    {
        T.Section("E. Skinning a synthetic tube with the solver's output (what the game's renderer does with the bones)");
        const float R0 = 0.03f, L = 1.5f;
        var solver = new TentacleBoneSolver();
        string[] shapes = { "straight", "arc90", "s-curve", "helix" };
        float worstRadius = 0, bestRadius = 9;
        int cases = 0;
        var worstByShape = new Dictionary<string, float>(); var predByShape = new Dictionary<string, float>();
        foreach (var c in Conventions_())
        {
            solver.SetRest(c.Pos, c.Rot, c.Scale);
            var tube = BuildTube(c, R0);
            foreach (var shape in shapes)
            {
                var center = Centerline(shape, L, c.Pos[0], new Vector3(0.3f, 0.8f, 0.5f));
                var rad = Taper();
                var np = new Vector3[16]; var nq = new Quaternion[16]; var ns = new Vector3[16];
                solver.Solve(center, rad, 0f, default, np, nq, ns);
                var skinned = Skin(tube, c, np, nq, ns);
                cases++;
                // per ring: centroid vs the target centerline, radius vs the taper
                for (int st = 6; st < tube.Stations - 6; st++)   // only the span between the first and last bone
                {
                    float s = tube.StationS(st); if (s < 0.5f || s > 14.5f) continue;
                    Vector3 cen = default; for (int k = 0; k < tube.PerRing; k++) cen += skinned[st * tube.PerRing + k];
                    cen /= tube.PerRing;
                    int i0 = (int)MathF.Floor(s); float f = s - i0;
                    Vector3 want = CenterAt(shape, L, c.Pos[0], new Vector3(0.3f, 0.8f, 0.5f), s / 15f);   // the smooth curve, not the chord
                    float dev = Vector3.Distance(cen, want) / L;
                    worstByShape[shape] = MathF.Max(worstByShape.GetValueOrDefault(shape), dev);
                    // for reference: how far the chord between bone positions is from the same curve
                    float chordDev = Vector3.Distance(Vector3.Lerp(center[i0], center[i0 + 1], f), want) / L;
                    predByShape[shape] = MathF.Max(predByShape.GetValueOrDefault(shape), chordDev);

                    Vector3 tg = Vector3.Normalize(center[i0 + 1] - center[i0]);
                    float rr = 0; for (int k = 0; k < tube.PerRing; k++) { Vector3 d = skinned[st * tube.PerRing + k] - cen; rr += (d - tg * Vector3.Dot(d, tg)).Length(); }
                    rr /= tube.PerRing;
                    float ratio = rr / (R0 * Lerp(rad[i0], rad[i0 + 1], f));
                    worstRadius = MathF.Max(worstRadius, ratio); bestRadius = MathF.Min(bestRadius, ratio);
                }
            }
        }
        foreach (var shape in shapes)
            T.Info($"ring-centre error vs the smooth curve, {shape}", $"skinned mesh {worstByShape[shape] * 100:F2}% of length; a straight chord between the bone positions would be {predByShape[shape] * 100:F2}%");
        // Visual criterion, stated up front: the rendered centre may be displaced by less than half the tube's own radius.
        float halfRadius = 0.5f * R0 / L;
        T.Check($"straight / arc / S targets: ring centres within half a tube radius ({halfRadius * 100:F1}% of length) of the smooth curve, incl. curved rests",
            worstByShape["straight"] < halfRadius && worstByShape["arc90"] < halfRadius && worstByShape["s-curve"] < halfRadius,
            $"straight {worstByShape["straight"] * 100:F2}%, arc {worstByShape["arc90"] * 100:F2}%, S {worstByShape["s-curve"] * 100:F2}%");
        T.Check("the 1.5-turn helix (far tighter than the rig makes) is also within half a tube radius", worstByShape["helix"] < halfRadius, $"{worstByShape["helix"] * 100:F2}%");
        T.Check("skinned cross-section follows the taper (no collapse, no bulge)", bestRadius > 0.85f && worstRadius < 1.15f, $"radius ratio {bestRadius:F3} .. {worstRadius:F3}");

        // End to end: the tube skinned with poses the rig actually produces (the real use), against the rig's own smooth curve.
        {
            float minRatio = 9f, maxRatio = 0f, worstCtr = 0f, worstChord = 0f, worstExtra = 0f, turnAtWorst = 0f, worstSoft = 0f, worstSharp = 0f, maxNodeTurnSeen = 0f; int poses = 0; string worstChain = ""; string worstWhere = ""; var errByBone = new float[16];
            var rigPts = new Vector3[16]; var dense = new Vector3[64];
            foreach (var chain in new[] { Conventions_()[0], Conventions_()[2], Conventions_()[4] })
            {
                solver.SetRest(chain.Pos, chain.Rot, chain.Scale);
                var tube = BuildTube(chain, R0);
                for (int seed = 1; seed <= 4; seed++)
                {
                    var rig = new TentacleRig3D { Length = L, FloorY = 0f, AllowGrip = true };
                    rig.Restart(seed, new Vector3(0, 0, 0), Vector3.UnitZ, 0f);
                    for (int f = 1; f <= 60 * 30; f++)
                    {
                        rig.Step(1f / 60f, f / 60f, Vector3.Zero, Vector3.UnitZ);
                        if (f % 20 != 0 || rig.Reveal < 0.99f) continue;
                        rig.SampleEven(rigPts, 1f); rig.SampleDense(dense);
                        float nodeTurn = 0f;   // the strand's own sharpest turn between neighbouring links, before any sampling
                        for (int n = 1; n < TentacleRig3D.Nodes - 1; n++)
                        {
                            Vector3 la = Vector3.Normalize(rig.Strand.Pos[n] - rig.Strand.Pos[n - 1]), lb = Vector3.Normalize(rig.Strand.Pos[n + 1] - rig.Strand.Pos[n]);
                            nodeTurn = MathF.Max(nodeTurn, MathF.Acos(Math.Clamp(Vector3.Dot(la, lb), -1f, 1f)));
                        }
                        maxNodeTurnSeen = MathF.Max(maxNodeTurnSeen, nodeTurn);
                        var rad = Taper();
                        var np = new Vector3[16]; var nq = new Quaternion[16]; var ns = new Vector3[16];
                        solver.Solve(rigPts, rad, 0f, default, np, nq, ns);
                        var sk = Skin(tube, chain, np, nq, ns);
                        poses++;
                        for (int st = 0; st < tube.Stations; st++)
                        {
                            float sPos = tube.StationS(st); if (sPos < 0.5f || sPos > 14.5f) continue;
                            Vector3 cen = default; for (int k = 0; k < tube.PerRing; k++) cen += sk[st * tube.PerRing + k]; cen /= tube.PerRing;
                            float nearest = float.MaxValue; for (int d = 0; d < 63; d++) nearest = MathF.Min(nearest, DistToSegment(cen, dense[d], dense[d + 1]));
                            int ci = (int)MathF.Floor(sPos); float cf = sPos - ci;
                            Vector3 onChord = Vector3.Lerp(rigPts[ci], rigPts[ci + 1], cf);
                            float chordNearest = float.MaxValue; for (int d = 0; d < 63; d++) chordNearest = MathF.Min(chordNearest, DistToSegment(onChord, dense[d], dense[d + 1]));
                            worstChord = MathF.Max(worstChord, chordNearest / L);
                            errByBone[ci] = MathF.Max(errByBone[ci], nearest / L);
                            if (nodeTurn > 0.45f) worstSharp = MathF.Max(worstSharp, nearest / L); else worstSoft = MathF.Max(worstSoft, nearest / L);
                            // skinning's own contribution: how far it is from the chord, beyond what the chord already is from the curve
                            worstExtra = MathF.Max(worstExtra, MathF.Max(0f, nearest - chordNearest) / L);
                            if (nearest / L > worstCtr)
                            {
                                worstCtr = nearest / L; worstChain = chain.Name;
                                worstWhere = $"bone {ci}+{cf:F2}, seed {seed}, f={f}, segment {Vector3.Distance(rigPts[ci], rigPts[ci + 1]):F3} (rest spacing {Vector3.Distance(chain.Pos[ci], chain.Pos[ci + 1]):F3}), chord err {chordNearest / L * 100:F2}%";
                                Vector3 ta = Vector3.Normalize(rigPts[Math.Max(0, ci - 1)] - rigPts[ci]), tb = Vector3.Normalize(rigPts[Math.Min(15, ci + 2)] - rigPts[ci + 1]);
                                turnAtWorst = MathF.Acos(Math.Clamp(Vector3.Dot(-ta, tb), -1f, 1f));
                            }
                            int i0 = (int)MathF.Floor(sPos); float fr = sPos - i0;
                            Vector3 tg = Vector3.Normalize(rigPts[i0 + 1] - rigPts[i0]);
                            float rr = 0; for (int k = 0; k < tube.PerRing; k++) { Vector3 dd = sk[st * tube.PerRing + k] - cen; rr += (dd - tg * Vector3.Dot(dd, tg)).Length(); }
                            float ratio = rr / tube.PerRing / (R0 * Lerp(rad[i0], rad[i0 + 1], fr));
                            minRatio = MathF.Min(minRatio, ratio); maxRatio = MathF.Max(maxRatio, ratio);
                        }
                    }
                }
            }
            T.Info("  worst ring", worstWhere);
            T.Info("  worst error by bone", string.Join(" ", Array.ConvertAll(errByBone, e => (e * 100).ToString("F1"))));
            T.Info("rig poses, skinned", $"{poses} poses x 3 rest conventions: ring centre within {worstCtr * 100:F2}% of length of the rig's curve; cross-section {minRatio:F2}x .. {maxRatio:F2}x of intended");
            T.Info("  where the error comes from", $"a straight chord between the same 16 bone positions is already {worstChord * 100:F2}% off the curve; skinning's own extra beyond the chord: {worstExtra * 100:F2}%; worst ring on '{worstChain}', bend of {Deg(turnAtWorst):F0} deg across the 3 bones around it");
            T.Info("  error vs the strand's own sharpest node-to-node turn", $"frames whose strand turns < 26 deg per node: worst ring-centre error {worstSoft * 100:F2}%; frames with a turn of 26 deg or more: {worstSharp * 100:F2}% (sharpest seen {Deg(maxNodeTurnSeen):F0} deg)");
            // Where the strand turns sharply inside one 16-bone segment, a chain cannot follow it: that is the chain's resolution, not the solver.
            // So two bars: gentle poses within half a tube radius, and everything within one tube radius.
            T.Check("rig poses with no sharp node turn: ring centres within half a tube radius of the rig's curve", worstSoft < halfRadius, $"{worstSoft * 100:F2}% vs limit {halfRadius * 100:F1}%");
            T.Check("all rig poses: ring centres within one tube radius of the rig's curve", worstCtr < 2f * halfRadius, $"{worstCtr * 100:F2}% vs limit {2f * halfRadius * 100:F1}%");
            T.Check("rig poses: no ring pinched below 70% or swollen past 130% of the intended cross-section", minRatio > 0.70f && maxRatio < 1.30f, $"{minRatio:F2} .. {maxRatio:F2}");
        }

        // the tip curl is a harder case for any 16-bone chain: report it, do not hide it
        {
            var c = Conventions_()[0]; solver.SetRest(c.Pos, c.Rot, c.Scale);
            var tube = BuildTube(c, R0);
            var center = Centerline("tip curl", L, c.Pos[0], Vector3.UnitX);
            var rad = Taper(); var np = new Vector3[16]; var nq = new Quaternion[16]; var ns = new Vector3[16];
            solver.Solve(center, rad, 0f, default, np, nq, ns);
            var sk = Skin(tube, c, np, nq, ns);
            float lo = 9f;
            for (int st = 0; st < tube.Stations; st++)
            {
                float s = tube.StationS(st); if (s < 11f || s > 14.5f) continue;
                Vector3 cen = default; for (int k = 0; k < tube.PerRing; k++) cen += sk[st * tube.PerRing + k]; cen /= tube.PerRing;
                int i0 = (int)MathF.Floor(s); float f = s - i0;
                Vector3 tg = Vector3.Normalize(center[Math.Min(15, i0 + 1)] - center[i0]);
                float rr = 0; for (int k = 0; k < tube.PerRing; k++) { Vector3 d = sk[st * tube.PerRing + k] - cen; rr += (d - tg * Vector3.Dot(d, tg)).Length(); }
                lo = MathF.Min(lo, rr / tube.PerRing / (R0 * Lerp(rad[i0], rad[Math.Min(15, i0 + 1)], f)));
            }
            T.Info("300-degree tip curl on 16 bones", $"thinnest cross-section {lo:F2} x expected (linear-blend skinning pinches tight curls; the rig curls ~110 degrees)");
        }

        // twist: the solver against the PoC's per-bone FromTo(restAxis, tangent) * restRot, on a straight rest chain
        T.Section("F. Twist about the bones' own axis (spurious roll between neighbouring bones)");
        {
            var c = Conventions_()[0]; solver.SetRest(c.Pos, c.Rot, c.Scale);
            foreach (var shape in new[] { "arc90", "s-curve", "helix", "tip curl" })
            {
                var center = Centerline(shape, L, c.Pos[0], new Vector3(0.3f, 0.8f, 0.5f));
                var rad = Taper(); var np = new Vector3[16]; var nq = new Quaternion[16]; var ns = new Vector3[16];
                solver.Solve(center, rad, 0f, default, np, nq, ns);
                var nt = new Vector3[16]; TentacleBoneSolver.Tangents(center, nt);
                Vector3 restAxis = Vector3.Normalize(c.Pos[15] - c.Pos[0]);
                var poc = new Quaternion[16];
                for (int i = 0; i < 16; i++)
                    poc[i] = Quaternion.Normalize(TentacleBoneSolver.Swing(restAxis, nt[i]) * c.Rot[i]);

                float mine = TotalTwist(nq, nt, c.Rot, solver), theirs = TotalTwist(poc, nt, c.Rot, solver);
                float mineMax = MaxStepTwist(nq, nt, c.Rot, solver), theirsMax = MaxStepTwist(poc, nt, c.Rot, solver);
                T.Info($"{shape,-9}", $"net twist, root to tip: solver {Deg(mine):F2} deg vs PoC method {Deg(theirs):F2} deg; worst neighbour step {Deg(mineMax):F2} vs {Deg(theirsMax):F2} deg");
                T.Check($"solver adds no twist along a {shape} chain", MathF.Abs(mine) < 0.01f);
            }
        }
    }

    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    internal static float DistToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a; float t = Math.Clamp(Vector3.Dot(p - a, ab) / MathF.Max(1e-10f, ab.LengthSquared()), 0f, 1f);
        return Vector3.Distance(p, a + ab * t);
    }

    /// Roll of a bone's cross-section axis about its own tangent, relative to the previous bone's after parallel transport.
    static float StepTwist(Quaternion qPrev, Quaternion qCur, Vector3 tPrev, Vector3 tCur, Quaternion rest, TentacleBoneSolver s, int i)
    {
        int al = s.AlongAxes[i];
        Vector3 cross = al == 0 ? Vector3.UnitY : Vector3.UnitX;   // any local axis that is not the along axis
        Vector3 uPrev = Vector3.Transform(cross, qPrev), uCur = Vector3.Transform(cross, qCur);
        Vector3 carried = Vector3.Transform(uPrev, TentacleBoneSolver.Swing(tPrev, tCur));
        carried -= tCur * Vector3.Dot(carried, tCur); uCur -= tCur * Vector3.Dot(uCur, tCur);
        carried = Vector3.Normalize(carried); uCur = Vector3.Normalize(uCur);
        float cos = Math.Clamp(Vector3.Dot(carried, uCur), -1f, 1f);
        float sign = Vector3.Dot(Vector3.Cross(carried, uCur), tCur) >= 0 ? 1f : -1f;
        return sign * MathF.Acos(cos);
    }

    static float TotalTwist(Quaternion[] q, Vector3[] t, Quaternion[] rest, TentacleBoneSolver s)
    {
        float sum = 0f; for (int i = 1; i < 16; i++) sum += StepTwist(q[i - 1], q[i], t[i - 1], t[i], rest[i], s, i); return sum;
    }
    static float MaxStepTwist(Quaternion[] q, Vector3[] t, Quaternion[] rest, TentacleBoneSolver s)
    {
        float m = 0f; for (int i = 1; i < 16; i++) m = MathF.Max(m, MathF.Abs(StepTwist(q[i - 1], q[i], t[i - 1], t[i], rest[i], s, i))); return m;
    }
}
