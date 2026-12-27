namespace FPSBooster;

/// The posed body as world-space capsules, so tentacle strands can go round it instead of through it.
public sealed class TentacleBodyShape
{
    public struct Capsule
    {
        public Vector3 A, B;
        public float Radius;
        /// Limb (0 left forearm, 1 right forearm, 2 left shin, 3 right shin) this capsule is part of, so its own coil ignores it; -1 = none.
        public int Limb;
        /// Limb whose elbow or knee this capsule meets: ignored by the last links before that limb's coil; -1 = none.
        public int Junction;
    }

    public const int MaxCapsules = 18;
    public readonly Capsule[] Capsules = new Capsule[MaxCapsules];
    public int Count { get; private set; }

    public void Clear() => Count = 0;

    /// joints are world positions indexed by BodyJoint. Missing or non-finite samples are skipped independently,
    /// so one unavailable extremity does not disable collision for the rest of the posed body.
    public void Build(ReadOnlySpan<Vector3> joints, float clearance)
    {
        Count = 0;
        Vector3 J(ReadOnlySpan<Vector3> source, int index)
            => (uint)index < (uint)source.Length ? source[index] : new Vector3(float.NaN);

        Vector3 pelvis = J(joints, (int)BodyJoint.Pelvis);
        Vector3 spine2 = J(joints, (int)BodyJoint.Spine2);
        Vector3 neck = J(joints, (int)BodyJoint.Neck);
        float torsoLength = 0f;
        int torsoSegments = 0;
        if (TryLength(pelvis, spine2, out float lower)) { torsoLength += lower; torsoSegments++; }
        if (TryLength(spine2, neck, out float upper)) { torsoLength += upper; torsoSegments++; }
        // If only one torso span is present, use it as an estimate of half the torso rather than letting
        // a missing sample collapse every other capsule to the minimum size.
        float scale = torsoSegments == 0 ? 1f
            : Math.Clamp((torsoLength * 2f / torsoSegments) / 0.55f, 0.4f, 2f);
        float safeClearance = Math.Clamp(float.IsFinite(clearance) ? clearance : 1f, 0.25f, 2f);
        float r = scale * safeClearance;

        Vector3 chest = J(joints, (int)BodyJoint.Chest), head = J(joints, (int)BodyJoint.Head);
        Add(J(joints, (int)BodyJoint.HipL), J(joints, (int)BodyJoint.HipR), 0.095f * r);
        Add(pelvis, spine2, 0.11f * r);
        Add(spine2, neck, 0.11f * r);
        // The ribcage is wider than it is deep, which one capsule down the spine misses.
        Add(Vector3.Lerp(chest, J(joints, (int)BodyJoint.ShoulderL), 0.55f),
            Vector3.Lerp(chest, J(joints, (int)BodyJoint.ShoulderR), 0.55f), 0.09f * r);
        Add(neck, head, 0.05f * r);
        Vector3 crown = TentaclePoseMath.NormalizeOr(head - neck, Vector3.UnitY) * scale;
        Add(head + crown * 0.02f, head + crown * 0.10f, 0.10f * r);

        for (int side = 0; side < 2; side++)
        {
            int arm = side, leg = 2 + side;
            Vector3 shoulder = J(joints, (int)BodyJoint.ShoulderL + side);
            Vector3 elbow = J(joints, (int)BodyJoint.ElbowL + side);
            Vector3 wrist = J(joints, (int)BodyJoint.WristL + side);
            Vector3 hip = J(joints, (int)BodyJoint.HipL + side);
            Vector3 knee = J(joints, (int)BodyJoint.KneeL + side);
            Vector3 ankle = J(joints, (int)BodyJoint.AnkleL + side);
            Vector3 toe = J(joints, (int)BodyJoint.ToeL + side);
            Add(shoulder, elbow, 0.045f * r, junction: arm);
            Add(elbow, wrist, 0.035f * r, limb: arm);
            Add(wrist, wrist + TentaclePoseMath.NormalizeOr(wrist - elbow, -Vector3.UnitY) * (0.09f * scale), 0.035f * r, limb: arm);
            Add(hip, knee, 0.075f * r, junction: leg);
            Add(knee, ankle, 0.05f * r, limb: leg);
            Add(ankle, toe, 0.04f * r, limb: leg);
        }
    }

