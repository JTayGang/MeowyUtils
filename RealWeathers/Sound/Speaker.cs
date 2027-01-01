using System.Runtime.InteropServices;

namespace RealWeathers.Sound;

/// Plays a Synth on the default output through winmm, from a thread of its own that holds the device only while there is something to hear.
/// Fails soft: without a device it tries again now and then. If the frames stop coming (the interface is hidden, a loading screen), it falls silent by itself.
public sealed unsafe class Speaker : IDisposable
{
    const int Frames = 1792, Buffers = 4;            // 41 ms each
    const int Silence = Synth.Rate / Frames * 3;     // buffers of nothing before the device is let go
    readonly Synth _synth;
    readonly Thread _thread;
    readonly AutoResetEvent _done = new(false);
    volatile bool _stop;
    long _heardFrom;
    float _volume;

    public string Status { get; private set; } = "silent";

    public Speaker(Synth synth)
    {
        _synth = synth;
        _thread = new Thread(Run) { IsBackground = true, Name = "RealWeathers sound", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// Call once a frame.
    public void Feed(in Soundscape s, in Mix mix, float volume)
    {
        Volatile.Write(ref _volume, volume); Interlocked.Exchange(ref _heardFrom, Environment.TickCount64);
        _synth.Set(s, mix);
    }

    void Run()
    {
        nint device = 0; var headers = (WaveHeader*)NativeMemory.AllocZeroed((nuint)(Buffers * sizeof(WaveHeader))); var data = (short*)NativeMemory.AllocZeroed(Buffers * Frames * 4);
        var mix = new float[Frames * 2]; float volume = 0f; int quiet = 0;
        try
        {
            while (!_stop)
            {
                if (Environment.TickCount64 - Interlocked.Read(ref _heardFrom) > 400) _synth.Hush();
                if (device == 0)
                {
                    if (_synth.Idle || Volatile.Read(ref _volume) <= 0.0005f) { Status = "silent"; _done.WaitOne(120); continue; }
                    if ((device = Open(headers, data)) == 0) { Status = "no sound device"; _done.WaitOne(3000); continue; }
                    Status = "playing"; quiet = 0;
                }
                bool wrote = false, lost = false;
                for (int b = 0; b < Buffers && !lost; b++)
                {
                    if ((Volatile.Read(ref headers[b].Flags) & Queued) != 0) continue;
                    _synth.Render(mix);
                    float to = Volatile.Read(ref _volume); short* o = data + b * Frames * 2; bool sounds = false;
                    for (int i = 0; i < mix.Length; i++)
                    {
                        if ((i & 1) == 0) volume += (to - volume) * 0.0006f;
                        float v = mix[i] * volume; o[i] = (short)(Math.Clamp(v, -1f, 1f) * 32767f); sounds |= o[i] is > 1 or < -1;
                    }
                    quiet = sounds ? 0 : quiet + 1;
                    lost = waveOutWrite(device, &headers[b], sizeof(WaveHeader)) != 0; wrote = true;
                }
                if (lost || quiet > Silence && (_synth.Idle || to0())) { Close(ref device, headers); if (lost) _done.WaitOne(1000); continue; }
                if (!wrote) _done.WaitOne(100);
            }
        }
        catch (Exception e) { Status = "stopped: " + e.Message; }
        finally { Close(ref device, headers); NativeMemory.Free(headers); NativeMemory.Free(data); }
        bool to0() => Volatile.Read(ref _volume) <= 0.0005f;
    }

    nint Open(WaveHeader* headers, short* data)
    {
        var format = new WaveFormat { Tag = 1, Channels = 2, Rate = Synth.Rate, BytesPerSecond = Synth.Rate * 4, Align = 4, Bits = 16 };
        // an event to wake the thread, not a call back into code that may have been unloaded
        if (waveOutOpen(out nint device, uint.MaxValue, &format, _done.SafeWaitHandle.DangerousGetHandle(), 0, 0x50000) != 0) return 0;
        for (int b = 0; b < Buffers; b++)
        {
            headers[b] = new WaveHeader { Data = (nint)(data + b * Frames * 2), Length = Frames * 4 };
            if (waveOutPrepareHeader(device, &headers[b], sizeof(WaveHeader)) == 0) continue;
            Close(ref device, headers); return 0;
        }
        return device;
    }

    static void Close(ref nint device, WaveHeader* headers)
    {
        if (device == 0) return;
        waveOutReset(device);
        for (int b = 0; b < Buffers; b++) if ((headers[b].Flags & Prepared) != 0) waveOutUnprepareHeader(device, &headers[b], sizeof(WaveHeader));
        waveOutClose(device); device = 0;
    }

    public void Dispose()
    {
        _stop = true; _done.Set();
        if (_thread.Join(3000)) _done.Dispose();
    }

    const uint Prepared = 2, Queued = 0x10;
    [StructLayout(LayoutKind.Sequential)] struct WaveHeader { public nint Data; public uint Length, Recorded; public nint User; public uint Flags, Loops; public nint Next, Reserved; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct WaveFormat { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
    [DllImport("winmm.dll")] static extern int waveOutOpen(out nint device, uint id, WaveFormat* format, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(nint device, WaveHeader* header, int size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(nint device, WaveHeader* header, int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(nint device, WaveHeader* header, int size);
    [DllImport("winmm.dll")] static extern int waveOutReset(nint device);
    [DllImport("winmm.dll")] static extern int waveOutClose(nint device);
}
