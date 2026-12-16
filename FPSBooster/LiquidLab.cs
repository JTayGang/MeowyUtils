using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using ControlStruct = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using CameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;
using SceneCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Camera;
using FfxivVector2 = FFXIVClientStructs.FFXIV.Common.Math.Vector2;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;

namespace FPSBooster;

/// <summary>A LivePose-mapped bone identity from the current local-player skeleton.</summary>
public readonly record struct LivePoseBoneChoice(int PartialIndex, int BoneIndex, int PoseSlot, string Name)
{
    public string Label => $"P{PartialIndex}: {Name} (B{BoneIndex})";
}

/// <summary>
/// W0 prototype for the RealDebuffs plan (Part III, phase W0): liquid shed by the character falls on analytic
/// ballistic paths, lands on the BGCollision ground and feeds persistent, world-anchored ground pools.
/// CPU only, drawn through the ImGui background draw list. No depth occlusion (that is L0). Reads game state; writes none.
/// </summary>
public sealed unsafe class LiquidLab : IDisposable
{
    private enum Kind { Blood = 0, Water = 1, Slime = 2, Drool = 3 }
    private enum Mode { Manual, AutoStatus }

    private static readonly string[] ManualKindLabels = { "Blood", "Water", "Drool (tongue out)", "Slime" };

    private const int MaxDrops = 192;
    private const int MaxSplash = 256;
    private const int MaxStrands = 24;
    private const int MaxRippleDraws = 6;
    private const int MaxPools = 8;
    private const int N = 40;                       // cells per pool side
    private const float CellSize = 0.06f;           // yalms
    private const float PoolHalf = N * CellSize * 0.5f;
    // The GPU puddle pass packs pools with these exact dimensions; a mismatch fails the build (constant divide-by-zero).
    private const int GpuPackingGuard = 1 / (N == PuddleGpuData.GridCells && MaxPools <= PuddleGpuData.MaxPuddles && CellSize == PuddleGpuData.CellSize ? 1 : 0);
    private const float CellArea = CellSize * CellSize;
    private const float PoolStep = 1f / 30f;
    private const float Gravity = 9.8f;
    private const float RimDrain = 0.35f;
    private const float DryThreshold = 2e-5f;       // film thinner than this (yalms) counts as bare ground
    private const float EdgeDryBoost = 2.0f;         // evaporation multiplier gained by a cell as its neighbours go dry: x(1 + boost * dryFraction)
    private const int MaxRaysPerFrame = 8;
    private const int MaxSpawnPerFrame = 6;
    private const int GridVerts = (N + 1) * (N + 1);
    private const int EmbeddedSceneCameraOffset = 0x10;
    // SimpleHeels LivePose's BrioCharacterBase overlay reads these two scale factors
    // from the CharacterBase allocation and multiplies them into DrawObject.Scale.
    private const int LivePoseScaleFactor1Offset = 0x2A0;
    private const int LivePoseScaleFactor2Offset = 0x2A4;

    private static readonly string[] BloodKeywords = { "bleed", "hemorrhage" };
    private static readonly string[] WaterKeywords = { "dropsy", "drowning", "drenched", "waterlogged", "flooded" };

    // Prefer the Dawntrail lower-center opening-lip pair: it places the drip origin on the
    // lower mouth edge. Other lip pairs remain as compatibility fallbacks for older/custom rigs.
    private static readonly (string Left, string Right)[] MouthBonePairs =
    {
        // Some YAS/Rue+ builds expose the left lower-lip bone with a numeric suffix ("_1").
        ("j_f_dlip_02_1", "j_f_dlip_02_r"),
        ("j_f_dlip_02_l", "j_f_dlip_02_r"),
        ("j_f_dlip_01_l", "j_f_dlip_01_r"),
        ("j_f_dlip_l", "j_f_dlip_r"),
        ("j_f_ulip_02_l", "j_f_ulip_02_r"),
        ("j_f_ulip_01_l", "j_f_ulip_01_r"),
        ("j_f_ulip_l", "j_f_ulip_r"),
        ("n_f_ulip_l", "n_f_ulip_r"),
        ("j_f_lip_l", "j_f_lip_r"),
        ("n_f_lip_l", "n_f_lip_r"),
    };
    private static readonly string[] MouthSingleBoneCandidates =
    {
        "j_f_dlip_02_1", "j_f_dlip_02_l", "j_f_dlip_02_r", "j_f_dlip_01_l", "j_f_dlip_01_r",
        "j_f_dlip_l", "j_f_dlip_r", "j_f_dlip",
        "j_f_ulip_02_l", "j_f_ulip_02_r", "j_f_ulip_01_l", "j_f_ulip_01_r",
        "n_f_ulip_l", "n_f_ulip_r", "j_f_ulip_l", "j_f_ulip_r",
        "j_f_ulip", "n_f_ulip", "j_f_lip_l", "j_f_lip_r", "n_f_lip_l", "n_f_lip_r",
    };
    private struct Drop
    {
        public bool Alive;
        public Kind Kind;
        public Vector3 P0, V0;
        public float T0, Duration, Radius, Volume;
        public Vector3 LandPoint, LandNormal;
    }

    private struct Splash
    {
        public bool Alive, Ripple;
        public Kind Kind;
        public Vector3 P0, V0, Normal;
        public float T0, Life, Radius;
    }

    private sealed class Pool
    {
        public bool Alive, Evicting;
        public Kind Kind;
        public Vector3 Center, Normal, AxisX, AxisZ;
        public readonly float[] T = new float[N * N];
        public readonly float[] Tmp = new float[N * N];
        public float Wet = 1f, Fade = 1f, LastAdd;
        public double Present;
        public int MinU = int.MaxValue, MaxU = -1, MinV = int.MaxValue, MaxV = -1;
        public double StepAccumulator;
        public int SeedU, SeedV;   // offsets into DryRoughness so neighbouring pools do not dry in the same pattern
    }

    private struct PlayerState
    {
        public Vector3 Position, Forward, Velocity;
        public Vector3 MouthAnchor, MouthLeftReference, MouthRightReference;
        public bool HasMouthAnchor, HasMouthPairReferences;
        public float Height;
        public int BloodStacks, WaterStacks;
    }

    private sealed class BoneChoice
    {
        public int PartialIndex;
        public int BoneIndex;
        public int PoseSlot;
        public string Name = string.Empty;
    }

    private sealed class BoneAnchor
    {
        public int PartialIndex;
        public int BoneIndex;
        public int PoseSlot = -1;
        public string BoneName = string.Empty;
        public bool Enabled = true;
        public float Rate = 1f;
        public float Accumulator;
        public Vector3 WorldPosition;
        public bool HasWorldPosition;
        public string TransformInfo = string.Empty;
    }

    // services
    private readonly IObjectTable _objects;
    private readonly IClientState _clientState;
    private readonly IDataManager _data;
    private readonly RealDebuffsResearch _research;
    private readonly SceneDepthCaptureProbe _depth;
    private readonly FluidSimulationProbe _fluid;
    private readonly LiquidLabDepthRenderer _depthRenderer;

    // state
    private readonly Drop[] _drops = new Drop[MaxDrops];
    private readonly Splash[] _splashes = new Splash[MaxSplash];
    private readonly LiquidStrand[] _strands = new LiquidStrand[MaxStrands];
    private readonly Pool[] _pools = new Pool[MaxPools];
    private readonly List<BoneChoice> _availableBoneChoices = new();
    private readonly List<BoneAnchor> _customBoneAnchors = new();
    private float _mouthAccumulator;
    private readonly Vector2[] _sx = new Vector2[GridVerts];
    private readonly uint[] _sc = new uint[GridVerts];
    private readonly float[] _sz = new float[GridVerts];
    private readonly bool[] _sv = new bool[GridVerts];
    private readonly HashSet<uint> _bloodIds = new();
    private readonly HashSet<uint> _waterIds = new();
    private bool _statusSetsBuilt;
    private string _statusSetInfo = "not built";

    private long _lastTimestamp;
    private float _clock;
    private uint _rng = 0x9E3779B9u;
    private uint _territory;
    private bool _hasPrevPosition;
    private Vector3 _prevPosition, _smoothedVelocity;
    private nint _anchorCharacterBase, _anchorSkeleton;
    private bool _anchorMapBuilt;
    private int _anchorMapRetryCounter;
    private int _partialSkeletonCount;
    private int _mouthPartialSkeleton = -1;
    private int _mouthLeftBoneIndex = -1;
    private string _mouthLeftBoneName = string.Empty;
    private int _mouthRightPartialSkeleton = -1;
    private int _mouthRightBoneIndex = -1;
    private string _mouthRightBoneName = string.Empty;
    private bool _mouthAnchorOn = true;
    private float _mouthAnchorRate = 1f;
    private int _bonePickerPartial;
    private int _selectedBoneChoice = -1;
    private string _bonePickerSearch = string.Empty;
    private const string MouthAttachmentSafetyStatus =
        "Native CharacterBase attachment virtuals remain disabled because GetAttachBoneWorldTransform crashed in-game. The mouth uses a read-only mathematical reproduction of LivePose partial reparenting: child target Propagate × inverse(child root Propagate) × cached P0 parent DontPropagate. DrawObject world scale includes CharacterBase scale factors at 0x2A0 and 0x2A4; markers use the active SceneCamera.WorldToScreen. The game-owned Havok pose is never modified.";
    private string _mouthAnchorSource = "Waiting for live lower-lip bones.";
    private PlayerState _framePlayerState;
    private bool _hasFramePlayerState;
    private string _skeletonStatus = "Waiting for the local character skeleton.";
    private long _lastTickSequence;
    private int _pendingBurst;
    private int _raysThisFrame;
    private long _raysTotal;
    private float _raysPerSecond;
    private long _raysAtLastSecond;
    private float _secondAccumulator;
    private double _updateMs, _drawMs;
    private int _vertsDrawn, _dropsAlive, _splashAlive, _strandsAlive, _poolsAlive;
    private double _ledgerAdded, _ledgerEvaporated, _ledgerEvicted;
    private string _status = "Off.";
    private string _lightStatus = "";
    private string _depthStatus = "Waiting for scene-depth capture.";
    private string _copyStatus = "";
    private Kind _activeKind = Kind.Blood;
    private bool _activeDripping;
    private bool _disposed;

    // settings
    private bool _enabled;
    private Mode _mode = Mode.Manual;
    private Kind _manualKind = Kind.Blood;
    private bool _manualDripping = true;
    private bool _showAnchors = true;
    private float _dropRadius = 0.03f;
    private float _inheritVelocity = 0.8f;
    private float _jitter = 0.25f;
    private float _strandLength = 0.62f;
    private float _strandLife = 0.95f;
    private float _strandDamping = 0.82f;
    private bool _burstOnTick = true;
    private int _tickBurst = 5;
    private float _dryMultiplier = 1f;
    private float _crustSeconds = 60f;
    private float _evictDistance = 80f;
    private bool _useGameLight = true;
    private float _lightAzimuth = 40f, _lightElevation = 50f;
    private float _gloss = 1f, _shininess = 90f, _relief = 8f, _ambient = 0.62f, _opacity = 1f;
    private bool _showPoolBounds;
    private bool _depthOcclusionEnabled = true;
    private bool _conservativeDepthSample;
    private bool _gpuPuddles = true;                   // per-pixel GPU puddle surface (falls back to the CPU mesh automatically)
    private float _puddleEdge = 0.15f;                 // rim position, as a fraction of the liquid's contact thickness
    private float _puddleSoft = 0.60f;                 // rim feather, as a fraction of the contact thickness
    private bool _showDepthRejects;
    private const float PuddleLift = 0.005f;           // yalms the GPU puddle plane sits above the collision hit
    private const float FallbackAnchorHeight = 1.8f;   // used only when both native player-height values are invalid

    public LiquidLab(IObjectTable objects, IClientState clientState, IDataManager data, RealDebuffsResearch research,
        SceneDepthCaptureProbe depth, FluidSimulationProbe fluid)
    {
        _objects = objects;
        _clientState = clientState;
        _data = data;
        _research = research;
        _depth = depth;
        _fluid = fluid;
        _depthRenderer = new LiquidLabDepthRenderer(fluid);
        for (int i = 0; i < MaxPools; i++) _pools[i] = new Pool();
        for (int i = 0; i < MaxStrands; i++) _strands[i] = new LiquidStrand();
    }

    // ------------------------------------------------------------------ small helpers

    private float Rand()
    {
        _rng ^= _rng << 13;
        _rng ^= _rng >> 17;
        _rng ^= _rng << 5;
        return (_rng & 0xFFFFFF) / 16777216f;
    }

    private float RandSigned() => Rand() * 2f - 1f;

