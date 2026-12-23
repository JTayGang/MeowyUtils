using System;
using System.Collections.Generic;
using System.Numerics;

namespace FPSBooster;

/// <summary>
/// Small CPU Position-Based Fluids (PBF) solver used as a 3D research prototype.
/// It keeps particles in world space and constrains them against a collision-sampled
/// height field. This is intentionally capped to a modest particle count; it is not
/// the final high-throughput solver intended for RealDebuffs.
/// </summary>
internal sealed class Fluid3DSolver
{
    private const int MaximumParticles = 900;
    private const int GroundGridSize = 9;
    private const float GroundExtent = 1.35f;
    private const int SolverIterations = 4;

    private readonly Vector3[] _positions = new Vector3[MaximumParticles];
    private readonly Vector3[] _velocities = new Vector3[MaximumParticles];
    private readonly Vector3[] _predicted = new Vector3[MaximumParticles];
    private readonly Vector3[] _corrections = new Vector3[MaximumParticles];
    private readonly float[] _lambdas = new float[MaximumParticles];
    private readonly float[] _groundHeights = new float[GroundGridSize * GroundGridSize];
    private readonly Vector3[] _groundNormals = new Vector3[GroundGridSize * GroundGridSize];
    private readonly bool[] _groundValid = new bool[GroundGridSize * GroundGridSize];
    private readonly Vector3[] _velocityScratch = new Vector3[MaximumParticles];
    private readonly Dictionary<CellKey, List<int>> _grid = new();

    private int _count;
    private float _restDensity = 1f;
    private float _smoothingLength = 0.24f;
    private float _particleRadius = 0.075f;
    private float _halfExtent = 1.25f;
    private float _maxHeight = 1.8f;
    private Vector3 _anchor;
    private Vector3 _right = Vector3.UnitX;
    private Vector3 _forward = Vector3.UnitZ;
    private Vector3 _averageGroundNormal = Vector3.UnitY;
    private bool _hasPlayerCollider;
    private Vector3 _playerColliderBase;
    private float _playerColliderHeight;
    private float _playerColliderRadius;
    private long _playerCollisionTotalContacts;
    private int _playerCollisionLastStepContacts;
    private float _playerCollisionLastStepMaxPush;
    private float _playerCollisionTotalMaxPush;

    private readonly struct CellKey : IEquatable<CellKey>
    {
        public readonly int X;
        public readonly int Y;
        public readonly int Z;

        public CellKey(int x, int y, int z) { X = x; Y = y; Z = z; }
        public bool Equals(CellKey other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object? obj) => obj is CellKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    }

    public int Count => _count;
    public int Capacity => MaximumParticles;
    public float ParticleRadius
    {
        get => _particleRadius;
        set
        {
            float next = Math.Clamp(value, 0.045f, 0.16f);
            if (MathF.Abs(next - _particleRadius) < 1e-5f) return;
            _particleRadius = next;
            _smoothingLength = _particleRadius * 3.2f;
            if (_count > 0) RecalculateRestDensity();
        }
    }
    public ReadOnlySpan<Vector3> Positions => new(_positions, 0, _count);
    public Vector3 Anchor => _anchor;
    public float RestDensity => _restDensity;
    public bool HasPlayerCollider => _hasPlayerCollider;
    public float PlayerColliderHeight => _playerColliderHeight;
    public float PlayerColliderRadius => _playerColliderRadius;
    public long PlayerCollisionTotalContacts => _playerCollisionTotalContacts;
    public int PlayerCollisionLastStepContacts => _playerCollisionLastStepContacts;
    public float PlayerCollisionLastStepMaxPush => _playerCollisionLastStepMaxPush;
    public float PlayerCollisionTotalMaxPush => _playerCollisionTotalMaxPush;

