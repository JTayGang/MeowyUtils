namespace RealDebuffs.Effects.Framework.Anatomy;

public sealed class TailSettings
{
    public bool Enabled = true;
    /// How quickly each joint springs back to the animation's shape (rad/s). Lower is looser.
    public float Stiffness = 12f;
    /// How fast swinging dies away (1/s).
    public float Damping = 5f;
    /// Downward pull, m/s².
    public float Gravity = 2f;

    public TailSettings Clone() => (TailSettings)MemberwiseClone();
}

/// The tail as a chain of points in the world. Each joint is drawn toward where the animation would put it relative to the
/// joint before, keeps its own momentum, and keeps its length; the bones are then turned to follow the points.
public sealed class TailSim
{
    const float Substep = 1f / 120f;
    readonly int[] _bones;
    readonly Vector3[] _position, _previous, _shape;
    readonly float[] _length;
    float _step = Substep;   // length of the last substep, to carry momentum across uneven frame rates
    const float Inertia = 0.22f, Trailing = 0.15f;
    Vector3 _travel;         // of the root, in the last substep
    bool _running;

    TailSim(int[] bones)
    {
        _bones = bones;
        // One more point than bones: the last bone needs something to point at.
        _position = new Vector3[bones.Length + 1];
        _previous = new Vector3[bones.Length + 1];
        _shape = new Vector3[bones.Length + 1];
        _length = new float[bones.Length + 1];
    }

    /// Null when the skeleton has no tail worth simulating.
    public static TailSim? Find(TentacleModelPose pose, Func<string, int> find)
    {
        var bones = new List<int>();
        foreach (char c in "abcde")
        {
            int b = find("n_sippo_" + c);
            if (b < 0 || b >= pose.Count || (bones.Count > 0 && !pose.IsDescendant(bones[^1], b))) break;
            bones.Add(b);
        }
        return bones.Count >= 3 ? new TailSim(bones.ToArray()) : null;
    }

    public void Reset() => _running = false;

    /// pose: this frame's animated (or posed) skeleton, edited in place. world: model to world. floorY: ground in world space.
    /// capsules: thick lines the tail may not enter (the legs and hips), in world space.
    public void Step(TentacleModelPose pose, Func<Vector3, Vector3> toWorld, Func<Vector3, Vector3> toModel, float floorY,
        float dt, TailSettings settings, ReadOnlySpan<(Vector3 A, Vector3 B, float Radius)> capsules = default, float amount = 1f)
    {
        int n = _bones.Length;
        for (int i = 0; i < n; i++) _shape[i] = toWorld(pose.Position[_bones[i]]);
        _shape[n] = _shape[n - 1] + (_shape[n - 1] - _shape[n - 2]) * 0.8f;
        for (int i = 1; i <= n; i++) _length[i] = Vector3.Distance(_shape[i - 1], _shape[i]);

        // A teleport or a long hitch starts over from the animation instead of flinging the tail across the world.
        if (!_running || !TentaclePoseMath.IsFinite(_position[0]) || Vector3.Distance(_position[0], _shape[0]) > 1.5f || dt > 0.25f)
        {
            _shape.CopyTo(_position, 0);
            _shape.CopyTo(_previous, 0);
            _step = Substep;
            _travel = Vector3.Zero;
            _running = true;
            return;
        }

        // Substeps fill the frame exactly, so the tail never lags a frame behind its own root at high frame rates.
        float frame = Math.Clamp(dt, 0f, 0.1f);
        Vector3 rootFrom = _position[0];
        int steps = frame > 1e-4f ? (int)Ceiling(frame / Substep) : 0;
        float h = steps > 0 ? frame / steps : Substep;
        // A spring's pull grows with the square of the step; written this way it is the same at any frame rate and stays stable.
        float keep = Exp(-Max(0f, settings.Damping) * h), springing = Max(0f, settings.Stiffness) * h, pull = 1f - Exp(-springing * springing);
        for (int step = 1; step <= steps; step++)
        {
            _previous[0] = _position[0];
            _position[0] = Vector3.Lerp(rootFrom, _shape[0], step / (float)steps);
            // The whole tail goes along with the character, trailing only a little; a start or a stop, which in the game takes a
            // frame, throws it by a part of the change in speed and no more, or it would fly out a metre.
            Vector3 travel = _position[0] - _previous[0], before = _travel * (h / _step);
            Vector3 jolt = (travel - before) * Inertia + travel * (Trailing * (1f - keep));
            _travel = travel;
            for (int i = 1; i <= n; i++)
            {
                Vector3 p = _position[i];
                Vector3 own = (p - _previous[i]) * (h / _step) - before - jolt;
                Vector3 moved = p + travel + own * keep - Vector3.UnitY * (settings.Gravity * h * h);
                Vector3 rest = _position[i - 1] + (_shape[i] - _shape[i - 1]);
                moved = Vector3.Lerp(moved, rest, pull);
                _previous[i] = p;

                foreach (var (a, b, radius) in capsules)
                {
                    Vector3 ab = b - a;
                    float t = Saturate(Vector3.Dot(moved - a, ab) / Max(1e-6f, ab.LengthSquared()));
                    Vector3 off = moved - (a + ab * t);
                    float d = off.Length();
                    if (d < radius && d > 1e-5f && i > 1) moved += off * ((radius - d) / d);
                }
                if (moved.Y < floorY + 0.025f && i > 1) moved.Y = floorY + 0.025f;

                Vector3 from = moved - _position[i - 1];
                float length = from.Length();
                if (length > 1e-6f) moved = _position[i - 1] + from * (_length[i] / length);
                _position[i] = moved;
            }
            _step = h;
        }

        // Turn each bone, root first, to point at the next simulated point.
        for (int i = 0; i < n; i++)
        {
            int bone = _bones[i];
            Vector3 origin = pose.Position[bone];
            Vector3 now = (i + 1 < n ? pose.Position[_bones[i + 1]] : origin + (origin - pose.Position[_bones[i - 1]]) * 0.8f) - origin;
            Vector3 wanted = toModel(_position[i + 1]) - origin;
            pose.RotateSubtree(bone, origin, Quaternion.Slerp(Quaternion.Identity, TentaclePoseMath.Swing(now, wanted), amount));
        }
    }
}
