using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>Tunables for the suspension body solver. Limpness: 0 = muscle holds the animated pose, 1 = dead weight.</summary>
public sealed class TentacleSuspensionSettings
{
    public TentacleSuspensionSettings Clone() => (TentacleSuspensionSettings)MemberwiseClone();

    public float Gravity = 9.8f;
    public float LimpTorso = 0.55f, LimpHead = 0.75f, LimpArms = 0.9f, LimpLegs = 0.9f, LimpFeet = 0.95f;
    /// <summary>Velocity damping per second. Higher settles swings faster.</summary>
    public float DampTorso = 1.8f, DampLimbs = 2.4f, DampFeet = 9f;
    public int Substeps = 6, Iterations = 6;
    public bool Floor = true;
    public float FloorFriction = 0.55f;
    /// <summary>0..1 how firmly a grounded, un-held foot stays where the animation put it.</summary>
    public float FootPlant = 0.85f;
    public float ElbowMinDeg = 25f, ElbowMaxDeg = 179f, KneeMinDeg = 22f, KneeMaxDeg = 179f, AnkleMinDeg = 70f, AnkleMaxDeg = 150f;
}

/// <summary>A tentacle's grip on one joint (wrist or ankle). Anchor is where the tentacle holds it, in world space.</summary>
public struct SuspensionHold
{
    public bool Active;
    public BodyJoint Joint;
    public Vector3 Anchor;
    /// <summary>0..1 grip establishment (1 = rigid).</summary>
    public float Grip;
}

/// <summary>
/// Position-based-dynamics model of a hanging/pulled body: 20 joints, rigid bones, joint-range limits, elbow/knee fold sides,
/// floor and torso collisions, gravity scaled by limpness, and hard pins at held joints. World space, Y up.
/// Pure math; the same instance keeps velocities between frames so swings and settling are continuous.
/// </summary>
public sealed class TentacleSuspensionSolver
{
    private const int N = TentacleJoints.Count;
    private const float TensePull = 14f, LimpPull = 1.6f; // drift rate toward the animated pose, per second

    private static readonly float[] Mass =
    {
        0.14f, 0.08f, 0.08f, 0.14f, 0.01f, 0.07f,     // pelvis, spine1, spine2, chest, neck, head
        0.03f, 0.03f, 0.02f, 0.02f, 0.015f, 0.015f,   // shoulders, elbows, wrists
        0.06f, 0.06f, 0.065f, 0.065f, 0.03f, 0.03f, 0.03f, 0.03f, // hips, knees, ankles, toes (feet carry rotational inertia a lone particle lacks)
    };

    // Rigid bone and brace links (rest taken from the baseline pose every step).
    private static readonly (BodyJoint A, BodyJoint B)[] Rigid =
    {
        (BodyJoint.Pelvis, BodyJoint.Spine1), (BodyJoint.Spine1, BodyJoint.Spine2), (BodyJoint.Spine2, BodyJoint.Chest),
        (BodyJoint.Chest, BodyJoint.Neck), (BodyJoint.Neck, BodyJoint.Head),
        (BodyJoint.Pelvis, BodyJoint.HipL), (BodyJoint.Pelvis, BodyJoint.HipR), (BodyJoint.HipL, BodyJoint.HipR),
        (BodyJoint.Spine1, BodyJoint.HipL), (BodyJoint.Spine1, BodyJoint.HipR),
        (BodyJoint.ShoulderL, BodyJoint.ElbowL), (BodyJoint.ElbowL, BodyJoint.WristL),
        (BodyJoint.ShoulderR, BodyJoint.ElbowR), (BodyJoint.ElbowR, BodyJoint.WristR),
        (BodyJoint.HipL, BodyJoint.KneeL), (BodyJoint.KneeL, BodyJoint.AnkleL), (BodyJoint.AnkleL, BodyJoint.ToeL),
        (BodyJoint.HipR, BodyJoint.KneeR), (BodyJoint.KneeR, BodyJoint.AnkleR), (BodyJoint.AnkleR, BodyJoint.ToeR),
    };