    private static float Saturate(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

    private static uint Pack(float r, float g, float b, float a) =>
        ((uint)(Saturate(a) * 255f + 0.5f) << 24) | ((uint)(Saturate(b) * 255f + 0.5f) << 16) | ((uint)(Saturate(g) * 255f + 0.5f) << 8) | (uint)(Saturate(r) * 255f + 0.5f);

    // Shared finite-value guard for the LivePose matrix diagnostics and world-space candidates.
    private static bool IsFinite(Vector2 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool UsableHeight(float h) => float.IsFinite(h) && h > 0.3f && h < 6f;

    private static float FallTime(float startY, float velocityY, float groundY)
    {
        float drop = startY - groundY;
        if (drop <= 0f) return 0f;
        float discriminant = velocityY * velocityY + 2f * Gravity * drop;
        return MathF.Max(0f, (velocityY + MathF.Sqrt(discriminant)) / Gravity);
    }

    // Time at which the ballistic path crosses the plane through `hit` with `normal`; -1 if it never does.
    private static float PlaneTime(in Vector3 start, in Vector3 velocity, in Vector3 hit, in Vector3 normal)
    {
        float a = -0.5f * Gravity * normal.Y;
        float b = Vector3.Dot(normal, velocity);
        float c = Vector3.Dot(normal, start - hit);
        if (c <= 0f) return 0f;
        if (MathF.Abs(a) < 1e-6f) return -1f;
        float disc = b * b - 4f * a * c;
        if (disc < 0f) return -1f;
        float root = MathF.Sqrt(disc);
        float t = MathF.Max((-b + root) / (2f * a), (-b - root) / (2f * a));
        return t >= 0f ? t : -1f;
    }

    private static float PlaneHeight(in Vector3 hit, in Vector3 normal, float x, float z) =>
        hit.Y - (normal.X * (x - hit.X) + normal.Z * (z - hit.Z)) / MathF.Max(0.25f, normal.Y);

    private static Vector3 BallisticPosition(in Vector3 p0, in Vector3 v0, float t) =>
        new(p0.X + v0.X * t, p0.Y + v0.Y * t - 0.5f * Gravity * t * t, p0.Z + v0.Z * t);

    private static bool ContainsAny(string text, string[] keywords)
    {
        for (int i = 0; i < keywords.Length; i++)
            if (text.Contains(keywords[i], StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void EnsureStatusSets()
    {
        if (_statusSetsBuilt) return;
        _statusSetsBuilt = true;
        try
        {
            foreach (var row in _data.GetExcelSheet<Lumina.Excel.Sheets.Status>(ClientLanguage.English))
            {
                string name = row.Name.ToString();
                if (name.Length == 0) continue;
                if (ContainsAny(name, BloodKeywords)) _bloodIds.Add(row.RowId);
                else if (ContainsAny(name, WaterKeywords)) _waterIds.Add(row.RowId);
            }
            _statusSetInfo = $"{_bloodIds.Count} bleeding-type and {_waterIds.Count} dropsy-type statuses matched by name (same keywords as RealDebuffs).";
        }
        catch (Exception ex) { _statusSetInfo = "Status sheet read failed: " + ex.Message; }
    }

    // ------------------------------------------------------------------ per-frame entry point

    public void DrawOverlay()
    {
        if (_disposed || !_enabled) return;
        try { Frame(); }
        catch (Exception ex) { _status = "Frame failed: " + ex.GetType().Name + ": " + ex.Message; }
    }

    private void Frame()
    {
        long now = Stopwatch.GetTimestamp();
        float dt = _lastTimestamp == 0 ? 0.016f : (float)((now - _lastTimestamp) / (double)Stopwatch.Frequency);
        _lastTimestamp = now;
        dt = Math.Clamp(dt, 0.0005f, 0.1f);
        _clock += dt;

        _raysThisFrame = 0;
        Update(dt);
        long afterUpdate = Stopwatch.GetTimestamp();
        Render();
        long afterRender = Stopwatch.GetTimestamp();

        double toMs = 1000.0 / Stopwatch.Frequency;
        _updateMs += ((afterUpdate - now) * toMs - _updateMs) * 0.05;
        _drawMs += ((afterRender - afterUpdate) * toMs - _drawMs) * 0.05;

        _secondAccumulator += dt;
        if (_secondAccumulator >= 1f)
        {
            _raysPerSecond = (_raysTotal - _raysAtLastSecond) / _secondAccumulator;
            _raysAtLastSecond = _raysTotal;
            _secondAccumulator = 0f;
        }
    }

    // ------------------------------------------------------------------ update

    private bool TryReadPlayer(float dt, out PlayerState state)
    {
        state = default;
        _hasFramePlayerState = false;
        var player = _objects.LocalPlayer;
        if (player == null || player.Address == 0) return false;
        _research.NotifyLocalPlayerAddress(player.Address);

        GameObject* obj = (GameObject*)player.Address;
        Vector3 position = obj->Position;
        float rotation = obj->Rotation;
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) || !float.IsFinite(rotation)) return false;

        float virtualHeight = obj->GetHeight();
        float fieldHeight = obj->Height;
        float height = UsableHeight(virtualHeight) ? virtualHeight : (UsableHeight(fieldHeight) ? fieldHeight : FallbackAnchorHeight);

        Vector3 forward = new(MathF.Sin(rotation), 0f, MathF.Cos(rotation));

        Vector3 velocity = Vector3.Zero;
        if (_hasPrevPosition && dt > 1e-4f)
        {
            Vector3 delta = position - _prevPosition;
            if (delta.LengthSquared() < 64f)
            {
                Vector3 raw = delta / dt;
                raw.Y = 0f;
                if (raw.Length() > 14f) raw = Vector3.Normalize(raw) * 14f;
                _smoothedVelocity = Vector3.Lerp(_smoothedVelocity, raw, 0.35f);
            }
            else _smoothedVelocity = Vector3.Zero;
            velocity = _smoothedVelocity;
        }
        _prevPosition = position;
        _hasPrevPosition = true;

        int blood = 0, water = 0;
        if (_mode == Mode.AutoStatus)
        {
            EnsureStatusSets();
            foreach (var status in player.StatusList)
            {
                if (status == null || status.StatusId == 0) continue;
                int stacks = Math.Max(1, (int)status.Param);
                if (_bloodIds.Contains(status.StatusId)) blood = Math.Max(blood, stacks);
                else if (_waterIds.Contains(status.StatusId)) water = Math.Max(water, stacks);
            }
        }

        state = new PlayerState { Position = position, Forward = forward, Velocity = velocity, Height = height, BloodStacks = blood, WaterStacks = water };
        TryPopulateSkeletonAnchors(obj, ref state);
        _framePlayerState = state;
        _hasFramePlayerState = true;
        return true;
    }

    private void Update(float dt)
    {
        uint territory = _clientState.TerritoryType;
        if (territory != _territory)
        {
            if (_territory != 0) EvictAllPools(true);
            _territory = territory;
        }

        bool havePlayer = TryReadPlayer(dt, out PlayerState player);

        // what is dripping and how hard
        bool dripping;
        Kind kind;
        float intensity = 1f;
        if (_mode == Mode.Manual) { dripping = _manualDripping; kind = _manualKind; }
        else if (player.BloodStacks > 0) { dripping = true; kind = Kind.Blood; intensity = 1f + 0.5f * (player.BloodStacks - 1); }
        else if (player.WaterStacks > 0) { dripping = true; kind = Kind.Water; intensity = 1f + 0.5f * (player.WaterStacks - 1); }
        else { dripping = false; kind = _manualKind; }
        _activeKind = kind;
        _activeDripping = dripping && havePlayer;

        // DoT tick pulses from the research hook (shared so the same function is only hooked once)
        long tickSequence = _research.LocalTickSequence;
        if (tickSequence != _lastTickSequence)
        {
            if (_burstOnTick && _research.TryGetLastLocalTick(out var tick) && tick.Sequence > _lastTickSequence)
            {
                bool isBloodTick = _mode == Mode.Manual || _bloodIds.Contains(tick.StatusId) || _bloodIds.Count == 0;
                if (isBloodTick) _pendingBurst += _tickBurst;
            }
            _lastTickSequence = tickSequence;
        }

        if (havePlayer)
        {
            int spawned = 0;
            if (_activeDripping)
            {
                if (_mouthAnchorOn && player.HasMouthAnchor)
                {
                    _mouthAccumulator = MathF.Min(_mouthAccumulator + _mouthAnchorRate * intensity * dt, 3f);
                    while (_mouthAccumulator >= 1f && spawned < MaxSpawnPerFrame)
                    {
                        if (!TrySpawnAtAnchor(0, player.MouthAnchor, kind, player)) break;
                        _mouthAccumulator -= 1f;
                        spawned++;
                    }
                }
                else _mouthAccumulator = 0f;

                for (int i = 0; i < _customBoneAnchors.Count; i++)
                {
                    if (spawned >= MaxSpawnPerFrame) break;
                    BoneAnchor anchor = _customBoneAnchors[i];
                    if (!anchor.Enabled || !anchor.HasWorldPosition)
                    {
                        anchor.Accumulator = 0f;
                        continue;
                    }

                    anchor.Accumulator = MathF.Min(anchor.Accumulator + anchor.Rate * intensity * dt, 3f);
                    while (anchor.Accumulator >= 1f && spawned < MaxSpawnPerFrame)
                    {
                        if (!TrySpawnAtAnchor(i + 1, anchor.WorldPosition, kind, player)) break;
                        anchor.Accumulator -= 1f;
                        spawned++;
                    }
                }
            }
            while (_pendingBurst > 0 && spawned < MaxSpawnPerFrame)
            {
                int anchor = PickEnabledAnchor(player);
                if (anchor < 0 || !TrySpawnEnabledAnchor(anchor, kind, player)) break;
                _pendingBurst--;
                spawned++;
            }
            if (_pendingBurst > 64) _pendingBurst = 64;
        }

        UpdateStrands(dt, player, havePlayer);
        UpdateDrops();
        UpdatePools(dt, havePlayer ? player.Position : default, havePlayer);

        int dropsAlive = 0, splashAlive = 0, strandsAlive = 0, poolsAlive = 0;
        for (int i = 0; i < MaxDrops; i++) if (_drops[i].Alive) dropsAlive++;
        for (int i = 0; i < MaxSplash; i++) if (_splashes[i].Alive) splashAlive++;
        for (int i = 0; i < MaxStrands; i++) if (_strands[i].Alive) strandsAlive++;
        for (int i = 0; i < MaxPools; i++) if (_pools[i].Alive) poolsAlive++;
        _dropsAlive = dropsAlive;
        _splashAlive = splashAlive;
        _strandsAlive = strandsAlive;
        _poolsAlive = poolsAlive;
        _status = havePlayer ? (_activeDripping ? $"Dripping {kind} (intensity {intensity:F1})." : "Idle.") : "Local player unavailable.";
    }

    // Anchor index 0 is the fixed lower-lip midpoint; 1..N address user-selected bones.
    private int PickEnabledAnchor(in PlayerState player)
    {
        int count = _mouthAnchorOn && player.HasMouthAnchor ? 1 : 0;
        for (int i = 0; i < _customBoneAnchors.Count; i++)
            if (_customBoneAnchors[i].Enabled && _customBoneAnchors[i].HasWorldPosition) count++;
        if (count == 0) return -1;

        int pick = (int)(Rand() * count);
        if (_mouthAnchorOn && player.HasMouthAnchor && pick-- == 0) return 0;
        for (int i = 0; i < _customBoneAnchors.Count; i++)
        {
            var anchor = _customBoneAnchors[i];
            if (!anchor.Enabled || !anchor.HasWorldPosition) continue;
            if (pick-- == 0) return i + 1;
        }
        return -1;
    }

    private bool TrySpawnEnabledAnchor(int anchorIndex, Kind kind, in PlayerState player)
    {
        if (anchorIndex == 0)
            return player.HasMouthAnchor && TrySpawnAtAnchor(0, player.MouthAnchor, kind, player);
        int customIndex = anchorIndex - 1;
        if (customIndex < 0 || customIndex >= _customBoneAnchors.Count) return false;
        BoneAnchor anchor = _customBoneAnchors[customIndex];
        return anchor.Enabled && anchor.HasWorldPosition && TrySpawnAtAnchor(anchorIndex, anchor.WorldPosition, kind, player);
    }

    private void ResetAnchorBoneMap()
    {
        _anchorCharacterBase = 0;
        _anchorSkeleton = 0;
        _anchorMapBuilt = false;
        _anchorMapRetryCounter = 0;
        _partialSkeletonCount = 0;
        _availableBoneChoices.Clear();
        _mouthPartialSkeleton = -1;
        _mouthLeftBoneIndex = -1;
        _mouthLeftBoneName = string.Empty;
        _mouthRightPartialSkeleton = -1;
        _mouthRightBoneIndex = -1;
        _mouthRightBoneName = string.Empty;
        _selectedBoneChoice = -1;
        foreach (var anchor in _customBoneAnchors)
        {
            anchor.PartialIndex = -1;
            anchor.BoneIndex = -1;
            anchor.PoseSlot = -1;
            anchor.HasWorldPosition = false;
            anchor.TransformInfo = "Waiting for skeleton scan.";
        }
        _mouthAnchorSource = "Waiting for live lower-lip bones.";
        _skeletonStatus = "Skeleton map reset; waiting for a live pose.";
    }

    private static bool TryGetBestPose(Skeleton* skeleton, int partialIndex, out HavokPose* pose, out int poseSlot)
    {
        pose = null;
        poseSlot = -1;
        if (skeleton == null || skeleton->PartialSkeletons == null
            || partialIndex < 0 || partialIndex >= skeleton->PartialSkeletonCount)
            return false;

        // SimpleHeels LivePose keeps every available Havok pose (slots 0..3) and uses the
        // first valid one for its live transform cache. Match that behavior per partial.
        var partial = &skeleton->PartialSkeletons[partialIndex];
        for (int slot = 0; slot < 4; slot++)
        {
            HavokPose* candidate = partial->GetHavokPose(slot);
            if (candidate == null || candidate->Skeleton == null
                || candidate->Skeleton->Bones.Data == null || candidate->Skeleton->Bones.Length <= 0)
                continue;
            pose = candidate;
            poseSlot = slot;
            return true;
        }
        return false;
    }

    private void EnsureAnchorBoneMap(CharacterBase* characterBase)
    {
        if (characterBase == null || characterBase->Skeleton == null)
        {
            _skeletonStatus = "Character draw object or skeleton is unavailable.";
            return;
        }

        Skeleton* skeleton = characterBase->Skeleton;
        nint characterAddress = (nint)characterBase;
        nint skeletonAddress = (nint)skeleton;
        bool sameSkeleton = _anchorMapBuilt && _anchorCharacterBase == characterAddress && _anchorSkeleton == skeletonAddress;
        if (sameSkeleton)
        {
            bool complete = _availableBoneChoices.Count > 0 && (_mouthLeftBoneIndex >= 0 || _mouthRightBoneIndex >= 0);
            if (complete || (++_anchorMapRetryCounter % 90) != 0) return;
        }

        bool changedSkeleton = !sameSkeleton;
        _anchorCharacterBase = characterAddress;
        _anchorSkeleton = skeletonAddress;
        _anchorMapBuilt = true;
        _anchorMapRetryCounter = 0;
        _availableBoneChoices.Clear();
        _selectedBoneChoice = -1;
        _mouthPartialSkeleton = -1;
        _mouthLeftBoneIndex = -1;
        _mouthLeftBoneName = string.Empty;
        _mouthRightPartialSkeleton = -1;
        _mouthRightBoneIndex = -1;
        _mouthRightBoneName = string.Empty;

        if (changedSkeleton)
        {
            foreach (var anchor in _customBoneAnchors)
            {
                anchor.PartialIndex = -1;
                anchor.BoneIndex = -1;
                anchor.PoseSlot = -1;
                anchor.HasWorldPosition = false;
                anchor.TransformInfo = "Remapping bone on the current character.";
            }
        }

        int partialCount = Math.Min((int)skeleton->PartialSkeletonCount, 32);
        _partialSkeletonCount = partialCount;
        if (skeleton->PartialSkeletons == null || partialCount == 0)
        {
            _skeletonStatus = "Skeleton exists, but has no loaded partial skeletons yet.";
            return;
        }

        int validPoses = 0;
        var poseSlots = new int[partialCount];
        Array.Fill(poseSlots, -1);
        for (int partialIndex = 0; partialIndex < partialCount; partialIndex++)
        {
            if (!TryGetBestPose(skeleton, partialIndex, out HavokPose* pose, out int slot)
                || pose == null || pose->Skeleton == null)
                continue;

            validPoses++;
            poseSlots[partialIndex] = slot;
            int boneCount = Math.Min(pose->Skeleton->Bones.Length, 2048);
            for (int boneIndex = 0; boneIndex < boneCount; boneIndex++)
            {
                string? boneName;
                try { boneName = pose->Skeleton->Bones[boneIndex].Name.String; }
                catch { continue; }
                if (string.IsNullOrWhiteSpace(boneName)) continue;
                _availableBoneChoices.Add(new BoneChoice
                {
                    PartialIndex = partialIndex,
                    BoneIndex = boneIndex,
                    PoseSlot = slot,
                    Name = boneName,
                });
            }
        }

        // Keep the tested lower-lip pair as the permanent mouth anchor.
        bool mouthPairFound = false;
        foreach (var pair in MouthBonePairs)
        {
            if (!TryFindSkeletonBone(skeleton, partialCount, pair.Left, out int leftPartial, out int leftBone)) continue;
            if (!TryFindSkeletonBone(skeleton, partialCount, pair.Right, out int rightPartial, out int rightBone)) continue;
            if (leftPartial != rightPartial) continue;

            _mouthPartialSkeleton = leftPartial;
            _mouthLeftBoneIndex = leftBone;
            _mouthLeftBoneName = pair.Left;
            _mouthRightPartialSkeleton = rightPartial;
            _mouthRightBoneIndex = rightBone;
            _mouthRightBoneName = pair.Right;
            mouthPairFound = true;
            break;
        }

        if (!mouthPairFound)
        {
            foreach (string candidate in MouthSingleBoneCandidates)
            {
                if (!TryFindSkeletonBone(skeleton, partialCount, candidate, out int partialIndex, out int boneIndex)) continue;
                _mouthPartialSkeleton = partialIndex;
                _mouthLeftBoneIndex = boneIndex;
                _mouthLeftBoneName = candidate;
                break;
            }
        }

        // Re-resolve user-added bones by their exact name, preferring the previous partial.
        foreach (var anchor in _customBoneAnchors)
            ResolveCustomBoneAnchor(anchor, preferExistingPartial: !changedSkeleton);

        int customResolved = 0;
        foreach (var anchor in _customBoneAnchors)
            if (anchor.PartialIndex >= 0 && anchor.BoneIndex >= 0) customResolved++;

        if (_mouthLeftBoneIndex >= 0)
        {
            int mouthSlot = poseSlots[_mouthPartialSkeleton];
            _mouthAnchorSource = _mouthRightBoneIndex >= 0
                ? $"LivePose lower-lip pair: {_mouthLeftBoneName} + {_mouthRightBoneName} (P{_mouthPartialSkeleton}, slot {mouthSlot}); midpoint."
                : $"LivePose lower-lip bone: {_mouthLeftBoneName} (P{_mouthPartialSkeleton}, slot {mouthSlot}).";
        }
        else _mouthAnchorSource = "No lower-lip bone found; using the body-relative safety fallback.";

        _skeletonStatus = $"LivePose bone map: {validPoses}/{partialCount} partials have poses; {_availableBoneChoices.Count} selectable bones; mouth {(_mouthLeftBoneIndex >= 0 ? "mapped" : "fallback")}; custom {customResolved}/{_customBoneAnchors.Count} mapped.";
    }

    private void ResolveCustomBoneAnchor(BoneAnchor anchor, bool preferExistingPartial)
    {
        int preferredPartial = anchor.PartialIndex;
        anchor.PartialIndex = -1;
        anchor.BoneIndex = -1;
        anchor.PoseSlot = -1;
        anchor.HasWorldPosition = false;
        if (string.IsNullOrWhiteSpace(anchor.BoneName)) return;

        BoneChoice? fallback = null;
        foreach (var choice in _availableBoneChoices)
        {
            if (!string.Equals(choice.Name, anchor.BoneName, StringComparison.OrdinalIgnoreCase)) continue;
            if (preferExistingPartial && choice.PartialIndex == preferredPartial)
            {
                fallback = choice;
                break;
            }
            fallback ??= choice;
        }

        if (fallback == null)
        {
            anchor.TransformInfo = "Bone not found on the current character.";
            return;
        }

        anchor.PartialIndex = fallback.PartialIndex;
        anchor.BoneIndex = fallback.BoneIndex;
        anchor.PoseSlot = fallback.PoseSlot;
        anchor.TransformInfo = $"P{fallback.PartialIndex}/B{fallback.BoneIndex}, pose slot {fallback.PoseSlot}";
    }

    private static bool TryFindSkeletonBone(Skeleton* skeleton, int partialCount, string candidate, out int partialIndex, out int boneIndex)
    {
        partialIndex = -1;
        boneIndex = -1;
        if (skeleton == null || skeleton->PartialSkeletons == null) return false;

        for (int currentPartial = 0; currentPartial < partialCount; currentPartial++)
        {
            if (!TryGetBestPose(skeleton, currentPartial, out HavokPose* pose, out _)) continue;
            int boneCount = Math.Min(pose->Skeleton->Bones.Length, 2048);
            for (int index = 0; index < boneCount; index++)
            {
                string? name = pose->Skeleton->Bones[index].Name.String;
                if (!string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase)) continue;
                partialIndex = currentPartial;
                boneIndex = index;
                return true;
            }
        }
        return false;
    }

    // Convert one current Havok model-space bone transform to the same row-vector matrix
    // convention used by SimpleHeels LivePose's Transform.ToMatrix().
    private static bool TryGetHavokBoneModelMatrix(
        HavokPose* pose, int boneIndex, HavokPose.PropagateOrNot propagation, out Matrix4x4 matrix)
    {
        matrix = Matrix4x4.Identity;
        if (pose == null || pose->Skeleton == null || boneIndex < 0
            || boneIndex >= pose->Skeleton->Bones.Length)
            return false;

        // Read one Havok model-space transform using the same propagation mode as the
        // corresponding step in LivePose's cache/reparent sequence.
        var transform = pose->AccessBoneModelSpace(boneIndex, propagation);
        if (transform == null) return false;

        Vector3 translation = new(transform->Translation.X, transform->Translation.Y, transform->Translation.Z);
        Quaternion rotation = new(transform->Rotation.X, transform->Rotation.Y, transform->Rotation.Z, transform->Rotation.W);
        Vector3 scale = new(transform->Scale.X, transform->Scale.Y, transform->Scale.Z);
        if (!IsFinite(translation) || !IsFinite(scale)
            || !float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y)
            || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W))
            return false;

        matrix = Matrix4x4.CreateScale(scale)
            * Matrix4x4.CreateFromQuaternion(rotation)
            * Matrix4x4.CreateTranslation(translation);
        return IsFinite(Vector3.Transform(Vector3.Zero, matrix));
    }

