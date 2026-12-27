using System.IO.Compression;
using System.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace FPSBooster;

/// Publishes the held pose as SimpleHeels' "LivePose_v2" tag. SimpleHeels hands its data to sync plugins itself, so nothing
/// here talks to them. Whatever the tag held before is put back afterwards. Framework thread only.
sealed class TentaclePoseShare
{
    const string Tag = "LivePose_v2";
    const float MinimumGap = 5f; // never two uploads closer than this, whatever asks

    readonly ICallGateSubscriber<int, string, string, object?> _set;
    readonly ICallGateSubscriber<int, string, string?> _get;
    readonly ICallGateSubscriber<int, string, object?> _remove;
    readonly IPluginLog _log;
    string? _before, _sent;
    float _lastSend = -100f;

    public TentaclePoseShare(IDalamudPluginInterface plugin, IPluginLog log)
    {
        _log = log;
        _set = plugin.GetIpcSubscriber<int, string, string, object?>("SimpleHeels.SetTag");
        _get = plugin.GetIpcSubscriber<int, string, string?>("SimpleHeels.GetTag");
        _remove = plugin.GetIpcSubscriber<int, string, object?>("SimpleHeels.RemoveTag");
    }

    public bool Sharing => _sent != null;
    public string Status { get; private set; } = "nothing shared";

    /// True once the pose is out (or already was); false to try again later.
    public bool Publish(string json, float now)
    {
        if (now - _lastSend < MinimumGap) return false;
        try
        {
            string packed = Pack(json);
            if (packed == _sent) return true;
            if (_sent == null) _before = _get.InvokeFunc(0, Tag);
            _set.InvokeAction(0, Tag, packed);
            _sent = packed;
            _lastSend = now;
            Status = $"shared ({packed.Length / 1024f:F1} KB)";
            return true;
        }
        catch (Exception ex)
        {
            _lastSend = now;
            Status = "SimpleHeels did not take it (is it installed?): " + ex.GetBaseException().Message;
            _log.Debug(ex, "FPSBooster: pose share failed.");
            return true; // no point retrying the same pose every frame
        }
    }

    public void Clear()
    {
        if (_sent == null) return;
        try
        {
            if (_before != null) _set.InvokeAction(0, Tag, _before);
            else _remove.InvokeAction(0, Tag);
            Status = "cleared";
        }
        catch (Exception ex)
        {
            Status = "could not clear the shared pose: " + ex.GetBaseException().Message;
            _log.Debug(ex, "FPSBooster: pose share clear failed.");
        }
        _sent = _before = null;
    }

    static string Pack(string json)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionMode.Compress, true))
            gzip.Write(Encoding.UTF8.GetBytes(json));
        return Convert.ToBase64String(packed.ToArray());
    }
}
