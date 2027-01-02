namespace RealWeathers.Weathers;

/// The height of the topmost thing over every square yalm round the camera: a roof where there is one, the ground elsewhere. What lies below it is sheltered.
/// It also knows how high water stands there, since snow does not lie on it.
/// The map wraps round, so moving only asks about the squares that come into it. Rays are the caller's (Game/WorldReader); a few are cast a frame, nearest first.
public sealed class ShelterMap
{
    public const int Side = 128;
    /// A square nothing is known about, or with nothing below: open to the sky.
    public const float Unknown = -10000f;
    const float Above = 60f, Depth = 260f, Level = 25f;
    /// A ceiling is drawn a little higher than its collision lies, vaults most of all: this much of what is above it still counts as within.
    const float Vault = 2f;

    /// Heights, at [z mod Side, x mod Side]: X the topmost solid thing, Y the surface of water. The shader reads it the same way.
    public readonly Vector2[] Height = new Vector2[Side * Side];
    readonly (int X, int Z, int Turn)[] _of = new (int, int, int)[Side * Side];
    static readonly (int X, int Z)[] Order = Enumerable.Range(0, Side * Side).Select(i => (X: i % Side - Side / 2, Z: i / Side - Side / 2)).OrderBy(c => c.X * c.X + c.Z * c.Z).ToArray();
    // squares under a ceiling (1), and those beside one whose corners were tried (2); and the floor below each ceiling
    readonly byte[] _under = new byte[Side * Side]; readonly float[] _floor = new float[Side * Side];
    int _next, _turn = 1, _cx = int.MinValue, _cz;
    float _base = float.NaN;

    /// Something in Height changed since the renderer last sent it up.
    public bool Changed = true;
    public bool Complete => _next >= Order.Length;

    public ShelterMap() => Clear();

    public void Clear() { Array.Fill(Height, new(Unknown)); Array.Fill(_of, (0, 0, 0)); Array.Clear(_under); _next = 0; _base = float.NaN; _cx = int.MinValue; Changed = true; }

    static int Wrap(int v) => v & (Side - 1);
    static int Slot(int x, int z) => Wrap(z) * Side + Wrap(x);

    /// ray(from, how far down) gives the heights of the first solid thing and of the first water under a point, or null.
    /// up(from, how far up) gives the height of the first ceiling over a point. Many rooms have a ceiling that is solid from below only: a ray from above goes through it to the floor.
    public void Update(Vector3 eye, Func<Vector3, float, (float? Solid, float? Water)> ray, int rays, Func<Vector3, float, float?>? up = null)
    {
        int cx = (int)Floor(eye.X), cz = (int)Floor(eye.Z);
        if (float.IsNaN(_base) || Abs(eye.Y - _base) > Level) { _base = eye.Y; _turn++; _next = 0; }     // flown up or down: ask again, keeping what was known meanwhile
        if (cx != _cx || cz != _cz) { _cx = cx; _cz = cz; _next = 0; }
        // looking a square up costs next to nothing, a ray does not: both have a limit
        for (int looked = 0; _next < Order.Length && rays > 0 && looked < 4096; _next++, looked++)
        {
            int x = cx + Order[_next].X, z = cz + Order[_next].Z, at = Slot(x, z);
            if (_of[at] == (x, z, _turn)) continue;
            _of[at] = (x, z, _turn);
            var (solid, water) = ray(new(x + 0.5f, _base + Above, z + 0.5f), Depth);
            if (up != null && solid is { } floor && floor < _base + Above - 1f && up(new(x + 0.5f, floor + 0.3f, z + 0.5f), _base + Above - floor) is { } ceiling) { solid = ceiling + Vault; _under[at] = 1; _floor[at] = floor; }
            else _under[at] = 0;
            Vector2 h = new(solid ?? Unknown, water ?? Unknown);
            if (Height[at] != h) { Height[at] = h; Changed = true; }
            rays--;
            if (up == null) continue;
            // the middle of a square may lie within a wall, where there is neither floor nor ceiling, and its rim still be in the room
            for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0) continue;
                int beside = Slot(x + dx, z + dz);
                if (_of[beside] != (x + dx, z + dz, _turn)) continue;
                if (_under[at] == 1 && _under[beside] == 0) { Rim(x + dx, z + dz, beside, at, up); rays--; }
                else if (_under[at] == 0 && _under[beside] == 1) { Rim(x, z, at, beside, up); rays--; }
            }
        }
    }

    /// A square beside one under a ceiling is under it too if any of its corners is.
    void Rim(int x, int z, int at, int room, Func<Vector3, float, float?> up)
    {
        float floor = _floor[room], most = Height[room].X - Vault - floor + 1f;
        for (int i = 0; i < 4; i++)
        {
            if (up(new(x + (i % 2 == 0 ? 0.08f : 0.92f), floor + 0.3f, z + (i < 2 ? 0.08f : 0.92f)), most) is not { } ceiling) continue;
            if (Height[at].X < ceiling + Vault) { Height[at].X = ceiling + Vault; Changed = true; }
            _under[at] = 2;
            return;
        }
    }

    public float At(float x, float z) => Height[Slot((int)Floor(x), (int)Floor(z))].X;

    /// How much of the sky stands open over a point: 1 outside, 0 well inside.
    public float Open(Vector3 p)
    {
        int open = 0, all = 0;
        for (int z = -2; z <= 2; z++) for (int x = -2; x <= 2; x++) { all++; if (At(p.X + x, p.Z + z) < p.Y + 0.4f) open++; }
        return open / (float)all;
    }
}