    // Reproduce the exact transform relationship used by SimpleHeels LivePose without writing
    // into the game-owned Havok pose. LivePose's sequence is:
    //   1) Cache P0 Bone.LastTransform from AccessBoneModelSpace(DontPropagate).
    //   2) Read a child partial root with Propagate and replace that root's model transform
    //      with its mapped P0 parent's cached LastTransform.
    //   3) Refresh the model-space cache and display each bone.LastTransform.Position.
    // For a read-only query, replacing the root is equivalent to applying:
    //   targetModel * inverse(originalRootModel) * cachedParentModel.
    private static bool TryGetLivePoseBoneModelPosition(
        Skeleton* skeleton, int partialIndex, int boneIndex,
        out Vector3 modelPosition, out int poseSlot, out string hierarchyInfo)
    {
        modelPosition = default;
        poseSlot = -1;
        hierarchyInfo = "pose unavailable";

        if (!TryGetBestPose(skeleton, partialIndex, out HavokPose* pose, out poseSlot)
            || pose == null || pose->Skeleton == null
            || boneIndex < 0 || boneIndex >= pose->Skeleton->Bones.Length)
            return false;

        // LivePose's first partial is the skeleton root. Its cached bone transforms are
        // direct DontPropagate model-space reads; no partial-root bridge is applied.
        if (partialIndex == 0)
        {
            if (!TryGetHavokBoneModelMatrix(pose, boneIndex,
                HavokPose.PropagateOrNot.DontPropagate, out Matrix4x4 bodyBoneLastTransform))
            {
                hierarchyInfo = $"P0/B{boneIndex} LastTransform (DontPropagate) unavailable";
                return false;
            }

            modelPosition = Vector3.Transform(Vector3.Zero, bodyBoneLastTransform);
            hierarchyInfo = $"P0/B{boneIndex} LastTransform (slot {poseSlot}; DontPropagate)";
            return IsFinite(modelPosition);
        }

        if (skeleton == null || skeleton->PartialSkeletons == null
            || partialIndex >= skeleton->PartialSkeletonCount)
        {
            hierarchyInfo = $"P{partialIndex} partial table unavailable";
            return false;
        }

        var partial = &skeleton->PartialSkeletons[partialIndex];
        var partialSkeleton = pose->Skeleton;
        int boneCount = partialSkeleton->Bones.Length;
        if (partialSkeleton->ParentIndices.Data == null
            || partialSkeleton->ParentIndices.Length < boneCount)
        {
            hierarchyInfo = $"P{partialIndex} ParentIndices unavailable";
            return false;
        }

        // Build the ancestor chain exactly as LivePose does from ParentIndices.
        int rootIndex = boneIndex;
        bool reachedRoot = false;
        for (int depth = 0; depth < boneCount; depth++)
        {
            short parent = partialSkeleton->ParentIndices[rootIndex];
            if (parent < 0)
            {
                reachedRoot = true;
                break;
            }
            if (parent >= boneCount)
            {
                hierarchyInfo = $"P{partialIndex}/B{rootIndex} has invalid ParentIndices[{rootIndex}]={parent}";
                return false;
            }
            rootIndex = parent;
        }
        if (!reachedRoot)
        {
            hierarchyInfo = $"P{partialIndex}/B{boneIndex} did not reach a partial root";
            return false;
        }

        int rootCount = 0;
        for (int i = 0; i < boneCount; i++)
            if (partialSkeleton->ParentIndices[i] < 0) rootCount++;

        int parentBoneIndex = -1;
        string connectionKind;
        if (rootCount == 1)
        {
            // Skeleton.cs maps ConnectedBoneIndex -> ConnectedParentBoneIndex on P0.
            // ReparentPartials only replaces an actual partial-root bone when that root
            // has a Parent. If the connected index does not identify this root, LivePose
            // would not reparent this root, so do not invent a bridge.
            int connectedBoneIndex = partial->ConnectedBoneIndex;
            parentBoneIndex = partial->ConnectedParentBoneIndex;
            if (connectedBoneIndex != rootIndex)
            {
                hierarchyInfo = $"P{partialIndex}/B{rootIndex} is not ConnectedBoneIndex B{connectedBoneIndex}; LivePose root has no matching parent";
                return false;
            }
            connectionKind = "single-root ConnectedBoneIndex/ConnectedParentBoneIndex";
        }
        else
        {
            // Skeleton.cs maps each root in a multi-root partial by exact bone name to P0.
            string? rootName;
            try { rootName = partialSkeleton->Bones[rootIndex].Name.String; }
            catch { rootName = null; }
            if (string.IsNullOrEmpty(rootName)
                || !TryGetBestPose(skeleton, 0, out HavokPose* bodyPoseForName, out _)
                || bodyPoseForName == null || bodyPoseForName->Skeleton == null)
            {
                hierarchyInfo = $"P{partialIndex}/B{rootIndex} multi-root name mapping unavailable";
                return false;
            }

            int bodyBoneCount = Math.Min(bodyPoseForName->Skeleton->Bones.Length, 2048);
            for (int i = 0; i < bodyBoneCount; i++)
            {
                string? bodyName;
                try { bodyName = bodyPoseForName->Skeleton->Bones[i].Name.String; }
                catch { continue; }
                if (!string.Equals(bodyName, rootName, StringComparison.Ordinal)) continue;
                parentBoneIndex = i;
                break;
            }
            if (parentBoneIndex < 0)
            {
                hierarchyInfo = $"P{partialIndex}/B{rootIndex} root '{rootName}' has no exact P0 name match";
                return false;
            }
            connectionKind = $"multi-root exact name '{rootName}'";
        }

        if (!TryGetBestPose(skeleton, 0, out HavokPose* bodyPose, out int bodyPoseSlot)
            || bodyPose == null || bodyPose->Skeleton == null
            || parentBoneIndex < 0 || parentBoneIndex >= bodyPose->Skeleton->Bones.Length)
        {
            hierarchyInfo = $"P0/B{parentBoneIndex} parent pose unavailable";
            return false;
        }

        // LivePose's first UpdateCachedTransforms pass stores the P0 parent's
        // DontPropagate model-space transform in Bone.LastTransform.
        if (!TryGetHavokBoneModelMatrix(bodyPose, parentBoneIndex,
            HavokPose.PropagateOrNot.DontPropagate, out Matrix4x4 cachedParentModel))
        {
            hierarchyInfo = $"P0/B{parentBoneIndex} cached LastTransform unavailable";
            return false;
        }

        // If SimpleHeels LivePose has already completed its root replacement and refreshed
        // the pose cache this frame, the partial root's DontPropagate transform will equal
        // the mapped P0 parent's cached LastTransform. In that case read the target cache
        // directly, exactly as Skeleton.UpdateCachedTransforms does for Bone.LastTransform.
        if (TryGetHavokBoneModelMatrix(pose, rootIndex,
                HavokPose.PropagateOrNot.DontPropagate, out Matrix4x4 cachedPartialRoot)
            && AreLivePoseTransformsEquivalent(cachedPartialRoot, cachedParentModel))
        {
            if (!TryGetHavokBoneModelMatrix(pose, boneIndex,
                    HavokPose.PropagateOrNot.DontPropagate, out Matrix4x4 cachedTarget))
            {
                hierarchyInfo = $"P{partialIndex}/B{boneIndex} cached LastTransform unavailable after LivePose reparent";
                return false;
            }

            modelPosition = Vector3.Transform(Vector3.Zero, cachedTarget);
            hierarchyInfo = $"P{partialIndex}/B{rootIndex} already matches P0/B{parentBoneIndex}; direct LivePose LastTransform (DontPropagate; slots {poseSlot}/{bodyPoseSlot})";
            return IsFinite(modelPosition);
        }

        // Otherwise LivePose has not reparented this partial yet. Reproduce its result
        // without writing to the game pose: replace the root with the cached parent and
        // resolve the target's original model transform relative to that root.
        if (!TryGetHavokBoneModelMatrix(pose, rootIndex,
                HavokPose.PropagateOrNot.Propagate, out Matrix4x4 originalRootModel)
            || !TryGetHavokBoneModelMatrix(pose, boneIndex,
                HavokPose.PropagateOrNot.Propagate, out Matrix4x4 originalTargetModel)
            || !Matrix4x4.Invert(originalRootModel, out Matrix4x4 inverseOriginalRoot))
        {
            hierarchyInfo = $"P{partialIndex} root/target Propagate transform unavailable or singular";
            return false;
        }

        Matrix4x4 reparentedTargetModel = originalTargetModel * inverseOriginalRoot * cachedParentModel;
        modelPosition = Vector3.Transform(Vector3.Zero, reparentedTargetModel);
        hierarchyInfo = $"P{partialIndex}/B{rootIndex} -> P0/B{parentBoneIndex} ({connectionKind}; read-only LivePose root replacement; target/root Propagate; parent LastTransform DontPropagate; slots {poseSlot}/{bodyPoseSlot})";
        return IsFinite(modelPosition);
    }

    private static bool AreLivePoseTransformsEquivalent(in Matrix4x4 a, in Matrix4x4 b)
    {
        const float positionTolerance = 0.005f;
        const float basisTolerance = 0.003f;
        Vector3 aPosition = new(a.M41, a.M42, a.M43);
        Vector3 bPosition = new(b.M41, b.M42, b.M43);
        if (Vector3.DistanceSquared(aPosition, bPosition) > positionTolerance * positionTolerance)
            return false;

        return MathF.Abs(a.M11 - b.M11) <= basisTolerance
            && MathF.Abs(a.M12 - b.M12) <= basisTolerance
            && MathF.Abs(a.M13 - b.M13) <= basisTolerance
            && MathF.Abs(a.M21 - b.M21) <= basisTolerance
            && MathF.Abs(a.M22 - b.M22) <= basisTolerance
            && MathF.Abs(a.M23 - b.M23) <= basisTolerance
            && MathF.Abs(a.M31 - b.M31) <= basisTolerance
            && MathF.Abs(a.M32 - b.M32) <= basisTolerance
            && MathF.Abs(a.M33 - b.M33) <= basisTolerance;
    }

    // Same DrawObject model-to-world matrix used by LivePose's PosingOverlayWindow:
    // Position + Rotation + (DrawObject.Scale * BrioCharacterBase.ScaleFactor).
    private static bool TryTransformModelPositionToWorld(
        CharacterBase* characterBase, Vector3 modelPosition,
        out Vector3 worldPosition, out float livePoseScaleFactor)
    {
        worldPosition = default;
        livePoseScaleFactor = 1f;
        if (characterBase == null || !IsFinite(modelPosition)) return false;

        DrawObject* drawObject = (DrawObject*)characterBase;
        Vector3 rootPosition = drawObject->Position;
        Quaternion rootRotation = drawObject->Rotation;
        Vector3 drawObjectScale = drawObject->Scale;

        // BrioCharacterBase exposes these two adjacent factors at these exact offsets;
        // LivePose multiplies them before applying the model matrix.
        float scaleFactor1 = *((float*)((byte*)characterBase + LivePoseScaleFactor1Offset));
        float scaleFactor2 = *((float*)((byte*)characterBase + LivePoseScaleFactor2Offset));
        livePoseScaleFactor = scaleFactor1 * scaleFactor2;

        if (!IsFinite(rootPosition) || !IsFinite(drawObjectScale)
            || !float.IsFinite(rootRotation.X) || !float.IsFinite(rootRotation.Y)
            || !float.IsFinite(rootRotation.Z) || !float.IsFinite(rootRotation.W)
            || !float.IsFinite(scaleFactor1) || !float.IsFinite(scaleFactor2)
            || !float.IsFinite(livePoseScaleFactor) || livePoseScaleFactor <= 0f || livePoseScaleFactor > 8f)
            return false;

        Vector3 rootScale = drawObjectScale * livePoseScaleFactor;
        Matrix4x4 modelToWorld = Matrix4x4.CreateScale(rootScale)
            * Matrix4x4.CreateFromQuaternion(rootRotation)
            * Matrix4x4.CreateTranslation(rootPosition);
        worldPosition = Vector3.Transform(modelPosition, modelToWorld);
        return IsFinite(worldPosition);
    }

    private static bool TryGetLivePoseBoneWorldPosition(
        CharacterBase* characterBase, Skeleton* skeleton, int partialIndex, int boneIndex,
        out Vector3 worldPosition, out int poseSlot, out string hierarchyInfo)
    {
        worldPosition = default;
        poseSlot = -1;
        hierarchyInfo = "character transform unavailable";
        if (characterBase == null || !TryGetLivePoseBoneModelPosition(
            skeleton, partialIndex, boneIndex, out Vector3 modelPosition, out poseSlot, out hierarchyInfo))
            return false;

        if (!TryTransformModelPositionToWorld(characterBase, modelPosition, out worldPosition, out float scaleFactor))
        {
            hierarchyInfo += "; DrawObject world transform/LivePose scale factor invalid";
            return false;
        }

        hierarchyInfo += $"; DrawObject world transform (ScaleFactor1×ScaleFactor2={scaleFactor:F3})";
        return true;
    }

    // LivePose projects through the active Game.Camera's embedded Scene.Camera and adds
    // MainViewport.Pos. Do not project bone markers with Control.ViewProjectionMatrix.
    private static bool TryProjectLivePoseWorld(Vector3 worldPosition, Vector2 viewportPos, out Vector2 screenPosition)
    {
        screenPosition = default;
        if (!IsFinite(worldPosition)) return false;

        CameraManager* cameraManager = CameraManager.Instance();
        if (cameraManager == null) return false;
        GameCamera* gameCamera = cameraManager->GetActiveCamera();
        if (gameCamera == null) return false;

        SceneCamera* sceneCamera = (SceneCamera*)((byte*)gameCamera + EmbeddedSceneCameraOffset);
        if (sceneCamera == null || !sceneCamera->WorldToScreen(worldPosition, out FfxivVector2 cameraScreenNative))
            return false;

        // FFXIVClientStructs exposes its own Vector2 type here; convert explicitly to System.Numerics.Vector2
        // used by the ImGui overlay and the rest of LiquidLab.
        Vector2 cameraScreen = new(cameraScreenNative.X, cameraScreenNative.Y);
        screenPosition = viewportPos + cameraScreen;
        return IsFinite(screenPosition);
    }

    private void AddSelectedBoneAnchor()
    {
        if (_selectedBoneChoice < 0 || _selectedBoneChoice >= _availableBoneChoices.Count) return;
        BoneChoice choice = _availableBoneChoices[_selectedBoneChoice];
        foreach (var existing in _customBoneAnchors)
        {
            if (existing.PartialIndex == choice.PartialIndex && existing.BoneIndex == choice.BoneIndex)
            {
                _copyStatus = $"{choice.Name} is already an anchor.";
                return;
            }
        }

        _customBoneAnchors.Add(new BoneAnchor
        {
            PartialIndex = choice.PartialIndex,
            BoneIndex = choice.BoneIndex,
            PoseSlot = choice.PoseSlot,
            BoneName = choice.Name,
            Enabled = true,
            Rate = 1f,
            TransformInfo = $"P{choice.PartialIndex}/B{choice.BoneIndex}, pose slot {choice.PoseSlot}",
        });
        _copyStatus = $"Added {choice.Name} from P{choice.PartialIndex}/B{choice.BoneIndex}.";
    }

    /// <summary>Returns the available current-character bone choices using the existing LivePose-compatible map.</summary>
    public LivePoseBoneChoice[] GetAvailablePlayerBoneChoices()
    {
        var player = _objects.LocalPlayer;
        if (player == null || player.Address == 0) return Array.Empty<LivePoseBoneChoice>();

        GameObject* obj = (GameObject*)player.Address;
        if (obj == null || obj->DrawObject == null) return Array.Empty<LivePoseBoneChoice>();

        CharacterBase* characterBase = (CharacterBase*)obj->DrawObject;
        EnsureAnchorBoneMap(characterBase);

        var result = new List<LivePoseBoneChoice>(_availableBoneChoices.Count);
        foreach (var choice in _availableBoneChoices)
            result.Add(new LivePoseBoneChoice(choice.PartialIndex, choice.BoneIndex, choice.PoseSlot, choice.Name));
        return result.ToArray();
    }