    // Flexible links: distance may vary within [Lo, Hi] x rest (spine curl, shoulder shrug, torso twist, neck).
    private static readonly (BodyJoint A, BodyJoint B, float Lo, float Hi)[] Flex =
    {
        (BodyJoint.Pelvis, BodyJoint.Spine2, 0.84f, 1.0f), (BodyJoint.Pelvis, BodyJoint.Chest, 0.72f, 1.0f),
        (BodyJoint.Spine1, BodyJoint.Chest, 0.84f, 1.0f), (BodyJoint.Pelvis, BodyJoint.Neck, 0.64f, 1.0f),
        (BodyJoint.Chest, BodyJoint.Head, 0.72f, 1.0f),
        // The clavicle swings the shoulder tangentially around the chest; radial change is not reproducible by a bone, so keep it tight.
        (BodyJoint.Chest, BodyJoint.ShoulderL, 0.985f, 1.015f), (BodyJoint.Chest, BodyJoint.ShoulderR, 0.985f, 1.015f),
        (BodyJoint.Neck, BodyJoint.ShoulderL, 0.94f, 1.10f), (BodyJoint.Neck, BodyJoint.ShoulderR, 0.94f, 1.10f),
        (BodyJoint.Spine2, BodyJoint.ShoulderL, 0.94f, 1.10f), (BodyJoint.Spine2, BodyJoint.ShoulderR, 0.94f, 1.10f),
        (BodyJoint.ShoulderL, BodyJoint.ShoulderR, 0.96f, 1.06f),
        (BodyJoint.HipL, BodyJoint.ShoulderL, 0.80f, 1.12f), (BodyJoint.HipR, BodyJoint.ShoulderR, 0.80f, 1.12f),
        (BodyJoint.HipL, BodyJoint.ShoulderR, 0.80f, 1.12f), (BodyJoint.HipR, BodyJoint.ShoulderL, 0.80f, 1.12f),
    };

    public readonly Vector3[] X = new Vector3[N];
    private readonly Vector3[] _v = new Vector3[N];
    private readonly Vector3[] _prev = new Vector3[N];
    private readonly Vector3[] _base = new Vector3[N];
    private readonly Vector3[] _goal = new Vector3[N];
    private readonly float[] _invMass = new float[N];
    private readonly float[] _limp = new float[N];
    private readonly float[] _pinStrength = new float[N];
    private readonly Vector3[] _pinAnchor = new Vector3[N];
    private readonly float[] _rigidRest = new float[Rigid.Length];
    private readonly float[] _flexRest = new float[Flex.Length];
    private readonly float[] _load = new float[N];
    private readonly Vector3[] _push = new Vector3[N];
    private bool _initialized;
    private float _bodyScale = 1f;

    public bool Initialized => _initialized;
    public ReadOnlySpan<Vector3> Solved => X;
    /// <summary>Body weights carried by each held joint (smoothed); 0 for free joints.</summary>
    public ReadOnlySpan<float> PinLoad => _load;
    public float TotalMass { get; private set; }
    public bool HasGroundContact { get; private set; }

    public void Reset(ReadOnlySpan<Vector3> baseline)
    {
        for (int i = 0; i < N; i++)
        {
            X[i] = baseline[i];
            _prev[i] = baseline[i];
            _v[i] = Vector3.Zero;
            _load[i] = 0f;
        }
        _initialized = true;
    }

    public void Invalidate() => _initialized = false;

    /// <summary>Largest relative error of any rigid bone link in the current solution (diagnostic).</summary>
    public float MaxBoneError()
    {
        float worst = 0f;
        for (int k = 0; k < Rigid.Length; k++)
        {
            float rest = _rigidRest[k];
            if (rest < 1e-5f) continue;
            float d = Vector3.Distance(X[(int)Rigid[k].A], X[(int)Rigid[k].B]);
            worst = MathF.Max(worst, MathF.Abs(d - rest) / rest);
        }
        return worst;
    }

