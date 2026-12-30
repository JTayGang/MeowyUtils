namespace RealDebuffs.Effects.Framework.Anatomy;

/// A vertex of a worn model, on the character's own skeleton in its reference pose (model space).
public readonly record struct SkinVertex(int Bone, Vector3 Position);

/// Ground contact against the body's surface rather than its joints: a few outline points per bone, in that bone's own space,
/// measured from what the character wears where that can be read, otherwise rounded limbs worked out from the skeleton. After posing, anything that would be under the floor is brought up (SkinContact).
public sealed class SkinShape
{
    /// Points per bone index, in bone space; null for a bone with no skin of its own.
    public readonly Vector3[]?[] Points;

    public int MeasuredBones { get; private set; }

    SkinShape(int bones) => Points = new Vector3[]?[bones];

    public int PointCount
    {
        get
        {
            int n = 0;
            foreach (var p in Points) n += p?.Length ?? 0;
            return n;
        }
    }

    // ------------------------------------------------------------ rounded limbs from the skeleton alone

    /// bind: the reference pose in model space (+Y up, +Z forward). find: bone index by name, or -1.
    public static SkinShape Rounded(TentacleModelPose bind, Func<string, int> find)
    {
        var shape = new SkinShape(bind.Count);
        var raw = new List<Vector3>[bind.Count];
        int head = find("j_kao"), ankle = find("j_asi_d_l");
        float height = head >= 0 && ankle >= 0 ? bind.Position[head].Y - bind.Position[ankle].Y : 1.42f;
        float k = Math.Clamp(height / 1.42f, 0.4f, 1.8f);

        void Add(int bone, Vector3 world)
            => (raw[bone] ??= new List<Vector3>()).Add(Vector3.Transform(world - bind.Position[bone], Quaternion.Conjugate(bind.Rotation[bone])));

        // Rings round the stretch from one bone to another, carried by the first.
        void Limb(string from, string to, float startRadius, float endRadius, float beyond = 0f)
        {
            int a = find(from), b = find(to);
            if (a < 0 || b < 0) return;
            Vector3 start = bind.Position[a], end = bind.Position[b];
            end += TentaclePoseMath.NormalizeOr(end - start, Vector3.UnitY) * (beyond * k);
            Vector3 axis = TentaclePoseMath.NormalizeOr(end - start, Vector3.UnitY);
            Vector3 side = TentaclePoseMath.SafePerpendicular(axis), other = Vector3.Cross(axis, side);
            for (int step = 0; step <= 2; step++)
            {
                float t = step * 0.5f, radius = Lerp(startRadius, endRadius, t) * k;
                for (int i = 0; i < 8; i++)
                {
                    float angle = i * PI / 4f;
                    Add(a, Vector3.Lerp(start, end, t) + (side * Cos(angle) + other * Sin(angle)) * radius);
                }
            }
        }

        Limb("j_kosi", "j_sebo_a", 0.115f, 0.10f);
        Limb("j_sebo_a", "j_sebo_b", 0.10f, 0.11f);
        Limb("j_sebo_b", "j_sebo_c", 0.11f, 0.12f);
        Limb("j_sebo_c", "j_kubi", 0.125f, 0.07f);
        Limb("j_kubi", "j_kao", 0.05f, 0.05f);
        if (head >= 0)
        {
            // The head bone sits low in the skull: face and chin reach forward of it, the crown well above.
            foreach (var (x, y, z) in new[]
            {
                (0f, 0.05f, 0.11f), (0f, -0.01f, 0.095f), (0f, 0.11f, 0.095f), (0f, 0.17f, 0.02f), (0f, 0.10f, -0.10f), (0f, 0.02f, -0.075f),
                (0.085f, 0.06f, 0f), (-0.085f, 0.06f, 0f), (0.06f, 0.03f, 0.075f), (-0.06f, 0.03f, 0.075f), (0.065f, 0.14f, -0.03f), (-0.065f, 0.14f, -0.03f),
            })
                Add(head, bind.Position[head] + new Vector3(x, y, z) * k);
        }

        foreach (string s in new[] { "_l", "_r" })
        {
            Limb("j_ude_a" + s, "j_ude_b" + s, 0.052f, 0.042f);
            Limb("j_ude_b" + s, "j_te" + s, 0.042f, 0.027f);
            Limb("j_te" + s, "j_naka_a" + s, 0.022f, 0.018f);
            foreach (string finger in new[] { "j_hito", "j_naka", "j_kusu", "j_ko", "j_oya" })
            {
                Limb(finger + "_a" + s, finger + "_b" + s, 0.012f, 0.010f);
                // The last joint has no bone beyond it: carry on in the same direction.
                int a = find(finger + "_a" + s), b = find(finger + "_b" + s);
                if (a < 0 || b < 0) continue;
                Vector3 tip = bind.Position[b] + (bind.Position[b] - bind.Position[a]) * 0.8f;
                Vector3 axis = TentaclePoseMath.NormalizeOr(tip - bind.Position[b], Vector3.UnitY);
                Vector3 side = TentaclePoseMath.SafePerpendicular(axis), other = Vector3.Cross(axis, side);
                for (int i = 0; i < 4; i++)
                {
                    float angle = i * PI / 2f;
                    Add(b, tip + (side * Cos(angle) + other * Sin(angle)) * (0.009f * k));
                }
            }

            Limb("j_asi_a" + s, "j_asi_c" + s, 0.085f, 0.060f);
            Limb("j_asi_c" + s, "j_asi_d" + s, 0.058f, 0.038f);
            Limb("j_asi_d" + s, "j_asi_e" + s, 0.045f, 0.028f);
            int toe = find("j_asi_e" + s);
            if (toe >= 0)
                foreach (var (x, y, z) in new[] { (0f, -0.018f, 0.05f), (0f, 0.02f, 0.05f), (0.03f, 0f, 0.035f), (-0.03f, 0f, 0.035f), (0f, -0.022f, 0f) })
                    Add(toe, bind.Position[toe] + new Vector3(x, y, z) * k);
        }

        for (int b = 0; b < bind.Count; b++) shape.Points[b] = raw[b]?.ToArray();
        return shape;
    }