    /// <summary>Reads a selected local-player bone through the already-tested LivePose partial-skeleton bridge.
    /// This is read-only and deliberately does not call CharacterBase attachment virtuals.</summary>
    public bool TryGetPlayerBoneWorldPosition(LivePoseBoneChoice choice, out Vector3 worldPosition, out string status)
    {
        worldPosition = default;
        status = "Local player or character skeleton is unavailable.";
        var player = _objects.LocalPlayer;
        if (player == null || player.Address == 0) return false;

        GameObject* obj = (GameObject*)player.Address;
        if (obj == null || obj->DrawObject == null) return false;

        CharacterBase* characterBase = (CharacterBase*)obj->DrawObject;
        EnsureAnchorBoneMap(characterBase);
        Skeleton* skeleton = characterBase->Skeleton;
        if (skeleton == null || (nint)skeleton != _anchorSkeleton)
        {
            status = "The current character skeleton is still being mapped.";
            return false;
        }

        // Re-resolve by exact partial/name if the skeleton changed or its bone ordering differs.
        BoneChoice? match = null;
        foreach (var candidate in _availableBoneChoices)
        {
            if (candidate.PartialIndex == choice.PartialIndex && candidate.BoneIndex == choice.BoneIndex
                && string.Equals(candidate.Name, choice.Name, StringComparison.OrdinalIgnoreCase))
            {
                match = candidate;
                break;
            }
        }
        if (match == null)
        {
            status = $"Bone {choice.Label} is not present on the current skeleton.";
            return false;
        }

        if (!TryGetLivePoseBoneWorldPosition(characterBase, skeleton, match.PartialIndex, match.BoneIndex,
            out worldPosition, out int poseSlot, out string hierarchyInfo))
        {
            status = $"LivePose could not resolve {choice.Label}.";
            return false;
        }

        status = $"{choice.Label}, pose slot {poseSlot}; {hierarchyInfo}";
        return true;
    }

    private void TryPopulateSkeletonAnchors(GameObject* obj, ref PlayerState state)
    {
        foreach (var anchor in _customBoneAnchors) anchor.HasWorldPosition = false;
        if (obj == null || obj->DrawObject == null)
        {
            _skeletonStatus = "Local character draw object is unavailable; custom bone anchors are temporarily unavailable.";
            return;
        }

        CharacterBase* characterBase = (CharacterBase*)obj->DrawObject;
        EnsureAnchorBoneMap(characterBase);
        Skeleton* skeleton = characterBase->Skeleton;
        if (skeleton == null || (nint)skeleton != _anchorSkeleton) return;

        // User-selected anchors and the permanent mouth pair use the same proven LivePose
        // model-space, partial-root bridge, DrawObject world transform and SceneCamera path.
        foreach (var anchor in _customBoneAnchors)
        {
            if (anchor.PartialIndex < 0 || anchor.BoneIndex < 0) continue;
            if (TryGetLivePoseBoneWorldPosition(characterBase, skeleton, anchor.PartialIndex, anchor.BoneIndex,
                out Vector3 worldPosition, out int poseSlot, out string transformInfo))
            {
                anchor.WorldPosition = worldPosition;
                anchor.PoseSlot = poseSlot;
                anchor.TransformInfo = transformInfo;
                anchor.HasWorldPosition = true;
            }
            else anchor.TransformInfo = "LivePose transform unavailable for selected bone.";
        }

        Vector3 mouthWorld = default;
        bool mouthFound = false;
        Vector3 leftLipWorld = default;
        Vector3 rightLipWorld = default;
        int leftPoseSlot = -1;
        int rightPoseSlot = -1;
        string leftHierarchy = "unavailable";
        string rightHierarchy = "unavailable";

        bool hasLeftLip = _mouthPartialSkeleton >= 0 && _mouthLeftBoneIndex >= 0
            && TryGetLivePoseBoneWorldPosition(characterBase, skeleton,
                _mouthPartialSkeleton, _mouthLeftBoneIndex, out leftLipWorld, out leftPoseSlot, out leftHierarchy);
        bool hasRightLip = _mouthRightPartialSkeleton >= 0 && _mouthRightBoneIndex >= 0
            && TryGetLivePoseBoneWorldPosition(characterBase, skeleton,
                _mouthRightPartialSkeleton, _mouthRightBoneIndex, out rightLipWorld, out rightPoseSlot, out rightHierarchy);

        if (hasLeftLip && hasRightLip)
        {
            state.MouthLeftReference = leftLipWorld;
            state.MouthRightReference = rightLipWorld;
            state.HasMouthPairReferences = true;
            mouthWorld = (leftLipWorld + rightLipWorld) * 0.5f;
            mouthFound = IsFinite(mouthWorld);
            if (mouthFound)
                _mouthAnchorSource = $"LivePose lower-lip midpoint: {_mouthLeftBoneName} + {_mouthRightBoneName}; {leftHierarchy}; {rightHierarchy}.";
        }
        else if (hasLeftLip || hasRightLip)
        {
            mouthWorld = hasLeftLip ? leftLipWorld : rightLipWorld;
            mouthFound = IsFinite(mouthWorld);
            if (mouthFound)
                _mouthAnchorSource = $"LivePose single lip bone: {(hasLeftLip ? _mouthLeftBoneName : _mouthRightBoneName)}; {(hasLeftLip ? leftHierarchy : rightHierarchy)}.";
        }

        if (!mouthFound)
        {
            // Last-resort estimate only. No other fixed body anchors are tracked anymore.
            float scale = state.Height / 1.8f;
            mouthWorld = state.Position + state.Forward * (0.06f * scale)
                + Vector3.UnitY * (0.90f * state.Height);
            mouthFound = IsFinite(mouthWorld);
            if (mouthFound) _mouthAnchorSource = "Body-root height fallback; live lower-lip pose unavailable.";
        }

        if (mouthFound)
        {
            state.MouthAnchor = mouthWorld;
            state.HasMouthAnchor = true;
        }
    }

    private bool TrySpawnAtAnchor(int anchorId, Vector3 start, Kind kind, in PlayerState player)
    {
        if (kind == Kind.Drool || kind == Kind.Slime)
            return TrySpawnStrand(anchorId, start, player, kind);
        return TrySpawnAt(start, kind, player);
    }

    private bool TrySpawnStrand(int anchorId, Vector3 start, in PlayerState player, Kind kind)
    {
        for (int i = 0; i < MaxStrands; i++)
        {
            LiquidStrand strand = _strands[i];
            if (strand.Alive) continue;

            Vector3 inherited = player.Velocity * 0.10f
                + new Vector3(RandSigned() * 0.025f, 0f, RandSigned() * 0.025f);
            float maxLength = kind == Kind.Slime ? _strandLength * 1.35f : _strandLength;
            float life = kind == Kind.Slime ? _strandLife * 1.35f : _strandLife;
            float radius = _dropRadius * (kind == Kind.Slime ? 0.42f : 0.28f);
            LiquidStrandSolver.Initialize(strand, anchorId, (int)kind, start, inherited, radius, maxLength, life);
            return true;
        }
        return false;
    }

    private bool TryGetStrandAnchor(int anchorId, in PlayerState player, bool havePlayer, out Vector3 anchor)
    {
        anchor = Vector3.Zero;
        if (!havePlayer) return false;
        if (anchorId == 0)
        {
            anchor = player.MouthAnchor;
            return player.HasMouthAnchor;
        }

        int customIndex = anchorId - 1;
        if (customIndex < 0 || customIndex >= _customBoneAnchors.Count) return false;
        BoneAnchor item = _customBoneAnchors[customIndex];
        anchor = item.WorldPosition;
        return item.Enabled && item.HasWorldPosition;
    }

    private void UpdateStrands(float dt, in PlayerState player, bool havePlayer)
    {
        for (int i = 0; i < MaxStrands; i++)
        {
            LiquidStrand strand = _strands[i];
            if (!strand.Alive) continue;

            if (TryGetStrandAnchor(strand.AnchorId, player, havePlayer, out Vector3 liveAnchor))
                strand.LastAnchor = liveAnchor;

            float gravity = strand.Material == (int)Kind.Slime ? 3.6f : 4.8f;
            float damping = strand.Material == (int)Kind.Slime
                ? 2.0f + _strandDamping * 3.0f
                : 2.2f + _strandDamping * 3.5f;
            LiquidStrandSolver.Step(strand, dt, strand.LastAnchor, gravity, damping);

            if (strand.Age < strand.Life) continue;

            Vector3 release = strand.Current[LiquidStrand.NodeCount - 1];
            Vector3 releaseVelocity = strand.TipVelocity + (havePlayer ? player.Velocity * 0.10f : Vector3.Zero);
            float releaseSpeed = releaseVelocity.Length();
            if (releaseSpeed > 2.5f) releaseVelocity *= 2.5f / releaseSpeed;
            Kind kind = (Kind)strand.Material;
            if (havePlayer && TrySpawnAt(release, kind, player, releaseVelocity))
                strand.Alive = false;
            else if (strand.Age > strand.Life + 0.35f)
                strand.Alive = false;
        }
    }

    private bool TrySpawnAt(Vector3 start, Kind kind, in PlayerState player, Vector3? velocityOverride = null)
    {
        if (_raysThisFrame + 2 > MaxRaysPerFrame) return false;
        int slot = -1;
        for (int i = 0; i < MaxDrops; i++) if (!_drops[i].Alive) { slot = i; break; }
        if (slot < 0) return false;

        Vector3 velocity;
        if (velocityOverride.HasValue)
            velocity = velocityOverride.Value;
        else
        {
            float inherit = kind == Kind.Drool ? 0.25f : _inheritVelocity;
            float spread = kind == Kind.Water ? _jitter * 0.55f : _jitter;
            float down = kind == Kind.Water ? -0.025f - Rand() * 0.075f : -Rand() * 0.4f;
            velocity = player.Velocity * inherit
                + new Vector3(RandSigned() * spread, down, RandSigned() * spread);
        }

        // Two collision samples establish a local landing plane. Drag-aware plane intersection
        // keeps the visual trajectory and deposition point on the same path for water and saliva.
        _raysThisFrame++;
        _raysTotal++;
        if (!CollisionProbe.TrySampleGroundPoint(start, 0.15f, 12f, 1, out Vector3 hit0, out Vector3 normal0)) return false;
        if (normal0.Y < 0.5f) normal0 = Vector3.UnitY;
        normal0 = Vector3.Normalize(normal0);
        float t1 = PlaneTimeForKind(start, velocity, hit0, normal0, kind);
        if (t1 < 0f) t1 = FallTime(start.Y, velocity.Y, hit0.Y);
        Vector3 column = DropPosition(start, velocity, t1, kind);
        Vector3 hit = hit0, normal = normal0;
        _raysThisFrame++;
        _raysTotal++;
        if (CollisionProbe.TrySampleGroundPoint(column, 1.2f, 4f, 1, out Vector3 hit1, out Vector3 normal1))
        {
            if (normal1.Y < 0.5f) normal1 = Vector3.UnitY;
            hit = hit1;
            normal = Vector3.Normalize(normal1);
        }
        float duration = PlaneTimeForKind(start, velocity, hit, normal, kind);
        if (duration < 0f) duration = FallTime(start.Y, velocity.Y, hit.Y);
        if (!float.IsFinite(duration) || duration > 3f) return false;
        Vector3 predicted = DropPosition(start, velocity, duration, kind);
        float landX = predicted.X, landZ = predicted.Z;
        Vector3 landPoint = new(landX, PlaneHeight(hit, normal, landX, landZ), landZ);

        float radius = _dropRadius * (kind == Kind.Drool ? 1.18f : 0.8f + 0.4f * Rand());
        _drops[slot] = new Drop
        {
            Alive = true,
            Kind = kind,
            P0 = start,
            V0 = velocity,
            T0 = _clock,
            Duration = duration,
            Radius = radius,
            Volume = 0f,
            LandPoint = landPoint,
            LandNormal = normal,
        };
        _drops[slot].Volume = 4f / 3f * MathF.PI * radius * radius * radius;
        return true;
    }

    private static float AirDrag(Kind kind) => kind switch
    {
        Kind.Water => 0.08f,
        Kind.Drool => 0.90f,
        Kind.Blood => 0.18f,
        _ => 0.55f,
    };

    private static Vector3 DropPosition(in Vector3 p0, in Vector3 v0, float t, Kind kind)
    {
        float drag = AirDrag(kind);
        if (drag < 0.001f) return BallisticPosition(p0, v0, t);
        float e = MathF.Exp(-drag * t);
        float horizontal = (1f - e) / drag;
        float y = (v0.Y + Gravity / drag) * horizontal - Gravity * t / drag;
        return new Vector3(p0.X + v0.X * horizontal, p0.Y + y, p0.Z + v0.Z * horizontal);
    }

    private static Vector3 DropVelocity(in Vector3 v0, float t, Kind kind)
    {
        float drag = AirDrag(kind);
        if (drag < 0.001f) return new Vector3(v0.X, v0.Y - Gravity * t, v0.Z);
        float e = MathF.Exp(-drag * t);
        return new Vector3(v0.X * e, (v0.Y + Gravity / drag) * e - Gravity / drag, v0.Z * e);
    }

    private static float DropPlaneDistance(Vector3 start, Vector3 velocity, Vector3 hit, Vector3 normal, float time, Kind kind) =>
        Vector3.Dot(normal, DropPosition(start, velocity, time, kind) - hit);

    private static float PlaneTimeForKind(Vector3 start, Vector3 velocity, Vector3 hit, Vector3 normal, Kind kind)
    {
        float previousTime = 0f;
        if (DropPlaneDistance(start, velocity, hit, normal, 0f, kind) <= 0f) return 0f;
        const float step = 0.04f;
        for (int i = 1; i <= 75; i++)
        {
            float time = i * step;
            if (DropPlaneDistance(start, velocity, hit, normal, time, kind) <= 0f)
            {
                float lo = previousTime, hi = time;
                for (int j = 0; j < 12; j++)
                {
                    float mid = (lo + hi) * 0.5f;
                    if (DropPlaneDistance(start, velocity, hit, normal, mid, kind) > 0f) lo = mid; else hi = mid;
                }
                return (lo + hi) * 0.5f;
            }
            previousTime = time;
        }
        return -1f;
    }

    private void UpdateDrops()
    {
        for (int i = 0; i < MaxDrops; i++)
        {
            if (!_drops[i].Alive) continue;
            if (_clock - _drops[i].T0 < _drops[i].Duration) continue;
            ref Drop drop = ref _drops[i];
            AddToPool(drop.LandPoint, drop.LandNormal, drop.Kind, drop.Volume, drop.Radius);
            SpawnSplash(drop);
            drop.Alive = false;
        }
        for (int i = 0; i < MaxSplash; i++)
            if (_splashes[i].Alive && _clock - _splashes[i].T0 >= _splashes[i].Life) _splashes[i].Alive = false;
    }

    private void SpawnSplash(in Drop drop)
    {
        // Water gets a spreading impact ring plus a small crown of satellite droplets.
        int count = drop.Kind switch { Kind.Water => 6, Kind.Blood => 3, Kind.Drool => 1, _ => 1 };
        for (int n = 0; n < count; n++)
        {
            int slot = -1;
            for (int i = 0; i < MaxSplash; i++) if (!_splashes[i].Alive) { slot = i; break; }
            if (slot < 0) return;
            bool waterRipple = drop.Kind == Kind.Water && n == 0;
            float speed = drop.Kind == Kind.Drool ? 0.20f + Rand() * 0.25f : 0.4f + Rand() * 0.8f;
            _splashes[slot] = new Splash
            {
                Alive = true,
                Ripple = waterRipple,
                Kind = drop.Kind,
                P0 = drop.LandPoint + drop.LandNormal * 0.01f,
                Normal = drop.LandNormal,
                V0 = waterRipple ? Vector3.Zero : new Vector3(RandSigned() * speed, (drop.Kind == Kind.Drool ? 0.25f : 0.8f) + Rand() * speed, RandSigned() * speed),
                T0 = _clock,
                Life = waterRipple ? 0.48f : (drop.Kind == Kind.Drool ? 0.22f : 0.35f),
                Radius = drop.Radius * (waterRipple ? 1.1f : (drop.Kind == Kind.Drool ? 0.28f : 0.4f)),
            };
        }
    }

    // ------------------------------------------------------------------ pools

    // The tile is square but a puddle is not: liquid is drained progressively outside a circle instead of only on the
    // tile's edge cells, so a big pool ends in a rounded rim instead of a dead-straight cut along the tile border.
    private static readonly float[] RimWeight = BuildRimWeight();

    // Smooth per-cell multiplier (0.6..1.4, mean ~1) on the evaporation rate so the last of a drying film breaks into
    // irregular islands instead of every cell crossing the visibility threshold in the same frame.
    private static readonly float[] DryRoughness = BuildDryRoughness();

    private static float[] BuildRimWeight()
    {
        var w = new float[N * N];
        float r0 = PoolHalf * 0.72f, r1 = PoolHalf;
        for (int v = 0; v < N; v++)
            for (int u = 0; u < N; u++)
            {
                float x = (u + 0.5f - N * 0.5f) * CellSize, z = (v + 0.5f - N * 0.5f) * CellSize;
                float s = Math.Clamp((MathF.Sqrt(x * x + z * z) - r0) / (r1 - r0), 0f, 1f);
                s = s * s * (3f - 2f * s);
                if (u == 0 || u == N - 1 || v == 0 || v == N - 1) s = 1f;   // the tile edge always drains, as before
                w[v * N + u] = s;
            }
        return w;
    }