    public void Step(float dt, ReadOnlySpan<Vector3> baseline, Vector3 forwardWorld, ReadOnlySpan<SuspensionHold> holds,
        float floorY, float limpScale, TentacleSuspensionSettings s)
    {
        if (!_initialized) Reset(baseline);
        dt = Math.Clamp(dt, 0f, 0.05f);
        if (dt <= 1e-5f) return;
        limpScale = Math.Clamp(limpScale, 0f, 1f);
        forwardWorld = TentaclePoseMath.NormalizeOr(new Vector3(forwardWorld.X, 0f, forwardWorld.Z), Vector3.UnitZ);

        for (int i = 0; i < N; i++) _base[i] = baseline[i];
        PrepareConstants(s, limpScale);
        PreparePins(holds);

        int substeps = Math.Clamp(s.Substeps, 1, 16);
        int iterations = Math.Clamp(s.Iterations, 1, 24);
        float h = dt / substeps;
        float damp = 0f;

        for (int step = 0; step < substeps; step++)
        {
            Array.Clear(_push, 0, N);
            ComputeGoals(forwardWorld, out Quaternion pelvisTurn, out Quaternion chestTurn);

            // Predict: dead-weight gravity, damping, and a spring toward the animated pose scaled by (1 - limp).
            for (int i = 0; i < N; i++)
            {
                _prev[i] = X[i];
                if (_invMass[i] <= 0f) continue;
                float limp = _limp[i];
                Vector3 v = _v[i];
                v.Y -= s.Gravity * limp * h;
                float c = IsTorso(i) ? s.DampTorso : IsFoot(i) ? s.DampFeet : s.DampLimbs;
                damp = MathF.Exp(-c * h);
                v *= damp;
                Vector3 predicted = X[i] + v * h;
                float rate = Lerp(TensePull, LimpPull, limp);
                // Muscle tone is an overdamped drift toward the animated pose. It shifts position and the
                // previous position together, so it never turns into momentum (re-reading it as velocity made
                // it ~1/h times too strong and rang like a stiff undamped spring).
                Vector3 shift = (_goal[i] - predicted) * (1f - MathF.Exp(-rate * h));
                _prev[i] += shift;
                X[i] = predicted + shift;
            }
            ApplyPinsHard();
            ApplyDrifts(s, forwardWorld, pelvisTurn, chestTurn, floorY, h);

            for (int it = 0; it < iterations; it++)
            {
                SolveLimits(s);
                SolveRigid();
                SolveCollisions(s, floorY);
                SolveRigid();
                ApplyPinsHard();
            }
            // Final exact-length passes with pinned joints immovable.
            for (int k = 0; k < 3; k++) SolveRigid();
            if (s.Floor) ClampFloor(floorY);

            // Velocity from the position change; ground friction on tangential motion of grounded joints.
            for (int i = 0; i < N; i++)
            {
                if (_invMass[i] <= 0f) { _v[i] = Vector3.Zero; continue; }
                Vector3 v = (X[i] - _prev[i]) / h;
                if (_push[i].LengthSquared() > 1e-12f)
                {
                    Vector3 n = Vector3.Normalize(_push[i]);
                    float into = Vector3.Dot(v, n);
                    if (into < 0f) v -= n * into; // remove the part of the velocity still heading into the limit/contact
                }
                if (s.Floor && X[i].Y <= floorY + Radius(i) + 0.012f)
                {
                    v.X *= 1f - s.FloorFriction * MathF.Min(1f, h * 40f);
                    v.Z *= 1f - s.FloorFriction * MathF.Min(1f, h * 40f);
                    if (v.Y < 0f) v.Y = 0f;
                    HasGroundContact = true;
                }
                _v[i] = LimitSpeed(v, 12f * _bodyScale);
            }
        }

        MeasureLoad(holds, s, dt);
        // Anything non-finite means a numerical blow-up: fall back to the animation and restart cleanly.
        for (int i = 0; i < N; i++)
            if (!TentaclePoseMath.IsFinite(X[i])) { Reset(baseline); return; }
    }

    /// <summary>Blends baseline→solved joint positions then re-relaxes bone lengths so a partial blend stays skeleton-valid.</summary>
    public static void Blend(ReadOnlySpan<Vector3> baseline, ReadOnlySpan<Vector3> solved, float weight, Span<Vector3> output)
    {
        weight = Math.Clamp(weight, 0f, 1f);
        for (int i = 0; i < N; i++) output[i] = Vector3.Lerp(baseline[i], solved[i], weight);
        if (weight >= 0.9999f || weight <= 0.0001f) return;
        for (int pass = 0; pass < 6; pass++)
            for (int k = 0; k < Rigid.Length; k++)
            {
                int a = (int)Rigid[k].A, b = (int)Rigid[k].B;
                float rest = Vector3.Distance(baseline[a], baseline[b]);
                Vector3 d = output[b] - output[a];
                float len = d.Length();
                if (len < 1e-6f || rest < 1e-6f) continue;
                Vector3 corr = d * (0.5f * (len - rest) / len);
                output[a] += corr;
                output[b] -= corr;
            }
    }

    // ---------------------------------------------------------------- setup

    private void PrepareConstants(TentacleSuspensionSettings s, float limpScale)
    {
        float total = 0f;
        for (int i = 0; i < N; i++) total += Mass[i];
        TotalMass = total;

        for (int i = 0; i < N; i++)
        {
            _invMass[i] = 1f / Mass[i];
            float group = GroupLimp(i, s);
            _limp[i] = Math.Clamp(group * limpScale, 0f, 1f);
        }
        for (int k = 0; k < Rigid.Length; k++) _rigidRest[k] = Vector3.Distance(_base[(int)Rigid[k].A], _base[(int)Rigid[k].B]);
        for (int k = 0; k < Flex.Length; k++) _flexRest[k] = Vector3.Distance(_base[(int)Flex[k].A], _base[(int)Flex[k].B]);
        float width = Vector3.Distance(_base[(int)BodyJoint.ShoulderL], _base[(int)BodyJoint.ShoulderR]);
        _bodyScale = Math.Clamp(width / 0.38f, 0.3f, 3f);
    }