    // ------------------------------------------------------------ measured from the worn models

    static readonly Vector3[] Directions = BuildDirections();

    static Vector3[] BuildDirections()
    {
        var list = new List<Vector3>(26);
        for (int x = -1; x <= 1; x++)
        for (int y = -1; y <= 1; y++)
        for (int z = -1; z <= 1; z++)
            if (x != 0 || y != 0 || z != 0)
                list.Add(Vector3.Normalize(new Vector3(x, y, z)));
        return list.ToArray();
    }

    /// Replaces the rounded points of every bone that has enough believable vertices with the outermost of them.
    /// plausible: whether a vertex can really be that bone's skin; see Plausible.
    public static SkinShape Measured(SkinShape rounded, TentacleModelPose bind, IReadOnlyList<SkinVertex> vertices, Func<SkinVertex, bool> plausible)
    {
        var shape = new SkinShape(rounded.Points.Length);
        Array.Copy(rounded.Points, shape.Points, rounded.Points.Length);
        var perBone = new Dictionary<int, List<Vector3>>();
        foreach (SkinVertex v in vertices)
        {
            if ((uint)v.Bone >= (uint)bind.Count || !TentaclePoseMath.IsFinite(v.Position)) continue;
            if (!plausible(v)) continue;
            Vector3 offset = v.Position - bind.Position[v.Bone];
            if (!perBone.TryGetValue(v.Bone, out var list)) perBone[v.Bone] = list = new List<Vector3>();
            list.Add(offset);
        }

        foreach (var (bone, offsets) in perBone)
        {
            if (offsets.Count < 12) continue;
            var chosen = new HashSet<int>();
            foreach (Vector3 direction in Directions)
            {
                int best = 0;
                float far = float.MinValue;
                for (int i = 0; i < offsets.Count; i++)
                {
                    float d = Vector3.Dot(offsets[i], direction);
                    if (d > far) { far = d; best = i; }
                }
                chosen.Add(best);
            }
            Quaternion toBone = Quaternion.Conjugate(bind.Rotation[bone]);
            shape.Points[bone] = chosen.Select(i => Vector3.Transform(offsets[i], toBone)).ToArray();
            shape.MeasuredBones++;
        }
        return shape;
    }

    // How far skin can be from the stretch of a bone (to the named next one), in metres for a middling body. Generous for
    // real flesh, far short of what hangs off it.
    static readonly (string Bone, string? Next, float Reach)[] Thickness = BuildThickness();