    static bool TryLength(Vector3 a, Vector3 b, out float length)
    {
        length = 0f;
        if (!TentaclePoseMath.IsFinite(a) || !TentaclePoseMath.IsFinite(b)) return false;
        length = Vector3.Distance(a, b);
        return float.IsFinite(length) && length > 0.02f;
    }

    public void Add(Vector3 a, Vector3 b, float radius, int limb = -1, int junction = -1)
    {
        if (Count >= MaxCapsules || !TentaclePoseMath.IsFinite(a) || !TentaclePoseMath.IsFinite(b)
            || !float.IsFinite(radius) || radius <= 1e-4f) return;
        Capsules[Count++] = new Capsule { A = a, B = b, Radius = radius, Limb = limb, Junction = junction };
    }

    /// Closest points of segment p0-p1 and a capsule's axis: t along the link, q on the axis. Returns the distance.
    public static float Closest(Vector3 p0, Vector3 p1, Vector3 a, Vector3 b, out float t, out Vector3 q)
    {
        if (!TentaclePoseMath.IsFinite(p0) || !TentaclePoseMath.IsFinite(p1)
            || !TentaclePoseMath.IsFinite(a) || !TentaclePoseMath.IsFinite(b))
        {
            t = 0f;
            q = TentaclePoseMath.IsFinite(a) ? a : Vector3.Zero;
            return float.PositiveInfinity;
        }

        Vector3 d1 = p1 - p0, d2 = b - a, w = p0 - a;
        float aa = d1.LengthSquared(), ee = d2.LengthSquared(), f = Vector3.Dot(d2, w), u;
        if (!float.IsFinite(aa) || !float.IsFinite(ee) || !float.IsFinite(f))
        {
            t = 0f; q = a;
            return float.PositiveInfinity;
        }
        if (aa <= 1e-10f) { t = 0f; u = ee > 1e-10f ? Saturate(f / ee) : 0f; }
        else
        {
            float c = Vector3.Dot(d1, w);
            if (ee <= 1e-10f) { u = 0f; t = Saturate(-c / aa); }
            else
            {
                float bb = Vector3.Dot(d1, d2), denom = aa * ee - bb * bb;
                t = denom > 1e-10f ? Saturate((bb * f - c * ee) / denom) : 0f;
                u = (bb * t + f) / ee;
                if (u < 0f) { u = 0f; t = Saturate(-c / aa); }
                else if (u > 1f) { u = 1f; t = Saturate((bb - c) / aa); }
            }
        }
        q = a + d2 * u;
        float distance = Vector3.Distance(p0 + d1 * t, q);
        return float.IsFinite(distance) ? distance : float.PositiveInfinity;
    }

    /// How deep the segment p0-p1, as a tube of the given radius, sits in any capsule that does not belong to limb.
    public float Penetration(Vector3 p0, Vector3 p1, float tube, int limb)
    {
        if (!TentaclePoseMath.IsFinite(p0) || !TentaclePoseMath.IsFinite(p1) || !float.IsFinite(tube) || tube < 0f) return 0f;
        float worst = 0f;
        for (int c = 0; c < Count; c++)
        {
            ref readonly Capsule cap = ref Capsules[c];
            if (limb >= 0 && cap.Limb == limb) continue;
            if (!TentaclePoseMath.IsFinite(cap.A) || !TentaclePoseMath.IsFinite(cap.B) || !float.IsFinite(cap.Radius) || cap.Radius <= 0f) continue;
            float penetration = cap.Radius + tube - Closest(p0, p1, cap.A, cap.B, out _, out _);
            if (float.IsFinite(penetration)) worst = Max(worst, penetration);
        }
        return worst;
    }
}