    private void PreparePins(ReadOnlySpan<SuspensionHold> holds)
    {
        Array.Clear(_pinStrength, 0, N);
        for (int k = 0; k < holds.Length; k++)
        {
            SuspensionHold hold = holds[k];
            if (!hold.Active || !TentaclePoseMath.IsFinite(hold.Anchor)) continue;
            int j = (int)hold.Joint;
            if ((uint)j >= N) continue;
            _pinStrength[j] = Math.Clamp(hold.Grip, 0f, 1f);
            _pinAnchor[j] = hold.Anchor;
        }
        for (int i = 0; i < N; i++)
            if (_pinStrength[i] >= 0.999f) _invMass[i] = 0f;
            else if (_pinStrength[i] > 0f) _invMass[i] *= 1f - _pinStrength[i];
    }

    private void ApplyPinsHard()
    {
        for (int i = 0; i < N; i++)
        {
            float g = _pinStrength[i];
            if (g <= 0f) continue;
            X[i] = g >= 0.999f ? _pinAnchor[i] : Vector3.Lerp(X[i], _pinAnchor[i], g);
        }
    }

    private static float GroupLimp(int i, TentacleSuspensionSettings s) => (BodyJoint)i switch
    {
        BodyJoint.Pelvis or BodyJoint.Spine1 or BodyJoint.Spine2 or BodyJoint.Chest => s.LimpTorso,
        BodyJoint.Neck or BodyJoint.Head => s.LimpHead,
        BodyJoint.ShoulderL or BodyJoint.ShoulderR => s.LimpTorso,
        BodyJoint.ElbowL or BodyJoint.ElbowR or BodyJoint.WristL or BodyJoint.WristR => s.LimpArms,
        BodyJoint.HipL or BodyJoint.HipR => s.LimpTorso,
        BodyJoint.KneeL or BodyJoint.KneeR => s.LimpLegs,
        _ => s.LimpFeet,
    };

    private static bool IsFoot(int i) => i is (int)BodyJoint.AnkleL or (int)BodyJoint.AnkleR or (int)BodyJoint.ToeL or (int)BodyJoint.ToeR;

    private static bool IsTorso(int i) => i <= (int)BodyJoint.Head || i is (int)BodyJoint.ShoulderL or (int)BodyJoint.ShoulderR
        or (int)BodyJoint.HipL or (int)BodyJoint.HipR;

    private float Radius(int i) => _bodyScale * ((BodyJoint)i switch
    {
        BodyJoint.Head => 0.10f,
        BodyJoint.Pelvis or BodyJoint.Spine1 or BodyJoint.Spine2 or BodyJoint.Chest => 0.10f,
        BodyJoint.ToeL or BodyJoint.ToeR => 0.025f,
        BodyJoint.AnkleL or BodyJoint.AnkleR => 0.05f,
        _ => 0.045f,
    });

    // ---------------------------------------------------------------- goals (tone)

    private Quaternion PelvisFrame(ReadOnlySpan<Vector3> p)
        => TentaclePoseMath.FrameRotation(p[(int)BodyJoint.Spine2] - p[(int)BodyJoint.Pelvis], p[(int)BodyJoint.HipL] - p[(int)BodyJoint.HipR]);

    private Quaternion ChestFrame(ReadOnlySpan<Vector3> p)
        => TentaclePoseMath.FrameRotation(p[(int)BodyJoint.Neck] - p[(int)BodyJoint.Spine2], p[(int)BodyJoint.ShoulderL] - p[(int)BodyJoint.ShoulderR]);