    static (string, string?, float)[] BuildThickness()
    {
        var list = new List<(string, string?, float)>
        {
            ("j_kosi", "j_sebo_a", 0.22f), ("j_sebo_a", "j_sebo_b", 0.22f), ("j_sebo_b", "j_sebo_c", 0.22f), ("j_sebo_c", "j_kubi", 0.23f),
            ("j_kubi", "j_kao", 0.11f), ("j_kao", null, 0.20f),
        };
        foreach (string s in new[] { "_l", "_r" })
        {
            list.AddRange(new (string, string?, float)[]
            {
                ("j_mune" + s, null, 0.20f), ("j_sako" + s, "j_ude_a" + s, 0.18f), ("j_ude_a" + s, "j_ude_b" + s, 0.11f),
                ("j_ude_b" + s, "j_te" + s, 0.09f), ("j_te" + s, "j_naka_a" + s, 0.08f), ("j_asi_a" + s, "j_asi_c" + s, 0.18f),
                ("j_asi_b" + s, null, 0.13f), ("j_asi_c" + s, "j_asi_d" + s, 0.11f), ("j_asi_d" + s, "j_asi_e" + s, 0.16f), ("j_asi_e" + s, null, 0.11f),
            });
            foreach (string finger in new[] { "j_hito", "j_naka", "j_kusu", "j_ko", "j_oya" })
            {
                list.Add((finger + "_a" + s, finger + "_b" + s, 0.04f));
                list.Add((finger + "_b" + s, null, 0.05f));
            }
        }
        return list.ToArray();
    }

    /// A test for measured vertices: near enough to its bone to be body, not hair, a ribbon or a trailing coat. Bones not
    /// listed (mods' own) get a small reach. scale: the body's height against a middling one.
    public static Func<SkinVertex, bool> Plausible(TentacleModelPose bind, Func<string, int> find, float scale)
    {
        var known = new Dictionary<int, (int Next, float Reach)>();
        foreach (var (bone, next, reach) in Thickness)
            if (find(bone) is var index and >= 0 && index < bind.Count)
                known[index] = (next == null ? -1 : find(next), reach);

        return v =>
        {
            if ((uint)v.Bone >= (uint)bind.Count) return false;
            var (next, reach) = known.TryGetValue(v.Bone, out var found) ? found : (-1, 0.15f);
            Vector3 start = bind.Position[v.Bone], span = next >= 0 && next < bind.Count ? bind.Position[next] - start : Vector3.Zero;
            float t = span.LengthSquared() > 1e-8f ? Saturate(Vector3.Dot(v.Position - start, span) / span.LengthSquared()) : 0f;
            return Vector3.Distance(v.Position, start + span * t) <= reach * scale;
        };
    }

    /// The same from vertices as a model file has them, by bone name. Hair, skirts, capes and other loose cloth move on their own and must not hold
    /// anyone off the floor; the head keeps its rounded shape, since only a collar or a hood of what is measured hangs on it.
    public static SkinShape Worn(SkinShape rounded, TentacleModelPose bind, IReadOnlyList<ModelVertex> worn, Func<string, int> find)
    {
        int head = find("j_kao"), ankle = find("j_asi_d_l");
        float k = head >= 0 && ankle >= 0 ? Math.Clamp((bind.Position[head].Y - bind.Position[ankle].Y) / 1.42f, 0.4f, 1.8f) : 1f;
        var vertices = new List<SkinVertex>(worn.Count);
        foreach (ModelVertex v in worn)
        {
            if (v.Bone.StartsWith("j_kami", StringComparison.Ordinal) || v.Bone.StartsWith("j_sk", StringComparison.Ordinal) || v.Bone.StartsWith("j_ex", StringComparison.Ordinal)
                || v.Bone.StartsWith("n_sippo", StringComparison.Ordinal)) continue;
            int bone = find(v.Bone);
            if (bone >= 0 && bone != head) vertices.Add(new SkinVertex(bone, v.Position));
        }
        return Measured(rounded, bind, vertices, Plausible(bind, find, k));
    }