    public void SetPlayerCollider(Vector3 basePosition, float height, float radius)
    {
        if (!float.IsFinite(basePosition.X) || !float.IsFinite(basePosition.Y) || !float.IsFinite(basePosition.Z)
            || !float.IsFinite(height) || !float.IsFinite(radius) || height <= 0f || radius <= 0f)
        {
            ClearPlayerCollider();
            return;
        }

        _playerColliderBase = basePosition;
        _playerColliderRadius = Math.Clamp(radius, 0.15f, 1.25f);
        _playerColliderHeight = Math.Clamp(height, _playerColliderRadius * 2f, 4.5f);
        _hasPlayerCollider = true;
    }

    public void ClearPlayerCollider() => _hasPlayerCollider = false;

    public void SetGround(Vector3 anchor, Vector3 right, Vector3 forward, ReadOnlySpan<float> heights,
        ReadOnlySpan<Vector3> normals, ReadOnlySpan<bool> valid)
    {
        if (heights.Length != GroundGridSize * GroundGridSize
            || normals.Length != GroundGridSize * GroundGridSize
            || valid.Length != GroundGridSize * GroundGridSize)
            throw new ArgumentException("Ground height field must be 9×9.");

        _anchor = anchor;
        Vector3 flatRight = new(right.X, 0f, right.Z);
        _right = flatRight.LengthSquared() > 1e-6f ? Vector3.Normalize(flatRight) : Vector3.UnitX;
        Vector3 flatForward = new(forward.X, 0f, forward.Z);
        // Keep the local grid orthogonal even if an upstream heading basis contains tiny drift.
        flatForward -= _right * Vector3.Dot(flatForward, _right);
        if (flatForward.LengthSquared() < 1e-6f)
            flatForward = Vector3.Cross(_right, Vector3.UnitY);
        _forward = Vector3.Normalize(flatForward);
        heights.CopyTo(_groundHeights);
        normals.CopyTo(_groundNormals);
        valid.CopyTo(_groundValid);

        Vector3 normalSum = Vector3.Zero;
        int normalCount = 0;
        for (int i = 0; i < _groundNormals.Length; i++)
        {
            if (!_groundValid[i] || _groundNormals[i].LengthSquared() < 0.25f)
                continue;
            normalSum += Vector3.Normalize(_groundNormals[i]);
            normalCount++;
        }
        _averageGroundNormal = normalCount > 0 && normalSum.LengthSquared() > 1e-6f
            ? Vector3.Normalize(normalSum)
            : Vector3.UnitY;
    }

    public void Clear()
    {
        _count = 0;
        _grid.Clear();
        _restDensity = 1f;
        _playerCollisionTotalContacts = 0;
        _playerCollisionLastStepContacts = 0;
        _playerCollisionLastStepMaxPush = 0f;
        _playerCollisionTotalMaxPush = 0f;
    }

    public int SeedPool()
    {
        Clear();
        _particleRadius = Math.Clamp(_particleRadius, 0.045f, 0.16f);
        _smoothingLength = _particleRadius * 3.2f;
        const int countX = 9;
        const int countY = 4;
        const int countZ = 9;
        float spacing = _particleRadius * 1.82f;

        for (int z = 0; z < countZ; z++)
        for (int x = 0; x < countX; x++)
        {
            float localX = (x - (countX - 1) * 0.5f) * spacing;
            float localZ = (z - (countZ - 1) * 0.5f) * spacing;
            float floorY = SampleGroundHeight(localX, localZ);
            for (int y = 0; y < countY; y++)
            {
                Vector3 horizontal = _anchor + _right * localX + _forward * localZ;
                Vector3 position = new(horizontal.X, floorY + _particleRadius + 0.035f + y * spacing, horizontal.Z);
                AddParticle(position, Vector3.Zero);
            }
        }

        RecalculateRestDensity();
        return _count;
    }

    public int AddDroplet(Vector3 center, Vector3 initialVelocity, int sideCount = 3)
    {
        sideCount = Math.Clamp(sideCount, 2, 4);
        float spacing = _particleRadius * 1.45f;
        int before = _count;
        float centerOffset = (sideCount - 1) * 0.5f;
        for (int z = 0; z < sideCount; z++)
        for (int y = 0; y < sideCount; y++)
        for (int x = 0; x < sideCount; x++)
        {
            Vector3 p = center + new Vector3((x - centerOffset) * spacing,
                (y - centerOffset) * spacing, (z - centerOffset) * spacing);
            AddParticle(p, initialVelocity);
        }

        if (_count > before && _restDensity <= 1.0001f)
            RecalculateRestDensity();
        return _count - before;
    }

