using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using ControlStruct = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using RenderCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Camera;

namespace RealWeathers.Game;

/// Fills a WorldView from the game once a frame, and answers what the weather is and what stands over a point. Strictly read-only.
internal sealed unsafe class WorldReader(IObjectTable objects)
{
    readonly WorldView _view = new();
    public string Body => $"knees at {_view.Knee:0.00}, tail of {_view.TailPoints} points";
    readonly TailReader _tail = new();
    float _sign = 1f;

    /// The weather row the game shows now, 0 when it says nothing.
    public static byte WeatherId()
    {
        var manager = WeatherManager.Instance();
        return manager == null ? (byte)0 : manager->GetCurrentWeather();
    }

    /// others: whether other players matter to what is shown.
    public WorldView? Sample(bool others)
    {
        ControlStruct* control = ControlStruct.Instance();
        if (control == null || !_view.SetCamera(control->ViewProjectionMatrix)) return null;
        var player = objects.LocalPlayer;
        _view.Root = player?.Position ?? default;
        _view.Tall = player == null ? 0f : 1.7f;
        _view.Floor = null;
        if (player != null)
        {
            var (solid, water) = Under(_view.Root + new Vector3(0f, 0.6f, 0f), 200f);
            _view.Floor = solid is { } s && water is { } l ? Max(s, l) : solid ?? water;
        }
        _tail.Read(player?.Address ?? 0, _view);
        if (others && player != null) ReadOthers(); else _view.OtherCount = 0;
        ReadSun();
        return _view;
    }

    readonly (float Far, int Index, float Knee)[] _near = new (float, int, float)[WorldView.MostOthers];
    int _nearCount; long _nextLook;

    /// The nearest few other players, by place alone: who they are is looked up four times a second, and no bones are read.
    void ReadOthers()
    {
        long now = Environment.TickCount64;
        if (now >= _nextLook)
        {
            _nextLook = now + 250; _nearCount = 0;
            // characters have the even places, and the player the first
            for (int i = 2; i < 200; i += 2)
            {
                if (objects[i] is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter who) continue;
                float far = Vector3.DistanceSquared(who.Position, _view.Root);
                if (far > 30f * 30f || _nearCount == _near.Length && far >= _near[^1].Far) continue;
                int at = _nearCount < _near.Length ? _nearCount++ : _near.Length - 1;
                for (; at > 0 && _near[at - 1].Far > far; at--) _near[at] = _near[at - 1];
                _near[at] = (far, i, who.Customize[0] == 3 ? 0.25f : 0.45f);      // Lalafell
            }
        }
        int n = 0;
        for (int k = 0; k < _nearCount; k++)
        {
            nint at = objects.GetObjectAddress(_near[k].Index);
            if (at != 0) _view.Others[n++] = new(((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)at)->Position, _near[k].Knee);
        }
        _view.OtherCount = n;
    }

    /// The way of the light is the shadow camera's axis; which end of it is the sun follows from the hour, except near sunrise and sunset, when the last answer stands.
    void ReadSun()
    {
        var env = EnvManager.Instance();
        if (env == null) return;
        float hours = Math.Clamp(env->DayTimeSeconds, 0f, 86400f) / 3600f, height = Sin((hours - 6f) * (PI / 12f));
        _view.Day = Math.Clamp(height, 0f, 1f); _view.Hour = hours;
        var m = ((RenderCamera*)&env->ShadowCamera)->ViewMatrix;
        Vector3 axis = new(m.M13, m.M23, m.M33);
        float l = axis.Length();
        // where nothing casts shadows that camera is not set up, and would have the sun lie on the horizon at noon: then the hour alone says where it stands
        if (!float.IsFinite(l) || l is < 0.5f or > 2f || Abs(height) >= 0.35f && Abs(axis.Y) < 0.1f * l)
        {
            float a = (hours - 6f) * (PI / 12f) + (height < 0f ? PI : 0f);
            _view.ToSun = Vector3.Normalize(new(Cos(a), Sin(a), 0.35f));
            return;
        }
        axis /= l;
        // the lamp of the hour, sun or moon, stands above the horizon
        if (Abs(height) >= 0.12f && Abs(axis.Y) > 0.05f) _sign = axis.Y > 0f ? 1f : -1f;
        _view.ToSun = axis * _sign;
    }

    /// The heights of the first solid thing and the first water below a point, for ShelterMap.
    public static (float? Solid, float? Water) Under(Vector3 from, float down)
    {
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var module = framework == null ? null : framework->BGCollisionModule;
        if (module == null || module->ShuttingDown) return default;
        // Bits of a surface's material. What one can stand on has 0x4000. Water does not, so a ray for the ground falls through it to the bed: seas and lakes have 0x8000 (one can
        // fish there), pools and fountains only their kind of ground, 0xD in the lowest five bits. Seen in the collision files of Limsa Lominsa, La Noscea, Mist and the Fringes.
        float? sea = Cast(module, from, down, 0x8000)?.Point.Y;
        float? pool = Cast(module, from, down, 0xD) is { } hit && (hit.Material & 0x1F) == 0xD ? hit.Point.Y : null;
        return (Cast(module, from, down, 0x4000)?.Point.Y, sea is { } a && pool is { } b ? Max(a, b) : sea ?? pool);
    }

    /// The height of the first ceiling over a point. Surfaces stop a ray only from the side they face, and ceilings face down: seen in the Hyaline, in Ul'dah's passages and Ishgard's halls.
    public static float? Over(Vector3 from, float up)
    {
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var module = framework == null ? null : framework->BGCollisionModule;
        return module == null || module->ShuttingDown ? null : Cast(module, from, up, 0x4000, 1f)?.Point.Y;
    }

    /// Straight down, or up, to the first surface whose material has all of these bits.
    static RaycastHit? Cast(BGCollisionModule* module, Vector3 from, float far, int bits, float y = -1f)
    {
        RaycastHit hit = default;
        Vector3 way = new(0f, y, 0f);
        int* flags = stackalloc int[] { bits, 0, bits, 0 };
        return module->RaycastMaterialFilter(&hit, &from, &way, far, 1, flags) && float.IsFinite(hit.Point.Y) ? hit : null;
    }
}