    private void ComputeGoals(Vector3 forward, out Quaternion pelvisTurn, out Quaternion chestTurn)
    {
        pelvisTurn = Quaternion.Normalize(PelvisFrame(X) * Quaternion.Inverse(PelvisFrame(_base)));
        chestTurn = Quaternion.Normalize(ChestFrame(X) * Quaternion.Inverse(ChestFrame(_base)));

        Vector3 pelvisBase = _base[(int)BodyJoint.Pelvis], pelvisNow = X[(int)BodyJoint.Pelvis];
        Vector3 chestBase = _base[(int)BodyJoint.Chest], chestNow = X[(int)BodyJoint.Chest];
        for (int i = 0; i < N; i++)
        {
            Vector3 shape;
            switch ((BodyJoint)i)
            {
                case BodyJoint.Pelvis: shape = X[i]; break;
                case BodyJoint.Spine1:
                case BodyJoint.Chest:
                case BodyJoint.HipL: case BodyJoint.HipR: case BodyJoint.KneeL: case BodyJoint.KneeR:
                case BodyJoint.AnkleL: case BodyJoint.AnkleR: case BodyJoint.ToeL: case BodyJoint.ToeR:
                    shape = pelvisNow + Vector3.Transform(_base[i] - pelvisBase, pelvisTurn); break;
                case BodyJoint.Spine2:
                    shape = 0.5f * (pelvisNow + Vector3.Transform(_base[i] - pelvisBase, pelvisTurn))
                          + 0.5f * (chestNow + Vector3.Transform(_base[i] - chestBase, chestTurn)); break;
                default: // neck, head, shoulders, elbows, wrists follow the chest
                    shape = chestNow + Vector3.Transform(_base[i] - chestBase, chestTurn); break;
            }
            // Fully tense = the animation in world space; fully limp = the animation's shape in the body's own frame.
            _goal[i] = Vector3.Lerp(_base[i], shape, _limp[i]);
        }
    }

    // ---------------------------------------------------------------- constraints

    private void SolveRigid()
    {
        for (int k = 0; k < Rigid.Length; k++)
            Distance((int)Rigid[k].A, (int)Rigid[k].B, _rigidRest[k], _rigidRest[k]);
    }

    /// <summary>Inelastic correction: moves position and previous position together (no rebound) and records the push direction.</summary>
    private void Push(int i, Vector3 delta)
    {
        X[i] += delta;
        _prev[i] += delta;
        _push[i] += delta;
    }

    private void Distance(int a, int b, float lo, float hi)
    {
        float wa = _invMass[a], wb = _invMass[b];
        float wsum = wa + wb;
        if (wsum <= 0f) return;
        Vector3 d = X[b] - X[a];
        float len = d.Length();
        if (len < 1e-7f) return;
        float err = len < lo ? len - lo : len > hi ? len - hi : 0f;
        if (err == 0f) return;
        Vector3 corr = d / len * (err / wsum);
        if (hi - lo > 1e-6f)
        {
            // A range limit (joint range, spine curl, shoulder): stop, do not rebound.
            Push(a, corr * wa);
            Push(b, -corr * wb);
        }
        else
        {
            X[a] += corr * wa;
            X[b] -= corr * wb;
        }
    }

    private static float Reach(float a, float b, float deg)
        => MathF.Sqrt(MathF.Max(1e-8f, a * a + b * b - 2f * a * b * MathF.Cos(deg * (MathF.PI / 180f))));

    private void SolveLimits(TentacleSuspensionSettings s)
    {
        for (int k = 0; k < Flex.Length; k++)
        {
            float rest = _flexRest[k];
            Distance((int)Flex[k].A, (int)Flex[k].B, rest * Flex[k].Lo, rest * Flex[k].Hi);
        }

        for (int side = 0; side < 2; side++)
        {
            bool left = side == 0;
            LimbLimit(left ? BodyJoint.ShoulderL : BodyJoint.ShoulderR, left ? BodyJoint.ElbowL : BodyJoint.ElbowR,
                left ? BodyJoint.WristL : BodyJoint.WristR, s.ElbowMinDeg, s.ElbowMaxDeg);
            LimbLimit(left ? BodyJoint.HipL : BodyJoint.HipR, left ? BodyJoint.KneeL : BodyJoint.KneeR,
                left ? BodyJoint.AnkleL : BodyJoint.AnkleR, s.KneeMinDeg, s.KneeMaxDeg);
            // Ankle flex: knee-to-toe reach bounds the foot's angle to the shin.
            int knee = (int)(left ? BodyJoint.KneeL : BodyJoint.KneeR);
            int ankle = (int)(left ? BodyJoint.AnkleL : BodyJoint.AnkleR);
            int toe = (int)(left ? BodyJoint.ToeL : BodyJoint.ToeR);
            float shin = _rigidRest[RigidIndex(left ? BodyJoint.KneeL : BodyJoint.KneeR, left ? BodyJoint.AnkleL : BodyJoint.AnkleR)];
            float foot = _rigidRest[RigidIndex(left ? BodyJoint.AnkleL : BodyJoint.AnkleR, left ? BodyJoint.ToeL : BodyJoint.ToeR)];
            Distance(knee, toe, Reach(shin, foot, s.AnkleMinDeg), Reach(shin, foot, s.AnkleMaxDeg));
        }

        // Axial twist: the hip line may not yaw past ~65 deg from the ankle line, nor the shoulder line past ~110 deg from the
        // wrist line. Without this the body winds its legs/arms around each other like a twisted rope and unwinds violently.
        // The spine itself can only twist about 50 deg between hip line and shoulder line (the cross braces above barely resist it).
        TwistLimit(BodyJoint.HipL, BodyJoint.HipR, BodyJoint.ShoulderL, BodyJoint.ShoulderR, 50f);
        TwistLimit(BodyJoint.HipL, BodyJoint.HipR, BodyJoint.AnkleL, BodyJoint.AnkleR, 65f);
        TwistLimit(BodyJoint.ShoulderL, BodyJoint.ShoulderR, BodyJoint.WristL, BodyJoint.WristR, 110f);
    }

