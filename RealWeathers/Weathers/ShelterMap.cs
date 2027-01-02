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
    int _next, _known, _turn = 1, _cx = int.MinValue, _cz;
    float _base = float.NaN;

    /// Something in Height changed since the renderer last sent it up.
    public bool Changed = true;
    public bool Complete => _known >= Order.Length && _next >= Order.Length;

    public ShelterMap() => Clear();

    public void Clear() { Array.Fill(Height, new(Unknown)); Array.Fill(_of, (0, 0, 0)); Array.Clear(_under); Array.Fill(_cell, (int.MinValue, 0)); _next = _known = 0; _base = float.NaN; _cx = int.MinValue; Changed = true; }

    static int Wrap(int v) => v & (Side - 1);
    static int Slot(int x, int z) => Wrap(z) * Side + Wrap(x);

    /// ray(from, how far down) gives the heights of the first solid thing and of the first water under a point, or null.
    /// up(from, how far up) gives the height of the first ceiling over a point. Many rooms have a ceiling that is solid from below only: a ray from above goes through it to the floor.
    public void Update(Vector3 eye, Func<Vector3, float, (float? Solid, float? Water)> ray, int rays, Func<Vector3, float, float?>? up = null)
    {
        int cx = (int)Floor(eye.X), cz = (int)Floor(eye.Z);
        if (float.IsNaN(_base) || Abs(eye.Y - _base) > Level) { _base = eye.Y; _turn++; _next = 0; }     // flown up or down: ask again, keeping what was known meanwhile
        if (cx != _cx || cz != _cz) { _cx = cx; _cz = cz; _next = _known = 0; }
        // looking a square up costs next to nothing, a ray does not: both have a limit. Squares nothing is known about go first, then those to ask again
        for (int looked = 0; _next < Order.Length && rays > 0 && looked < Order.Length + 4096; looked++)
        {
            bool first = _known < Order.Length; var (ox, oz) = Order[first ? _known++ : _next++];
            int x = cx + ox, z = cz + oz, at = Slot(x, z);
            if (_of[at] == (x, z, _turn) || first && _of[at].Turn != 0 && _of[at].X == x && _of[at].Z == z) continue;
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

    // ---- the lie of the land: how high the ground or the water is, over squares of eight yalms, without the houses on it ----

    public const int Wide = 16, Cell = 8;
    /// At [z mod Wide, x mod Wide]. The shader reads it the same way.
    public readonly float[] Lie = new float[Wide * Wide];
    readonly (int X, int Z)[] _cell = new (int, int)[Wide * Wide]; readonly float[] _aim = new float[Wide * Wide];
    int _mx, _mz, _round; float _ex, _ez;

    /// How far from the eye it is read, in squares; beyond, as at that rim. Short of the map's own edge, where squares come and go.
    public const float Reach = 5f;
    // from the middle outwards
    static readonly (int X, int Z)[] Rings = Enumerable.Range(0, Wide * Wide).Select(i => (X: i % Wide - Wide / 2, Z: i / Wide - Wide / 2)).OrderBy(c => Math.Max(Math.Abs(c.X), Math.Abs(c.Z))).ToArray();

    /// Call every frame. usual: the height to go by where nothing is known.
    /// Nothing in it may jump as the eye moves on: a new square starts out as high as the one before it, and counts only once all of it has been looked at.
    public void Settle(Vector3 eye, float usual, float dt)
    {
        _mx = (int)Floor(eye.X) >> 3; _mz = (int)Floor(eye.Z) >> 3; _ex = eye.X; _ez = eye.Z; _round = (_round + 1) & 15; float ease = 1f - Exp(-dt / 0.8f);
        Span<float> aim = stackalloc float[Wide * Wide], low = stackalloc float[Wide * Wide];
        foreach (var (dx, dz) in Rings)
        {
            int x = _mx + dx, z = _mz + dz, at = (z & 15) * Wide + (x & 15), here = (dz + Wide / 2) * Wide + dx + Wide / 2;
            int most = Math.Max(Math.Abs(dx), Math.Abs(dz)), ix = Math.Abs(dx) == most ? dx - Math.Sign(dx) : dx, iz = Math.Abs(dz) == most ? dz - Math.Sign(dz) : dz;
            bool fresh = _cell[at] != (x, z);
            if (fresh) { _cell[at] = (x, z); _aim[at] = float.NaN; Lie[at] = most == 0 ? usual : Lie[(_mz + iz & 15) * Wide + (_mx + ix & 15)]; }
            if (fresh || (at & 15) == _round || float.IsNaN(_aim[at])) Guess(x, z, ref _aim[at]);
            aim[here] = !float.IsNaN(_aim[at]) ? _aim[at] : most == 0 ? usual : aim[(iz + Wide / 2) * Wide + ix + Wide / 2];
        }
        // the lowest round about, and of those the highest: what stands up by itself and is no more than two squares wide is a house, and goes; slopes and cliffs stay
        for (int z = 0; z < Wide; z++) for (int x = 0; x < Wide; x++) low[z * Wide + x] = Round(x, z, false, aim);
        for (int z = 0; z < Wide; z++) for (int x = 0; x < Wide; x++) { int at = (_mz - Wide / 2 + z & 15) * Wide + (_mx - Wide / 2 + x & 15); Lie[at] += (Round(x, z, true, low) - Lie[at]) * ease; }
    }
    static float Round(int cx, int cz, bool high, ReadOnlySpan<float> of)
    {
        float best = of[cz * Wide + cx];
        for (int z = Math.Max(cz - 1, 0); z <= Math.Min(cz + 1, Wide - 1); z++) for (int x = Math.Max(cx - 1, 0); x <= Math.Min(cx + 1, Wide - 1); x++)
            best = high ? Max(best, of[z * Wide + x]) : Min(best, of[z * Wide + x]);
        return best;
    }

    /// Lower than most of what stands in the square, so that houses and trees do not count. Stays as it was while part of the square is not known, or no longer.
    void Guess(int cx, int cz, ref float guess)
    {
        Span<float> all = stackalloc float[Cell * Cell]; int n = 0;
        for (int z = cz * Cell; z < cz * Cell + Cell; z++) for (int x = cx * Cell; x < cx * Cell + Cell; x++)
        {
            int at = Slot(x, z); if (_of[at].X != x || _of[at].Z != z || _of[at].Turn == 0) return;
            if (Ground(x, z) is var h && !float.IsNaN(h)) all[n++] = h;
        }
        if (n < 8) { guess = float.NaN; return; }
        all = all[..n]; all.Sort();
        guess = all[n * 35 / 100];
    }

    /// Ground or water in one square yalm, below a ceiling if there is one; not a number when unknown.
    float Ground(int x, int z)
    {
        int at = Slot(x, z); if (_of[at].X != x || _of[at].Z != z || _of[at].Turn == 0) return float.NaN;
        float h = Max(_under[at] == 1 ? _floor[at] : Height[at].X, Height[at].Y);
        return h > Unknown * 0.9f ? h : float.NaN;
    }

    /// As GroundAt in the shader.
    public float LieAt(float x, float z, float reach = Reach)
    {
        float mx = _ex / Cell - 0.5f, mz = _ez / Cell - 0.5f, u = Math.Clamp(x / Cell - 0.5f, mx - reach, mx + reach), v = Math.Clamp(z / Cell - 0.5f, mz - reach, mz + reach);
        int i = (int)Floor(u), j = (int)Floor(v); float f = u - i, g = v - j; 
        float L(int a, int b) => Lie[(b & 15) * Wide + (a & 15)];
        return float.Lerp(float.Lerp(L(i, j), L(i + 1, j), f), float.Lerp(L(i, j + 1), L(i + 1, j + 1), f), g);
    }

    /// Where something that stands at a point has its foot: on the ground or the water there, but not on a roof or up a wall.
    public float Foot(float x, float z)
    {
        float lie = LieAt(x, z, 6f), h = Ground((int)Floor(x), (int)Floor(z));
        return float.IsNaN(h) || h > lie + 3f ? lie : h;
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