    private void AddParticle(Vector3 position, Vector3 velocity)
    {
        if (_count >= MaximumParticles)
            return;
        _positions[_count] = position;
        _velocities[_count] = velocity;
        _predicted[_count] = position;
        _count++;
    }

    public void Step(float deltaSeconds, float gravity, float viscosity, float surfaceCohesion)
    {
        _playerCollisionLastStepContacts = 0;
        _playerCollisionLastStepMaxPush = 0f;
        if (_count == 0)
            return;
        deltaSeconds = Math.Clamp(deltaSeconds, 1f / 240f, 1f / 30f);
        gravity = Math.Clamp(gravity, 0f, 35f);
        viscosity = Math.Clamp(viscosity, 0f, 1f);
        surfaceCohesion = Math.Clamp(surfaceCohesion, 0f, 1f);

        Vector3 worldGravity = new(0f, -gravity, 0f);
        Vector3 tangentGravity = worldGravity - _averageGroundNormal * Vector3.Dot(worldGravity, _averageGroundNormal);
        float inverseStep = 1f / deltaSeconds;

        for (int i = 0; i < _count; i++)
        {
            Vector3 p = _positions[i];
            Vector3 v = _velocities[i];
            float floor = SampleGroundHeight(Vector3.Dot(p - _anchor, _right), Vector3.Dot(p - _anchor, _forward));
            if (p.Y - floor < _particleRadius * 2.5f)
                v += tangentGravity * deltaSeconds;
            else
                v += worldGravity * deltaSeconds;
            _velocities[i] = v;
            _predicted[i] = p + v * deltaSeconds;
            ClampBoundary(ref _predicted[i], ref _velocities[i], i);
        }

        for (int iteration = 0; iteration < SolverIterations; iteration++)
        {
            BuildGrid();
            CalculateDensityAndLambda();
            CalculatePositionCorrections(surfaceCohesion);
            for (int i = 0; i < _count; i++)
            {
                Vector3 p = _predicted[i] + _corrections[i];
                Vector3 v = _velocities[i];
                ClampBoundary(ref p, ref v, i);
                _predicted[i] = p;
                _velocities[i] = v;
            }
        }

        BuildGrid();
        for (int i = 0; i < _count; i++)
        {
            _velocities[i] = (_predicted[i] - _positions[i]) * inverseStep;
            _positions[i] = _predicted[i];
        }

        if (viscosity > 0.001f)
            ApplyXsphViscosity(viscosity);

        for (int i = 0; i < _count; i++)
        {
            Vector3 v = _velocities[i] * 0.9995f;
            float speed = v.Length();
            if (speed > 8f)
                v *= 8f / speed;
            _velocities[i] = v;
        }
    }