    private void TwistLimit(BodyJoint a1, BodyJoint a2, BodyJoint b1, BodyJoint b2, float maxDeg)
    {
        int l1 = (int)a1, r1 = (int)a2, l2 = (int)b1, r2 = (int)b2;
        Vector3 u = X[l1] - X[r1], v = X[l2] - X[r2];
        float lu = u.Length(), lv = v.Length();
        if (lu < 1e-5f || lv < 1e-5f) return;
        Vector3 uh = u / lu, vh = v / lv;
        float angle = MathF.Acos(Math.Clamp(Vector3.Dot(uh, vh), -1f, 1f));
        float max = maxDeg * (MathF.PI / 180f);
        if (angle <= max) return;
        Vector3 axis = Vector3.Cross(uh, vh);
        if (axis.LengthSquared() < 1e-10f) axis = Vector3.UnitY;
        axis = Vector3.Normalize(axis);
        float excess = (angle - max) * 0.25f; // gradual: a hard snap here spins the whole body in one frame
        float wu = _invMass[l1] + _invMass[r1], wv = _invMass[l2] + _invMass[r2];
        if (wu + wv <= 0f) return;
        float shareU = wu / (wu + wv);
        RotatePair(l1, r1, axis, excess * shareU);
        RotatePair(l2, r2, axis, -excess * (1f - shareU));
    }

    private void RotatePair(int l, int r, Vector3 axis, float angle)
    {
        float wl = _invMass[l], wr = _invMass[r];
        if (wl + wr <= 0f || MathF.Abs(angle) < 1e-7f) return;
        Vector3 u = X[l] - X[r];
        Vector3 delta = Vector3.Transform(u, Quaternion.CreateFromAxisAngle(axis, angle)) - u;
        Push(l, delta * (wl / (wl + wr)));
        Push(r, -delta * (wr / (wl + wr)));
    }

    private static int RigidIndex(BodyJoint a, BodyJoint b)
    {
        for (int k = 0; k < Rigid.Length; k++)
            if ((Rigid[k].A == a && Rigid[k].B == b) || (Rigid[k].A == b && Rigid[k].B == a)) return k;
        throw new InvalidOperationException("no such rigid link");
    }

    private void LimbLimit(BodyJoint js, BodyJoint je, BodyJoint jw, float minDeg, float maxDeg)
    {
        float upper = _rigidRest[RigidIndex(js, je)], lower = _rigidRest[RigidIndex(je, jw)];
        Distance((int)js, (int)jw, Reach(upper, lower, minDeg), Reach(upper, lower, maxDeg));
    }

    // ---------------------------------------------------------------- drifts (momentum-free corrections)

    /// <summary>Shifts a particle and its previous position together so the move never becomes velocity.</summary>
    private void Drift(int i, Vector3 delta, float maxStep)
    {
        if (_invMass[i] <= 0f) return;
        float len = delta.Length();
        if (len < 1e-9f) return;
        if (len > maxStep) delta *= maxStep / len;
        X[i] += delta;
        _prev[i] += delta;
    }

    private void ApplyDrifts(TentacleSuspensionSettings s, Vector3 forward, Quaternion pelvisTurn, Quaternion chestTurn, float floorY, float h)
    {
        float maxStep = 8f * _bodyScale * h;
        for (int side = 0; side < 2; side++)
        {
            bool left = side == 0;
            FoldDrift(left ? BodyJoint.ShoulderL : BodyJoint.ShoulderR, left ? BodyJoint.ElbowL : BodyJoint.ElbowR,
                left ? BodyJoint.WristL : BodyJoint.WristR, forward, chestTurn, true, maxStep);
            FoldDrift(left ? BodyJoint.HipL : BodyJoint.HipR, left ? BodyJoint.KneeL : BodyJoint.KneeR,
                left ? BodyJoint.AnkleL : BodyJoint.AnkleR, forward, pelvisTurn, false, maxStep);
            ConeDrift((int)(left ? BodyJoint.HipL : BodyJoint.HipR), (int)(left ? BodyJoint.KneeL : BodyJoint.KneeR), pelvisTurn, 105f, maxStep);
        }
        if (s.Floor) PlantFeet(s, floorY, h);
    }