    /// The lowest point of one bone's skin as posed; +infinity when it has none. stretch: the bone's own scale.
    public float Lowest(TentacleModelPose pose, int bone, out Vector3 at, Vector3 stretch)
    {
        at = default;
        float low = float.PositiveInfinity;
        if (Points[bone] is not { } points) return low;
        foreach (Vector3 local in points)
        {
            Vector3 p = pose.Position[bone] + Vector3.Transform(local * stretch, pose.Rotation[bone]);
            if (p.Y < low) { low = p.Y; at = p; }
        }
        return low;
    }

    public float Lowest(TentacleModelPose pose, int bone, out Vector3 at) => Lowest(pose, bone, out at, Vector3.One);
}

/// Brings a posed skeleton's skin up out of the floor. The hips and legs set the height; the spine then bends so the chest
/// rests on the floor too, rather than the whole body being held up on it; the neck does the same for the face; and each
/// arm and leg is reached again so what was planted stays planted.
public sealed class SkinContact
{
    enum Part { None, Trunk, Chest, Head, UpperArmL, UpperArmR, HandL, HandR, Thigh, ShinL, ShinR, FootL, FootR }

    const float MaxSpine = 28f * PI / 180f, MaxNeck = 35f * PI / 180f;

    readonly Part[] _part;
    readonly int _root, _neck, _lumbar, _upper;
    readonly int[] _shoulder = new int[2], _elbow = new int[2], _wrist = new int[2], _hip = new int[2], _knee = new int[2], _ankle = new int[2];
    readonly float[] _low = new float[16];
    readonly int[] _lowBone = new int[16];

    /// The bones' own scales for this frame (chest size is a scale on the breast bones); null for all ones.
    public Vector3[]? BoneScales;
    /// How far the body as a whole was raised (or, settling, lowered) on the last call, in model units.
    public float LastLift { get; private set; }
    /// How far the spine was bent on the last call, radians; positive raises the chest.
    public float LastBend { get; private set; }
    /// The bone whose skin was furthest under the floor before anything was done, and by how much.
    public int DeepestBone { get; private set; } = -1;
    public float DeepestDepth { get; private set; }

    public SkinContact(TentacleModelPose bind, Func<string, int> find)
    {
        for (int i = 0; i < 2; i++)
        {
            string s = i == 0 ? "_l" : "_r";
            _shoulder[i] = find("j_ude_a" + s); _elbow[i] = find("j_ude_b" + s); _wrist[i] = find("j_te" + s);
            _hip[i] = find("j_asi_a" + s); _knee[i] = find("j_asi_c" + s); _ankle[i] = find("j_asi_d" + s);
        }
        int pelvis = find("j_kosi"), neck = find("j_kubi");
        _neck = neck;
        _lumbar = find("j_sebo_a");
        _upper = find("j_sebo_b");

        // What moves when the whole body is raised: the highest ancestor of the pelvis short of the very root.
        _root = pelvis;
        while (_root >= 0 && bind.Parent[_root] >= 0 && bind.Parent[bind.Parent[_root]] >= 0) _root = bind.Parent[_root];

        _part = new Part[bind.Count];
        for (int b = 0; b < bind.Count; b++)
        {
            if (_root < 0 || !bind.IsDescendant(_root, b)) continue;
            Part part = Part.Trunk;
            if (Under(_upper, b)) part = Part.Chest;
            if (Under(neck, b)) part = Part.Head;
            for (int i = 0; i < 2; i++)
            {
                if (Under(_wrist[i], b)) part = Part.HandL + i;
                else if (Under(_elbow[i], b)) part = NearEnd(bind, b, _elbow[i], _wrist[i]) ? Part.HandL + i : Part.UpperArmL + i;
                else if (Under(_shoulder[i], b)) part = Part.UpperArmL + i;
                else if (Under(_ankle[i], b)) part = Part.FootL + i;
                else if (Under(_knee[i], b)) part = NearEnd(bind, b, _knee[i], _ankle[i]) ? Part.FootL + i : Part.ShinL + i;
                else if (Under(_hip[i], b)) part = Part.Thigh;
            }
            _part[b] = part;
        }

        bool Under(int ancestor, int bone) => ancestor >= 0 && bind.IsDescendant(ancestor, bone);
    }

    static bool NearEnd(TentacleModelPose bind, int bone, int from, int to)
    {
        if (from < 0 || to < 0) return false;
        Vector3 axis = bind.Position[to] - bind.Position[from];
        return Vector3.Dot(bind.Position[bone] - bind.Position[from], axis) > 0.6f * axis.LengthSquared();
    }

