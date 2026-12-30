using System.Globalization;
using System.Text;

namespace RealDebuffs.Effects.Framework.Anatomy;

/// Writes a posed skeleton in LivePose's form, so that SimpleHeels can carry it to people who sync with the player.
/// LivePose applies, bone by bone from the root: add a model-space offset, then turn by a rotation in the bone's own frame,
/// each carrying the bone's children along. So each bone only needs what its parents have not already given it.
public static class PoseEncoder
{
    /// animated: the pose the viewer's game will have before LivePose acts. posed: what it should show.
    /// Null when nothing differs.
    public static string? Encode(TentacleModelPose animated, TentacleModelPose posed, IReadOnlyList<string?> names)
    {
        var entries = new StringBuilder();
        int written = 0;
        for (int b = 0; b < posed.Count && b < names.Count; b++)
        {
            if (names[b] is not { Length: > 0 } name) continue;
            Quaternion carried = animated.Rotation[b];
            Vector3 at = animated.Position[b];
            int parent = posed.Parent[b];
            if (parent >= 0)
            {
                Quaternion turn = Quaternion.Normalize(posed.Rotation[parent] * Quaternion.Conjugate(animated.Rotation[parent]));
                carried = Quaternion.Normalize(turn * carried);
                at = posed.Position[parent] + Vector3.Transform(animated.Position[b] - animated.Position[parent], turn);
            }

            Vector3 move = posed.Position[b] - at;
            Quaternion own = Quaternion.Normalize(Quaternion.Conjugate(carried) * posed.Rotation[b]);
            if (own.W < 0f) own = Quaternion.Negate(own);
            bool moves = move.LengthSquared() > 1e-6f, turns = own.W < 0.999998f;
            if (!moves && !turns) continue;
            if (!moves) move = Vector3.Zero;
            if (!turns) own = Quaternion.Identity;
            if (!TentaclePoseMath.IsFinite(move) || !TentaclePoseMath.IsFinite(own)) continue;

            if (written++ > 0) entries.Append(',');
            entries.Append("{\"BonePoseInfoId\":{\"BoneName\":\"").Append(name).Append("\",\"Partial\":0,\"Slot\":0},\"Stacks\":[{\"Transform\":{")
                .Append("\"Position\":{\"X\":").Append(N(move.X)).Append(",\"Y\":").Append(N(move.Y)).Append(",\"Z\":").Append(N(move.Z))
                .Append("},\"Rotation\":{\"X\":").Append(N(own.X)).Append(",\"Y\":").Append(N(own.Y)).Append(",\"Z\":").Append(N(own.Z))
                .Append(",\"W\":").Append(N(own.W)).Append("},\"Scale\":{\"X\":0,\"Y\":0,\"Z\":0}},\"Propogate\":3}]}");
        }

        // "CursedPose" is LivePose's one pose for every animation; the per-animation lists would miss on a viewer whose
        // copy of the player is playing something else. "Propogate" is spelled as LivePose spells it.
        return written == 0 ? null : "{\"CursedPose\":[" + entries + "],\"BodyPoses\":[],\"FacePoses\":[],\"Frozen\":false}";

        static string N(float v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
    }
}

/// Decides what should be shared, and keeps it slow: a first copy once the body is in place, after that no more often
/// than the interval and only if the pose has visibly changed, and removal once the hold is over.
public sealed class PoseShareSchedule
{
    const float InPlaceFor = 2f;     // the body has been up (or down) this long before the first copy
    const float GiveUpWaiting = 8f;  // send anyway, so that a hold that never counts as in place is still shown
    const float CalmWait = 4f;       // how long to wait for a gap between struggle heaves
    const float GoneFor = 1f;        // a hold has to be over this long before its pose is taken down

    float _held, _inPlace, _since, _waiting, _gone;
    TentacleModelPose? _sent;

    /// What should be up now, in LivePose's form; null for nothing.
    public string? Current { get; private set; }

    public void Reset()
    {
        _held = _inPlace = _since = _waiting = _gone = 0f;
        _sent = null;
        Current = null;
    }

    public void Tick(float dt, float interval, bool holding, bool inPlace, bool moving, bool calm,
        TentacleModelPose animated, TentacleModelPose posed, IReadOnlyList<string?> names)
    {
        if (!holding)
        {
            _gone += dt;
            if (_gone >= GoneFor) Reset();
            return;
        }

        _gone = 0f;
        _held += dt;
        _since += dt;
        _inPlace = inPlace ? _inPlace + dt : 0f;
        // On the way from one pose to another the last one stays up.
        if (moving || (Current != null && _since < interval)) return;
        if (Current == null && _inPlace < InPlaceFor && _held < GiveUpWaiting) return;
        if (!calm && (_waiting += dt) < CalmWait) return;
        _waiting = 0f;

        if (_sent != null && !Differs(_sent, posed))
        {
            _since = 0f; // nothing new to show; look again after another interval
            return;
        }

        if (PoseEncoder.Encode(animated, posed, names) is not { } json) return;
        Current = json;
        _sent = posed.Clone();
        _since = 0f;
    }

    /// Whether anyone would notice the difference: a bone turned by more than a few degrees or moved by a few centimetres.
    static bool Differs(TentacleModelPose a, TentacleModelPose b)
    {
        if (a.Count != b.Count) return true;
        for (int i = 0; i < a.Count; i++)
            if (Vector3.DistanceSquared(a.Position[i], b.Position[i]) > 0.03f * 0.03f
                || TentaclePoseMath.AngleBetween(a.Rotation[i], b.Rotation[i]) > 6f * PI / 180f)
                return true;
        return false;
    }
}
