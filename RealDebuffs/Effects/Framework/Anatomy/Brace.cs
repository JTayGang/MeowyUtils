namespace RealDebuffs.Effects.Framework.Anatomy;

/// What a person does when something hauls on a limb: the hips are dragged off balance and sink, the chest leans the other way, the
/// standing leg bends under it with its foot planted, and free arms go out for balance. Works through the ragdoll's own means (soft
/// pins, and how much of each segment is simulated), so joint limits hold and a pull that stops leaves the animation as it was.
public sealed class Brace
{
    /// How many holds Apply may add beyond the ones it is given.
    public const int Pins = 2;
    /// How limp the muscles go at full brace: stiffer than this and the standing leg will not give.
    public const float Slack = 0.62f;

    Vector3 _hips, _hipsSpeed, _chest, _chestSpeed;
    float _level, _time;

    /// How far the body is braced, 0..1.
    public float Level => _level;

    public void Reset() { _hips = _hipsSpeed = _chest = _chestSpeed = Vector3.Zero; _level = 0f; }

    /// pull: how far each held limb is dragged (world, yalms; left and right wrist, left and right ankle), zero when it is free.
    /// holds starts with the hold controller's own, count of them; returns how many there are after. balance scales what the free arms do (0 leaves them to the animation).
    public int Apply(float dt, RagdollAnimation anim, ReadOnlySpan<Vector3> pull, Span<SuspensionHold> holds, int count, Span<float> influence, in BodyMetrics body, float lift, float balance)
    {
        dt = Math.Clamp(dt, 0f, 0.05f);
        _time += dt;
        float scale = body.Scale;
        Vector3 arms = pull[0] + pull[1], legs = pull[2] + pull[3];
        arms.Y = 0f; legs.Y = 0f;
        float strain = Saturate((arms.Length() + legs.Length()) / (0.34f * scale)) * (1f - Saturate(lift * 4f));

        // off balance: loosely sprung, so a yank staggers the body past where a steady haul would hold it
        Vector3 hips = legs * 0.34f - arms * 0.10f, chest = legs * -0.16f + arms * 0.30f;
        hips.Y = -0.085f * scale * strain;
        chest.Y = hips.Y * 1.15f;
        Swing(ref _hips, ref _hipsSpeed, Limit(hips, 0.17f * scale), 8.5f, 0.42f, dt);
        Swing(ref _chest, ref _chestSpeed, Limit(chest, 0.19f * scale), 7.0f, 0.38f, dt);
        _level += (strain - _level) * (1f - Exp(-dt * (strain > _level ? 9f : 4f)));
        if (_level < 0.02f && _hips.LengthSquared() < 1e-6f || lift > 0.25f) return count;

        float on = Saturate(_level * 2.5f) * (1f - Saturate(lift * 4f));
        int n = count;
        n = Pin(holds, n, BodyJoint.Pelvis, anim.World(BodyJoint.Pelvis) + _hips, 0.75f * on);
        n = Pin(holds, n, BodyJoint.Chest, anim.World(BodyJoint.Chest) + _chest, 0.55f * on);
        for (int seg = 0; seg <= 3; seg++) influence[seg] = Max(influence[seg], 0.85f * on);
        influence[4] = Max(influence[4], 0.45f * on); influence[5] = Max(influence[5], 0.30f * on);

        for (int side = 0; side < 2; side++)
        {
            // the foot nothing has hold of stays where the animation plants it, and the leg above it gives
            if (!holds[2 + side].Active)
            {
                holds[2 + side] = new SuspensionHold { Active = true, Joint = side == 0 ? BodyJoint.AnkleL : BodyJoint.AnkleR, Anchor = anim.World(side == 0 ? BodyJoint.AnkleL : BodyJoint.AnkleR), Grip = on };
                influence[12 + side] = Max(influence[12 + side], on); influence[14 + side] = Max(influence[14 + side], on);
            }
            if (!holds[side].Active && balance > 0.01f)
            {
                BodyJoint wrist = side == 0 ? BodyJoint.WristL : BodyJoint.WristR, shoulder = side == 0 ? BodyJoint.ShoulderL : BodyJoint.ShoulderR;
                BodyJoint other = side == 0 ? BodyJoint.ShoulderR : BodyJoint.ShoulderL;
                Vector3 across = anim.World(shoulder) - anim.World(other); across.Y = 0f;
                Vector3 outward = TentaclePoseMath.NormalizeOr(across, Vector3.UnitX), away = TentaclePoseMath.NormalizeOr(-(legs + arms), Vector3.Zero);
                float reach = body.ArmLengthFor(side), wave = 0.10f * Sin(_time * 7.3f + side * 2.4f);
                Vector3 up = new(0f, reach * (-0.30f + wave), 0f);
                Vector3 want = anim.World(shoulder) + _chest + outward * (reach * 0.74f) + away * (reach * 0.22f) + up;
                float k = balance * Smooth(Saturate((_level - 0.25f) / 0.6f));
                if (k <= 0.01f) continue;
                holds[side] = new SuspensionHold { Active = true, Joint = wrist, Anchor = Vector3.Lerp(anim.World(wrist) + _chest, want, k), Grip = Saturate(k * 1.5f) * 0.6f };
                influence[6 + side] = Max(influence[6 + side], k); influence[8 + side] = Max(influence[8 + side], k); influence[10 + side] = Max(influence[10 + side], 0.5f * k);
            }
        }
        return n;
    }

    /// One pin per joint: a hold already on it keeps it.
    static int Pin(Span<SuspensionHold> holds, int n, BodyJoint joint, Vector3 at, float grip)
    {
        for (int i = 0; i < n; i++) if (holds[i].Active && holds[i].Joint == joint) return n;
        if (n >= holds.Length) return n;
        holds[n] = new SuspensionHold { Active = true, Joint = joint, Anchor = at, Grip = grip };
        return n + 1;
    }

    static Vector3 Limit(Vector3 v, float most) { float l = v.Length(); return l > most ? v * (most / l) : v; }

    static void Swing(ref Vector3 x, ref Vector3 v, Vector3 to, float omega, float damp, float dt)
    {
        v += ((to - x) * (omega * omega) - v * (2f * damp * omega)) * dt;
        x += v * dt;
    }
}
