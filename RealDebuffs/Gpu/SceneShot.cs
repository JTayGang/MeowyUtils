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
        catch (EndOfStreamException) { s.Loose = []; }
        return s;
    }
}