    float Lowest(TentacleModelPose pose, SkinShape shape, int bone, out Vector3 at)
        => shape.Lowest(pose, bone, out at, BoneScales != null && bone < BoneScales.Length ? BoneScales[bone] : Vector3.One);

    void Survey(TentacleModelPose pose, SkinShape shape)
    {
        Array.Fill(_low, float.PositiveInfinity);
        Array.Fill(_lowBone, -1);
        for (int b = 0; b < _part.Length; b++)
        {
            Part part = _part[b];
            if (part == Part.None) continue;
            float low = Lowest(pose, shape, b, out _);
            if (low < _low[(int)part]) { _low[(int)part] = low; _lowBone[(int)part] = b; }
        }
    }

    float Depth(Part part, float floor) => Max(0f, floor - _low[(int)part]);

    /// Lowest any skin point sits, for reports and tests.
    public float LowestPoint(TentacleModelPose pose, SkinShape shape)
    {
        Survey(pose, shape);
        float low = float.PositiveInfinity;
        for (int i = 1; i <= (int)Part.FootR; i++) low = Min(low, _low[i]);
        return low;
    }

    /// How high the lowest skin of the hips and of the chest sit, for reports and tests.
    public (float Hips, float Chest) Heights(TentacleModelPose pose, SkinShape shape)
    {
        Survey(pose, shape);
        return (_low[(int)Part.Trunk], _low[(int)Part.Chest]);
    }

    /// floor: the ground's height in model space. weight: 0 leaves the pose alone, 1 clears the floor completely.
    /// settle: 0..1, also bring down what hovers just above the floor, for a body that has arrived where it rests (on the way
    /// down, lowering the hips would fold the still upright legs); restChest:
    /// the chest and head are among what rests. tied: bit per hand (left, right) held on the back. slack: how far the body
    /// is deliberately off the floor at this moment (a struggling heave), which settling leaves alone.
    public void Resolve(TentacleModelPose pose, SkinShape shape, float floor, float weight, float settle = 0f, int tied = 0,
        bool restChest = false, float slack = 0f)
    {
        LastLift = LastBend = DeepestDepth = 0f;
        DeepestBone = -1;
        weight = Saturate(weight);
        if (weight <= 0f || _root < 0) return;
        bool bends = _lumbar >= 0 && _upper >= 0;

        Survey(pose, shape);
        for (int i = 1; i <= (int)Part.FootR; i++)
            if (floor - _low[i] > DeepestDepth) { DeepestDepth = floor - _low[i]; DeepestBone = _lowBone[i]; }

        Span<float> handDepth = stackalloc float[2], footDepth = stackalloc float[2];
        Span<Vector3> wristAt = stackalloc Vector3[2], ankleAt = stackalloc Vector3[2];
        for (int i = 0; i < 2; i++)
        {
            handDepth[i] = Depth(Part.HandL + i, floor);
            footDepth[i] = Depth(Part.FootL + i, floor);
        }
        Ends(pose, wristAt, ankleAt);

        // The hips and legs decide how high the body sits.
        float body = 0f;
        foreach (Part part in new[] { Part.Trunk, Part.Thigh, Part.ShinL, Part.ShinR })
            body = Max(body, Depth(part, floor));
        if (!bends) body = Max(body, Max(Depth(Part.Chest, floor), Depth(Part.Head, floor)));
        pose.TranslateSubtree(_root, new Vector3(0f, body * weight, 0f));
        LastLift = body * weight;

        // A chest still under the floor (lying on it) comes up by the spine bending.
        if (bends)
        {
            Survey(pose, shape);
            float under = Depth(Part.Chest, floor);
            if (under > 0f) BendSpine(pose, shape, under * weight);
        }

        Survey(pose, shape);
        float head = Depth(Part.Head, floor);
        if (head > 0f) BendNeck(pose, shape, head * weight);

        // Each hand and foot goes back where it was, raised only by as much as it was itself under the floor.
        for (int i = 0; i < 2; i++)
        {
            if ((tied & (1 << i)) == 0)
                Reach(pose, _shoulder[i], _elbow[i], _wrist[i], wristAt[i] + new Vector3(0f, handDepth[i] * weight, 0f));
            Reach(pose, _hip[i], _knee[i], _ankle[i], ankleAt[i] + new Vector3(0f, footDepth[i] * weight, 0f));
        }

        // Elbows that the new reach put under the floor swing out of it.
        Survey(pose, shape);
        for (int i = 0; i < 2; i++)
            Swivel(pose, _shoulder[i], _elbow[i], _wrist[i], Depth(Part.UpperArmL + i, floor) * weight);

        if (settle > 0f) Settle(pose, shape, floor, weight * Saturate(settle), tied, restChest && bends, Max(0f, slack));

        // Whatever bending and reaching could not clear is cleared by raising everything.
        Survey(pose, shape);
        float left = 0f;
        for (int i = 1; i <= (int)Part.FootR; i++) left = Max(left, floor - _low[i]);
        if (left > 0.002f)
        {
            pose.TranslateSubtree(_root, new Vector3(0f, left * weight, 0f));
            LastLift += left * weight;
        }
    }