    private void BuildGrid()
    {
        foreach (List<int> bucket in _grid.Values)
            bucket.Clear();

        float cell = _smoothingLength;
        for (int i = 0; i < _count; i++)
        {
            Vector3 p = _predicted[i];
            var key = new CellKey((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
            if (!_grid.TryGetValue(key, out List<int>? bucket))
            {
                bucket = new List<int>(24);
                _grid.Add(key, bucket);
            }
            bucket.Add(i);
        }
    }

    private void CalculateDensityAndLambda()
    {
        float h = _smoothingLength;
        float inverseRest = 1f / Math.Max(_restDensity, 0.01f);
        float inverseRestSquared = inverseRest * inverseRest;
        float cellSize = h;
        for (int i = 0; i < _count; i++)
        {
            Vector3 p = _predicted[i];
            CellKey key = GetCell(p, cellSize);
            float density = 1f;
            Vector3 gradientSum = Vector3.Zero;
            float gradientSquares = 0f;

            for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if (!_grid.TryGetValue(new CellKey(key.X + x, key.Y + y, key.Z + z), out List<int>? bucket))
                    continue;
                for (int k = 0; k < bucket.Count; k++)
                {
                    int j = bucket[k];
                    if (j == i) continue;
                    Vector3 difference = p - _predicted[j];
                    float distanceSquared = difference.LengthSquared();
                    if (distanceSquared < 1e-10f || distanceSquared >= h * h) continue;
                    float distance = MathF.Sqrt(distanceSquared);
                    float q = 1f - distance / h;
                    density += q * q * q;
                    Vector3 gradient = difference * (-3f * q * q / (h * distance));
                    gradientSum += gradient;
                    gradientSquares += gradient.LengthSquared();
                }
            }

            Vector3 selfGradient = -gradientSum * inverseRest;
            float denominator = selfGradient.LengthSquared() + gradientSquares * inverseRestSquared + 0.025f;
            float constraint = density * inverseRest - 1f;
            _lambdas[i] = -constraint / denominator;
        }
    }

    private void CalculatePositionCorrections(float cohesion)
    {
        float h = _smoothingLength;
        float inverseRest = 1f / Math.Max(_restDensity, 0.01f);
        for (int i = 0; i < _count; i++)
        {
            Vector3 p = _predicted[i];
            CellKey key = GetCell(p, h);
            Vector3 correction = Vector3.Zero;
            float lambdaI = _lambdas[i];

            for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if (!_grid.TryGetValue(new CellKey(key.X + x, key.Y + y, key.Z + z), out List<int>? bucket))
                    continue;
                for (int k = 0; k < bucket.Count; k++)
                {
                    int j = bucket[k];
                    if (j == i) continue;
                    Vector3 difference = p - _predicted[j];
                    float distanceSquared = difference.LengthSquared();
                    if (distanceSquared < 1e-10f || distanceSquared >= h * h) continue;
                    float distance = MathF.Sqrt(distanceSquared);
                    float q = 1f - distance / h;
                    float weight = q * q * q;
                    Vector3 gradient = difference * (-3f * q * q / (h * distance));
                    float artificialPressure = -cohesion * 0.0025f * weight * weight;
                    correction += (lambdaI + _lambdas[j] + artificialPressure) * gradient;
                }
            }

            correction *= inverseRest;
            float magnitude = correction.Length();
            if (magnitude > 0.035f)
                correction *= 0.035f / magnitude;
            _corrections[i] = correction;
        }
    }