    private static float[] BuildDryRoughness()
    {
        const int lattice = 7;
        const int stride = lattice + 1;
        var g = new float[stride * stride];
        uint state = 0x2545F491u;
        for (int i = 0; i < g.Length; i++) { state ^= state << 13; state ^= state >> 17; state ^= state << 5; g[i] = (state & 0xFFFF) / 65535f; }
        for (int i = 0; i <= lattice; i++) { g[lattice * stride + i] = g[i]; g[i * stride + lattice] = g[i * stride]; }   // tileable
        var r = new float[N * N];
        for (int v = 0; v < N; v++)
            for (int u = 0; u < N; u++)
            {
                float fu = u * lattice / (float)N, fv = v * lattice / (float)N;
                int iu = (int)fu, iv = (int)fv;
                float tu = fu - iu, tv = fv - iv;
                tu = tu * tu * (3f - 2f * tu); tv = tv * tv * (3f - 2f * tv);
                float a = g[iv * stride + iu], b = g[iv * stride + iu + 1], c = g[(iv + 1) * stride + iu], d = g[(iv + 1) * stride + iu + 1];
                float n = (a * (1f - tu) + b * tu) * (1f - tv) + (c * (1f - tu) + d * tu) * tv;
                r[v * N + u] = 0.6f + 0.8f * n;
            }
        return r;
    }

    private static float Viscosity(Kind kind) => kind switch
    {
        Kind.Water => 0.16f, Kind.Blood => 0.09f, Kind.Drool => 0.055f, _ => 0.04f,
    };
    private static float MinThickness(Kind kind) => kind switch
    {
        Kind.Water => 0.0010f, Kind.Blood => 0.0018f, Kind.Drool => 0.0015f, _ => 0.0030f,
    };
    private static float Evaporation(Kind kind) => kind switch
    {
        Kind.Water => 0.00008f, Kind.Blood => 0.00002f, Kind.Drool => 0.000035f, _ => 0.00001f,
    };

    private void BuildBasis(Pool pool, Vector3 normal)
    {
        Vector3 axisX = Vector3.UnitX - normal * Vector3.Dot(Vector3.UnitX, normal);
        if (axisX.LengthSquared() < 1e-4f) axisX = Vector3.UnitZ - normal * Vector3.Dot(Vector3.UnitZ, normal);
        axisX = Vector3.Normalize(axisX);
        pool.Normal = normal;
        pool.AxisX = axisX;
        pool.AxisZ = Vector3.Normalize(Vector3.Cross(axisX, normal));
    }

    private Pool? AcquirePool(Vector3 point, Vector3 normal, Kind kind)
    {
        Pool? best = null;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < MaxPools; i++)
        {
            Pool p = _pools[i];
            if (!p.Alive || p.Evicting || p.Kind != kind) continue;
            Vector3 d = point - p.Center;
            if (MathF.Abs(Vector3.Dot(d, p.Normal)) > 0.4f) continue;
            float u = Vector3.Dot(d, p.AxisX), v = Vector3.Dot(d, p.AxisZ);
            if (MathF.Abs(u) > PoolHalf - 0.35f || MathF.Abs(v) > PoolHalf - 0.35f) continue;
            float dist = u * u + v * v;
            if (dist < bestDistance) { bestDistance = dist; best = p; }
        }
        if (best != null) return best;