    void Ends(TentacleModelPose pose, Span<Vector3> wrist, Span<Vector3> ankle)
    {
        for (int i = 0; i < 2; i++)
        {
            if (_wrist[i] >= 0) wrist[i] = pose.Position[_wrist[i]];
            if (_ankle[i] >= 0) ankle[i] = pose.Position[_ankle[i]];
        }
    }

    /// How much of a gap under a part is closed: all of a small one, none of one too big to be anything but intended.
    static float Closing(float gap) => gap > 0f ? gap * (1f - TentaclePoseMath.SmoothStep(0.08f, 0.16f, gap)) : 0f;

    void Settle(TentacleModelPose pose, SkinShape shape, float floor, float weight, int tied, bool restChest, float slack)
    {
        Span<Vector3> wrist = stackalloc Vector3[2], ankle = stackalloc Vector3[2];

        // The body first: if nothing that bears weight is touching, all of it comes down, hands and feet staying put.
        Survey(pose, shape);
        float gap = float.PositiveInfinity;
        foreach (Part part in new[] { Part.Trunk, Part.Chest, Part.Head, Part.Thigh, Part.ShinL, Part.ShinR, Part.UpperArmL, Part.UpperArmR })
            gap = Min(gap, _low[(int)part] - floor);
        float drop = float.IsFinite(gap) ? Closing(gap - slack) * weight : 0f;
        if (drop > 0f)
        {
            Ends(pose, wrist, ankle);
            pose.TranslateSubtree(_root, new Vector3(0f, -drop, 0f));
            LastLift -= drop;
            for (int i = 0; i < 2; i++)
            {
                // A hand bound to the back goes down with the body.
                if ((tied & (1 << i)) == 0) Reach(pose, _shoulder[i], _elbow[i], _wrist[i], wrist[i]);
                Reach(pose, _hip[i], _knee[i], _ankle[i], ankle[i]);
            }
        }

        // Then, lying down, the chest and the face: hips on the floor with the chest in the air is a back that has not bent.
        if (restChest)
        {
            Survey(pose, shape);
            float chest = Closing(_low[(int)Part.Chest] - floor - slack) * weight;
            if (chest > 0f)
            {
                Ends(pose, wrist, ankle);
                BendSpine(pose, shape, -chest);
                for (int i = 0; i < 2; i++)
                    if ((tied & (1 << i)) == 0) Reach(pose, _shoulder[i], _elbow[i], _wrist[i], wrist[i]);
            }

            Survey(pose, shape);
            float face = Closing(_low[(int)Part.Head] - floor - slack) * weight;
            if (face > 0f) BendNeck(pose, shape, -face);
        }

        // Then each hand and foot that hovers is set down. Twice: setting one down can leave room the first pass did not have.
        for (int pass = 0; pass < 2; pass++)
        for (int i = 0; i < 2; i++)
        {
            Survey(pose, shape);
            float hand = (tied & (1 << i)) == 0 ? Closing(_low[(int)Part.HandL + i] - floor) * weight : 0f;
            float foot = Closing(_low[(int)Part.FootL + i] - floor) * weight;
            if (hand > 0f) SetDown(pose, shape, floor, _shoulder[i], _elbow[i], _wrist[i], Part.HandL + i, Part.UpperArmL + i, hand);
            if (foot > 0f) SetDown(pose, shape, floor, _hip[i], _knee[i], _ankle[i], Part.FootL + i, Part.ShinL + i, foot);
        }
    }