/// One strand's collision with the body. Prepare once per frame, Route the guide curve, then the strand calls Resolve after every sub-step.
public sealed class TentacleBodyCollider : IStrandCollider
{
    const int MaxPairs = 24 * TentacleBodyShape.MaxCapsules; // every link against every capsule: none is ever silently dropped
    readonly int[] _link = new int[MaxPairs], _capsule = new int[MaxPairs];
    int _pairs, _freeEnd, _exempt = -1;
    float[] _tube = Array.Empty<float>();
    // Last frame's detour per node, so the route keeps to the side it chose and can only change gradually.
    Vector3[] _detour = Array.Empty<Vector3>(), _raw = Array.Empty<Vector3>(), _offset = Array.Empty<Vector3>();
    TentacleBodyShape? _body;
    Vector3 _root;

    /// Nodes from freeEnd on are the coil (already laid on the skin) and are never moved. limb is the one this strand holds or is after.
    public void Prepare(TentacleBodyShape body, int nodes, int freeEnd, int limb, float baseRadius, Vector3 root)
    {
        _body = body; _root = TentaclePoseMath.IsFinite(root) ? root : Vector3.Zero; _exempt = limb;
        nodes = Math.Max(0, nodes);
        _freeEnd = nodes == 0 ? 0 : Math.Clamp(freeEnd, 1, nodes);
        if (_tube.Length != nodes) { _tube = new float[nodes]; _detour = new Vector3[nodes]; _raw = new Vector3[nodes]; _offset = new Vector3[nodes]; }
        float radius = float.IsFinite(baseRadius) && baseRadius > 0f ? Math.Clamp(baseRadius, 0.001f, 0.5f) : 0.03f;
        for (int i = 0; i < nodes; i++)
        {
            float t = nodes > 1 ? i / (nodes - 1f) : 0f;
            _tube[i] = radius * TentacleProfile.Taper(t) * 0.85f;
        }
        _pairs = 0;
    }

    bool Applies(in TentacleBodyShape.Capsule cap, int link)
        => !(_exempt >= 0 && (cap.Limb == _exempt || cap.Junction == _exempt && link >= _freeEnd - 4));

    /// Lists the link/capsule pairs near enough to touch this frame, from where the strand is now and where its guide wants it.
    public void Gather(ReadOnlySpan<Vector3> strand, ReadOnlySpan<Vector3> guide)
    {
        _pairs = 0;
        if (_body == null) return;
        int available = Math.Min(strand.Length, guide.Length);
        for (int i = 0; i < available - 1 && i < _freeEnd && i < _tube.Length; i++)
            for (int c = 0; c < _body.Count && _pairs < MaxPairs; c++)
            {
                ref readonly TentacleBodyShape.Capsule cap = ref _body.Capsules[c];
                if (!Applies(cap, i) || !TentaclePoseMath.IsFinite(cap.A) || !TentaclePoseMath.IsFinite(cap.B)
                    || !float.IsFinite(cap.Radius) || cap.Radius <= 0f) continue;
                float reach = cap.Radius + _tube[i] + 0.15f;
                if (TentacleBodyShape.Closest(strand[i], strand[i + 1], cap.A, cap.B, out _, out _) > reach
                    && TentacleBodyShape.Closest(guide[i], guide[i + 1], cap.A, cap.B, out _, out _) > reach) continue;
                _link[_pairs] = i; _capsule[_pairs++] = c;
            }
    }

    /// Forgets the route taken so far, for a tentacle that starts afresh.
    public void Reset() => Array.Clear(_detour);

    const float DetourFade = 0.9f, DetourSmoothing = 0.22f, DetourResponse = 14f, DetourSpeed = 1.2f;
    const int RoutePasses = 4, CoilTaperNodes = 4;

