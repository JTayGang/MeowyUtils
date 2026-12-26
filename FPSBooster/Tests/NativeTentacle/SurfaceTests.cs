using System.Numerics;
using System.Text;
using System.Text.Json;
using FPSBooster;

namespace NativeTentacleTests;

/// Skin against the floor, hands, tail, model files and pose sharing.
static class SurfaceTests
{
    const float Rad = MathF.PI / 180f;
    static readonly int[] Four = { 0, 1, 2, 3 };
    static readonly GroundShape[] Shapes = Enum.GetValues<GroundShape>().Where(s => s != GroundShape.Auto).ToArray();

    public static void Run()
    {
        Floor();
        Heels();
        Measured();
        Hands();
        Tail();
        ModelFiles();
        Sharing();
        Arms();
    }

    static PipelineSim Pinned(int seed, GroundShape shape, float scale = 1f)
    {
        var sim = new PipelineSim(0.3f * seed, new Vector3(100f, 12f, -40f), scale, extremities: true);
        var c = sim.Controller.Config;
        c.Style = HoldStyle.PinToGround; c.PoseSeed = seed; c.GroundShape = shape; c.PoseVariety = 0.85f;
        sim.Run(0.4f);
        foreach (int i in Four) sim.Holding[i] = true;
        return sim;
    }

    static TentacleModelPose Bind(PipelineSim sim) => sim.Body.Pose;

    static void Floor()
    {
        foreach (GroundShape shape in Shapes)
        {
            float before = 9f, after = 9f, planted = 0f, lift = 0f, jump = 0f;
            foreach (int seed in new[] { 1, 2, 3, 5, 8, 13 })
            {
                float scale = seed % 3 == 0 ? 0.7f : seed % 3 == 1 ? 1f : 1.3f;
                PipelineSim sim = Pinned(seed, shape, scale);
                SkinShape skin = SkinShape.Rounded(Bind(sim), sim.Body.Find);
                var contact = new SkinContact(Bind(sim), sim.Body.Find);
                TentacleModelPose? last = null, lastRaw = null;
                for (int f = 0; f < 720; f++)
                {
                    sim.Step();
                    TentacleModelPose pose = sim.Work.Clone();
                    contact.Resolve(pose, skin, 0f, sim.Controller.BlendWeight * TentaclePoseMath.SmoothStep(0f, 0.5f, sim.Controller.Lift));
                    if (f > 420)
                    {
                        before = MathF.Min(before, contact.LowestPoint(sim.Work, skin) / scale);
                        after = MathF.Min(after, contact.LowestPoint(pose, skin) / scale);
                        lift = MathF.Max(lift, contact.LastLift / scale);
                        foreach (string bone in new[] { "j_te_l", "j_te_r", "j_asi_d_l", "j_asi_d_r" })
                        {
                            Vector3 moved = pose.Position[sim.Body.Find(bone)] - sim.Work.Position[sim.Body.Find(bone)];
                            planted = MathF.Max(planted, new Vector2(moved.X, moved.Z).Length() / scale);
                        }
                    }
                    // A pop is the correction moving a joint much further in a frame than the body itself did.
                    if (last != null)
                        foreach (int b in sim.Body.Rig.Bone)
                            jump = MathF.Max(jump, (Vector3.Distance(last.Position[b], pose.Position[b]) - Vector3.Distance(lastRaw!.Position[b], sim.Work.Position[b])) / scale);
                    last = pose;
                    lastRaw = sim.Work.Clone();
                }
            }
            T.Check($"{shape}: no skin below the floor, hands and feet stay where they were planted", after > -0.006f && planted < 0.05f && lift < 0.3f && jump < 0.06f,
                $"lowest {before * 100:F1} → {after * 100:F1} cm, hands/feet slid ≤{planted * 100:F1} cm, body raised ≤{lift * 100:F1} cm, extra jump ≤{jump * 100:F1} cm/frame");
        }

        PipelineSim still = Pinned(1, GroundShape.Flat);
        still.Run(6f);
        var none = new SkinContact(Bind(still), still.Body.Find);
        TentacleModelPose untouched = still.Work.Clone();
        none.Resolve(untouched, SkinShape.Rounded(Bind(still), still.Body.Find), 0f, 0f);
        T.Check("skin contact at weight 0 changes nothing", Enumerable.Range(0, untouched.Count).All(i => untouched.Position[i] == still.Work.Position[i]));
    }

