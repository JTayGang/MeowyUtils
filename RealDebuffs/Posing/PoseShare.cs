using System.IO;
using System.IO.Compression;
using System.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace RealDebuffs.Posing;

/// Shows the pose the character is held in to others, as SimpleHeels' "LivePose_v2" tag. SimpleHeels hands its data to sync plugins itself, so
/// nothing here talks to them. Whatever the tag held before is put back afterwards. Framework thread only.
internal sealed class PoseShare
{
    const string Tag = "LivePose_v2";
    /// Never two copies closer than this, whatever asks.
    public const float Interval = 5f;

    readonly ICallGateSubscriber<int, string, string, object?> _set;
    readonly ICallGateSubscriber<int, string, string?> _get;
    readonly ICallGateSubscriber<int, string, object?> _remove;
    readonly IPluginLog _log;
    string? _before, _sent, _asked;
    double _last = -100;

    public string Status { get; private set; } = "nothing shared";

    public PoseShare(IDalamudPluginInterface plugin, IPluginLog log)
    {
        _log = log;
        _set = plugin.GetIpcSubscriber<int, string, string, object?>("SimpleHeels.SetTag");
        _get = plugin.GetIpcSubscriber<int, string, string?>("SimpleHeels.GetTag");
        _remove = plugin.GetIpcSubscriber<int, string, object?>("SimpleHeels.RemoveTag");
    }

    /// Once a frame: the pose that should be up now (PoseEncoder's form), or null for none.
    public void Update(string? pose)
    {
        if (pose == null) { Clear(); return; }
        double now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        if (ReferenceEquals(pose, _asked) || now - _last < Interval) return;
        _last = now; _asked = pose;     // one try for each pose, taken or not
        try
        {
            string packed = Pack(pose);
            string? before = _sent == null ? _get.InvokeFunc(0, Tag) : _before;
            _set.InvokeAction(0, Tag, packed);
            _before = before; _sent = packed;
            Status = $"shared ({packed.Length / 1024f:F1} KB)";
        }
        catch (Exception ex)
        {
            Status = "SimpleHeels did not take it (is it installed?): " + ex.GetBaseException().Message;
            _log.Debug(ex, "RealDebuffs: sharing the pose failed.");
        }
    }

    public void Clear()
    {
        _asked = null;
        if (_sent == null) return;
        try
        {
            if (_before != null) _set.InvokeAction(0, Tag, _before); else _remove.InvokeAction(0, Tag);
            Status = "taken down again";
        }
        catch (Exception ex)
        {
            Status = "could not take the shared pose down: " + ex.GetBaseException().Message;
            _log.Debug(ex, "RealDebuffs: clearing the shared pose failed.");
        }
        _sent = _before = null;
    }

    static string Pack(string json)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionMode.Compress, true)) gzip.Write(Encoding.UTF8.GetBytes(json));
        return Convert.ToBase64String(packed.ToArray());
    }
}