    private void ApplyXsphViscosity(float viscosity)
    {
        float h = _smoothingLength;
        for (int i = 0; i < _count; i++)
        {
            Vector3 p = _predicted[i];
            Vector3 velocity = _velocities[i];
            CellKey key = GetCell(p, h);
            Vector3 delta = Vector3.Zero;
            float weightSum = 0f;

            for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if (!_grid.TryGetValue(new CellKey(key.X + x, key.Y + y, key.Z + z), out List<int>? bucket))
                    continue;
                for (int k = 0; k < bucket.Count; k++)
                {
                    int j = bucket[k];
                    if (j == i) continue;
                    float distance = Vector3.Distance(p, _predicted[j]);
                    if (distance >= h) continue;
                    float q = 1f - distance / h;
                    float weight = q * q * q;
                    delta += (_velocities[j] - velocity) * weight;
                    weightSum += weight;
                }
            }

            if (weightSum > 1e-4f)
                velocity += (delta / weightSum) * (viscosity * 0.12f);
            _velocityScratch[i] = velocity;
        }
        Array.Copy(_velocityScratch, _velocities, _count);
    }

    private void ClampBoundary(ref Vector3 position, ref Vector3 velocity, int particleIndex)
    {
        ClampHorizontalBounds(ref position, ref velocity);
        ResolvePlayerCollision(ref position, ref velocity, particleIndex);
        // Player displacement can move a particle toward the edge of the test volume.
        ClampHorizontalBounds(ref position, ref velocity);

        float localX = Vector3.Dot(position - _anchor, _right);
        float localZ = Vector3.Dot(position - _anchor, _forward);
        float floorY = SampleGroundHeight(localX, localZ);
        float minimumY = floorY + _particleRadius + 0.012f;
        if (position.Y < minimumY)
        {
            position.Y = minimumY;
            Vector3 normal = SampleGroundNormal(localX, localZ);
            float intoSurface = Vector3.Dot(velocity, normal);
            if (intoSurface < 0f)
                velocity -= normal * (intoSurface * 1.05f);
            Vector3 tangent = velocity - normal * Vector3.Dot(velocity, normal);
            velocity -= tangent * 0.08f;
        }

        float ceiling = floorY + _maxHeight;
        if (position.Y > ceiling)
        {
            position.Y = ceiling;
            if (velocity.Y > 0f) velocity.Y *= -0.15f;
        }
    }

    private void ClampHorizontalBounds(ref Vector3 position, ref Vector3 velocity)
    {
        float localX = Vector3.Dot(position - _anchor, _right);
        float localZ = Vector3.Dot(position - _anchor, _forward);
        float limit = _halfExtent - _particleRadius;
        float clampedX = Math.Clamp(localX, -limit, limit);
        float clampedZ = Math.Clamp(localZ, -limit, limit);
        if (clampedX != localX)
        {
            position += _right * (clampedX - localX);
            float outward = Vector3.Dot(velocity, _right) * MathF.Sign(localX);
            if (outward > 0f) velocity -= _right * (Vector3.Dot(velocity, _right) * 0.85f);
        }
        if (clampedZ != localZ)
        {
            position += _forward * (clampedZ - localZ);
            float outward = Vector3.Dot(velocity, _forward) * MathF.Sign(localZ);
            if (outward > 0f) velocity -= _forward * (Vector3.Dot(velocity, _forward) * 0.85f);
        }
    }

    private void ResolvePlayerCollision(ref Vector3 position, ref Vector3 velocity, int particleIndex)
    {
        if (!_hasPlayerCollider)
            return;

        float expandedRadius = _playerColliderRadius + _particleRadius;
        float bottom = _playerColliderBase.Y;
        float top = bottom + _playerColliderHeight;
        Vector3 normal;
        float distance;

        // Use the game's hitbox radius as a vertical cylinder from the feet to the head.
        // A rounded cap above the head avoids an abrupt flat top; the flat lower edge keeps
        // grounded particles from being pushed underneath the floor around the character's feet.
        if (position.Y <= top)
        {
            if (position.Y < bottom)
                return;

            Vector3 horizontal = new(position.X - _playerColliderBase.X, 0f,
                position.Z - _playerColliderBase.Z);
            distance = horizontal.Length();
            if (distance >= expandedRadius)
                return;

            normal = distance > 1e-5f
                ? horizontal / distance
                : GetDeterministicRadialDirection(particleIndex);
            if (normal.LengthSquared() < 1e-6f)
                normal = Vector3.UnitX;
            else
                normal = Vector3.Normalize(normal);

            RecordPlayerCollision(expandedRadius - distance);
            position.X = _playerColliderBase.X + normal.X * expandedRadius;
            position.Z = _playerColliderBase.Z + normal.Z * expandedRadius;
        }
        else
        {
            Vector3 capCenter = new(_playerColliderBase.X, top, _playerColliderBase.Z);
            Vector3 offset = position - capCenter;
            distance = offset.Length();
            if (distance >= expandedRadius)
                return;

            normal = distance > 1e-5f ? offset / distance : Vector3.UnitY;
            RecordPlayerCollision(expandedRadius - distance);
            position = capCenter + normal * expandedRadius;
        }

        float inwardSpeed = Vector3.Dot(velocity, normal);
        if (inwardSpeed < 0f)
            velocity -= normal * inwardSpeed;

        Vector3 tangentVelocity = velocity - normal * Vector3.Dot(velocity, normal);
        velocity -= tangentVelocity * 0.06f;
    }


    private Vector3 GetDeterministicRadialDirection(int particleIndex)
    {
        // Avoid sending every particle exactly on the player's centerline in the same direction.
        const float goldenAngle = 2.39996323f;
        float angle = particleIndex * goldenAngle;
        return Vector3.Normalize(_right * MathF.Cos(angle) + _forward * MathF.Sin(angle));
    }

    private void RecordPlayerCollision(float pushDistance)
    {
        _playerCollisionLastStepContacts++;
        _playerCollisionTotalContacts++;
        _playerCollisionLastStepMaxPush = Math.Max(_playerCollisionLastStepMaxPush, pushDistance);
        _playerCollisionTotalMaxPush = Math.Max(_playerCollisionTotalMaxPush, pushDistance);
    }

    private float SampleGroundHeight(float localX, float localZ)
    {
        float gx = Math.Clamp((localX / GroundExtent + 1f) * 0.5f * (GroundGridSize - 1), 0f, GroundGridSize - 1f);
        float gz = Math.Clamp((localZ / GroundExtent + 1f) * 0.5f * (GroundGridSize - 1), 0f, GroundGridSize - 1f);
        int x0 = (int)gx;
        int z0 = (int)gz;
        int x1 = Math.Min(x0 + 1, GroundGridSize - 1);
        int z1 = Math.Min(z0 + 1, GroundGridSize - 1);
        float tx = gx - x0;
        float tz = gz - z0;
        float a = Lerp(HeightAt(x0, z0), HeightAt(x1, z0), tx);
        float b = Lerp(HeightAt(x0, z1), HeightAt(x1, z1), tx);
        return Lerp(a, b, tz);
    }

    private Vector3 SampleGroundNormal(float localX, float localZ)
    {
        float gx = Math.Clamp((localX / GroundExtent + 1f) * 0.5f * (GroundGridSize - 1), 0f, GroundGridSize - 1f);
        float gz = Math.Clamp((localZ / GroundExtent + 1f) * 0.5f * (GroundGridSize - 1), 0f, GroundGridSize - 1f);
        int x0 = (int)gx;
        int z0 = (int)gz;
        int x1 = Math.Min(x0 + 1, GroundGridSize - 1);
        int z1 = Math.Min(z0 + 1, GroundGridSize - 1);
        float tx = gx - x0;
        float tz = gz - z0;
        Vector3 a = Vector3.Lerp(NormalAt(x0, z0), NormalAt(x1, z0), tx);
        Vector3 b = Vector3.Lerp(NormalAt(x0, z1), NormalAt(x1, z1), tx);
        Vector3 normal = Vector3.Lerp(a, b, tz);
        return normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.UnitY;
    }

    private float HeightAt(int x, int z)
    {
        int index = z * GroundGridSize + x;
        return _groundValid[index] ? _groundHeights[index] : _anchor.Y;
    }

    private Vector3 NormalAt(int x, int z)
    {
        int index = z * GroundGridSize + x;
        return _groundValid[index] ? _groundNormals[index] : Vector3.UnitY;
    }

    private void RecalculateRestDensity()
    {
        if (_count == 0) { _restDensity = 1f; return; }
        BuildGrid();
        float total = 0f;
        float h = _smoothingLength;
        for (int i = 0; i < _count; i++)
        {
            Vector3 p = _predicted[i] = _positions[i];
            CellKey key = GetCell(p, h);
            float density = 1f;
            for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if (!_grid.TryGetValue(new CellKey(key.X + x, key.Y + y, key.Z + z), out List<int>? bucket))
                    continue;
                for (int k = 0; k < bucket.Count; k++)
                {
                    int j = bucket[k];
                    if (j == i) continue;
                    float distance = Vector3.Distance(p, _positions[j]);
                    if (distance >= h) continue;
                    float q = 1f - distance / h;
                    density += q * q * q;
                }
            }
            total += density;
        }
        _restDensity = Math.Max(total / _count, 1f);
    }

    private CellKey GetCell(Vector3 p, float cellSize) => new(
        (int)MathF.Floor(p.X / cellSize),
        (int)MathF.Floor(p.Y / cellSize),
        (int)MathF.Floor(p.Z / cellSize));

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