    /// The model drawn above the game's position, as SimpleHeels draws it for heeled shoes: everything must still come down
    /// to the real ground.
    static void Heels()
    {
        T.Check("the ground is the character's height, not the model origin, unless they are implausibly far apart",
            TentacleMath.GroundHeight(10.1f, 10f) == 10f && TentacleMath.GroundHeight(9.9f, 10f) == 10f && TentacleMath.GroundHeight(12f, 10f) == 12f);

        foreach (GroundShape shape in Shapes)
        {
            float hover = 0f, sunk = 0f, ends = 0f;
            foreach (float offset in new[] { -0.05f, 0f, 0.12f })
            foreach (int seed in new[] { 1, 2, 3, 5, 8, 13 })
            {
                var sim = new PipelineSim(0.3f * seed, new Vector3(100f, 12f, -40f), extremities: true) { DrawOffset = offset };
                var c = sim.Controller.Config;
                c.Style = HoldStyle.PinToGround; c.PoseSeed = seed; c.GroundShape = shape; c.PoseVariety = 0.85f;
                sim.Settings.Struggle = 0f;
                sim.Run(0.4f);
                foreach (int i in Four) sim.Holding[i] = true;
                sim.Run(10f);
                SkinShape skin = SkinShape.Rounded(Bind(sim), sim.Body.Find);
                var contact = new SkinContact(Bind(sim), sim.Body.Find);
                float floor = -offset; // the real ground in model space
                TentacleModelPose pose = sim.Work.Clone();
                new HandPose(Bind(sim), sim.Body.Find).Apply(pose, floor, 1f, true);
                int tied = (sim.Controller.Holds[0].TiedToBack ? 1 : 0) | (sim.Controller.Holds[1].TiedToBack ? 2 : 0);
                contact.Resolve(pose, skin, floor, 1f, settle: true, tied);

                float lowest = contact.LowestPoint(pose, skin) - floor;
                hover = MathF.Max(hover, lowest);
                sunk = MathF.Max(sunk, -lowest);
                // A hand that is on the floor touches it.
                for (int i = 0; i < 2; i++)
                {
                    string s = i == 0 ? "_l" : "_r";
                    int wrist = sim.Body.Find("j_te" + s);
                    if ((tied & (1 << i)) != 0 || pose.Position[wrist].Y - floor > 0.12f) continue;
                    float low = sim.Body.Names.Values.Where(b => pose.IsDescendant(wrist, b)).Min(b => skin.Lowest(pose, b, out _)) - floor;
                    ends = MathF.Max(ends, low);
                }
            }
            T.Check($"{shape} drawn with heels, sunk or level: rests on the real ground", hover < 0.008f && sunk < 0.006f && ends < 0.015f,
                $"lowest point ≤{hover * 100:F1} cm above, ≤{sunk * 100:F1} cm below; hands on the floor ≤{ends * 100:F1} cm off");
        }
    }

    static void Measured()
    {
        var body = SyntheticHumanoid.Create(extremities: true);
        TentacleModelPose bind = body.Pose;
        SkinShape rounded = SkinShape.Rounded(bind, body.Find);
        int head = body.Find("j_kao"), shin = body.Find("j_asi_c_l");
        var vertices = new List<SkinVertex>();
        var rng = new Random(4);
        for (int i = 0; i < 500; i++)
            vertices.Add(new SkinVertex(head, bind.Position[head] + new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble(), (float)rng.NextDouble() - 0.5f) * 0.2f));
        vertices.Add(new SkinVertex(head, bind.Position[head] + new Vector3(0f, 0f, 0.13f)));  // the tip of a nose
        vertices.Add(new SkinVertex(head, bind.Position[head] + new Vector3(0f, 0f, 3f)));     // nonsense
        for (int i = 0; i < 5; i++) vertices.Add(new SkinVertex(shin, bind.Position[shin]));   // too few to trust

