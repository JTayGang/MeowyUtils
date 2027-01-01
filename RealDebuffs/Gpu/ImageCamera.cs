namespace RealDebuffs.Gpu;

/// Which camera the game's finished picture was drawn with. The game draws a step or more behind its own logic, so while the camera turns, Control's matrix is already ahead of the picture that ours are laid over:
/// things of ours slide over the ground, and part from the real shadows they cast in it. So every logic step's camera is kept here with where the character stood, CameraWatch reads back what a picture was
/// really drawn with, and the distance between the two (one picture is drawn for each step, so it stays the same) says which one belongs to the picture at hand.
/// Only used while measurements keep coming, which they do while ShadowCaster has meshes to cast; otherwise the live camera, as ever.
internal static class ImageCamera
{
    const int Kept = 32, Lasting = 30;
    struct Step { public long Number; public Matrix4x4 View; public Vector3 Root; }

    static readonly object Gate = new();
    static readonly Step[] Steps = new Step[Kept];
    static long _step, _image, _heard = long.MinValue / 2, _apart, _wanted;
    static long? _offset;
    static int _votes;

    public static string Status { get; private set; } = "live";

    /// The last step that was noted. What the game holds after it is the next one's.
    public static long Latest { get { lock (Gate) return _step; } }

    /// The picture that is being drawn now, by number; it will be on the screen when the next frame of ours is laid over it.
    public static long Drawing { get { lock (Gate) return _image + 1; } }

    /// At every logic step of the game (its main thread): the camera and the character's place as the last step left them.
    /// Returns the step's number, for whoever keeps more of it than that (BodySampler).
    public static long Note(in Matrix4x4 view, Vector3 root)
    {
        lock (Gate) { _step++; Steps[_step % Kept] = new Step { Number = _step, View = view, Root = root }; return _step; }
    }

    /// Once for each frame of ours, before anything is read from the game.
    public static void Next() { lock (Gate) _image++; }

    /// What the picture under this frame was drawn with; false: go by the live camera.
    public static bool TryGet(out Matrix4x4 view, out Vector3 root) => TryGet(out view, out root, out _);
    public static bool TryGet(out Matrix4x4 view, out Vector3 root, out long step)
    {
        lock (Gate)
        {
            view = default; root = default; step = 0;
            // pictures and steps no longer go hand in hand (hidden for a while, a loading screen): measured anew. Either may be one ahead at the moment of asking, hence 2
            if (_offset != null && Math.Abs(_step - _image - _apart) > 2) { _offset = null; _votes = 0; Status = "live, measuring"; }
            if (_offset is not { } o || _image - _heard > Lasting) return false;
            long want = _image + o;
            if (want > _step || want <= _step - Kept || want < 1) return false;      // newer than the last step noted is the live one
            var s = Steps[want % Kept];
            if (s.Number != want) return false;
            view = s.View; root = s.Root; step = want; return true;
        }
    }

    /// The cameras that were bound while a picture was drawn, some frames after. One left over from the picture before can be among them, so the latest that is known counts.
    /// Says nothing while the camera is still: then all are the same.
    public static void Measured(long image, List<Matrix4x4> bound)
    {
        lock (Gate)
        {
            // several looks were taken at each picture, the first perhaps before its camera was bound: they are judged together, when the next picture's come
            if (image != _judged) { Judge(); _judged = image; _latest = 0; _clear = false; _nearest = float.MaxValue; _many = 0; }
            foreach (var real in bound)
            {
                var (step, sure, off) = Match(real); _many++; _nearest = Math.Min(_nearest, off);
                if (step > _latest) (_latest, _clear) = (step, sure);
            }
        }
    }

    static void Judge()
    {
        if (_many == 0) return;
        if (_latest <= 0) { if (_offset == null) Status = $"live; none of {_many} bound is known, the nearest {_nearest:0.0000} off"; return; }
        _heard = Math.Max(_heard, _judged);
        if (!_clear) { if (_offset == null) Status = "live, waiting for the camera to turn"; return; }
        long offset = _latest - _judged;
        if (_offset == offset) { _votes = 0; _apart = _step - _image; return; }
        if (_wanted == offset) _votes++; else { _wanted = offset; _votes = 1; }
        if (_votes < 2) return;
        _offset = offset; _votes = 0; _apart = _step - _image;
        long old = _step - _image - offset; Status = old <= 0 ? "measured: the live one" : $"measured: {old} step(s) old";
    }
    static long _judged, _latest;
    static bool _clear;
    static float _nearest;
    static int _many;

    /// The step whose camera this is (0: none), whether it can only be that one, and how far off the screen's middle parts are, in halves of the screen.
    static (long Step, bool Sure, float Off) Match(Matrix4x4 real)
    {
        if (!Matrix4x4.Invert(real, out var back)) return (0, false, float.MaxValue);
        Span<Vector4> at = stackalloc Vector4[3]; Span<Vector2> where = [new(0f, 0f), new(0.6f, 0.5f), new(-0.6f, -0.3f)];
        for (int i = 0; i < 3; i++)
        {
            var p = Vector4.Transform(new Vector4(where[i], 0.01f, 1f), back);       // about ten yalms away, with the game's depth
            if (!(Math.Abs(p.W) > 1e-9f)) return (0, false, float.MaxValue);
            at[i] = p / p.W;
        }
        long best = 0; float least = float.MaxValue, next = float.MaxValue;
        foreach (var s in Steps)
        {
            if (s.Number == 0) continue;
            float off = 0f;
            for (int i = 0; i < 3; i++)
            {
                var c = Vector4.Transform(at[i], s.View);
                off = c.W > 0.01f ? Math.Max(off, Math.Max(Math.Abs(c.X / c.W - where[i].X), Math.Abs(c.Y / c.W - where[i].Y))) : float.MaxValue;
            }
            if (!(off < float.MaxValue)) continue;
            if (off < least || off == least && s.Number > best) { next = least; least = off; best = s.Number; } else if (off < next) next = off;
        }
        return least > 0.0015f ? (0, false, least) : (best, next >= 0.003f && next >= least * 3f, least);
    }

    public static void Reset() { lock (Gate) { Array.Clear(Steps); _step = _image = _apart = 0; _heard = long.MinValue / 2; _offset = null; _votes = 0; _judged = _latest = 0; _many = 0; Status = "live"; } }
}
