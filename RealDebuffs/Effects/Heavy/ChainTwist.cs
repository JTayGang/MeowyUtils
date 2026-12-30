using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Effects.Framework.Materials;

/// Which way up each link of a chain lies. A chain is not a rod: a link turns in the next one a little way before it takes that along, so a cuff that is
/// turned over turns the links by it, and each one after that less, and the rest lie as they lay.
internal sealed class ChainTwist(int most)
{
    /// How far a link turns in the next before it takes it along; and how fast the cuff turns the first, radians a second.
    public const float Play = 0.38f, Fastest = 7f;
    readonly Vector3[] _side = new Vector3[most], _along = new Vector3[most];
    int _known;

    public void Reset() => _known = 0;

    /// Which way link j ran when it was last asked for, or the one before it.
    public Vector3 Along(int j, Vector3 or) => j < _known ? _along[j] : j > 0 && j <= _known ? _along[j - 1] : or;

    /// Link j from the cuff, asked for in order from 0: across it, square to `along`. cuff: the way the limb in the cuff runs.
    public Vector3 Side(int j, Vector3 along, Vector3 cuff, float dt)
    {
        Vector3 side;
        if (j < _known)
        {
            // carried with the link as it swings, without turning about it
            side = Vector3.Transform(_side[j], TentaclePoseMath.Swing(_along[j], along));
            side = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(side, along), TentaclePoseMath.SafePerpendicular(along));
        }
        else
        {
            side = j == 0 ? Vector3.Cross(along, cuff) : Vector3.Transform(_side[j - 1], TentaclePoseMath.Swing(_along[j - 1], along));
            side = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(side, along), TentaclePoseMath.SafePerpendicular(along));
            _known = j + 1;
        }
        if (j == 0)
        {
            // where the limb runs along the chain it does not say which way up; and a link is the same turned half round
            Vector3 want = Vector3.Cross(along, cuff);
            float sure = Smooth(Saturate((want.Length() - 0.15f) / 0.5f)), most = Fastest * sure * dt;
            if (sure > 0f && TentaclePoseMath.TrySignedAngle(side, want, along, out float a)) side = Turn(side, along, Math.Clamp(Half(a), -most, most));
        }
        else
        {
            Vector3 next = Vector3.Transform(_side[j - 1], TentaclePoseMath.Swing(_along[j - 1], along));
            if (TentaclePoseMath.TrySignedAngle(side, next, along, out float a))
            {
                a = Half(a);
                if (Abs(a) > Play) side = Turn(side, along, a - Play * Sign(a));
            }
        }
        _side[j] = side; _along[j] = along;
        return side;
    }

    static float Sign(float a) => a < 0f ? -1f : 1f;
    static float Half(float a) => a > PI * 0.5f ? a - PI : a < -PI * 0.5f ? a + PI : a;
    static Vector3 Turn(Vector3 v, Vector3 axis, float by) => Vector3.Transform(v, Quaternion.CreateFromAxisAngle(axis, by));
}