    /// <summary>Eases the elbow/knee apex onto the anatomical side of the shoulder/hip–wrist/ankle line.</summary>
    private void FoldDrift(BodyJoint js, BodyJoint je, BodyJoint jw, Vector3 forward, Quaternion parentTurn, bool isArm, float maxStep)
    {
        int s = (int)js, e = (int)je, w = (int)jw;
        Vector3 defaultFold = isArm ? forward : -forward;
        Vector3 fold0 = TentacleHingeMath.FoldReference(_base[s], _base[e], _base[w], defaultFold, out _);
        Vector3 goalAxis = Vector3.Transform(TentaclePoseMath.NormalizeOr(_base[e] - _base[s], Vector3.UnitY), parentTurn);
        Vector3 goalFold = Vector3.Transform(fold0, parentTurn);
        Vector3 axisNow = TentaclePoseMath.NormalizeOr(X[e] - X[s], goalAxis);
        // Parallel-transport the animated fold direction from the animated limb axis to the current axis.
        Vector3 foldNow = Vector3.Transform(goalFold, TentaclePoseMath.Swing(goalAxis, axisNow, goalFold));
        Vector3 apex = -TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(foldNow, axisNow), -defaultFold);

        Vector3 chord = X[w] - X[s];
        float chordLen = chord.Length();
        if (chordLen < 1e-6f) return;
        Vector3 chordDir = chord / chordLen;
        Vector3 offset = X[e] - (X[s] + chordDir * Vector3.Dot(X[e] - X[s], chordDir));
        float side = Vector3.Dot(offset, apex);
        float margin = 0.004f * _bodyScale;
        if (side < margin) Drift(e, apex * ((margin - side) * 0.30f), maxStep);
    }

    private void ConeDrift(int apex, int tip, Quaternion parentTurn, float maxDeg, float maxStep)
    {
        Vector3 goalDir = Vector3.Transform(TentaclePoseMath.NormalizeOr(_base[tip] - _base[apex], -Vector3.UnitY), parentTurn);
        Vector3 d = X[tip] - X[apex];
        float len = d.Length();
        if (len < 1e-6f) return;
        Vector3 dir = d / len;
        float angle = MathF.Acos(Math.Clamp(Vector3.Dot(dir, goalDir), -1f, 1f));
        float max = maxDeg * (MathF.PI / 180f);
        if (angle <= max) return;
        Vector3 axis = Vector3.Cross(goalDir, dir);
        if (axis.LengthSquared() < 1e-10f) return;
        Vector3 clamped = Vector3.Transform(dir, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), max - angle)) * len;
        Drift(tip, (X[apex] + clamped - X[tip]) * 0.30f, maxStep);
    }

    private void SolveCollisions(TentacleSuspensionSettings s, float floorY)
    {
        float scale = _bodyScale;
        Vector3 a = X[(int)BodyJoint.Pelvis];
        Vector3 b = X[(int)BodyJoint.Chest];
        float torsoRadius = 0.135f * scale;
        BodyJoint[] limbs =
        {
            BodyJoint.ElbowL, BodyJoint.ElbowR, BodyJoint.WristL, BodyJoint.WristR,
            BodyJoint.KneeL, BodyJoint.KneeR, BodyJoint.AnkleL, BodyJoint.AnkleR, BodyJoint.ToeL, BodyJoint.ToeR,
        };
        foreach (BodyJoint j in limbs)
        {
            int i = (int)j;
            if (_invMass[i] <= 0f) continue;
            // Torso capsule (pelvis→chest). Thin capsule keeps the sides clear for arms hanging beside the body.
            PushOutOfCapsule(i, a, b, torsoRadius + Radius(i) * 0.5f);
            // Head sphere.
            PushOutOfSphere(i, X[(int)BodyJoint.Head] + (X[(int)BodyJoint.Head] - X[(int)BodyJoint.Neck]) * 0.5f, 0.105f * scale + Radius(i) * 0.5f);
        }
        SeparatePair(BodyJoint.WristL, BodyJoint.WristR, 0.07f * scale);
        SeparatePair(BodyJoint.ElbowL, BodyJoint.ElbowR, 0.10f * scale);
        SeparatePair(BodyJoint.KneeL, BodyJoint.KneeR, 0.11f * scale);
        SeparatePair(BodyJoint.AnkleL, BodyJoint.AnkleR, 0.09f * scale);
        SeparatePair(BodyJoint.ToeL, BodyJoint.ToeR, 0.07f * scale);

        if (s.Floor)
        {
            for (int i = 0; i < N; i++)
            {
                float minY = floorY + Radius(i);
                if (X[i].Y < minY && _invMass[i] > 0f) X[i].Y = minY;
            }
        }
    }

    private void ClampFloor(float floorY)
    {
        for (int i = 0; i < N; i++)
        {
            float minY = floorY + Radius(i);
            if (X[i].Y < minY && _invMass[i] > 0f) X[i].Y = minY;
        }
    }

    private void PlantFeet(TentacleSuspensionSettings s, float floorY, float h)
    {
        if (s.FootPlant <= 0f) return;
        float maxStep = 3f * _bodyScale * h;
        foreach (BodyJoint j in new[] { BodyJoint.AnkleL, BodyJoint.AnkleR, BodyJoint.ToeL, BodyJoint.ToeR })
        {
            int i = (int)j;
            if (_invMass[i] <= 0f || _pinStrength[i] > 0f) continue;
            // Only while the foot actually rests on the floor and the body is not being hoisted off it.
            if (X[i].Y > floorY + Radius(i) + 0.03f * _bodyScale) continue;
            float rate = 24f * s.FootPlant * (1f - _limp[i] * 0.55f);
            Vector3 toBase = new Vector3(_base[i].X - X[i].X, 0f, _base[i].Z - X[i].Z) * (1f - MathF.Exp(-rate * h));
            Drift(i, toBase, maxStep);
        }
    }

    private void PushOutOfCapsule(int i, Vector3 a, Vector3 b, float radius)
    {
        Vector3 ab = b - a;
        float len2 = ab.LengthSquared();
        if (len2 < 1e-10f) { PushOutOfSphere(i, a, radius); return; }
        float t = Math.Clamp(Vector3.Dot(X[i] - a, ab) / len2, 0f, 1f);
        PushOutOfSphere(i, a + ab * t, radius);
    }

    private void PushOutOfSphere(int i, Vector3 center, float radius)
    {
        Vector3 d = X[i] - center;
        float len = d.Length();
        if (len >= radius) return;
        Push(i, len < 1e-6f ? Vector3.UnitX * radius : d / len * radius - d);
    }

    private void SeparatePair(BodyJoint ja, BodyJoint jb, float minDistance)
    {
        int a = (int)ja, b = (int)jb;
        float wa = _invMass[a], wb = _invMass[b];
        if (wa + wb <= 0f) return;
        Vector3 d = X[b] - X[a];
        float len = d.Length();
        if (len >= minDistance) return;
        Vector3 n = len < 1e-6f ? Vector3.UnitX : d / len;
        Vector3 corr = n * ((minDistance - len) / (wa + wb));
        Push(a, -corr * wa);
        Push(b, corr * wb);
    }

    // ---------------------------------------------------------------- diagnostics

    private void MeasureLoad(ReadOnlySpan<SuspensionHold> holds, TentacleSuspensionSettings s, float dt)
    {
        // Static estimate: each pinned joint carries the weight of the body it is the sole support for,
        // shared in proportion to grip. Smoothed so tentacle strain visuals do not flicker.
        float pinned = 0f;
        for (int i = 0; i < N; i++) pinned += _pinStrength[i];
        float weightFraction = 0f;
        for (int i = 0; i < N; i++) if (_pinStrength[i] <= 0f) weightFraction += Mass[i];
        float lift = Math.Clamp(1f - (HasGroundContact ? 0.5f : 0f), 0f, 1f);
        for (int i = 0; i < N; i++)
        {
            float target = _pinStrength[i] > 0f && pinned > 0f
                ? _pinStrength[i] / pinned * (weightFraction / TotalMass) * lift * (_limp[i] > 0f ? 1f : 0f) * (s.Gravity > 0f ? 1f : 0f)
                : 0f;
            _load[i] += (target - _load[i]) * Math.Clamp(dt * 6f, 0f, 1f);
        }
        HasGroundContact = false;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static Vector3 LimitSpeed(Vector3 v, float max)
    {
        float l2 = v.LengthSquared();
        return l2 > max * max ? v * (max / MathF.Sqrt(l2)) : v;
    }
}