    /// Lowers one hand or foot. The forearm or calf comes down with it, so whatever of the limb that puts under the floor
    /// is taken back here; left for the whole-body clearance it would raise everything, the other hand and foot included.
    void SetDown(TentacleModelPose pose, SkinShape shape, float floor, int top, int middle, int end, Part endPart, Part limbPart, float drop)
    {
        if (top < 0 || middle < 0 || end < 0) return;
        Survey(pose, shape);
        float limbBefore = _low[(int)limbPart] - floor;
        Reach(pose, top, middle, end, pose.Position[end] - new Vector3(0f, drop, 0f));
        Survey(pose, shape);
        // Only what this lowering caused: a limb part that was already under is not this step's to fix.
        float under = Min(0f, limbBefore) - Min(0f, _low[(int)limbPart] - floor);
        under = Max(under, floor - _low[(int)endPart]);
        if (under > 0.0005f) Reach(pose, top, middle, end, pose.Position[end] + new Vector3(0f, under, 0f));
    }

    /// Bends the spine at the two lower vertebrae so that the lowest of the chest moves by rise (up positive), as far as
    /// the back will go. The head keeps the way it was facing.
    void BendSpine(TentacleModelPose pose, SkinShape shape, float rise)
    {
        float target = LowestChest(pose, shape, out _) + rise;
        if (!float.IsFinite(target)) return;
        // The hinge is square to the way the back lies, never to the particular point that is lowest: points to either
        // side of it would otherwise take turns twisting the back one way and the other.
        int top = _neck >= 0 ? _neck : _upper;
        Vector3 along = pose.Position[top] - pose.Position[_lumbar];
        along.Y = 0f;
        float reach = along.Length();
        // An upright back has nothing to gain by bending: the effect fades out as it stands up.
        float usable = TentaclePoseMath.SmoothStep(0.06f, 0.16f, reach);
        if (usable <= 0f) return;
        along /= reach;
        Vector3 axis = Vector3.Normalize(Vector3.Cross(along, Vector3.UnitY));

        Quaternion headFacing = _neck >= 0 ? pose.Rotation[_neck] : Quaternion.Identity;
        float total = 0f;
        for (int pass = 0; pass < 4; pass++)
        {
            float low = LowestChest(pose, shape, out Vector3 at);
            float level = Max(0.18f, Vector3.Dot(at - pose.Position[_lumbar], along));
            float step = Math.Clamp((target - low) / level * usable, -MaxSpine - total, MaxSpine - total);
            pose.RotateSubtree(_lumbar, pose.Position[_lumbar], Quaternion.CreateFromAxisAngle(axis, step * 0.55f));
            pose.RotateSubtree(_upper, pose.Position[_upper], Quaternion.CreateFromAxisAngle(axis, step * 0.45f));
            total += step;
        }
        LastBend += total;
        if (_neck >= 0) pose.RotateSubtree(_neck, pose.Position[_neck], Quaternion.Normalize(headFacing * Quaternion.Conjugate(pose.Rotation[_neck])));
    }

    float LowestChest(TentacleModelPose pose, SkinShape shape, out Vector3 lowest)
    {
        lowest = default;
        float low = float.PositiveInfinity;
        for (int b = 0; b < _part.Length; b++)
        {
            if (_part[b] != Part.Chest) continue;
            float y = Lowest(pose, shape, b, out Vector3 at);
            if (y < low) { low = y; lowest = at; }
        }
        return low;
    }

    /// Turns the neck so that the lowest of the head moves by rise.
    void BendNeck(TentacleModelPose pose, SkinShape shape, float rise)
    {
        if (_neck < 0) return;
        Vector3 pivot = pose.Position[_neck], lowest = default;
        float low = float.PositiveInfinity;
        foreach (int b in pose.Subtree(_neck))
        {
            float y = Lowest(pose, shape, b, out Vector3 at);
            if (y < low) { low = y; lowest = at; }
        }
        Vector3 centre = Vector3.Zero;
        int bones = 0;
        foreach (int b in pose.Subtree(_neck)) { centre += pose.Position[b]; bones++; }
        Vector3 along = centre / Math.Max(1, bones) - pivot;
        along.Y = 0f;
        float reach = along.Length();
        float usable = TentaclePoseMath.SmoothStep(0.015f, 0.05f, reach);
        if (usable <= 0f) return;
        along /= reach;
        Vector3 axis = Vector3.Normalize(Vector3.Cross(along, Vector3.UnitY));
        float level = Max(0.07f, Vector3.Dot(lowest - pivot, along));
        float angle = Math.Clamp(rise / level * usable, -MaxNeck, MaxNeck);
        pose.RotateSubtree(_neck, pivot, Quaternion.CreateFromAxisAngle(axis, angle));
    }

