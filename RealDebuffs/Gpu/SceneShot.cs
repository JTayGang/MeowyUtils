using System.IO.Compression;
using System.Text;

namespace RealDebuffs.Gpu;

/// One moment of the game as the renderers see it: the finished picture, its depth, the camera and the character's joints. Written by
/// '/realdebuffs capture', replayed by RealDebuffs-dev/viewer. Plain data, no game or D3D types.
public sealed class SceneShot
{
    const string Magic = "RDSHOT01";

    public int Width, Height, DepthWidth, DepthHeight;
    public byte[] Pixels = [];     // RGBA, top row first
    public float[] Depth = [];     // reversed Z; empty when it could not be read
    public Matrix4x4 ViewProj;
    public BodyPose? Body;
    /// Hair, tail and clothes beyond the body (WorldView.Loose). At the end of the file; older captures have none.
    public Vector4[] Loose = [];
    /// The skin and clothes, and how their bones stood (WorldView.Worn). After Loose; older captures have none.
    public Effects.Framework.Anatomy.WornPose? Worn;

    public void Save(string path)
    {
        using var file = new GZipStream(File.Create(path), CompressionLevel.Fastest);
        using var w = new BinaryWriter(file);
        w.Write(Encoding.ASCII.GetBytes(Magic));
        w.Write(Width); w.Write(Height); w.Write(DepthWidth); w.Write(DepthHeight);
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) w.Write(ViewProj[r, c]);
        w.Write(Body != null);
        if (Body is { } b)
        {
            void V(Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
            V(b.Root); w.Write(b.Yaw); w.Write(b.Height); w.Write(b.FromBones);
            foreach (var j in b.J) V(j);
        }
        w.Write(Pixels);
        w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(Depth));
        w.Write(Loose.Length); foreach (var v in Loose) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); w.Write(v.W); }
        if (Worn is not { } worn) { w.Write(0); return; }
        var m = worn.Mesh; w.Write(m.Bones.Length); foreach (var n in m.Bones) w.Write(n);
        w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<Matrix4x4>(m.Unpose)); w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<Matrix4x4>(worn.Bones));
        w.Write(m.Vertices.Length); w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<Vector4>(m.Vertices)); w.Write(m.Triangles.Length); w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<int>(m.Triangles));
        w.Write(m.Stand.Height); foreach (var j in m.Stand.J) { w.Write(j.X); w.Write(j.Y); w.Write(j.Z); }
    }

    public static SceneShot Load(string path)
    {
        using var r = new BinaryReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        if (Encoding.ASCII.GetString(r.ReadBytes(Magic.Length)) != Magic) throw new InvalidDataException(path + " is not a RealDebuffs capture.");
        var s = new SceneShot { Width = r.ReadInt32(), Height = r.ReadInt32(), DepthWidth = r.ReadInt32(), DepthHeight = r.ReadInt32() };
        for (int i = 0; i < 4; i++) for (int c = 0; c < 4; c++) s.ViewProj[i, c] = r.ReadSingle();
        if (r.ReadBoolean())
        {
            Vector3 V() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var b = s.Body = new BodyPose { Root = V(), Yaw = r.ReadSingle(), Height = r.ReadSingle(), FromBones = r.ReadBoolean() };
            for (int i = 0; i < b.J.Length; i++) b.J[i] = V();
        }
        s.Pixels = r.ReadBytes(s.Width * s.Height * 4);
        s.Depth = new float[s.DepthWidth * s.DepthHeight];
        r.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.Depth.AsSpan()));
        try { s.Loose = new Vector4[Math.Clamp(r.ReadInt32(), 0, 4096)]; for (int i = 0; i < s.Loose.Length; i++) s.Loose[i] = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }
        catch (EndOfStreamException) { s.Loose = []; return s; }
        try
        {
            int bones = r.ReadInt32(); if (bones is <= 0 or > 4096) return s;
            T[] Many<T>(int n) where T : unmanaged { var a = new T[Math.Clamp(n, 0, 4_000_000)]; r.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan())); return a; }
            var names = new string[bones]; for (int i = 0; i < bones; i++) names[i] = r.ReadString();
            var unpose = Many<Matrix4x4>(bones); var now = Many<Matrix4x4>(bones); var vertices = Many<Vector4>(r.ReadInt32()); var triangles = Many<int>(r.ReadInt32());
            var stand = new BodyPose { Height = r.ReadSingle(), FromBones = true }; for (int i = 0; i < stand.J.Length; i++) stand.J[i] = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.Worn = new(new(names, unpose, vertices, triangles, stand)); now.CopyTo(s.Worn.Bones, 0);
        }
        catch (EndOfStreamException) { s.Worn = null; }
        return s;
    }
}
