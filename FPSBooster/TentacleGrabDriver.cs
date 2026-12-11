using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>World-space strand behavior for one grab tentacle; no native model or player-bone writes are involved.</summary>
internal sealed class GrabTentacleDriver
{
    internal const int CenterlineNodes = 24;

    private enum GrabState { Idle, Reaching, Holding, Releasing }

    private readonly VerletStrand3 _strand = new(CenterlineNodes);
    private readonly Vector3[] _guide = new Vector3[CenterlineNodes];
    private readonly Vector3[] _holdFromGuide = new Vector3[CenterlineNodes];
    private Vector3 _anchor;
    private Vector3 _rootWorld;
    private float _yaw;
    private float _phase;
    private float _stateAge;
    private GrabState _state;
    private bool _enabled;
    private bool _blendIntoHold;
    private int _wrapStartIndex;
    private bool _hasWrapTarget;
    // Skin-aware wrap (null profile = the legacy circular helix).
    private readonly TentacleSkinWrap _skinWrap = new();
    private Vector3 _limbFront;
    private LimbSkinProfile? _skinProfile;
    private SkinWrapSettings _skinSettings;
    private float _stepDt = 1f / 60f;

    /// <summary>World position of the tentacle's ground root (the pre-lift tug direction and the strand's start).</summary>
    public Vector3 RootWorld => _rootWorld;

    /// <summary>Per-frame skin inputs. Pass a null profile to keep the legacy circular wrap.</summary>
    public void SetSkin(Vector3 limbFront, LimbSkinProfile? profile, in SkinWrapSettings settings)
    {
        _limbFront = limbFront;
        _skinProfile = profile;
        _skinSettings = settings;
    }

    /// <summary>Index where the coil begins in <see cref="Centerline"/> (valid while <see cref="HasWrapTarget"/>).</summary>
    public int WrapStartIndex => _wrapStartIndex;
    public bool HasWrapTarget => _hasWrapTarget;

    public bool IsEnabled => _enabled;
    public bool IsHolding => _state == GrabState.Holding && _enabled;
    public bool IsReaching => _state == GrabState.Reaching && _enabled;
    public bool IsEngaged => (_state == GrabState.Reaching || _state == GrabState.Holding) && _enabled;
    public bool CanAcquire => _state == GrabState.Idle && _enabled;
    /// <summary>Returns the current strand point nearest the held limb midpoint. Using the
    /// actual coil contact region makes the visual IK pull toward the wrap, not all the way
    /// toward the tentacle's distant world-space root.</summary>
    public Vector3 GetVisualPullTarget(Vector3 limbProximal, Vector3 limbDistal)
    {
        if (!_hasWrapTarget) return new Vector3(float.NaN);
        Vector3 midpoint = (limbProximal + limbDistal) * 0.5f;
        return TentacleVisualPullTargetSolver.TryFindNearestCoilPoint(
            _strand.Pos, _wrapStartIndex, midpoint, out Vector3 coilPoint)
            ? coilPoint
            : new Vector3(float.NaN);
    }

    public float DistanceToAnchor(Vector3 worldPosition) => Vector3.Distance(_anchor, worldPosition);
    public float Phase => _phase;
    public ReadOnlySpan<Vector3> Centerline => _strand.Pos;
    public string Status => _enabled
        ? $"{_state}; root=({_anchor.X:F1},{_anchor.Y:F1},{_anchor.Z:F1}); centerline={_strand.Count} nodes"
        : "stopped";

    public GrabTentacleDriver()
    {
        _strand.PinStart = true;
        _strand.PinEnd = false;
        _strand.Gravity = new Vector3(0f, -1.8f, 0f);
        _strand.Drag = 5.5f;
        _strand.Iterations = 14;
        _strand.BendStiffness = 0.30f;
    }

    public void Start(Vector3 anchor, float yaw, float phase, float now)
    {
        _anchor = anchor;
        _yaw = yaw;
        _phase = phase;
        _stateAge = 0f;
        _state = GrabState.Idle;
        _blendIntoHold = false;
        _hasWrapTarget = false;
        _skinWrap.Reset();
        _enabled = true;
        _rootWorld = anchor + Vector3.UnitY * 0.055f;
        _strand.FloorY = anchor.Y;
        BuildIdleGuide(now);
        _strand.Place(_guide);
        _strand.PinEnd = false;
    }

    public void Stop()
    {
        _enabled = false;
        _state = GrabState.Idle;
        _strand.PinEnd = false;
    }

