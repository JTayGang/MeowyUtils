using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace RealWeathers.Gpu;

/// One moment of the game as the renderer sees it: picture (with the interface in its alpha), depth, camera, character, sun. Written by '/realweathers capture',
/// replayed by RealWeathers-dev/viewer, which also reads RealDebuffs' captures. Plain data, no game or D3D types.
public sealed class SceneShot
{
    const string Magic = "RWSHOT01", Older = "RDSHOT01";

    public int Width, Height, DepthWidth, DepthHeight;
    public byte[] Pixels = [];     // RGBA, top row first
    public float[] Depth = [];     // reversed Z
    public Matrix4x4 ViewProj;
    public Vector3 Root, ToSun = Vector3.Normalize(new(-0.45f, 0.78f, 0.42f));
    public float Tall, Day = 1f;

    public WorldView View()
    {
        var w = new WorldView { Root = Root, Tall = Tall, Floor = Tall > 0f ? Root.Y : null, ToSun = ToSun, Day = Day };
        if (!w.SetCamera(ViewProj)) throw new InvalidDataException("The capture's camera is unusable.");
        return w;
    }

    public void Save(string path)
    {
        using var w = new BinaryWriter(new GZipStream(File.Create(path), CompressionLevel.Fastest));
        w.Write(Encoding.ASCII.GetBytes(Magic));
        w.Write(Width); w.Write(Height); w.Write(DepthWidth); w.Write(DepthHeight);
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) w.Write(ViewProj[r, c]);
        foreach (float f in new[] { Root.X, Root.Y, Root.Z, Tall, ToSun.X, ToSun.Y, ToSun.Z, Day }) w.Write(f);
        w.Write(Pixels); w.Write(MemoryMarshal.AsBytes<float>(Depth));
    }

    public static SceneShot Load(string path)
    {
        using var r = new BinaryReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        string magic = Encoding.ASCII.GetString(r.ReadBytes(Magic.Length));
        if (magic is not (Magic or Older)) throw new InvalidDataException(path + " is not a capture.");
        var s = new SceneShot { Width = r.ReadInt32(), Height = r.ReadInt32(), DepthWidth = r.ReadInt32(), DepthHeight = r.ReadInt32() };
        for (int i = 0; i < 4; i++) for (int c = 0; c < 4; c++) s.ViewProj[i, c] = r.ReadSingle();
        Vector3 V() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        if (magic == Magic) { s.Root = V(); s.Tall = r.ReadSingle(); s.ToSun = V(); s.Day = r.ReadSingle(); }
        else if (r.ReadBoolean()) { s.Root = V(); r.ReadSingle(); s.Tall = r.ReadSingle(); r.ReadBoolean(); for (int i = 0; i < 14; i++) V(); }   // yaw, from bones, fourteen joints
        s.Pixels = r.ReadBytes(s.Width * s.Height * 4);
        s.Depth = new float[s.DepthWidth * s.DepthHeight];
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(s.Depth.AsSpan()));
        return s;
    }
}
