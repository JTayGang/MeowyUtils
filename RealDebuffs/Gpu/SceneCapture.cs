using System.Runtime.InteropServices;
using Dalamud.Plugin;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace RealDebuffs.Gpu;

/// '/realdebuffs capture': reads one finished game frame (before Dalamud draws), its depth, the camera and the character's joints into a
/// SceneShot, so effects can be judged offline over a real scene. Read-only; a short hitch while the GPU hands the pictures over.
internal sealed unsafe class SceneCapture(IDalamudPluginInterface pi)
{
    /// Captures now (call while drawing) and writes the file on a worker. Returns where it is going; done reports the outcome.
    public string Take(WorldView? world, Action<string> done)
    {
        nint handle = pi.UiBuilder.DeviceHandle;
        if (handle == 0) throw new InvalidOperationException("The graphics device is not available yet.");
        Marshal.AddRef(handle);
        using var device = new ID3D11Device(handle);
        using var context = device.ImmediateContext;

        var shot = new SceneShot();
        if (!GameDepth.TryBackBuffer(out var back)) throw new InvalidOperationException("The game's back buffer is not available.");
        using (back) ReadPicture(device, context, back!, shot);
        if (GameDepth.TryDepthTexture(out var depth, out uint w, out uint h)) using (depth) ReadDepth(device, context, depth!, (int)w, (int)h, shot);
        if (world is { HasCamera: true })
        {
            shot.ViewProj = world.ViewProj;
            if (world.Body is { } body) { (shot.Body = new BodyPose()).CopyFrom(body); shot.Loose = world.Loose?.Invoke()?.ToArray() ?? []; shot.Worn = world.Worn?.Invoke(); }
        }
        else throw new InvalidOperationException("The game's camera could not be read.");

        string path = Path.Combine(Folder(), $"scene {DateTime.Now:yyyy-MM-dd HHmmss}.rdshot");
        Task.Run(() =>
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); shot.Save(path); done($"captured {shot.Width}x{shot.Height}, depth {shot.DepthWidth}x{shot.DepthHeight}, {(shot.Body == null ? "no character" : shot.Worn == null ? "with character, but without their skin: the models were still being read, so capture once more" : "with character")}: {path}"); }
            catch (Exception ex) { done("capture could not be written: " + ex.Message); }
        });
        return path;
    }

    // beside the dev tools when the plugin runs from its source folder, else with the plugin's settings
    string Folder()
    {
        for (var d = pi.AssemblyLocation.Directory; d != null; d = d.Parent)
            if (Path.Combine(d.FullName, "RealDebuffs-dev") is var dev && Directory.Exists(dev)) return Path.Combine(dev, "captures");
        return Path.Combine(pi.GetPluginConfigDirectory(), "captures");
    }

    static ID3D11Texture2D Staging(ID3D11Device device, ID3D11DeviceContext context, ID3D11Texture2D source, in Texture2DDescription d)
    {
        var copy = device.CreateTexture2D(new Texture2DDescription(d.Format, d.Width, d.Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        context.CopySubresourceRegion(copy, 0, 0, 0, 0, source, 0);
        return copy;
    }

    static void ReadPicture(ID3D11Device device, ID3D11DeviceContext context, ID3D11Texture2D source, SceneShot shot)
    {
        Texture2DDescription d = source.Description;
        if (d.SampleDescription.Count != 1) throw new NotSupportedException("The back buffer is multisampled.");
        bool ten = d.Format is Format.R10G10B10A2_UNorm or Format.R10G10B10A2_Typeless;
        bool bgr = d.Format is Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless;
        if (!ten && !bgr && d.Format is not (Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless))
            throw new NotSupportedException($"Back buffer format {d.Format} is not handled.");
        using var copy = Staging(device, context, source, in d);
        var map = context.Map(copy, 0, MapMode.Read);
        try
        {
            shot.Width = (int)d.Width; shot.Height = (int)d.Height; shot.Pixels = new byte[shot.Width * shot.Height * 4];
            for (int y = 0; y < shot.Height; y++)
            {
                uint* row = (uint*)((byte*)map.DataPointer + y * map.RowPitch);
                for (int x = 0; x < shot.Width; x++)
                {
                    uint c = row[x]; int at = (y * shot.Width + x) * 4;
                    byte a0 = ten ? (byte)((c & 1023) >> 2) : (byte)c, a1 = ten ? (byte)((c >> 10 & 1023) >> 2) : (byte)(c >> 8), a2 = ten ? (byte)((c >> 20 & 1023) >> 2) : (byte)(c >> 16);
                    shot.Pixels[at] = bgr ? a2 : a0; shot.Pixels[at + 1] = a1; shot.Pixels[at + 2] = bgr ? a0 : a2; shot.Pixels[at + 3] = ten ? (byte)((c >> 30) * 85) : (byte)(c >> 24);      // how much interface covers it
                }
            }
        }
        finally { context.Unmap(copy, 0); }
    }

    static void ReadDepth(ID3D11Device device, ID3D11DeviceContext context, ID3D11Texture2D source, int w, int h, SceneShot shot)
    {
        Texture2DDescription d = source.Description;
        int stride = d.Format switch { Format.R24G8_Typeless or Format.R32_Typeless => 4, Format.R32G8X24_Typeless => 8, Format.R16_Typeless => 2, _ => 0 };
        if (stride == 0 || d.SampleDescription.Count != 1) return;
        w = Math.Min(w, (int)d.Width); h = Math.Min(h, (int)d.Height);
        using var copy = Staging(device, context, source, in d);
        var map = context.Map(copy, 0, MapMode.Read);
        try
        {
            shot.DepthWidth = w; shot.DepthHeight = h; shot.Depth = new float[w * h];
            for (int y = 0; y < h; y++)
            {
                byte* row = (byte*)map.DataPointer + y * map.RowPitch;
                for (int x = 0; x < w; x++)
                    shot.Depth[y * w + x] = d.Format switch
                    {
                        Format.R24G8_Typeless => (((uint*)row)[x] & 0xFFFFFF) / 16777215f,
                        Format.R16_Typeless => ((ushort*)row)[x] / 65535f,
                        _ => *(float*)(row + x * stride),
                    };
            }
        }
        finally { context.Unmap(copy, 0); }
    }
}