    /// Two-bone reach: bends or straightens at the middle joint, swings at the top, and leaves the end turned as it was.
    static void Reach(TentacleModelPose pose, int top, int middle, int end, Vector3 target)
    {
        if (top < 0 || middle < 0 || end < 0) return;
        Vector3 root = pose.Position[top], mid = pose.Position[middle], tip = pose.Position[end];
        if (Vector3.DistanceSquared(tip, target) < 1e-8f) return;
        float a = Vector3.Distance(root, mid), b = Vector3.Distance(mid, tip);
        if (a < 1e-4f || b < 1e-4f) return;
        Quaternion kept = pose.Rotation[end];

        // Out of reach: keep the height, which is what matters on the ground, and come in toward the body instead.
        float longest = a + b - 1e-4f, high = target.Y - root.Y;
        if (Vector3.Distance(root, target) > longest && Math.Abs(high) < longest)
        {
            Vector3 flat = new(target.X - root.X, 0f, target.Z - root.Z);
            float across = flat.Length();
            if (across > 1e-4f) target = root + flat * (Sqrt(longest * longest - high * high) / across) + new Vector3(0f, high, 0f);
        }

        Vector3 upper = (mid - root) / a, lower = (tip - mid) / b;
        Vector3 axis = Vector3.Cross(upper, lower);
        if (axis.LengthSquared() > 1e-6f)
        {
            axis = Vector3.Normalize(axis);
            float bend = Acos(Math.Clamp(Vector3.Dot(upper, lower), -1f, 1f));
            float span = Math.Clamp(Vector3.Distance(root, target), Abs(a - b) + 1e-4f, a + b - 1e-4f);
            float wanted = Acos(Math.Clamp((span * span - a * a - b * b) / (2f * a * b), -1f, 1f));
            // A leg or arm that is all but straight has no settled way to bend: ease off instead of flipping.
            float sure = Saturate(bend / (8f * PI / 180f));
            pose.RotateSubtree(middle, mid, Quaternion.CreateFromAxisAngle(axis, (wanted - bend) * sure));
        }
        pose.RotateSubtree(top, root, TentaclePoseMath.Swing(pose.Position[end] - root, target - root));
        pose.RotateSubtree(end, pose.Position[end], Quaternion.Normalize(kept * Quaternion.Conjugate(pose.Rotation[end])));
    }

    /// Turns a bent limb about the line between its ends so the middle joint rises.
    static void Swivel(TentacleModelPose pose, int top, int middle, int end, float rise)
    {
        if (rise <= 0f || top < 0 || middle < 0 || end < 0) return;
        Vector3 root = pose.Position[top], line = TentaclePoseMath.NormalizeOr(pose.Position[end] - root, Vector3.UnitZ);
        Vector3 out_ = TentaclePoseMath.ProjectOnPlane(pose.Position[middle] - root, line);
        Vector3 up = TentaclePoseMath.ProjectOnPlane(Vector3.UnitY, line);
        float radius = out_.Length();
        if (radius < 0.02f || up.LengthSquared() < 0.04f) return;
        if (!TentaclePoseMath.TrySignedAngle(out_, up, line, out float toUp)) return;
        // An elbow pointing straight down could go round either way, and would hop between them: leave that one alone.
        float angle = Math.Clamp(toUp, -Min(rise / radius, 0.7f), Min(rise / radius, 0.7f)) * (1f - TentaclePoseMath.SmoothStep(0.7f * PI, 0.95f * PI, Abs(toUp)));
        Quaternion kept = pose.Rotation[end];
        pose.RotateSubtree(top, root, Quaternion.CreateFromAxisAngle(line, angle));
        pose.RotateSubtree(end, pose.Position[end], Quaternion.Normalize(kept * Quaternion.Conjugate(pose.Rotation[end])));
    }
}