        Pool? slot = null;
        for (int i = 0; i < MaxPools; i++) if (!_pools[i].Alive) { slot = _pools[i]; break; }
        if (slot == null)
        {
            float oldest = float.MaxValue;
            for (int i = 0; i < MaxPools; i++)
                if (_pools[i].LastAdd < oldest) { oldest = _pools[i].LastAdd; slot = _pools[i]; }
            if (slot == null) return null;
            FreePool(slot);
        }
        Array.Clear(slot.T);
        Array.Clear(slot.Tmp);
        slot.Alive = true;
        slot.Evicting = false;
        slot.Kind = kind;
        slot.Center = point;
        slot.Wet = 1f;
        slot.Fade = 1f;
        slot.LastAdd = _clock;
        slot.Present = 0;
        slot.StepAccumulator = 0;
        uint seed = unchecked((uint)(BitConverter.SingleToInt32Bits(point.X) * 73856093 ^ BitConverter.SingleToInt32Bits(point.Z) * 19349663));
        slot.SeedU = (int)(seed % N); slot.SeedV = (int)((seed >> 8) % N);
        slot.MinU = int.MaxValue; slot.MaxU = -1; slot.MinV = int.MaxValue; slot.MaxV = -1;
        BuildBasis(slot, normal);
        return slot;
    }

    private void FreePool(Pool pool)
    {
        _ledgerEvicted += pool.Present;
        pool.Present = 0;
        pool.Alive = false;
        pool.Evicting = false;
    }

    private void AddToPool(Vector3 point, Vector3 normal, Kind kind, float volume, float radius)
    {
        Pool? pool = AcquirePool(point, normal, kind);
        if (pool == null) return;

        Vector3 d = point - pool.Center;
        float u = Vector3.Dot(d, pool.AxisX) / CellSize + N * 0.5f;
        float v = Vector3.Dot(d, pool.AxisZ) / CellSize + N * 0.5f;
        float footprintRadius = MathF.Sqrt(volume / (MathF.PI * 0.006f));
        int reach = Math.Max(1, (int)MathF.Ceiling(footprintRadius / CellSize));
        int cu = (int)MathF.Floor(u), cv = (int)MathF.Floor(v);

        double weightSum = 0;
        for (int dv = -reach; dv <= reach; dv++)
            for (int du = -reach; du <= reach; du++)
            {
                int iu = cu + du, iv = cv + dv;
                if (iu < 0 || iu >= N || iv < 0 || iv >= N) continue;
                float dist = MathF.Sqrt((iu + 0.5f - u) * (iu + 0.5f - u) + (iv + 0.5f - v) * (iv + 0.5f - v));
                weightSum += MathF.Max(0f, 1f - dist / (reach + 0.5f));
            }
        if (weightSum <= 1e-9) return;

        double added = 0;
        for (int dv = -reach; dv <= reach; dv++)
            for (int du = -reach; du <= reach; du++)
            {
                int iu = cu + du, iv = cv + dv;
                if (iu < 0 || iu >= N || iv < 0 || iv >= N) continue;
                float dist = MathF.Sqrt((iu + 0.5f - u) * (iu + 0.5f - u) + (iv + 0.5f - v) * (iv + 0.5f - v));
                double w = MathF.Max(0f, 1f - dist / (reach + 0.5f));
                if (w <= 0) continue;
                double share = volume * w / weightSum;
                pool.T[iv * N + iu] += (float)(share / CellArea);
                added += share;
            }
        double before = pool.Present;
        pool.Present += added;
        _ledgerAdded += added;
        // Fresh liquid mixes into what is already there. Snapping Wet to 1 re-wetted a crusted pool across its whole
        // area the instant any drop landed, which read as the colour popping.
        pool.Wet = (float)Math.Min(1.0, (pool.Wet * before + added) / Math.Max(1e-12, before + added));
        // keep the occupied bounds current so a drop landing outside the last step's box is simulated and drawn at once
        pool.MinU = Math.Min(pool.MinU, Math.Max(0, cu - reach)); pool.MaxU = Math.Max(pool.MaxU, Math.Min(N - 1, cu + reach));
        pool.MinV = Math.Min(pool.MinV, Math.Max(0, cv - reach)); pool.MaxV = Math.Max(pool.MaxV, Math.Min(N - 1, cv + reach));
        pool.LastAdd = _clock;
        _ = radius;
    }

    private void EvictAllPools(bool fast)
    {
        for (int i = 0; i < MaxPools; i++)
        {
            Pool p = _pools[i];
            if (!p.Alive) continue;
            if (fast) FreePool(p); else p.Evicting = true;
        }
    }

    private void UpdatePools(float dt, Vector3 playerPosition, bool havePlayer)
    {
        for (int i = 0; i < MaxPools; i++)
        {
            Pool p = _pools[i];
            if (!p.Alive) continue;

            if (havePlayer && !p.Evicting)
            {
                Vector3 d = p.Center - playerPosition;
                if (d.X * d.X + d.Z * d.Z > _evictDistance * _evictDistance) p.Evicting = true;
            }
            if (p.Evicting)
            {
                p.Fade -= dt * 1.5f;
                if (p.Fade <= 0f) { FreePool(p); continue; }
            }

            if (p.Kind == Kind.Blood || p.Kind == Kind.Slime || p.Kind == Kind.Drool)
            {
                float crustScale = p.Kind == Kind.Slime ? 2f : (p.Kind == Kind.Drool ? 1.6f : 1f);
                p.Wet = MathF.Max(0f, p.Wet - dt / MathF.Max(1f, _crustSeconds * crustScale));
            }

            p.StepAccumulator += dt;
            int steps = 0;
            while (p.StepAccumulator >= PoolStep && steps < 3)
            {
                StepPool(p, PoolStep);
                p.StepAccumulator -= PoolStep;
                steps++;
            }
            if (p.StepAccumulator > PoolStep * 3) p.StepAccumulator = 0;

            if (p.Present < 1e-10 && !p.Evicting) { FreePool(p); }
        }
    }

    private void StepPool(Pool p, float dt)
    {
        float[] t = p.T, tmp = p.Tmp;
        Array.Copy(t, tmp, t.Length);
        float k = Viscosity(p.Kind);
        float hMin = MinThickness(p.Kind);
        int minU = int.MaxValue, maxU = -1, minV = int.MaxValue, maxV = -1;
        if (p.MaxU >= p.MinU)
        {
            int u0 = Math.Max(0, p.MinU - 1), u1 = Math.Min(N - 1, p.MaxU + 1);
            int v0 = Math.Max(0, p.MinV - 1), v1 = Math.Min(N - 1, p.MaxV + 1);
            for (int v = v0; v <= v1; v++)
                for (int u = u0; u <= u1; u++)
                {
                    int i = v * N + u;
                    float h = t[i];
                    if (h <= hMin) continue;
                    if (u > 0) { float dd = h - t[i - 1]; if (dd > 0f) { float f = k * dd; tmp[i] -= f; tmp[i - 1] += f; } }
                    if (u < N - 1) { float dd = h - t[i + 1]; if (dd > 0f) { float f = k * dd; tmp[i] -= f; tmp[i + 1] += f; } }
                    if (v > 0) { float dd = h - t[i - N]; if (dd > 0f) { float f = k * dd; tmp[i] -= f; tmp[i - N] += f; } }
                    if (v < N - 1) { float dd = h - t[i + N]; if (dd > 0f) { float f = k * dd; tmp[i] -= f; tmp[i + N] += f; } }
                }
        }
        else
        {
            // bounding box unknown (fresh pool): scan once
            for (int v = 0; v < N; v++)
                for (int u = 0; u < N; u++)
                {
                    int i = v * N + u;
                    float h = t[i];
                    if (h <= hMin) continue;
                    if (u > 0) { float dd = h - t[i - 1]; if (dd > 0f) { float f = k * dd; tmp[i] -= f; tmp[i - 1] += f; } }
                    if (u < N - 1) { float dd = h - t[i + 1]; if (dd > 0f) { float f = k * dd; tmp[i] -= f; tmp[i + 1] += f; } }
                    if (v > 0) { float dd = h - t[i - N]; if (dd > 0f) { float f = k * dd; tmp[i] -= f; tmp[i - N] += f; } }
                    if (v < N - 1) { float dd = h - t[i + N]; if (dd > 0f) { float f = k * dd; tmp[i] -= f; tmp[i + N] += f; } }
                }
        }

        float evap = Evaporation(p.Kind) / MathF.Max(0.05f, _dryMultiplier) * dt;
        double present = 0, evaporated = 0;
        for (int v = 0; v < N; v++)
            for (int u = 0; u < N; u++)
            {
                int i = v * N + u;
                float h = tmp[i];
                if (h <= 0f) { t[i] = 0f; continue; }
                float rim = RimWeight[i];
                if (rim > 0f)
                {
                    float drain = h * RimDrain * rim;   // the tile is finite: liquid reaching its rim is considered drained (counted as evaporated)
                    evaporated += drain;
                    h -= drain;
                }

                // Evaporation is fastest where the film meets bare ground (edge effect) and uneven across the tile, so a
                // drying pool recedes from its rim and breaks into islands rather than thinning as one flat sheet.
                int dry = 0;
                if (u == 0 || tmp[i - 1] <= DryThreshold) dry++;
                if (u == N - 1 || tmp[i + 1] <= DryThreshold) dry++;
                if (v == 0 || tmp[i - N] <= DryThreshold) dry++;
                if (v == N - 1 || tmp[i + N] <= DryThreshold) dry++;
                float rough = DryRoughness[((v + p.SeedV) % N) * N + (u + p.SeedU) % N];
                float after = h - evap * rough * (1f + EdgeDryBoost * dry * 0.25f);
                if (after < DryThreshold) { evaporated += h; t[i] = 0f; continue; }
                evaporated += h - after;
                t[i] = after;
                present += after;
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }
        p.Present = present * CellArea;
        _ledgerEvaporated += evaporated * CellArea;
        p.MinU = minU; p.MaxU = maxU; p.MinV = minV; p.MaxV = maxV;
    }

    /// <summary>Snapshot of a pool for the GPU puddle pass (see PuddleShader). edgeFraction / softFraction scale the kind's contact thickness.</summary>
    private static bool TryMakePuddle(Pool p, float lift, float edgeFraction, float softFraction, out PuddleInstance puddle)
    {
        puddle = default;
        if (!p.Alive || p.Present < 1e-10 || p.MaxU < p.MinU) return false;
        float contact = MinThickness(p.Kind);
        puddle = new PuddleInstance
        {
            Center = p.Center + p.Normal * lift,
            AxisX = p.AxisX,
            AxisZ = p.AxisZ,
            Normal = p.Normal,
            Kind = (int)p.Kind,
            Wet = p.Wet,
            Fade = p.Fade,
            EdgeThickness = contact * edgeFraction,
            EdgeSoftness = contact * softFraction,
            MinU = p.MinU, MaxU = p.MaxU, MinV = p.MinV, MaxV = p.MaxV,
            Thickness = p.T,
        };
        return true;
    }

    // ------------------------------------------------------------------ rendering

    private Vector3 LightDirection()
    {
        Vector3 light;
        if (_useGameLight && _research.TryGetShadowCameraAxis(out Vector3 axis))
        {
            light = Vector3.Normalize(axis);
            string flipped = "";
            if (light.Y < 0f) { light = -light; flipped = " (flipped to point sunward)"; }
            if (light.Y < 0.15f) { light.Y = 0.15f; light = Vector3.Normalize(light); }
            _lightStatus = $"game light axis {Vec(axis)}{flipped}";
        }
        else
        {
            float az = _lightAzimuth * MathF.PI / 180f, el = _lightElevation * MathF.PI / 180f;
            light = new Vector3(MathF.Cos(el) * MathF.Sin(az), MathF.Sin(el), MathF.Cos(el) * MathF.Cos(az));
            _lightStatus = "manual sun sliders";
        }
        return light;
    }

    private static string Vec(Vector3 v) => $"({v.X:F2}, {v.Y:F2}, {v.Z:F2})";

    private void Render()
    {
        var viewport = ImGui.GetMainViewport();
        Vector2 viewportPos = viewport.Pos, viewportSize = viewport.Size;
        if (viewportSize.X <= 1f || viewportSize.Y <= 1f) return;
        ControlStruct* control = ControlStruct.Instance();
        if (control == null) return;

        ImDrawListPtr dl = ImGui.GetBackgroundDrawList();
        Vector2 whiteUv = ImGui.GetFontTexUvWhitePixel() + ImGui.GetIO().Fonts.TexUvScale * 0.5f;

        // Depth XY and Z must use the same camera snapshot that was captured with the DSV.
        // The ordinary ImGui path remains the fallback when capture, projection, or GPU resources are unavailable.
        if (_depthOcclusionEnabled && _depth.IsCapturing
            && _depth.TryAcquireSelectedDepthSrv(out var depthSrv, out uint depthWidth, out uint depthHeight,
                out _, out _, out Matrix4x4 depthControlVp, out bool hasDepthProjection, out string projectionStatus))
        {
            try
            {
                if (depthSrv != null && hasDepthProjection && _fluid.IsCreated)
                {
                    _depthRenderer.BeginFrame(viewportSize);
                    int depthVerts = RenderGeometry(dl, depthControlVp, viewportPos, viewportSize, _depthRenderer, whiteUv, false);
                    if (_depthRenderer.TryRender(depthSrv, depthWidth, depthHeight, _conservativeDepthSample, out Vector2 imageMin, out Vector2 imageMax))
                    {
                        dl.AddImage(_depthRenderer.TextureId, viewportPos + imageMin, viewportPos + imageMax, Vector2.Zero, _depthRenderer.ImageUvMax, 0xFFFFFFFF);
                        if (_showAnchors) DrawAnchors(dl, viewportPos);
                        if (_showPoolBounds)
                            for (int i = 0; i < MaxPools; i++)
                                if (_pools[i].Alive) DrawPoolBounds(dl, _pools[i], depthControlVp, viewportPos, viewportSize);
                        _vertsDrawn = depthVerts;
                        _depthStatus = "Active · DSV-bound Control.ViewProjection for screen XY and reversed-Z depth. " + _depthRenderer.Status;
                        return;
                    }
                    _depthStatus = "Depth compositor unavailable; using depthless overlay. " + _depthRenderer.Status;
                }
                else
                {
                    _depthStatus = !hasDepthProjection
                        ? "Scene depth SRV is ready, but its DSV-bound camera snapshot is unavailable. " + projectionStatus
                        : "Scene depth is captured. Initialize shared GPU resources to enable the depth compositor.";
                }
            }
            finally { depthSrv?.Dispose(); }
        }
        else
        {
            _depthStatus = _depthOcclusionEnabled
                ? (_depth.IsCapturing ? "Waiting for a compatible selected single-sample scene-depth SRV." : "Open Liquid Lab > Grounded Patch > Scene depth tools to start capture; depthless rendering is active until then.")
                : "Scene-depth occlusion is disabled; using the original ImGui overlay.";
        }

        _vertsDrawn = RenderGeometry(dl, control->ViewProjectionMatrix, viewportPos, viewportSize, null, whiteUv, true);
    }

    private int RenderGeometry(ImDrawListPtr dl, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize,
        LiquidLabDepthRenderer? depthRenderer, Vector2 whiteUv, bool drawGuides)
    {
        bool hasEye = false;
        Vector3 eye = default;
        if (Matrix4x4.Invert(vp, out Matrix4x4 inverse))
        {
            Vector4 near = Vector4.Transform(new Vector4(0f, 0f, 1f, 1f), inverse);
            if (MathF.Abs(near.W) > 1e-8f) { eye = new Vector3(near.X, near.Y, near.Z) / near.W; hasEye = true; }
        }
        Vector3 light = LightDirection();

        int verts = 0;
        // Puddles are drawn per pixel on the GPU when the depth compositor is active; if that pass cannot be prepared
        // (no device, shader failed to build) the same frame falls back to the CPU mesh below.
        bool gpuPuddles = depthRenderer != null && hasEye && _gpuPuddles && depthRenderer.TryPreparePuddles();
        if (gpuPuddles)
        {
            depthRenderer!.BeginPuddles(new PuddleFrameSettings
            {
                ViewProjection = vp, Eye = eye, Light = light, ViewportSize = viewportSize,
                Relief = _relief, Ambient = _ambient, Gloss = _gloss, Shininess = _shininess, Opacity = _opacity,
                DebugMode = _showDepthRejects ? 1 : 0,
            });
            for (int i = 0; i < MaxPools; i++)
            {
                Pool pool = _pools[i];
                if (!pool.Alive) continue;
                if (TryMakePuddle(pool, PuddleLift, _puddleEdge, _puddleSoft, out PuddleInstance puddle))
                    depthRenderer.Puddles.Add(puddle);
            }
        }
        else
        {
            for (int i = 0; i < MaxPools; i++)
                if (_pools[i].Alive) verts += DrawPool(dl, _pools[i], vp, viewportPos, viewportSize, eye, hasEye, light, whiteUv, depthRenderer);
        }
        DrawDropsAndSplashes(dl, vp, viewportPos, viewportSize, light, depthRenderer);
        if (drawGuides)
        {
            if (_showAnchors) DrawAnchors(dl, viewportPos);
            if (_showPoolBounds)
                for (int i = 0; i < MaxPools; i++)
                    if (_pools[i].Alive) DrawPoolBounds(dl, _pools[i], vp, viewportPos, viewportSize);
        }
        return verts;
    }

    /// <summary>All four corners projected, and at least one of them has some opacity.</summary>
    private bool QuadVisible(int i00, int vcols) =>
        _sv[i00] && _sv[i00 + 1] && _sv[i00 + vcols] && _sv[i00 + vcols + 1]
        && ((_sc[i00] | _sc[i00 + 1] | _sc[i00 + vcols] | _sc[i00 + vcols + 1]) >> 24) != 0;

    private float CornerThickness(Pool p, int cu, int cv)
    {
        float sum = 0f;
        for (int dv = -1; dv <= 0; dv++)
            for (int du = -1; du <= 0; du++)
            {
                int u = cu + du, v = cv + dv;
                if (u < 0 || u >= N || v < 0 || v >= N) continue;
                sum += p.T[v * N + u];
            }
        return sum * 0.25f;
    }

    private int DrawPool(ImDrawListPtr dl, Pool p, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize,
        Vector3 eye, bool hasEye, Vector3 light, Vector2 whiteUv, LiquidLabDepthRenderer? depthRenderer)
    {
        if (p.MaxU < p.MinU) return 0;
        int u0 = Math.Max(0, p.MinU - 1), u1 = Math.Min(N - 1, p.MaxU + 1);
        int v0 = Math.Max(0, p.MinV - 1), v1 = Math.Min(N - 1, p.MaxV + 1);
        int cols = u1 - u0 + 1, rows = v1 - v0 + 1;
        int vcols = cols + 1, vrows = rows + 1;
        int vtxCount = vcols * vrows;
        if (vtxCount > GridVerts) return 0;

        Kind kind = p.Kind;
        float wet = p.Wet;
        float opacity = _opacity * p.Fade;
        float cellInverse = 1f / (2f * CellSize);

        for (int vr = 0; vr < vrows; vr++)
            for (int vc = 0; vc < vcols; vc++)
            {
                int index = vr * vcols + vc;
                int cu = u0 + vc, cv = v0 + vr;
                float h = CornerThickness(p, cu, cv);
                // Vertices past the rim stay valid with alpha 0 (instead of being dropped) so the rim feathers across a cell
                // rather than every quad touching an invisible corner vanishing, which left a stair-stepped silhouette.
                float visible = Saturate((h - 0.0003f) / 0.0030f);

                float lu = (cu - N * 0.5f) * CellSize, lv = (cv - N * 0.5f) * CellSize;
                Vector3 world = p.Center + p.AxisX * lu + p.AxisZ * lv + p.Normal * 0.012f;
                if (!CollisionProbe.TryProjectWorldScreenAllowOffscreen(world, vp, viewportPos, viewportSize, out Vector2 screen))
                {
                    _sv[index] = false; _sc[index] = 0; _sx[index] = default; _sz[index] = 0f;
                    continue;
                }
                float deviceDepth = 0f;
                if (depthRenderer != null
                    && (!CollisionProbe.TryProjectDeviceDepth(world, vp, out deviceDepth, out _)
                        || deviceDepth < 0f || deviceDepth > 1f))
                {
                    _sv[index] = false; _sc[index] = 0; _sx[index] = default; _sz[index] = 0f;
                    continue;
                }

                Vector3 groundNormal = p.Normal;
                float dhdu = (CornerThickness(p, cu + 1, cv) - CornerThickness(p, cu - 1, cv)) * cellInverse;
                float dhdv = (CornerThickness(p, cu, cv + 1) - CornerThickness(p, cu, cv - 1)) * cellInverse;
                Vector3 normal = Vector3.Normalize(groundNormal - p.AxisX * (dhdu * _relief) - p.AxisZ * (dhdv * _relief));
                float diffuse = Saturate(Vector3.Dot(normal, light));
                float shade = _ambient + (1f - _ambient) * diffuse;
                float specular = 0f;
                if (hasEye)
                {
                    Vector3 view = Vector3.Normalize(eye - world);
                    Vector3 half = Vector3.Normalize(light + view);
                    specular = MathF.Pow(Saturate(Vector3.Dot(normal, half)), _shininess);
                }

                float thick = Saturate(h / 0.006f);
                float r, g, b, a;
                float gloss;
                switch (kind)
                {
                    case Kind.Blood:
                    {
                        float fr = 0.70f + (0.32f - 0.70f) * thick, fg = 0.03f + (0.01f - 0.03f) * thick, fb = 0.04f + (0.02f - 0.04f) * thick;
                        r = 0.20f + (fr - 0.20f) * wet; g = 0.07f + (fg - 0.07f) * wet; b = 0.05f + (fb - 0.05f) * wet;
                        a = (0.55f + 0.40f * thick) * visible;
                        gloss = 0.15f + 0.85f * wet;
                        break;
                    }
                    case Kind.Water:
                        r = 0.10f; g = 0.17f; b = 0.24f;
                        a = (0.20f + 0.25f * thick) * visible;
                        gloss = 1f;
                        break;
                    case Kind.Drool:
                        r = 0.56f + 0.12f * thick; g = 0.72f + 0.14f * thick; b = 0.82f + 0.12f * thick;
                        a = (0.30f + 0.34f * thick) * visible;
                        gloss = 1.25f + 0.35f * wet;
                        break;
                    default:
                    {
                        r = 0.40f + (0.25f - 0.40f) * thick; g = 0.80f + (0.55f - 0.80f) * thick; b = 0.18f + (0.10f - 0.18f) * thick;
                        a = (0.70f + 0.25f * thick) * visible;
                        gloss = 0.6f + 0.4f * wet;
                        break;
                    }
                }
                float spec = specular * gloss * _gloss;
                float cr = r * shade + spec * 1.00f, cg = g * shade + spec * 0.96f, cb = b * shade + spec * 0.88f;
                float ca = Saturate(a + spec * 0.55f * visible) * opacity;
                _sv[index] = true;
                _sx[index] = screen;
                _sz[index] = deviceDepth;
                _sc[index] = Pack(cr, cg, cb, ca);
            }

        int quads = 0;
        for (int r2 = 0; r2 < rows; r2++)
            for (int c2 = 0; c2 < cols; c2++)
            {
                int i00 = r2 * vcols + c2;
                if (QuadVisible(i00, vcols)) quads++;
            }
        if (quads == 0)
        {
            if (depthRenderer == null && _showPoolBounds) DrawPoolBounds(dl, p, vp, viewportPos, viewportSize);
            return 0;
        }

        if (depthRenderer != null)
        {
            for (int r2 = 0; r2 < rows; r2++)
                for (int c2 = 0; c2 < cols; c2++)
                {
                    int i00 = r2 * vcols + c2;
                    if (!QuadVisible(i00, vcols)) continue;
                    int i10 = i00 + 1, i01 = i00 + vcols, i11 = i01 + 1;
                    depthRenderer.AddTriangle(_sx[i00] - viewportPos, _sz[i00], _sc[i00],
                        _sx[i10] - viewportPos, _sz[i10], _sc[i10],
                        _sx[i01] - viewportPos, _sz[i01], _sc[i01]);
                    depthRenderer.AddTriangle(_sx[i10] - viewportPos, _sz[i10], _sc[i10],
                        _sx[i11] - viewportPos, _sz[i11], _sc[i11],
                        _sx[i01] - viewportPos, _sz[i01], _sc[i01]);
                }
            return vtxCount;
        }

        dl.PrimReserve(quads * 6, vtxCount);
        ImDrawList* handle = dl.Handle;
        ImDrawVert* v = handle->VtxWritePtr;
        ushort* ix = handle->IdxWritePtr;
        uint b0 = handle->VtxCurrentIdx;
        if (b0 + (uint)vtxCount > 0xFFFFu) return 0;

        for (int i = 0; i < vtxCount; i++)
        {
            v[i].Pos = _sx[i];
            v[i].Uv = whiteUv;
            v[i].Col = _sc[i];
        }
        int w = 0;
        for (int r2 = 0; r2 < rows; r2++)
            for (int c2 = 0; c2 < cols; c2++)
            {
                int i00 = r2 * vcols + c2;
                if (!QuadVisible(i00, vcols)) continue;
                ushort a0 = unchecked((ushort)(b0 + (uint)i00));
                ushort a1 = unchecked((ushort)(a0 + 1));
                ushort a2 = unchecked((ushort)(a0 + vcols));
                ushort a3 = unchecked((ushort)(a2 + 1));
                ix[w++] = a0; ix[w++] = a1; ix[w++] = a2;
                ix[w++] = a1; ix[w++] = a3; ix[w++] = a2;
            }
        handle->VtxWritePtr = v + vtxCount;
        handle->IdxWritePtr = ix + w;
        handle->VtxCurrentIdx = b0 + (uint)vtxCount;

        if (_showPoolBounds) DrawPoolBounds(dl, p, vp, viewportPos, viewportSize);
        return vtxCount;
    }

    private void DrawPoolBounds(ImDrawListPtr dl, Pool p, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize)
    {
        Span<Vector2> corners = stackalloc Vector2[4];
        for (int i = 0; i < 4; i++)
        {
            float su = (i == 0 || i == 3) ? -PoolHalf : PoolHalf;
            float sv = (i < 2) ? -PoolHalf : PoolHalf;
            Vector3 world = p.Center + p.AxisX * su + p.AxisZ * sv + p.Normal * 0.02f;
            if (!CollisionProbe.TryProjectWorldPoint(world, vp, viewportPos, viewportSize, out corners[i], out _)) return;
        }
        uint col = Pack(1f, 1f, 0.2f, 0.7f);
        for (int i = 0; i < 4; i++) dl.AddLine(corners[i], corners[(i + 1) % 4], col, 1.5f);
        if (CollisionProbe.TryProjectWorldPoint(p.Center + p.Normal * 0.02f, vp, viewportPos, viewportSize, out Vector2 center, out _))
            dl.AddCircleFilled(center, 3f, col, 8);
    }

    private static void KindColor(Kind kind, out float r, out float g, out float b, out float a)
    {
        switch (kind)
        {
            case Kind.Blood: r = 0.48f; g = 0.018f; b = 0.028f; a = 0.94f; break;
            case Kind.Water: r = 0.48f; g = 0.78f; b = 0.94f; a = 0.62f; break;
            case Kind.Drool: r = 0.70f; g = 0.83f; b = 0.90f; a = 0.78f; break;
            default: r = 0.48f; g = 0.82f; b = 0.20f; a = 0.90f; break;
        }
    }

    private float PixelRadius(Vector3 world, float radius, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize, Vector2 screen)
    {
        if (!CollisionProbe.TryProjectWorldPoint(world + Vector3.UnitY * radius, vp, viewportPos, viewportSize, out Vector2 top, out _))
            return 1.5f;
        return MathF.Max(1.2f, MathF.Abs(top.Y - screen.Y));
    }

    private bool TryProjectDepthPoint(Vector3 world, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize,
        out Vector2 screen, out float depth)
    {
        screen = default;
        depth = 0f;
        return CollisionProbe.TryProjectWorldScreenAllowOffscreen(world, vp, viewportPos, viewportSize, out screen)
            && CollisionProbe.TryProjectDeviceDepth(world, vp, out depth, out _)
            && depth >= 0f && depth <= 1f;
    }

    private static void AddDepthCircle(LiquidLabDepthRenderer renderer, Vector2 center, float depth, float radius, uint color)
    {
        const int segments = 12;
        Vector2 previous = center + new Vector2(radius, 0f);
        for (int i = 1; i <= segments; i++)
        {
            float angle = i * (MathF.Tau / segments);
            Vector2 next = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            renderer.AddTriangle(center, depth, color, previous, depth, color, next, depth, color);
            previous = next;
        }
    }

    private static void AddDepthLine(LiquidLabDepthRenderer renderer, Vector2 a, float depthA, Vector2 b, float depthB, float thickness, uint color)
    {
        Vector2 delta = b - a;
        float length = delta.Length();
        if (length < 0.01f) return;
        Vector2 side = new(-delta.Y / length * thickness * 0.5f, delta.X / length * thickness * 0.5f);
        Vector2 a0 = a - side, a1 = a + side, b0 = b - side, b1 = b + side;
        renderer.AddTriangle(a0, depthA, color, a1, depthA, color, b0, depthB, color);
        renderer.AddTriangle(a1, depthA, color, b1, depthB, color, b0, depthB, color);
    }

    private void DrawStrands(ImDrawListPtr dl, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize,
        LiquidLabDepthRenderer? depthRenderer)
    {
        for (int strandIndex = 0; strandIndex < MaxStrands; strandIndex++)
        {
            LiquidStrand strand = _strands[strandIndex];
            if (!strand.Alive) continue;
            Kind kind = (Kind)strand.Material;
            float fade = 1f - Saturate((strand.Age / MathF.Max(0.01f, strand.Life)) * 0.82f);
            if (fade <= 0.02f) continue;
            KindColor(kind, out float r, out float g, out float b, out float a);

            bool havePrevious = false;
            Vector2 previousScreen = default;
            float previousDepth = 0f, previousWidth = 1f;
            for (int node = 0; node < LiquidStrand.NodeCount; node++)
            {
                Vector3 world = strand.Current[node];
                Vector2 screen;
                float deviceDepth = 0f;
                bool projected = depthRenderer != null
                    ? TryProjectDepthPoint(world, vp, viewportPos, viewportSize, out screen, out deviceDepth)
                    : CollisionProbe.TryProjectWorldPoint(world, vp, viewportPos, viewportSize, out screen);
                if (!projected) { havePrevious = false; continue; }

                float along = node / (float)(LiquidStrand.NodeCount - 1);
                float nodeRadius = strand.Radius * (1f - 0.42f * along);
                float width = MathF.Max(1.0f, PixelRadius(world, nodeRadius, vp, viewportPos, viewportSize, screen) * 1.05f);
                if (havePrevious)
                {
                    float alpha = a * fade * (1f - 0.18f * along);
                    uint body = Pack(r * 0.76f, g * 0.86f, b, alpha * 0.68f);
                    uint core = Pack(r * 0.94f + 0.05f, g * 0.98f, b, alpha * 0.86f);
                    uint highlight = Pack(0.96f, 0.99f, 1f, alpha * 0.56f);
                    if (depthRenderer != null)
                    {
                        AddDepthLine(depthRenderer, previousScreen - viewportPos, previousDepth,
                            screen - viewportPos, deviceDepth, width * 1.9f, body);
                        AddDepthLine(depthRenderer, previousScreen - viewportPos, previousDepth,
                            screen - viewportPos, deviceDepth, MathF.Max(1f, width * 0.70f), core);
                        AddDepthLine(depthRenderer, previousScreen - viewportPos + new Vector2(-0.55f, -0.45f), previousDepth,
                            screen - viewportPos + new Vector2(-0.55f, -0.45f), deviceDepth, MathF.Max(0.65f, width * 0.20f), highlight);
                    }
                    else
                    {
                        dl.AddLine(previousScreen, screen, body, width * 1.9f);
                        dl.AddLine(previousScreen, screen, core, MathF.Max(1f, width * 0.70f));
                        dl.AddLine(previousScreen + new Vector2(-0.55f, -0.45f), screen + new Vector2(-0.55f, -0.45f), highlight, MathF.Max(0.65f, width * 0.20f));
                    }
                }
                previousScreen = screen;
                previousDepth = deviceDepth;
                previousWidth = width;
                havePrevious = true;
            }

            Vector3 tip = strand.Current[LiquidStrand.NodeCount - 1];
            Vector2 tipScreen;
            float tipDepth = 0f;
            bool tipProjected = depthRenderer != null
                ? TryProjectDepthPoint(tip, vp, viewportPos, viewportSize, out tipScreen, out tipDepth)
                : CollisionProbe.TryProjectWorldPoint(tip, vp, viewportPos, viewportSize, out tipScreen);
            if (tipProjected)
            {
                float bead = MathF.Max(1.3f, previousWidth * 0.88f);
                if (depthRenderer != null)
                {
                    AddDepthCircle(depthRenderer, tipScreen - viewportPos, tipDepth, bead, Pack(r, g, b, a * fade));
                    AddDepthCircle(depthRenderer, tipScreen - viewportPos + new Vector2(-bead * 0.27f, -bead * 0.30f), tipDepth,
                        MathF.Max(0.7f, bead * 0.27f), Pack(1f, 1f, 1f, 0.72f * fade));
                }
                else
                {
                    dl.AddCircleFilled(tipScreen, bead, Pack(r, g, b, a * fade), 10);
                    dl.AddCircleFilled(tipScreen + new Vector2(-bead * 0.27f, -bead * 0.30f), MathF.Max(0.7f, bead * 0.27f), Pack(1f, 1f, 1f, 0.72f * fade), 8);
                }
            }
        }
    }

    private void DrawWaterRipple(ImDrawListPtr dl, in Splash splash, float age, in Matrix4x4 vp,
        Vector2 viewportPos, Vector2 viewportSize, LiquidLabDepthRenderer? depthRenderer)
    {
        float progress = Saturate(age / MathF.Max(0.01f, splash.Life));
        float fade = (1f - progress) * (1f - progress);
        if (fade <= 0.01f) return;

        Vector3 normal = splash.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(splash.Normal) : Vector3.UnitY;
        Vector3 axisX = Vector3.Cross(normal, MathF.Abs(normal.Y) < 0.92f ? Vector3.UnitY : Vector3.UnitZ);
        if (axisX.LengthSquared() < 1e-6f) axisX = Vector3.UnitX;
        axisX = Vector3.Normalize(axisX);
        Vector3 axisZ = Vector3.Normalize(Vector3.Cross(normal, axisX));

        float radius = splash.Radius + 0.13f * progress;
        DrawWaterRippleRing(dl, splash.P0, axisX, axisZ, radius, Pack(0.64f, 0.86f, 1f, 0.44f * fade),
            1.5f + fade * 0.5f, vp, viewportPos, viewportSize, depthRenderer);
        DrawWaterRippleRing(dl, splash.P0, axisX, axisZ, radius * 0.72f, Pack(0.90f, 0.98f, 1f, 0.22f * fade),
            1f, vp, viewportPos, viewportSize, depthRenderer);
    }

    private void DrawWaterRippleRing(ImDrawListPtr dl, Vector3 center, Vector3 axisX, Vector3 axisZ,
        float ringRadius, uint color, float thickness, Matrix4x4 vp, Vector2 viewportPos,
        Vector2 viewportSize, LiquidLabDepthRenderer? depthRenderer)
    {
        const int segments = 16;
        bool havePrevious = false;
        Vector2 previousScreen = default;
        float previousDepth = 0f;
        for (int i = 0; i <= segments; i++)
        {
            float angle = (i / (float)segments) * (MathF.PI * 2f);
            Vector3 world = center + (axisX * MathF.Cos(angle) + axisZ * MathF.Sin(angle)) * ringRadius;
            Vector2 currentScreen;
            float currentDepth = 0f;
            bool ok = depthRenderer != null
                ? TryProjectDepthPoint(world, vp, viewportPos, viewportSize, out currentScreen, out currentDepth)
                : CollisionProbe.TryProjectWorldPoint(world, vp, viewportPos, viewportSize, out currentScreen);
            if (!ok) { havePrevious = false; continue; }
            if (havePrevious)
            {
                if (depthRenderer != null)
                    AddDepthLine(depthRenderer, previousScreen - viewportPos, previousDepth,
                        currentScreen - viewportPos, currentDepth, thickness, color);
                else
                    dl.AddLine(previousScreen, currentScreen, color, thickness);
            }
            previousScreen = currentScreen;
            previousDepth = currentDepth;
            havePrevious = true;
        }
    }

    private void DrawDropsAndSplashes(ImDrawListPtr dl, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize,
        Vector3 light, LiquidLabDepthRenderer? depthRenderer)
    {
        _ = light;
        DrawStrands(dl, vp, viewportPos, viewportSize, depthRenderer);

        int rippleDraws = 0;
        for (int i = 0; i < MaxSplash; i++)
        {
            ref Splash splash = ref _splashes[i];
            if (!splash.Alive) continue;
            if (splash.Ripple && rippleDraws >= MaxRippleDraws) continue;
            float t = _clock - splash.T0;
            Vector3 position = splash.Ripple ? splash.P0 : BallisticPosition(splash.P0, splash.V0, t);
            Vector2 screen;
            float deviceDepth = 0f;
            bool projected = depthRenderer != null
                ? TryProjectDepthPoint(position, vp, viewportPos, viewportSize, out screen, out deviceDepth)
                : CollisionProbe.TryProjectWorldPoint(position, vp, viewportPos, viewportSize, out screen);
            if (!projected) continue;

            if (splash.Ripple)
            {
                DrawWaterRipple(dl, splash, t, vp, viewportPos, viewportSize, depthRenderer);
                rippleDraws++;
                continue;
            }

            KindColor(splash.Kind, out float r, out float g, out float b, out float a);
            float fade = 1f - t / splash.Life;
            float radius = PixelRadius(position, splash.Radius, vp, viewportPos, viewportSize, screen);
            uint color = Pack(r, g, b, a * fade * 0.75f);
            if (depthRenderer != null)
                AddDepthCircle(depthRenderer, screen - viewportPos, deviceDepth, radius, color);
            else
                dl.AddCircleFilled(screen, radius, color, 8);
        }

        for (int i = 0; i < MaxDrops; i++)
        {
            ref Drop drop = ref _drops[i];
            if (!drop.Alive) continue;
            float t = _clock - drop.T0;
            Vector3 position = DropPosition(drop.P0, drop.V0, t, drop.Kind);
            Vector3 velocity = DropVelocity(drop.V0, t, drop.Kind);
            Vector2 screen;
            float deviceDepth = 0f;
            bool projected = depthRenderer != null
                ? TryProjectDepthPoint(position, vp, viewportPos, viewportSize, out screen, out deviceDepth)
                : CollisionProbe.TryProjectWorldPoint(position, vp, viewportPos, viewportSize, out screen);
            if (!projected) continue;

            KindColor(drop.Kind, out float r, out float g, out float b, out float a);
            float px = PixelRadius(position, drop.Radius, vp, viewportPos, viewportSize, screen);
            float speed = velocity.Length();
            Vector3 travel = speed > 0.05f ? velocity / speed : new Vector3(0f, -1f, 0f);
            float stretch = drop.Kind == Kind.Water ? Math.Clamp(1.0f + speed * 0.10f, 1.0f, 2.25f)
                : (drop.Kind == Kind.Drool ? Math.Clamp(1.0f + speed * 0.035f, 1.0f, 1.45f) : 1.15f);
            Vector3 tailWorld = position - travel * (drop.Radius * stretch * 1.35f);
            Vector2 tailScreen = screen;
            float tailDepth = deviceDepth;
            bool tailProjected = depthRenderer != null
                ? TryProjectDepthPoint(tailWorld, vp, viewportPos, viewportSize, out tailScreen, out tailDepth)
                : CollisionProbe.TryProjectWorldPoint(tailWorld, vp, viewportPos, viewportSize, out tailScreen);

            uint halo = Pack(r, g, b, a * (drop.Kind == Kind.Water ? 0.16f : 0.10f));
            uint body = Pack(r, g, b, a);
            uint rim = Pack(0.84f, 0.96f, 1f, drop.Kind == Kind.Water ? 0.68f : 0.46f);
            uint glint = Pack(1f, 1f, 1f, drop.Kind == Kind.Water ? 0.88f : 0.72f);
            if (tailProjected)
            {
                float trailWidth = MathF.Max(1f, px * (drop.Kind == Kind.Water ? 0.70f : 0.48f));
                if (depthRenderer != null)
                {
                    AddDepthLine(depthRenderer, tailScreen - viewportPos, tailDepth, screen - viewportPos, deviceDepth,
                        trailWidth * 1.8f, Pack(r, g, b, a * 0.20f));
                    AddDepthLine(depthRenderer, tailScreen - viewportPos, tailDepth, screen - viewportPos, deviceDepth,
                        trailWidth * 0.62f, Pack(0.82f, 0.94f, 1f, a * 0.48f));
                }
                else
                {
                    dl.AddLine(tailScreen, screen, Pack(r, g, b, a * 0.20f), trailWidth * 1.8f);
                    dl.AddLine(tailScreen, screen, Pack(0.82f, 0.94f, 1f, a * 0.48f), trailWidth * 0.62f);
                }
            }

            if (depthRenderer != null)
            {
                AddDepthCircle(depthRenderer, screen - viewportPos, deviceDepth, px * 1.20f, halo);
                AddDepthCircle(depthRenderer, screen - viewportPos, deviceDepth, px, body);
                AddDepthCircle(depthRenderer, screen - viewportPos + new Vector2(-px * 0.12f, px * 0.14f), deviceDepth,
                    px * 0.66f, Pack(r * 0.60f, g * 0.75f, b * 0.85f, a * 0.18f));
                AddDepthCircle(depthRenderer, screen - viewportPos + new Vector2(-px * 0.30f, -px * 0.34f), deviceDepth,
                    MathF.Max(0.8f, px * 0.29f), glint);
                AddDepthCircle(depthRenderer, screen - viewportPos, deviceDepth, px * 1.03f, rim);
            }
            else
            {
                dl.AddCircleFilled(screen, px * 1.20f, halo, 14);
                dl.AddCircleFilled(screen, px, body, 14);
                dl.AddCircleFilled(screen + new Vector2(-px * 0.12f, px * 0.14f), px * 0.66f,
                    Pack(r * 0.60f, g * 0.75f, b * 0.85f, a * 0.18f), 12);
                dl.AddCircle(screen, px * 1.03f, rim, 14, MathF.Max(0.7f, px * 0.10f));
                dl.AddCircleFilled(screen + new Vector2(-px * 0.30f, -px * 0.34f), MathF.Max(0.8f, px * 0.29f), glint, 8);
            }
        }
    }

    private void DrawAnchors(ImDrawListPtr dl, Vector2 viewportPos)
    {
        if (!_hasFramePlayerState) return;
        PlayerState state = _framePlayerState;

        if (state.HasMouthPairReferences)
        {
            if (TryProjectLivePoseWorld(state.MouthLeftReference, viewportPos, out Vector2 leftScreen))
            {
                uint leftColor = Pack(0.25f, 0.85f, 1f, 0.95f);
                dl.AddCircleFilled(leftScreen, 3.5f, leftColor, 10);
                dl.AddText(leftScreen + new Vector2(6f, -6f), leftColor, "Lip L");
            }
            if (TryProjectLivePoseWorld(state.MouthRightReference, viewportPos, out Vector2 rightScreen))
            {
                uint rightColor = Pack(0.8f, 0.45f, 1f, 0.95f);
                dl.AddCircleFilled(rightScreen, 3.5f, rightColor, 10);
                dl.AddText(rightScreen + new Vector2(6f, -6f), rightColor, "Lip R");
            }
        }

        if (state.HasMouthAnchor && TryProjectLivePoseWorld(state.MouthAnchor, viewportPos, out Vector2 mouthScreen))
        {
            uint mouthColor = _mouthAnchorOn ? Pack(1f, 1f, 0.3f, 0.95f) : Pack(0.7f, 0.7f, 0.7f, 0.5f);
            dl.AddCircle(mouthScreen, 5f, mouthColor, 12, 1.5f);
            dl.AddText(mouthScreen + new Vector2(7f, -7f), mouthColor, "Mouth");
        }

        foreach (var anchor in _customBoneAnchors)
        {
            if (!anchor.HasWorldPosition || !TryProjectLivePoseWorld(anchor.WorldPosition, viewportPos, out Vector2 screen)) continue;
            uint color = anchor.Enabled ? Pack(1f, 1f, 0.3f, 0.95f) : Pack(0.7f, 0.7f, 0.7f, 0.5f);
            dl.AddCircle(screen, 5f, color, 12, 1.5f);
            dl.AddText(screen + new Vector2(7f, -7f), color, anchor.BoneName);
        }
    }



    // ------------------------------------------------------------------ UI

    private static string KindName(Kind k) => k switch
    {
        Kind.Blood => "Blood", Kind.Water => "Water", Kind.Drool => "Drool (tongue out)", _ => "Slime",
    };

    private static int KindToComboIndex(Kind kind) => kind switch
    {
        Kind.Blood => 0, Kind.Water => 1, Kind.Drool => 2, _ => 3,
    };

    private static Kind KindFromComboIndex(int index) => index switch
    {
        0 => Kind.Blood, 1 => Kind.Water, 2 => Kind.Drool, _ => Kind.Slime,
    };

    public void Draw()
    {
        ImGui.TextDisabled("Mouth and selected skeleton bones spawn drips onto BGCollision ground.");
        ImGui.Checkbox("Overlay on##liq", ref _enabled);
        ImGui.SameLine();
        ImGui.TextDisabled(_status);

        ImGui.Separator();
        if (ImGui.Button($"Mode: {(_mode == Mode.Manual ? "Manual" : "Auto from statuses")}##liqmode")) _mode = _mode == Mode.Manual ? Mode.AutoStatus : Mode.Manual;
        ImGui.SameLine();
        if (_mode == Mode.Manual)
        {
            int materialIndex = KindToComboIndex(_manualKind);
            if (ImGui.Combo("Material##liqkind", ref materialIndex, ManualKindLabels, ManualKindLabels.Length))
                _manualKind = KindFromComboIndex(materialIndex);
            ImGui.SameLine();
            ImGui.Checkbox("Dripping##liqdrip", ref _manualDripping);
            if (_manualKind == Kind.Drool)
            {
                ImGui.TextDisabled("Tongue-out saliva: a cohesive strand stretches from the active anchor, then releases a viscous bead.");
                ImGui.TextDisabled("For a tongue-tip source, add the tongue bone below and disable the Mouth anchor.");
            }
        }
        else
        {
            EnsureStatusSets();
            ImGui.TextDisabled("Bleeding → blood · Dropsy → water. Drool is a separate manual tongue-out material.");
            if (_statusSetInfo.StartsWith("Status sheet read failed", StringComparison.Ordinal))
                ImGui.TextColored(new Vector4(.95f, .75f, .30f, 1f), _statusSetInfo);
        }
        ImGui.Text($"Now: {(_activeDripping ? "dripping " + KindName(_activeKind) : "idle")}");

        if (ImGui.Button("Burst of 20")) _pendingBurst += 20;
        ImGui.SameLine();
        if (ImGui.Button("Clear pools (fade)")) EvictAllPools(false);
        ImGui.SameLine();
        if (ImGui.Button("Clear instantly"))
        {
            EvictAllPools(true);
            for (int i = 0; i < MaxDrops; i++) _drops[i].Alive = false;
            for (int i = 0; i < MaxSplash; i++) _splashes[i].Alive = false;
            for (int i = 0; i < MaxStrands; i++) _strands[i].Alive = false;
        }

        if (ImGui.CollapsingHeader("Character anchors##liqanch", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var localPlayer = _objects.LocalPlayer;
            if (localPlayer != null && localPlayer.Address != 0)
            {
                GameObject* gameObject = (GameObject*)localPlayer.Address;
                if (gameObject->DrawObject != null)
                    EnsureAnchorBoneMap((CharacterBase*)gameObject->DrawObject);
            }

            ImGui.Checkbox("Show anchor markers##liqshow", ref _showAnchors);
            ImGui.Separator();
            ImGui.Text("Mouth · lower-lip pair");
            ImGui.SameLine();
            ImGui.Checkbox("Enable##liqmouthon", ref _mouthAnchorOn);
            ImGui.SliderFloat("Mouth drips/s##liqmouthrate", ref _mouthAnchorRate, 0.2f, 12f, "%.1f");
            ImGui.TextDisabled(_mouthAnchorSource);
            if (_mouthLeftBoneIndex < 0)
                ImGui.TextDisabled("The mouth uses a body-height fallback until a lower-lip bone is available.");

            ImGui.Separator();
            ImGui.Text("Custom bone anchors");
            if (ImGui.Button("Add bone##liqaddbone"))
            {
                _bonePickerSearch = string.Empty;
                _selectedBoneChoice = -1;
                ImGui.OpenPopup("Add bone anchor##liqbonepicker");
            }
            ImGui.SameLine();
            ImGui.TextDisabled($"{_customBoneAnchors.Count} added");

            if (ImGui.BeginPopup("Add bone anchor##liqbonepicker"))
            {
                ImGui.Text("Choose a partial skeleton and bone.");
                if (_availableBoneChoices.Count == 0)
                {
                    ImGui.TextDisabled("No live bones found yet. Rescan the character after the skeleton loads.");
                }
                else
                {
                    string[] partialLabels = new string[Math.Max(1, _partialSkeletonCount)];
                    for (int i = 0; i < partialLabels.Length; i++) partialLabels[i] = $"Partial P{i}";
                    _bonePickerPartial = Math.Clamp(_bonePickerPartial, 0, partialLabels.Length - 1);
                    if (ImGui.Combo("Partial skeleton##liqp", ref _bonePickerPartial, partialLabels, partialLabels.Length))
                        _selectedBoneChoice = -1;
                    ImGui.InputTextWithHint("Search bones##liqbonesearch", "Type a bone name...", ref _bonePickerSearch, 96);

                    int shown = 0;
                    bool hasResults = false;
                    bool childVisible = ImGui.BeginChild("BonePickerResults##liq", new Vector2(0f, 220f), true);
                    if (childVisible)
                    {
                        for (int i = 0; i < _availableBoneChoices.Count; i++)
                        {
                            BoneChoice choice = _availableBoneChoices[i];
                            if (choice.PartialIndex != _bonePickerPartial) continue;
                            if (_bonePickerSearch.Length > 0
                                && !choice.Name.Contains(_bonePickerSearch, StringComparison.OrdinalIgnoreCase)) continue;
                            hasResults = true;
                            shown++;
                            bool selected = _selectedBoneChoice == i;
                            if (ImGui.Selectable($"{choice.Name}  (B{choice.BoneIndex})##bonechoice{i}", selected))
                                _selectedBoneChoice = i;
                        }
                        if (!hasResults) ImGui.TextDisabled("No matching bones in this partial.");
                    }
                    ImGui.EndChild();
                    ImGui.TextDisabled($"{shown} matching bone(s).");

                    bool canAdd = _selectedBoneChoice >= 0 && _selectedBoneChoice < _availableBoneChoices.Count
                        && _availableBoneChoices[_selectedBoneChoice].PartialIndex == _bonePickerPartial;
                    if (!canAdd) ImGui.BeginDisabled();
                    if (ImGui.Button("Add selected bone##liqaddselected"))
                    {
                        AddSelectedBoneAnchor();
                        ImGui.CloseCurrentPopup();
                    }
                    if (!canAdd) ImGui.EndDisabled();
                }
                ImGui.SameLine();
                if (ImGui.Button("Close##liqboneclose")) ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
            }

            for (int i = 0; i < _customBoneAnchors.Count; i++)
            {
                BoneAnchor anchor = _customBoneAnchors[i];
                ImGui.Separator();
                ImGui.Checkbox($"##liqboneenabled{i}", ref anchor.Enabled);
                ImGui.SameLine();
                ImGui.Text(anchor.BoneName);
                ImGui.SameLine();
                if (ImGui.SmallButton($"Remove##liqboneremove{i}"))
                {
                    _customBoneAnchors.RemoveAt(i);
                    i--;
                    continue;
                }
                ImGui.SliderFloat($"drips/s##liqbonerate{i}", ref anchor.Rate, 0.2f, 12f, "%.1f");
                ImGui.TextDisabled(anchor.HasWorldPosition
                    ? $"P{anchor.PartialIndex}/B{anchor.BoneIndex}, slot {anchor.PoseSlot}"
                    : anchor.TransformInfo.Length > 0 ? anchor.TransformInfo : "Waiting for live pose.");
            }

            if (ImGui.Button("Rescan character skeleton##liqskel")) ResetAnchorBoneMap();
            ImGui.TextDisabled("Yellow = enabled source · gray = disabled. Cyan/purple = left/right lower lip.");
            ImGui.TextWrapped(_skeletonStatus);
            if (ImGui.CollapsingHeader("Mouth pose details and safety##liqmouthprobe"))
            {
                ImGui.TextWrapped(MouthAttachmentSafetyStatus);
                ImGui.TextDisabled("Mouth drip origin is the midpoint of the live lower-lip pair. Custom anchors use the same LivePose-compatible partial-skeleton and world-transform path.");
            }
        }


        if (ImGui.CollapsingHeader("Drops and pools##liqphys", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.SliderFloat("Drop radius (yalms)##liqdr", ref _dropRadius, 0.012f, 0.06f, "%.3f");
            ImGui.SliderFloat("Inherit your velocity##liqinh", ref _inheritVelocity, 0f, 1.5f, "%.2f");
            ImGui.SliderFloat("Random spread##liqjit", ref _jitter, 0f, 1f, "%.2f");
            if (ImGui.CollapsingHeader("Cohesive strand physics (Drool + Slime)", ImGuiTreeNodeFlags.None))
            {
                ImGui.SliderFloat("Maximum strand length##liqstrandlen", ref _strandLength, 0.20f, 1.20f, "%.2f yalms");
                ImGui.SliderFloat("Strand growth / break time##liqstrandlife", ref _strandLife, 0.35f, 1.8f, "%.2f s");
                ImGui.SliderFloat("Damping / cohesion##liqstranddamp", ref _strandDamping, 0.50f, 0.98f, "%.2f");
                ImGui.TextDisabled("Drool uses the short, glossy profile. Slime shares the solver with a longer, thicker, slower strand.");
            }
            ImGui.Checkbox("Burst on your DoT ticks##liqtick", ref _burstOnTick);
            ImGui.SameLine();
            ImGui.SliderInt("burst size##liqtb", ref _tickBurst, 1, 20);
            bool hooked = _research.HotDotHookEnabled;
            if (ImGui.Checkbox("Enable the ProcessHotDot hook (shared with the RD Research tab)##liqhook", ref hooked)) _research.SetHotDotHook(hooked);
            ImGui.SliderFloat("Dry time multiplier##liqdry", ref _dryMultiplier, 0.1f, 8f, "%.2f");
            ImGui.SliderFloat("Blood crust time (s)##liqcrust", ref _crustSeconds, 5f, 300f, "%.0f");
            ImGui.SliderFloat("Pools fade beyond (yalms)##liqev", ref _evictDistance, 10f, 200f, "%.0f");
        }

        if (ImGui.CollapsingHeader("Scene-depth occlusion##liqdepth"))
        {
            ImGui.Checkbox("Use scene-depth occlusion##liqdepthon", ref _depthOcclusionEnabled);
            if (_depthOcclusionEnabled)
            {
                ImGui.Checkbox("Conservative 2x2 depth sample##liqdepth2x2", ref _conservativeDepthSample);
                ImGui.TextDisabled("Uses DSV-bound Control.ViewProjection and reversed-Z depth. 2×2 sampling is more conservative at edges. Requires Scene Depth Capture and shared GPU resources.");
            }
            ImGui.TextWrapped(_depthStatus);
            ImGui.TextDisabled(_depthRenderer.Status);
        }

        if (ImGui.CollapsingHeader("Puddle surface (GPU)##liqgpupud"))
        {
            ImGui.Checkbox("GPU puddle surface: smooth rim, per-pixel light##liqgpupudon", ref _gpuPuddles);
            ImGui.TextDisabled("Per-pixel puddles with soft drying rims and lighting. Falls back to the CPU mesh if unavailable.");
            if (_gpuPuddles)
            {
                ImGui.SliderFloat("Rim position (x contact thickness)##liqedge", ref _puddleEdge, 0.05f, 1.0f, "%.2f");
                ImGui.SliderFloat("Rim softness (x contact thickness)##liqsoft", ref _puddleSoft, 0.05f, 2.0f, "%.2f");
                ImGui.Checkbox("Paint depth-rejected puddle pixels magenta##liqrej", ref _showDepthRejects);
                if (_depthRenderer.PuddleShaderFailed)
                {
                    ImGui.TextColored(new Vector4(.95f, .75f, .30f, 1f), "GPU puddle pass failed; the CPU mesh is in use.");
                    if (ImGui.Button("Retry GPU puddle pass##liqretry")) _depthRenderer.RetryPuddles();
                }
            }
            ImGui.TextDisabled(_depthRenderer.PuddleStatus);
        }

        if (ImGui.CollapsingHeader("Look and projection##liqlook"))
        {
            ImGui.Text("Matrix: Live");
            ImGui.TextDisabled("Projection: live Control.ViewProjection; depth mode uses the matching DSV-bound snapshot.");
            ImGui.Checkbox("Use the game's light axis (E4)##liqgl", ref _useGameLight);
            ImGui.SameLine();
            ImGui.TextDisabled(_lightStatus);
            if (!_useGameLight)
            {
                ImGui.SliderFloat("Sun azimuth##liqaz", ref _lightAzimuth, 0f, 360f, "%.0f deg");
                ImGui.SliderFloat("Sun elevation##liqel", ref _lightElevation, 5f, 85f, "%.0f deg");
            }
            ImGui.SliderFloat("Gloss##liqgloss", ref _gloss, 0f, 2f, "%.2f");
            ImGui.SliderFloat("Shininess##liqshin", ref _shininess, 5f, 400f, "%.0f");
            ImGui.SliderFloat("Relief (normal exaggeration)##liqrel", ref _relief, 0f, 30f, "%.1f");
            ImGui.SliderFloat("Ambient##liqamb", ref _ambient, 0.2f, 1f, "%.2f");
            ImGui.SliderFloat("Opacity##liqop", ref _opacity, 0.1f, 1f, "%.2f");
            ImGui.Checkbox("Show pool bounds##liqbounds", ref _showPoolBounds);
        }

        if (ImGui.CollapsingHeader("Stats and mass ledger##liqstats"))
        {
            double present = 0;
            for (int i = 0; i < MaxPools; i++) if (_pools[i].Alive) present += _pools[i].Present;
            double error = _ledgerAdded - _ledgerEvaporated - _ledgerEvicted - present;
            ImGui.Text($"drops {_dropsAlive}, strands {_strandsAlive}, splashes {_splashAlive}, pools {_poolsAlive}/{MaxPools}, vertices drawn {_vertsDrawn}");
            ImGui.Text($"CPU: update {_updateMs:F3} ms, draw {_drawMs:F3} ms (smoothed) | raycasts {_raysPerSecond:F0}/s (budget {MaxRaysPerFrame}/frame)");
            ImGui.Text($"Mass ledger (yalm^3): added {_ledgerAdded:E3}, evaporated or rim-drained {_ledgerEvaporated:E3}, evicted {_ledgerEvicted:E3}, present {present:E3}");
            bool exact = Math.Abs(error) <= 1e-6 * Math.Max(1e-9, _ledgerAdded);
            ImGui.TextColored(exact ? new Vector4(.45f, .85f, .45f, 1f) : new Vector4(.95f, .75f, .30f, 1f), $"Ledger error {error:E2} ({(exact ? "exact within 1e-6 of the total added" : "check")})");
            if (ImGui.Button("Reset ledger and counters##liqreset")) { _ledgerAdded = _ledgerEvaporated = _ledgerEvicted = 0; for (int i = 0; i < MaxPools; i++) _ledgerAdded += _pools[i].Alive ? _pools[i].Present : 0; _raysTotal = 0; _raysAtLastSecond = 0; }
            ImGui.SameLine();
            if (ImGui.Button("Copy W0 report##liqcopy"))
            {
                try { ImGui.SetClipboardText(new ImU8String(BuildReport(present, error)).Span); _copyStatus = "Copied."; }
                catch (Exception ex) { _copyStatus = "Copy failed: " + ex.Message; }
            }
            ImGui.SameLine();
            ImGui.TextDisabled(_copyStatus);
        }

        if (ImGui.CollapsingHeader("Test checklist##liqcheck"))
        {
            ImGui.BulletText("Anchors: lower-lip mouth pair and user-selected bones; verify markers stay attached during movement.");
            ImGui.BulletText("Water: rounded, drag-aware beads with a velocity-aligned tail; Drool: cohesive strands that stretch, release and land.");
            ImGui.BulletText("Pools: spread, dry, stay world-anchored, and clear on zone change.");
            ImGui.BulletText("Check camera movement, lighting, slopes/stairs, water, and housing.");
            ImGui.BulletText("Test Auto with Bleeding/Dropsy and note CPU time and raycasts/s.");
        }
    }

    private string BuildReport(double present, double error)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("Character Drips report, FPSBooster 0.3.0.119");
        sb.AppendLine($"mode={_mode} kind={_manualKind} activeKind={_activeKind} dripping={_activeDripping} status='{_status}'");
        sb.AppendLine($"mouthAnchor={(_mouthAnchorOn ? "on" : "off")} rate={_mouthAnchorRate.ToString("F1", CultureInfo.InvariantCulture)}/s");
        sb.Append("customAnchors=");
        foreach (var anchor in _customBoneAnchors)
            sb.Append(anchor.BoneName).Append(" P").Append(anchor.PartialIndex).Append("/B").Append(anchor.BoneIndex)
                .Append(anchor.Enabled ? "(on " : "(off ").Append(anchor.Rate.ToString("F1", CultureInfo.InvariantCulture)).Append("/s) ");
        sb.AppendLine();
        sb.AppendLine($"dropRadius={_dropRadius:F3} inherit={_inheritVelocity:F2} spread={_jitter:F2} strandLength={_strandLength:F2} strandLife={_strandLife:F2} strandDamping={_strandDamping:F2} dryMul={_dryMultiplier:F2} crust={_crustSeconds:F0}s");
        sb.AppendLine($"skeletonAnchors='{_skeletonStatus}'");
        Vector3 mouthWorld = _hasFramePlayerState && _framePlayerState.HasMouthAnchor ? _framePlayerState.MouthAnchor : Vector3.Zero;
        sb.AppendLine($"mouthAnchorSource='{_mouthAnchorSource}' mouthWorld=({mouthWorld.X:F3},{mouthWorld.Y:F3},{mouthWorld.Z:F3})");
        sb.AppendLine($"mouthBones='{_mouthLeftBoneName}' P{_mouthPartialSkeleton}/B{_mouthLeftBoneIndex} + '{_mouthRightBoneName}' P{_mouthRightPartialSkeleton}/B{_mouthRightBoneIndex} mouthAttachmentSafety='{MouthAttachmentSafetyStatus}'");
        foreach (var anchor in _customBoneAnchors)
            sb.AppendLine($"customBone='{anchor.BoneName}' partial={anchor.PartialIndex} bone={anchor.BoneIndex} enabled={anchor.Enabled} hasWorld={anchor.HasWorldPosition} world=({anchor.WorldPosition.X:F3},{anchor.WorldPosition.Y:F3},{anchor.WorldPosition.Z:F3}) info='{anchor.TransformInfo}'");
        sb.AppendLine("boneWorldPath='LivePose-compatible partial-root mapping; DrawObject.Scale * ScaleFactor1 * ScaleFactor2; active SceneCamera.WorldToScreen'");
        sb.AppendLine($"matrix=Live depthOcclusion={_depthOcclusionEnabled} depth2x2={_conservativeDepthSample} depth='{_depthStatus}' light='{_lightStatus}' gloss={_gloss:F2} shininess={_shininess:F0} relief={_relief:F1}");
        sb.AppendLine($"gpuPuddles={_gpuPuddles} (shader failed={_depthRenderer.PuddleShaderFailed}: {_depthRenderer.PuddleStatus}) rimPos={_puddleEdge:F2} rimSoft={_puddleSoft:F2} showRejects={_showDepthRejects}");
        sb.AppendLine($"drops={_dropsAlive} strands={_strandsAlive} splashes={_splashAlive} pools={_poolsAlive} vertices={_vertsDrawn} updateMs={_updateMs:F3} drawMs={_drawMs:F3} spawnRays/s={_raysPerSecond:F0}");
        sb.AppendLine($"ledger added={_ledgerAdded:E3} evaporated={_ledgerEvaporated:E3} evicted={_ledgerEvicted:E3} present={present:E3} error={error:E2}");
        sb.AppendLine($"hotDotHook={_research.HotDotHookEnabled} lastTickSeq={_research.LocalTickSequence} territory={_territory}");
        sb.AppendLine("Observations (fill in): anchors / drops landing / pools persistence / matrix mode / light direction / ground cases / cost");
        return sb.ToString();
    }

    public void Dispose()
    {
        _disposed = true;
        _enabled = false;
        _depthRenderer.Dispose();
    }
}