    public void Step(float dt, float now, Vector3 playerPosition, bool hasLimb, Vector3 limbProximal,
        Vector3 limbDistal, float activationRadius, float releaseDistance, float limbSurfaceRadius,
        float tentacleBaseRadius)
    {
        if (!_enabled) return;
        float safeDt = Math.Clamp(dt, 0f, 0.1f);
        _stepDt = safeDt;
        _stateAge += safeDt;

        Vector3 midpoint = (limbProximal + limbDistal) * 0.5f;
        float playerDistance = Vector3.Distance(_anchor, playerPosition);
        float targetDistance = hasLimb ? Vector3.Distance(_anchor, midpoint) : float.PositiveInfinity;

        switch (_state)
        {
            case GrabState.Idle:
                if (hasLimb && targetDistance <= activationRadius)
                {
                    _state = GrabState.Reaching;
                    _stateAge = 0f;
                }
                break;
            case GrabState.Reaching:
                if (!hasLimb || playerDistance > releaseDistance)
                {
                    _state = GrabState.Releasing;
                    _stateAge = 0f;
                }
                else if (Vector3.Distance(_strand.Pos[CenterlineNodes - 1], limbDistal) < 0.24f || _stateAge >= 0.85f)
                {
                    Array.Copy(_guide, _holdFromGuide, CenterlineNodes);
                    _skinWrap.Reset(); // a new grip picks its start angle and winding from the strand's approach
                    _blendIntoHold = true;
                    _state = GrabState.Holding;
                    _stateAge = 0f;
                }
                break;
            case GrabState.Holding:
                if (!hasLimb || playerDistance > releaseDistance)
                {
                    _state = GrabState.Releasing;
                    _stateAge = 0f;
                }
                break;
            case GrabState.Releasing:
                if (Vector3.Distance(_strand.Pos[CenterlineNodes - 1], _guide[CenterlineNodes - 1]) < 0.30f)
                {
                    _state = GrabState.Idle;
                    _stateAge = 0f;
                }
                break;
        }

        if (_state == GrabState.Holding && !hasLimb)
            _state = GrabState.Releasing;

        switch (_state)
        {
            case GrabState.Reaching:
                BuildReachGuide(limbDistal);
                _strand.ShapeStiffness = 118f;
                _strand.Drag = 8f;
                _strand.BendStiffness = 0.46f;
                _strand.PinEnd = false;
                break;
            case GrabState.Holding:
                BuildWrapGuide(limbProximal, limbDistal, limbSurfaceRadius, tentacleBaseRadius);
                if (_blendIntoHold)
                {
                    float blend = Math.Clamp(_stateAge / 0.32f, 0f, 1f);
                    blend = blend * blend * (3f - 2f * blend);
                    for (int i = 0; i < CenterlineNodes; i++)
                        _guide[i] = Vector3.Lerp(_holdFromGuide[i], _guide[i], blend);
                    if (blend >= 0.999f)
                        _blendIntoHold = false;
                }
                _strand.ShapeStiffness = 154f;
                _strand.Drag = 10f;
                // The old 0.68 bend resistance fought the tight curvature needed to encircle
                // a limb, flattening the helix into a broad hook. Let the guide drive the coil.
                _strand.BendStiffness = 0.06f;
                _strand.PinEnd = true;
                break;
            case GrabState.Releasing:
                _blendIntoHold = false;
                BuildIdleGuide(now);
                _strand.ShapeStiffness = 92f;
                _strand.Drag = 7f;
                _strand.BendStiffness = 0.34f;
                _strand.PinEnd = false;
                break;
            default:
                BuildIdleGuide(now);
                _strand.ShapeStiffness = 56f;
                _strand.Drag = 5.5f;
                _strand.BendStiffness = 0.28f;
                _strand.PinEnd = false;
                break;
        }

        _strand.Length = Math.Clamp(GuideLength(_guide), 0.35f, 5.5f);
        // The approach is much longer than the coil. Uniform link lengths stretch the short
        // wrap section open, so preserve the guide's actual spacing along every link.
        _strand.SetRestLengths(_guide);
        for (int i = 0; i < CenterlineNodes; i++)
            _strand.Target[i] = _guide[i];
        _strand.SetEnds(_rootWorld, _guide[CenterlineNodes - 1]);
        _strand.Step(dt);
    }

    private void BuildIdleGuide(float now)
    {
        _hasWrapTarget = false;
        Vector3 up = Vector3.UnitY;
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw));
        Vector3 tip = _rootWorld + up * (0.42f + 0.08f * MathF.Sin(now * 1.1f + _phase)) + forward * 0.08f;
        BuildBezier(_rootWorld, _rootWorld + up * 0.24f + forward * 0.10f,
            tip - up * 0.10f, tip, _guide);
    }

    private void BuildReachGuide(Vector3 target)
    {
        _hasWrapTarget = false;
        Vector3 delta = target - _rootWorld;
        Vector3 direction = delta.LengthSquared() > 1e-6f ? Vector3.Normalize(delta) : Vector3.UnitZ;
        Vector3 side = SafePerpendicular(direction);
        Vector3 p1 = _rootWorld + Vector3.UnitY * 0.60f + direction * 0.25f + side * MathF.Sin(_phase) * 0.12f;
        Vector3 p2 = target - direction * 0.34f + Vector3.UnitY * 0.22f;
        BuildBezier(_rootWorld, p1, p2, target, _guide);
    }

    private void BuildWrapGuide(Vector3 proximal, Vector3 distal, float limbSurfaceRadius, float tentacleBaseRadius)
    {
        float expectedTubeRadius = tentacleBaseRadius * 0.78f;
        if (_skinProfile != null)
        {
            SkinWrapSettings settings = _skinSettings;
            settings.TubeRadius = expectedTubeRadius;
            var limb = new WrapLimb { Start = proximal, End = distal, Front = _limbFront };
            _hasWrapTarget = _skinWrap.TryBuild(_rootWorld, limb, _skinProfile, settings, _stepDt, _guide, out _wrapStartIndex);
        }
        else
        {
            _hasWrapTarget = TentacleGrabWrapSolver.TryBuild(_rootWorld, proximal, distal,
                limbSurfaceRadius, expectedTubeRadius, _guide, out _, out _wrapStartIndex);
        }
        if (!_hasWrapTarget)
            BuildReachGuide(distal);
    }

    private static void BuildBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3[] output)
    {
        for (int i = 0; i < output.Length; i++)
            output[i] = Cubic(p0, p1, p2, p3, i / (output.Length - 1f));
    }

    private static Vector3 Cubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
    }

    private static float GuideLength(Vector3[] points)
    {
        float length = 0f;
        for (int i = 1; i < points.Length; i++)
            length += Vector3.Distance(points[i - 1], points[i]);
        return length;
    }

    private static Vector3 SafePerpendicular(Vector3 direction)
    {
        Vector3 value = Vector3.Cross(direction, MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        return value.LengthSquared() > 1e-6f ? Vector3.Normalize(value) : Vector3.UnitX;
    }
}