        SkinShape measured = SkinShape.Measured(rounded, bind, vertices, _ => 0.3f);
        Vector3[] points = measured.Points[head]!;
        float farthest = points.Max(p => p.Length()), nose = points.Max(p => Vector3.Transform(p, bind.Rotation[head]).Z);
        T.Check("measured skin keeps the outermost vertices of a bone and drops the impossible", measured.MeasuredBones == 1 && points.Length <= 26
            && MathF.Abs(nose - 0.13f) < 1e-4f && farthest < 0.3f, $"{points.Length} points, reaches {nose * 100:F1} cm forward, farthest {farthest * 100:F1} cm");
        T.Check("a bone without enough vertices keeps its rounded shape", ReferenceEquals(measured.Points[shin], rounded.Points[shin]));
    }

    static void Hands()
    {
        var body = SyntheticHumanoid.Create(extremities: true);
        var hands = new HandPose(body.Pose, body.Find);
        T.Check("hand posing finds both hands", hands.Ready);
        foreach (bool palmsDown in new[] { true, false })
        foreach (string s in new[] { "l", "r" })
        {
            // The arm out to the side just above the floor, fingers curled, palm turned part way.
            TentacleModelPose pose = body.Pose.Clone();
            int shoulder = body.Find("j_ude_a_" + s), hand = body.Find("j_te_" + s);
            float side = s == "l" ? 1f : -1f;
            pose.RotateSubtree(shoulder, pose.Position[shoulder], Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * 90f * Rad));
            pose.RotateSubtree(shoulder, pose.Position[shoulder], Quaternion.CreateFromAxisAngle(Vector3.UnitX, (palmsDown ? 40f : 200f) * Rad));
            pose.TranslateSubtree(0, new Vector3(0f, 0.06f - pose.Position[hand].Y, 0f));
            foreach (string finger in new[] { "j_hito", "j_naka", "j_kusu", "j_ko" })
            {
                int b = body.Find($"{finger}_b_{s}");
                pose.RotateSubtree(b, pose.Position[b], Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1.0f));
            }

            Vector3 wrist = pose.Position[hand];
            TentacleModelPose flat = pose.Clone();
            hands.Apply(flat, 0f, 1f, palmsDown);
            Vector3 At(string bone) => flat.Position[body.Find($"{bone}_{s}")];
            Vector3 along = At("j_naka_a") - At("j_te"), across = At("j_hito_a") - At("j_ko_a");
            Vector3 palm = Vector3.Normalize(s == "l" ? Vector3.Cross(along, across) : Vector3.Cross(across, along));
            float level = MathF.Abs(palm.Y);
            float fan = TentaclePoseMath.ProjectOnPlane(At("j_hito_b") - At("j_hito_a"), Vector3.UnitY) is var i
                && TentaclePoseMath.ProjectOnPlane(At("j_ko_b") - At("j_ko_a"), Vector3.UnitY) is var k
                ? MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(i), Vector3.Normalize(k)), -1f, 1f)) / Rad : 0f;
            float curl = 0f;
            foreach (string finger in new[] { "j_hito", "j_naka", "j_kusu", "j_ko" })
            {
                int a = body.Find($"{finger}_a_{s}"), b = body.Find($"{finger}_b_{s}");
                curl = MathF.Max(curl, TentaclePoseMath.AngleBetween(Quaternion.Conjugate(body.Pose.Rotation[a]) * body.Pose.Rotation[b], Quaternion.Conjugate(flat.Rotation[a]) * flat.Rotation[b]) / Rad);
            }
            T.Check($"{(s == "l" ? "left" : "right")} hand on the ground, palm {(palmsDown ? "down" : "up")}: level, fingers straight and spread, wrist unmoved",
                level > 0.97f && (palmsDown ? palm.Y < 0f : palm.Y > 0f) && fan is > 25f and < 50f && curl < 1f && Vector3.Distance(wrist, At("j_te")) < 1e-4f,
                $"palm up-component {palm.Y:F2}, index-to-little {fan:F0}°, curl {curl:F1}°");

            TentacleModelPose high = body.Pose.Clone();
            hands.Apply(high, 0f, 1f, palmsDown);
            T.Check("a hand well off the ground is left alone", Enumerable.Range(0, high.Count).All(n => high.Rotation[n] == body.Pose.Rotation[n]));
        }
    }

    static void Tail()
    {
        var body = SyntheticHumanoid.Create(extremities: true);
        TailSim? sim = TailSim.Find(body.Pose, body.Find);
        T.Check("the tail chain is found", sim != null);
        if (sim == null) return;
        var settings = new TailSettings();
        int tip = body.Find("n_sippo_e"), root = body.Find("n_sippo_a");
        Vector3 offset = Vector3.Zero;
        Vector3 World(Vector3 m) => m + offset;
        Vector3 Model(Vector3 w) => w - offset;
        TentacleModelPose Frame(float floor = 0f, float dt = 1f / 60f)
        {
            TentacleModelPose pose = body.Pose.Clone();
            sim.Step(pose, World, Model, floor, dt, settings);
            return pose;
        }

        TentacleModelPose rest = body.Pose;
        for (int f = 0; f < 240; f++) rest = Frame();
        float sag = body.Pose.Position[tip].Y - rest.Position[tip].Y;
        float length = 0f, stretched = 0f;
        for (char c = 'a'; c < 'e'; c++)
        {
            int a = body.Find("n_sippo_" + c), b = body.Find("n_sippo_" + (char)(c + 1));
            stretched = MathF.Max(stretched, MathF.Abs(Vector3.Distance(rest.Position[a], rest.Position[b]) - Vector3.Distance(body.Pose.Position[a], body.Pose.Position[b])));
        }
        T.Check("a still tail hangs close to its animation, a little low, without stretching", sag is > 0f and < 0.12f && stretched < 1e-4f, $"tip {sag * 100:F1} cm low");

        // Walk forward: the tip trails where it hung at rest, then comes back.
        float settled = rest.Position[tip].Z, trail = 0f;
        for (int f = 0; f < 60; f++) { offset.Z += 3f / 60f; rest = Frame(); trail = MathF.Max(trail, settled - rest.Position[tip].Z); }
        for (int f = 0; f < 240; f++) rest = Frame();
        float back = MathF.Abs(settled - rest.Position[tip].Z);
        T.Check("the tail trails behind a walking character and settles when it stops", trail > 0.03f && back < 0.05f, $"trailed {trail * 100:F1} cm, then {back * 100:F1} cm");

        for (int f = 0; f < 240; f++) rest = Frame(floor: 0.62f);
        T.Check("the tail stays on top of the floor", rest.Position[tip].Y > 0.62f && rest.Position[root] == body.Pose.Position[root], $"tip at {rest.Position[tip].Y:F2}");

        offset.X += 50f;
        TentacleModelPose jumped = Frame();
        T.Check("a teleport does not fling the tail", Vector3.Distance(jumped.Position[tip], body.Pose.Position[tip]) < 1e-3f);

        float At(float fps)
        {
            sim.Reset(); offset = Vector3.Zero;
            TentacleModelPose p = Frame(dt: 1f / fps);
            for (int f = 0; f < (int)fps; f++) { offset.Z += 2f / fps; p = Frame(dt: 1f / fps); }
            return body.Pose.Position[tip].Z - p.Position[tip].Z;
        }
        float slow = At(30f), fast = At(144f);
        T.Check("the tail swings about the same at 30 and 144 frames a second", MathF.Abs(slow - fast) < 0.02f, $"{slow * 100:F1} vs {fast * 100:F1} cm");
    }

    // ------------------------------------------------------------ model and deformer files, written here to the same layout

    public static byte[] Model(uint version, string[] bones, (Vector3 P, byte[] Weights, byte[] Indices)[] vertices)
    {
        var strings = new MemoryStream();
        var offsets = new uint[bones.Length];
        for (int i = 0; i < bones.Length; i++) { offsets[i] = (uint)strings.Position; strings.Write(Encoding.UTF8.GetBytes(bones[i])); strings.WriteByte(0); }
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write(version); w.Write(0u); w.Write(0u); w.Write((ushort)1); w.Write((ushort)0);
        for (int i = 0; i < 12; i++) w.Write(0u);
        w.Write((byte)1); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0);
        // one declaration: position float3, weights 4 bytes, indices 4 bytes
        long declaration = file.Position;
        foreach (var (offset, type, usage) in new[] { ((byte)0, (byte)2, (byte)0), ((byte)12, (byte)8, (byte)1), ((byte)16, (byte)5, (byte)2) })
        { w.Write((byte)0); w.Write(offset); w.Write(type); w.Write(usage); w.Write(0u); }
        w.Write((byte)255);
        while (file.Position < declaration + 17 * 8) w.Write((byte)0);
        w.Write((ushort)bones.Length); w.Write((ushort)0); w.Write((uint)strings.Length); w.Write(strings.ToArray());
        w.Write(1f);
        foreach (int n in new[] { 1, 0, 0, 0, bones.Length, 1, 0, 0, 0 }) w.Write((ushort)n);
        w.Write((byte)1); w.Write((byte)0);
        w.Write((ushort)0); w.Write((byte)0); w.Write((byte)0);
        w.Write(new byte[56 - 28]);
        // three levels of detail; only the first matters
        w.Write((ushort)0); w.Write((ushort)1); w.Write(new byte[56]); w.Write(new byte[120]);
        w.Write((ushort)vertices.Length); w.Write((ushort)0); w.Write(0u); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); w.Write(0u);
        w.Write(0u); w.Write(0u); w.Write(0u); w.Write((byte)20); w.Write((byte)0); w.Write((byte)0); w.Write((byte)1);
        foreach (uint o in offsets) w.Write(o);
        if (version <= 0x01000005)
        {
            for (int i = 0; i < 64; i++) w.Write((ushort)(i < bones.Length ? i : 0));
            w.Write((byte)bones.Length); w.Write(new byte[3]);
        }
        else
        {
            w.Write((ushort)1); w.Write((ushort)bones.Length);       // one pair; its indices start one 4-byte step on
            for (int i = 0; i < bones.Length; i++) w.Write((ushort)i);
        }
        // what real files carry next: a submesh bone map, padding, then the bounding boxes
        w.Write(0u); w.Write((byte)0); w.Write(new byte[(4 + bones.Length) * 32]);
        uint data = (uint)file.Position;
        foreach (var v in vertices) { w.Write(v.P.X); w.Write(v.P.Y); w.Write(v.P.Z); w.Write(v.Weights); w.Write(v.Indices); }
        file.Position = 16; w.Write(data);
        return file.ToArray();
    }

    static byte[] Deformer()
    {
        // Two races: 0101, and 0201 below it, which moves bone "j_te_l" up by 0.1.
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write(2);
        int matrices = 4 + 2 * 12 + 2 * 8;
        w.Write((ushort)101); w.Write((short)0); w.Write(0); w.Write(1f);
        w.Write((ushort)201); w.Write((short)1); w.Write(matrices); w.Write(1f);
        foreach (var (parent, entry) in new[] { (-1, 0), (0, 1) }) { w.Write((short)parent); w.Write((short)-1); w.Write((short)-1); w.Write((short)entry); }
        w.Write(1);
        w.Write((ushort)(4 + 2 + 2 + 48)); w.Write((ushort)0);
        foreach (float f in new[] { 1f, 0, 0, 0, 0, 1, 0, 0.1f, 0, 0, 1, 0 }) w.Write(f);
        w.Write(Encoding.ASCII.GetBytes("j_te_l\0"));
        return file.ToArray();
    }

    static void ModelFiles()
    {
        string[] bones = { "j_kosi", "j_te_l" };
        var written = new[]
        {
            (new Vector3(0.1f, 1f, 0.2f), new byte[] { 200, 55, 0, 0 }, new byte[] { 1, 0, 0, 0 }),
            (new Vector3(-0.1f, 0.9f, 0f), new byte[] { 255, 0, 0, 0 }, new byte[] { 0, 0, 0, 0 }),
        };
        foreach (uint version in new uint[] { 0x01000005, 0x01000006 })
        {
            bool ok = TentacleModelFile.TryRead(Model(version, bones, written), 1000, out var read, out string why);
            T.Check($"model file version {version & 0xF}: positions and main bones are read", ok && read.Count == 2 && read[0].Bone == "j_te_l" && read[1].Bone == "j_kosi"
                && Vector3.Distance(read[0].Position, written[0].Item1) < 1e-5f && read[0].Weights.Length == 2, ok ? $"{read.Count} vertices" : why);
        }

        bool bad = TentacleModelFile.TryRead(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, 1000, out var nothing, out _);
        byte[] cut = Model(0x01000006, bones, written)[..200];
        T.Check("a damaged or cut-off model is refused, not guessed at", !bad && nothing.Count == 0 && !TentacleModelFile.TryRead(cut, 1000, out _, out _));

        TentacleModelFile.TryRead(Model(0x01000006, bones, written), 1000, out var vertices, out _);
        TentacleRaceDeformer? deformer = TentacleRaceDeformer.TryRead(Deformer());
        bool reshaped = deformer != null && deformer.TryReshape(vertices, 101, 201);
        float hand = vertices[0].Position.Y - written[0].Item1.Y, hips = vertices[1].Position.Y - written[1].Item1.Y;
        T.Check("a model made for another race is moved bone by bone to the wearer's", reshaped && MathF.Abs(hand - 0.1f * 200 / 255f) < 1e-3f && MathF.Abs(hips) < 1e-6f,
            $"hand vertex up {hand * 100:F2} cm, hip vertex {hips * 100:F2} cm");
    }

    // ------------------------------------------------------------ sharing

    /// What LivePose does with the data on the viewer's side.
    static void Receive(TentacleModelPose pose, IReadOnlyList<string?> names, string json)
    {
        using var document = JsonDocument.Parse(json);
        var entries = document.RootElement.GetProperty("CursedPose").EnumerateArray()
            .ToDictionary(e => e.GetProperty("BonePoseInfoId").GetProperty("BoneName").GetString()!, e => e.GetProperty("Stacks")[0].GetProperty("Transform"));
        float N(JsonElement e, string key) => e.GetProperty(key).GetSingle();
        for (int b = 0; b < pose.Count; b++)
        {
            if (names[b] is not { } name || !entries.TryGetValue(name, out JsonElement t)) continue;
            JsonElement p = t.GetProperty("Position"), r = t.GetProperty("Rotation");
            pose.TranslateSubtree(b, new Vector3(N(p, "X"), N(p, "Y"), N(p, "Z")));
            Quaternion now = pose.Rotation[b], next = now * new Quaternion(N(r, "X"), N(r, "Y"), N(r, "Z"), N(r, "W"));
            pose.RotateSubtree(b, pose.Position[b], Quaternion.Normalize(next * Quaternion.Conjugate(now)));
        }
    }

    static void Sharing()
    {
        float off = 0f, turned = 0f;
        int size = 0;
        foreach (GroundShape shape in Shapes)
        {
            PipelineSim sim = Pinned(3, shape);
            sim.Run(9f);
            var names = new string?[sim.Work.Count];
            foreach (var (name, index) in sim.Body.Names) names[index] = name;
            string? json = TentaclePoseEncoder.Encode(sim.Anim, sim.Work, names);
            if (json == null) { off = 9f; continue; }
            size = Math.Max(size, json.Length);
            TentacleModelPose viewer = sim.Anim.Clone();
            Receive(viewer, names, json);
            for (int b = 0; b < viewer.Count; b++)
            {
                off = MathF.Max(off, Vector3.Distance(viewer.Position[b], sim.Work.Position[b]));
                turned = MathF.Max(turned, TentaclePoseMath.AngleBetween(viewer.Rotation[b], sim.Work.Rotation[b]) / Rad);
            }
        }
        T.Check("a shared pose rebuilds on the viewer's side as LivePose applies it", off < 0.01f && turned < 0.8f, $"off by ≤{off * 100:F2} cm and {turned:F2}°, {size / 1024} KB before packing");

        var same = SyntheticHumanoid.Create();
        var all = new string?[same.Pose.Count];
        foreach (var (name, index) in same.Names) all[index] = name;
        T.Check("an unchanged pose shares nothing", TentaclePoseEncoder.Encode(same.Pose, same.Pose, all) == null);
    }

    static void Arms()
    {
        var seen = new HashSet<string>();
        bool hanging = false;
        for (int seed = 1; seed <= 60; seed++)
        {
            PipelineSim sim = Pinned(seed, GroundShape.HandsAndKnees);
            sim.Run(9f);
            int way = Math.Clamp((int)(sim.Controller.Pose.GroundStyle * 5f), 0, 4);
            int tied = (sim.Controller.Holds[0].TiedToBack ? 1 : 0) + (sim.Controller.Holds[1].TiedToBack ? 1 : 0);
            seen.Add($"{(CrawlStyle)way}:{tied}");
            for (int i = 0; i < 2; i++)
                if (!sim.Controller.Holds[i].TiedToBack && sim.Controller.Holds[i].Anchor.Y - sim.Player.Position.Y > 0.2f) hanging = true;
        }
        T.Check("hands and knees: a wrist is either on the floor or behind the back, never held in the air", !hanging
            && seen.Contains("BothArmsBehind:2") && seen.Contains("OneArmBehind:1") && seen.Contains("Tabletop:0"), string.Join(", ", seen.OrderBy(x => x)));

        var line = new[] { new Vector3(1f, 2f, 3f), new Vector3(1.2f, 2.3f, 3f), new Vector3(1.5f, 2.4f, 3f) };
        var buried = new Vector3[5];
        TentacleMath.Bury(line, 0.2f, buried);
        T.Check("a tentacle's root carries on under the ground", buried[0] == new Vector3(1f, 1.8f, 3f) && buried[2] == line[0] && buried[4] == line[2]);
    }
}
