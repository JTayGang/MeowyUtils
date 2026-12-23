using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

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
    static float MaxLinkError(VerletStrand3 s)
    {
        float rest = s.Length / (s.Count - 1), worst = 0f;
        for (int i = 1; i < s.Count; i++) worst = MathF.Max(worst, MathF.Abs(Vector3.Distance(s.Pos[i], s.Pos[i - 1]) - rest) / rest);
        return worst;
    }

    static void Strand()
    {
        T.Section("Shared VerletStrand3 simulation");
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

    public static void Run() => Strand();
}