    /// Bends the guide curve round the body. A point deep inside is sent out on the side the tentacle's root is on. The
    /// result is continuous in the inputs and in time: every step (push, smoothing, follow) varies smoothly as the body moves,
    /// so a strand grazing the body cannot flip between two routes on alternate frames.
    public void Route(Vector3[] guide, float floorY, float dt)
    {
        if (_body == null || guide.Length < 2 || _raw.Length < guide.Length || _offset.Length < guide.Length
            || _detour.Length < guide.Length || _tube.Length < guide.Length) return;
        int n = guide.Length, end = Math.Min(n, _freeEnd);
        if (end < 1) return;
        for (int i = 0; i < n; i++)
            if (!TentaclePoseMath.IsFinite(guide[i])) return; // don't poison the persistent detour with an unavailable sample
        float step = float.IsFinite(dt) ? Math.Clamp(dt, 0f, 0.1f) : 0f;
        for (int i = 0; i < n; i++)
        {
            _raw[i] = guide[i];
            _offset[i] = i > 0 && i < end ? _detour[i] * DetourFade : default; // fades once nothing is in the way
        }
        for (int pass = 0; pass < RoutePasses; pass++)
        {
            for (int i = 0; i < n; i++) guide[i] = _raw[i] + _offset[i];
            for (int i = 0; i < n - 1 && i < end; i++)
                for (int c = 0; c < _body.Count; c++)
                {
                    ref readonly TentacleBodyShape.Capsule cap = ref _body.Capsules[c];
                    if (!Applies(cap, i) || !TentaclePoseMath.IsFinite(cap.A) || !TentaclePoseMath.IsFinite(cap.B)
                        || !float.IsFinite(cap.Radius) || cap.Radius <= 0f) continue;
                    float radius = cap.Radius + _tube[i] + 0.012f;
                    // Cheap rejection before the segment test.
                    Vector3 mid = (guide[i] + guide[i + 1]) * 0.5f, centre = (cap.A + cap.B) * 0.5f;
                    float bound = radius + 0.5f * (Vector3.Distance(guide[i], guide[i + 1]) + Vector3.Distance(cap.A, cap.B));
                    if (Vector3.DistanceSquared(mid, centre) > bound * bound) continue;
                    float dist = TentacleBodyShape.Closest(guide[i], guide[i + 1], cap.A, cap.B, out float t, out Vector3 q);
                    if (dist >= radius) continue;

                    Vector3 axis = TentaclePoseMath.NormalizeOr(cap.B - cap.A, Vector3.UnitY);
                    Vector3 side = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(_root - q, axis),
                        TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(_detour[i], axis), TentaclePoseMath.SafePerpendicular(axis)));
                    Vector3 away = Vector3.Lerp(guide[i], guide[i + 1], t) - q;
                    Vector3 dir = TentaclePoseMath.NormalizeOr(away + side * (radius - dist), side);
                    Push(guide, i, t, dir * (radius - dist));
                }
            for (int i = 0; i < n; i++) _offset[i] = guide[i] - _raw[i];
            if (pass == RoutePasses - 1) break;
            // Spread each bump over its neighbours so the curve goes round the body in an arc, not with a kink. Applied to the
            // offset everywhere (not only where something was pushed this frame), so it cannot switch on and off.
            Vector3 previous = _offset[0];
            for (int i = 1; i < n - 1 && i < end; i++)
            {
                Vector3 here = _offset[i];
                _offset[i] = Vector3.Lerp(here, (previous + _offset[i + 1]) * 0.5f, DetourSmoothing);
                previous = here;
            }
        }
        // The route eases toward what it wants and never faster than DetourSpeed: a jump would yank the strand's links with it.
        float follow = 1f - Exp(-DetourResponse * step), most = DetourSpeed * step;
        for (int i = 0; i < n; i++)
        {
            Vector3 change = (_offset[i] - _detour[i]) * follow;
            float length = change.Length();
            if (length > most) change *= most / length;
            _detour[i] += change;
            // Tapered into the coil, which is already laid on the skin, instead of being cut off where it starts.
            float weight = i == 0 ? 0f : _freeEnd >= n ? 1f : Saturate((_freeEnd - i) / (float)CoilTaperNodes);
            guide[i] = _raw[i] + _detour[i] * weight;
            if (i > 0 && i < end && guide[i].Y < floorY) guide[i].Y = floorY;
        }
    }

    void Push(Vector3[] pts, int i, float t, Vector3 push)
    {
        float w0 = i > 0 && i < _freeEnd ? 1f - t : 0f;
        float w1 = i + 1 < _freeEnd && i + 1 < pts.Length ? t : 0f;
        float norm = w0 * w0 + w1 * w1;
        if (norm < 0.04f) return;
        if (w0 > 0f) pts[i] += push * (w0 / norm);
        if (w1 > 0f) pts[i + 1] += push * (w1 / norm);
    }

    /// The hard contact: whatever the springs and the moving body did, the strand ends the sub-step outside.
    public void Resolve(VerletStrand3 strand)
    {
        if (_body == null) return;
        Vector3[] pos = strand.Pos, prev = strand.Prev;
        for (int k = 0; k < _pairs; k++)
        {
            int i = _link[k];
            if (i < 0 || i + 1 >= pos.Length || i + 1 >= prev.Length || i >= _tube.Length || i >= _detour.Length) continue;
            if (!TentaclePoseMath.IsFinite(pos[i]) || !TentaclePoseMath.IsFinite(pos[i + 1])
                || !TentaclePoseMath.IsFinite(prev[i]) || !TentaclePoseMath.IsFinite(prev[i + 1])) continue;
            int capsuleIndex = _capsule[k];
            if ((uint)capsuleIndex >= (uint)_body.Count) continue;
            ref readonly TentacleBodyShape.Capsule cap = ref _body.Capsules[capsuleIndex];
            if (!TentaclePoseMath.IsFinite(cap.A) || !TentaclePoseMath.IsFinite(cap.B) || !float.IsFinite(cap.Radius) || cap.Radius <= 0f) continue;
            float radius = cap.Radius + _tube[i];
            float dist = TentacleBodyShape.Closest(pos[i], pos[i + 1], cap.A, cap.B, out float t, out Vector3 q);
            if (dist >= radius) continue;
            Vector3 dir = dist > 1e-4f ? (Vector3.Lerp(pos[i], pos[i + 1], t) - q) / dist
                : TentaclePoseMath.NormalizeOr(
                    TentaclePoseMath.ProjectOnPlane(_root - q, TentaclePoseMath.NormalizeOr(cap.B - cap.A, Vector3.UnitY)),
                    TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(_detour[i], TentaclePoseMath.NormalizeOr(cap.B - cap.A, Vector3.UnitY)),
                        TentaclePoseMath.SafePerpendicular(TentaclePoseMath.NormalizeOr(cap.B - cap.A, Vector3.UnitY))));

            float w0 = i > 0 && i < _freeEnd ? 1f - t : 0f;
            float w1 = i + 1 < _freeEnd && !(strand.PinEnd && i + 1 == strand.Count - 1) ? t : 0f;
            float norm = w0 * w0 + w1 * w1;
            if (norm < 0.04f) continue;
            // Capped, so a strand the body has swept onto is eased out rather than popped.
            float depth = Min((radius - dist) * 0.5f, 0.01f);
            if (w0 > 0f) Contact(pos, prev, i, dir, depth * (w0 / norm));
            if (w1 > 0f) Contact(pos, prev, i + 1, dir, depth * (w1 / norm));
        }
    }

    static void Contact(Vector3[] pos, Vector3[] prev, int i, Vector3 dir, float depth)
    {
        pos[i] += dir * depth;
        prev[i] += dir * depth;                               // a correction is not a velocity
        float inward = Vector3.Dot(pos[i] - prev[i], dir);
        if (inward < 0f) prev[i] += dir * inward;              // and nothing keeps pressing in
    }
}
