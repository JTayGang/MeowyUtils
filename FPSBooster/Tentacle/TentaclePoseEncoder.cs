using System.Globalization;
using System.Text;

namespace FPSBooster;

/// Writes a posed skeleton in LivePose's form, so that SimpleHeels can carry it to people who sync with the player.
/// LivePose applies, bone by bone from the root: add a model-space offset, then turn by a rotation in the bone's own frame,
/// each carrying the bone's children along. So each bone only needs what its parents have not already given it.
public static class TentaclePoseEncoder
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
