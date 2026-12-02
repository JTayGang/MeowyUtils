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
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using NativeMatrix4x4 = FFXIVClientStructs.FFXIV.Common.Math.Matrix4x4;

namespace FPSBooster;

/// <summary>
/// W0 prototype for the RealDebuffs plan (Part III, phase W0): liquid shed by the character falls on analytic
/// ballistic paths, lands on the BGCollision ground and feeds persistent, world-anchored ground pools.
/// CPU only, drawn through the ImGui background draw list. No depth occlusion (that is L0). Reads game state; writes none.
/// </summary>
public sealed unsafe class LiquidLab : IDisposable
{
    private enum Kind { Blood, Water, Slime }
    private enum Mode { Manual, AutoStatus }

    private const int MaxDrops = 192;
    private const int MaxSplash = 256;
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

    private static readonly string[] BloodKeywords = { "bleed", "hemorrhage" };
    private static readonly string[] WaterKeywords = { "dropsy", "drowning", "drenched", "waterlogged", "flooded" };

    private static readonly string[] AnchorNames = { "Mouth", "Chest", "Left hand", "Right hand", "Hem" };
    private static readonly float[] AnchorRight = { 0.00f, 0.00f, -0.40f, 0.40f, 0.00f };
    private static readonly float[] AnchorUp = { 0.90f, 0.68f, 0.50f, 0.50f, 0.28f };
    private static readonly float[] AnchorForward = { 0.06f, 0.14f, 0.12f, 0.12f, 0.05f };
    // Prefer the Dawntrail lower-center opening-lip pair: it places the drip origin on the
    // lower mouth edge. Other lip pairs remain as compatibility fallbacks for older/custom rigs.
    private static readonly (string Left, string Right)[] MouthBonePairs =
    {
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
        "j_f_dlip_02_l", "j_f_dlip_02_r", "j_f_dlip_01_l", "j_f_dlip_01_r",
        "j_f_dlip_l", "j_f_dlip_r", "j_f_dlip",
        "j_f_ulip_02_l", "j_f_ulip_02_r", "j_f_ulip_01_l", "j_f_ulip_01_r",
        "n_f_ulip_l", "n_f_ulip_r", "j_f_ulip_l", "j_f_ulip_r",
        "j_f_ulip", "n_f_ulip", "j_f_lip_l", "j_f_lip_r", "n_f_lip_l", "n_f_lip_r",
    };
    private static readonly string[][] AnchorBoneCandidates =
    {
        // Mouth is resolved separately from lip bones; it never uses a jaw/chin substitute.
        Array.Empty<string>(),
        new[] { "j_sebo_c", "j_sebo_b", "j_sebo_a", "n_hara" },
        new[] { "j_te_l", "n_hte_l", "n_hhiji_l", "j_ude_b_l", "j_ude_a_l" },
        new[] { "j_te_r", "n_hte_r", "n_hhiji_r", "j_ude_b_r", "j_ude_a_r" },
        new[] { "j_kosi", "n_hara", "j_sebo_a" },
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
        public bool Alive;
        public Kind Kind;
        public Vector3 P0, V0;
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
        public Vector3 Position, Forward, Right, Velocity;
        public Vector3 MouthAnchor, ChestAnchor, LeftHandAnchor, RightHandAnchor, HemAnchor;
        public float Height;
        public int BloodStacks, WaterStacks, SkeletonAnchorMask;

        public readonly Vector3 GetSkeletonAnchor(int anchor) => anchor switch
        {
            0 => MouthAnchor,
            1 => ChestAnchor,
            2 => LeftHandAnchor,
            3 => RightHandAnchor,
            _ => HemAnchor,
        };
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
    private readonly Pool[] _pools = new Pool[MaxPools];
    private readonly float[] _anchorAcc = new float[5];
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
    private readonly int[] _anchorPartialSkeleton = { -1, -1, -1, -1, -1 };
    private readonly int[] _anchorBoneIndex = { -1, -1, -1, -1, -1 };
    private readonly string[] _anchorBoneName = { "", "", "", "", "" };
    private readonly int[] _anchorSecondaryPartialSkeleton = { -1, -1, -1, -1, -1 };
    private readonly int[] _anchorSecondaryBoneIndex = { -1, -1, -1, -1, -1 };
    private readonly string[] _anchorSecondaryBoneName = { "", "", "", "", "" };
    private Vector3 _lastMouthAnchor;
    private bool _hasLastMouthAnchor;
    private bool _showMouthAttachmentDiagnostics = true;
    private Vector3 _mouthAttachWorld;
    private bool _mouthAttachWorldValid;
    private string _mouthAttachmentStatus = "Waiting for native attachment data.";
    private string _mouthAnchorSource = "Waiting for a live lower-lip bone pose.";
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
    private int _vertsDrawn, _dropsAlive, _splashAlive, _poolsAlive;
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
    private readonly bool[] _anchorOn = { true, false, false, false, false };
    private readonly float[] _anchorRate = { 1f, 1.5f, 1f, 1f, 1f };
    private bool _showAnchors = true;
    private float _dropRadius = 0.03f;
    private float _inheritVelocity = 0.8f;
    private float _jitter = 0.25f;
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
        Vector3 right = new(-MathF.Cos(rotation), 0f, MathF.Sin(rotation));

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

        state = new PlayerState { Position = position, Forward = forward, Right = right, Velocity = velocity, Height = height, BloodStacks = blood, WaterStacks = water };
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
                for (int a = 0; a < 5 && spawned < MaxSpawnPerFrame; a++)
                {
                    if (!_anchorOn[a]) { _anchorAcc[a] = 0f; continue; }
                    _anchorAcc[a] = MathF.Min(_anchorAcc[a] + _anchorRate[a] * intensity * dt, 3f);
                    while (_anchorAcc[a] >= 1f && spawned < MaxSpawnPerFrame)
                    {
                        if (!TrySpawn(a, kind, player)) break;
                        _anchorAcc[a] -= 1f;
                        spawned++;
                    }
                }
            }
            while (_pendingBurst > 0 && spawned < MaxSpawnPerFrame)
            {
                int anchor = PickEnabledAnchor();
                if (!TrySpawn(anchor, kind, player)) break;
                _pendingBurst--;
                spawned++;
            }
            if (_pendingBurst > 64) _pendingBurst = 64;
        }

        UpdateDrops();
        UpdatePools(dt, havePlayer ? player.Position : default, havePlayer);

        int dropsAlive = 0, splashAlive = 0, poolsAlive = 0;
        for (int i = 0; i < MaxDrops; i++) if (_drops[i].Alive) dropsAlive++;
        for (int i = 0; i < MaxSplash; i++) if (_splashes[i].Alive) splashAlive++;
        for (int i = 0; i < MaxPools; i++) if (_pools[i].Alive) poolsAlive++;
        _dropsAlive = dropsAlive;
        _splashAlive = splashAlive;
        _poolsAlive = poolsAlive;
        _status = havePlayer ? (_activeDripping ? $"Dripping {kind} (intensity {intensity:F1})." : "Idle.") : "Local player unavailable.";
    }

    private int PickEnabledAnchor()
    {
        int count = 0;
        for (int i = 0; i < 5; i++) if (_anchorOn[i]) count++;
        if (count == 0) return 1;
        int pick = (int)(Rand() * count);
        for (int i = 0; i < 5; i++)
        {
            if (!_anchorOn[i]) continue;
            if (pick-- == 0) return i;
        }
        return 1;
    }

    private Vector3 AnchorPosition(int anchor, in PlayerState player)
    {
        if ((player.SkeletonAnchorMask & (1 << anchor)) != 0)
            return player.GetSkeletonAnchor(anchor);

        // Retain the original body-relative estimate for any bone not exposed by the active model.
        float scale = player.Height / 1.8f;
        return player.Position
            + player.Right * (AnchorRight[anchor] * scale)
            + player.Forward * (AnchorForward[anchor] * scale)
            + Vector3.UnitY * (AnchorUp[anchor] * player.Height);
    }

    private void ResetAnchorBoneMap()
    {
        _anchorCharacterBase = 0;
        _anchorSkeleton = 0;
        _anchorMapBuilt = false;
        _anchorMapRetryCounter = 0;
        Array.Fill(_anchorPartialSkeleton, -1);
        Array.Fill(_anchorBoneIndex, -1);
        Array.Fill(_anchorBoneName, string.Empty);
        Array.Fill(_anchorSecondaryPartialSkeleton, -1);
        Array.Fill(_anchorSecondaryBoneIndex, -1);
        Array.Fill(_anchorSecondaryBoneName, string.Empty);
        _lastMouthAnchor = default;
        _hasLastMouthAnchor = false;
        _mouthAttachWorld = default;
        _mouthAttachWorldValid = false;
        _mouthAttachmentStatus = "Waiting for native attachment data.";
        _mouthAnchorSource = "Waiting for a live lower-lip bone pose.";
        _skeletonStatus = "Skeleton map reset; waiting for a live pose.";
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
            bool complete = true;
            for (int i = 0; i < 5; i++) complete &= _anchorBoneIndex[i] >= 0;
            // If the mouth bones are not present yet, retry periodically as the face partial can load later.
            if (complete || (++_anchorMapRetryCounter % 90) != 0) return;
        }

        _anchorCharacterBase = characterAddress;
        _anchorSkeleton = skeletonAddress;
        _anchorMapBuilt = true;
        Array.Fill(_anchorPartialSkeleton, -1);
        Array.Fill(_anchorBoneIndex, -1);
        Array.Fill(_anchorBoneName, string.Empty);
        Array.Fill(_anchorSecondaryPartialSkeleton, -1);
        Array.Fill(_anchorSecondaryBoneIndex, -1);
        Array.Fill(_anchorSecondaryBoneName, string.Empty);
        _mouthAnchorSource = "Scanning loaded partial skeletons for lower-lip bones.";
        _hasLastMouthAnchor = false;

        int partialCount = Math.Min((int)skeleton->PartialSkeletonCount, 32);
        if (skeleton->PartialSkeletons == null || partialCount == 0)
        {
            _skeletonStatus = "Skeleton exists, but has no loaded partial skeletons yet.";
            return;
        }

        int validPoses = 0;
        for (int partialIndex = 0; partialIndex < partialCount; partialIndex++)
        {
            var partial = &skeleton->PartialSkeletons[partialIndex];
            HavokPose* pose = partial->GetHavokPose(0);
            if (pose == null || pose->Skeleton == null) continue;
            if (pose->Skeleton->Bones.Length <= 0) continue;
            validPoses++;
        }

        // Resolve the mouth from the lower-center opening-lip pair first. Averaging the pair
        // centers the drip origin on the lower mouth edge; other lip pairs are compatibility fallbacks.
        bool mouthPairFound = false;
        foreach (var pair in MouthBonePairs)
        {
            if (!TryFindSkeletonBone(skeleton, partialCount, pair.Left, out int leftPartial, out int leftBone)) continue;
            if (!TryFindSkeletonBone(skeleton, partialCount, pair.Right, out int rightPartial, out int rightBone)) continue;

            _anchorPartialSkeleton[0] = leftPartial;
            _anchorBoneIndex[0] = leftBone;
            _anchorBoneName[0] = pair.Left;
            _anchorSecondaryPartialSkeleton[0] = rightPartial;
            _anchorSecondaryBoneIndex[0] = rightBone;
            _anchorSecondaryBoneName[0] = pair.Right;
            mouthPairFound = true;
            break;
        }

        if (!mouthPairFound)
        {
            foreach (string candidate in MouthSingleBoneCandidates)
            {
                if (!TryFindSkeletonBone(skeleton, partialCount, candidate, out int partialIndex, out int boneIndex)) continue;
                _anchorPartialSkeleton[0] = partialIndex;
                _anchorBoneIndex[0] = boneIndex;
                _anchorBoneName[0] = candidate;
                break;
            }
        }

        for (int anchor = 1; anchor < 5; anchor++)
        {
            string[] candidates = AnchorBoneCandidates[anchor];

            // Body anchors prefer the primary body partial (index 0). Only fall back to secondary
            // partials when the active model does not expose the bone there.
            foreach (string candidate in candidates)
            {
                if (!TryFindSkeletonBone(skeleton, partialCount, candidate, out int partialIndex, out int boneIndex)) continue;
                _anchorPartialSkeleton[anchor] = partialIndex;
                _anchorBoneIndex[anchor] = boneIndex;
                _anchorBoneName[anchor] = candidate;
                break;
            }
        }

        // Never substitute a jaw/chin bone for the mouth. If this rig exposes no lip bone,
        // AnchorPosition uses the height-based mouth estimate instead. A chin bone can sit
        // visibly below the lips and was indistinguishable from a failed mouth placement.
        if (_anchorBoneIndex[0] >= 0)
        {
            _mouthAnchorSource = _anchorSecondaryBoneIndex[0] >= 0
                ? $"Lip pair {_anchorBoneName[0]} + {_anchorSecondaryBoneName[0]} (P{_anchorPartialSkeleton[0]}/B{_anchorBoneIndex[0]} and P{_anchorSecondaryPartialSkeleton[0]}/B{_anchorSecondaryBoneIndex[0]})"
                : $"Single lip bone {_anchorBoneName[0]} (P{_anchorPartialSkeleton[0]}/B{_anchorBoneIndex[0]})";
        }
        else
        {
            _mouthAnchorSource = "No matching lip bones found; using the height-based mouth estimate (no jaw/chin fallback).";
        }

        int resolved = 0;
        var details = new StringBuilder(256);
        for (int anchor = 0; anchor < 5; anchor++)
        {
            if (_anchorBoneIndex[anchor] < 0)
            {
                details.Append(AnchorNames[anchor]).Append(anchor == 0
                    ? "=height estimate (no lip bone found); "
                    : "=height estimate; ");
                continue;
            }
            resolved++;
            details.Append(AnchorNames[anchor]).Append('=').Append(_anchorBoneName[anchor])
                .Append(" (P").Append(_anchorPartialSkeleton[anchor]).Append("/B")
                .Append(_anchorBoneIndex[anchor]).Append(')');
            if (_anchorSecondaryBoneIndex[anchor] >= 0)
            {
                details.Append(" + ").Append(_anchorSecondaryBoneName[anchor])
                    .Append(" (P").Append(_anchorSecondaryPartialSkeleton[anchor]).Append("/B")
                    .Append(_anchorSecondaryBoneIndex[anchor]).Append(')');
            }
            if (anchor == 0 && _anchorPartialSkeleton[0] > 0)
            {
                var facePartial = &skeleton->PartialSkeletons[_anchorPartialSkeleton[0]];
                details.Append(" [P").Append(_anchorPartialSkeleton[0])
                    .Append(" attached to P0: face bone ").Append(facePartial->ConnectedBoneIndex)
                    .Append(" -> body bone ").Append(facePartial->ConnectedParentBoneIndex).Append(']');
            }
            details.Append("; ");
        }

        _skeletonStatus = $"Live skeleton: {resolved}/5 anchors mapped across {partialCount} partial skeletons ({validPoses} partials have pose slot 0). {details}";
    }

    private static bool TryFindSkeletonBone(Skeleton* skeleton, int partialCount, string candidate, out int partialIndex, out int boneIndex)
    {
        partialIndex = -1;
        boneIndex = -1;
        if (skeleton == null || skeleton->PartialSkeletons == null) return false;

        for (int partialPass = 0; partialPass < partialCount; partialPass++)
        {
            int currentPartial = partialPass == 0 ? 0 : partialPass;
            var partial = &skeleton->PartialSkeletons[currentPartial];
            HavokPose* pose = partial->GetHavokPose(0);
            if (pose == null || pose->Skeleton == null) continue;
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

    // A character's face is normally a separate partial skeleton (commonly P1) attached to
    // the body skeleton (P0). AccessBoneModelSpace returns coordinates in that partial's own
    // model space, so convert through its ConnectedBoneIndex/ConnectedParentBoneIndex pair
    // before applying the character draw object's world transform.
    private static Matrix4x4 BoneTransformToMatrix(FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf* transform)
    {
        var translation = new Vector3(transform->Translation.X, transform->Translation.Y, transform->Translation.Z);
        var rotation = new Quaternion(transform->Rotation.X, transform->Rotation.Y, transform->Rotation.Z, transform->Rotation.W);
        var scale = new Vector3(transform->Scale.X, transform->Scale.Y, transform->Scale.Z);
        Matrix4x4 matrix = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation);
        matrix.Translation = translation;
        return matrix;
    }

    // Resolve a native attach-table slot back to the owning partial-skeleton bone.
    private static bool TryFindAttachBoneIndex(
        Skeleton* skeleton, int partialIndex, int boneIndex, out int attachBoneIndex)
    {
        attachBoneIndex = -1;
        if (skeleton == null || skeleton->AttachBoneMasks == null || skeleton->AttachBones == null)
            return false;

        int count = Math.Min((int)skeleton->AttachBoneCount, 2048);
        for (int i = 0; i < count; i++)
        {
            var mask = skeleton->AttachBoneMasks[i];
            if (mask.PartialSkeletonIdx != partialIndex || mask.BoneIdx != boneIndex) continue;
            attachBoneIndex = i;
            return true;
        }
        return false;
    }

    private static bool TryGetNativeAttachWorldMatrix(
        CharacterBase* characterBase, Skeleton* skeleton, int partialIndex, int boneIndex,
        out Matrix4x4 worldMatrix, out int attachBoneIndex)
    {
        worldMatrix = Matrix4x4.Identity;
        attachBoneIndex = -1;
        if (characterBase == null || !TryFindAttachBoneIndex(skeleton, partialIndex, boneIndex, out attachBoneIndex))
            return false;

        // The index passed to GetAttachBoneWorldTransform is the native attach-table slot,
        // not the raw Havok bone index. TryFindAttachBoneIndex resolves that mapping.
        if (!characterBase->HasAttachBone(attachBoneIndex))
            return false;

        NativeMatrix4x4 nativeMatrix = default;
        NativeMatrix4x4* result = characterBase->GetAttachBoneWorldTransform(&nativeMatrix, attachBoneIndex);
        if (result == null) return false;
        worldMatrix = (Matrix4x4)(*result);
        return IsFinite(worldMatrix);
    }

    // The face partial's lip bones are in face-model space. First ask DrawObject for the
    // native world transform of the face partial's own connected bone. This is preferable
    // to rebuilding the partial-skeleton hierarchy ourselves. If that face bone is not
    // exposed in the native attach table, use the parent body attachment as a fallback.
    private bool TryGetNativeAttachedMouthWorld(
        CharacterBase* characterBase, Skeleton* skeleton, out Vector3 worldPosition)
    {
        worldPosition = default;
        _mouthAttachWorldValid = false;
        if (characterBase == null || skeleton == null || skeleton->PartialSkeletons == null)
        {
            _mouthAttachmentStatus = "Native mouth attachment unavailable: character skeleton is missing.";
            return false;
        }

        int faceIndex = _anchorPartialSkeleton[0];
        int leftBone = _anchorBoneIndex[0];
        int rightBone = _anchorSecondaryBoneIndex[0];
        if (faceIndex <= 0 || leftBone < 0 || rightBone < 0 || faceIndex >= skeleton->PartialSkeletonCount)
        {
            _mouthAttachmentStatus = "Native mouth attachment requires a paired lower-lip mapping on a face partial skeleton.";
            return false;
        }

        var facePartial = &skeleton->PartialSkeletons[faceIndex];
        int faceAttachBone = facePartial->ConnectedBoneIndex;
        int bodyAttachBone = facePartial->ConnectedParentBoneIndex;
        HavokPose* facePose = facePartial->GetHavokPose(0);
        if (facePose == null || facePose->Skeleton == null
            || faceAttachBone < 0 || faceAttachBone >= facePose->Skeleton->Bones.Length
            || leftBone >= facePose->Skeleton->Bones.Length || rightBone >= facePose->Skeleton->Bones.Length)
        {
            _mouthAttachmentStatus = "Native mouth attachment unavailable: face pose slot 0 or connection bones are invalid.";
            return false;
        }

        var faceAttachTransform = facePose->AccessBoneModelSpace(faceAttachBone, HavokPose.PropagateOrNot.Propagate);
        var leftTransform = facePose->AccessBoneModelSpace(leftBone, HavokPose.PropagateOrNot.Propagate);
        var rightTransform = facePose->AccessBoneModelSpace(rightBone, HavokPose.PropagateOrNot.Propagate);
        if (faceAttachTransform == null || leftTransform == null || rightTransform == null)
        {
            _mouthAttachmentStatus = "Native mouth attachment unavailable: face model-space transforms are null.";
            return false;
        }

        Matrix4x4 faceAttachModel = BoneTransformToMatrix(faceAttachTransform);
        if (!Matrix4x4.Invert(faceAttachModel, out Matrix4x4 faceModelToAttach))
        {
            _mouthAttachmentStatus = "Native mouth attachment unavailable: face attachment transform is singular.";
            return false;
        }

        Vector3 leftFaceModel = new(leftTransform->Translation.X, leftTransform->Translation.Y, leftTransform->Translation.Z);
        Vector3 rightFaceModel = new(rightTransform->Translation.X, rightTransform->Translation.Y, rightTransform->Translation.Z);
        Vector3 leftAttachLocal = Vector3.Transform(leftFaceModel, faceModelToAttach);
        Vector3 rightAttachLocal = Vector3.Transform(rightFaceModel, faceModelToAttach);
        Vector3 mouthAttachLocal = (leftAttachLocal + rightAttachLocal) * 0.5f;

        Matrix4x4 attachWorld;
        int nativeAttachSlot;
        string attachSource;
        if (TryGetNativeAttachWorldMatrix(characterBase, skeleton, faceIndex, faceAttachBone,
                out attachWorld, out nativeAttachSlot))
        {
            attachSource = $"native face attachment P{faceIndex}/B{faceAttachBone}, slot {nativeAttachSlot}";
        }
        else if (TryGetNativeAttachWorldMatrix(characterBase, skeleton, 0, bodyAttachBone,
                     out attachWorld, out nativeAttachSlot))
        {
            attachSource = $"native parent attachment P0/B{bodyAttachBone}, slot {nativeAttachSlot}";
        }
        else
        {
            _mouthAttachmentStatus = $"Native mouth attachment unavailable: neither face P{faceIndex}/B{faceAttachBone} "
                + $"nor parent P0/B{bodyAttachBone} resolved to a valid native attach-table entry.";
            return false;
        }

        worldPosition = Vector3.Transform(mouthAttachLocal, attachWorld);
        if (!IsFinite(worldPosition))
        {
            _mouthAttachmentStatus = "Native mouth attachment produced a non-finite world position.";
            return false;
        }

        _mouthAttachWorld = new Vector3(attachWorld.M41, attachWorld.M42, attachWorld.M43);
        _mouthAttachWorldValid = IsFinite(_mouthAttachWorld);
        _mouthAttachmentStatus = $"Using {attachSource}; face connection P{faceIndex}/B{faceAttachBone} -> "
            + $"P0/B{bodyAttachBone}. Lower-lip offset in face-attach space: "
            + $"{mouthAttachLocal.X:F3}, {mouthAttachLocal.Y:F3}, {mouthAttachLocal.Z:F3}.";
        return true;
    }

    private static bool IsFinite(Matrix4x4 value) =>
        float.IsFinite(value.M11) && float.IsFinite(value.M12) && float.IsFinite(value.M13) && float.IsFinite(value.M14)
        && float.IsFinite(value.M21) && float.IsFinite(value.M22) && float.IsFinite(value.M23) && float.IsFinite(value.M24)
        && float.IsFinite(value.M31) && float.IsFinite(value.M32) && float.IsFinite(value.M33) && float.IsFinite(value.M34)
        && float.IsFinite(value.M41) && float.IsFinite(value.M42) && float.IsFinite(value.M43) && float.IsFinite(value.M44);

    private static bool TryGetPrimaryModelBonePosition(
        Skeleton* skeleton, int partialIndex, int boneIndex, out Vector3 modelPosition)
    {
        modelPosition = default;
        if (skeleton == null || skeleton->PartialSkeletons == null
            || partialIndex < 0 || partialIndex >= skeleton->PartialSkeletonCount) return false;

        var partial = &skeleton->PartialSkeletons[partialIndex];
        HavokPose* pose = partial->GetHavokPose(0);
        if (pose == null || pose->Skeleton == null || boneIndex < 0 || boneIndex >= pose->Skeleton->Bones.Length) return false;

        var targetTransform = pose->AccessBoneModelSpace(boneIndex, HavokPose.PropagateOrNot.Propagate);
        if (targetTransform == null) return false;

        Vector3 partialModelPosition = new(targetTransform->Translation.X, targetTransform->Translation.Y, targetTransform->Translation.Z);
        if (!IsFinite(partialModelPosition)) return false;

        // P0 is the character's primary/body model space and needs no partial-skeleton bridge.
        if (partialIndex == 0)
        {
            modelPosition = partialModelPosition;
            return true;
        }

        short childConnectionBone = partial->ConnectedBoneIndex;
        short parentConnectionBone = partial->ConnectedParentBoneIndex;
        if (childConnectionBone < 0 || parentConnectionBone < 0) return false;

        HavokPose* parentPose = skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (parentPose == null || parentPose->Skeleton == null
            || childConnectionBone >= pose->Skeleton->Bones.Length
            || parentConnectionBone >= parentPose->Skeleton->Bones.Length) return false;

        var childConnectionTransform = pose->AccessBoneModelSpace(childConnectionBone, HavokPose.PropagateOrNot.Propagate);
        var parentConnectionTransform = parentPose->AccessBoneModelSpace(parentConnectionBone, HavokPose.PropagateOrNot.Propagate);
        if (childConnectionTransform == null || parentConnectionTransform == null) return false;

        Matrix4x4 childConnection = BoneTransformToMatrix(childConnectionTransform);
        Matrix4x4 parentConnection = BoneTransformToMatrix(parentConnectionTransform);
        if (!Matrix4x4.Invert(childConnection, out Matrix4x4 inverseChildConnection)) return false;

        // Row-vector convention: child-model -> child attach bone -> body attach bone -> body model.
        Matrix4x4 childToBody = inverseChildConnection * parentConnection;
        modelPosition = Vector3.Transform(partialModelPosition, childToBody);
        return IsFinite(modelPosition);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private void TryPopulateSkeletonAnchors(GameObject* obj, ref PlayerState state)
    {
        if (obj == null || obj->DrawObject == null)
        {
            _skeletonStatus = "Local character draw object is unavailable; using approximate anchors.";
            return;
        }

        CharacterBase* characterBase = (CharacterBase*)obj->DrawObject;
        EnsureAnchorBoneMap(characterBase);
        Skeleton* skeleton = characterBase->Skeleton;
        if (skeleton == null || (nint)skeleton != _anchorSkeleton) return;

        Matrix4x4 rotation = Matrix4x4.CreateFromQuaternion(characterBase->Rotation);
        Vector3 rootPosition = characterBase->Position;
        Vector3 rootScale = characterBase->Scale;
        if (!IsFinite(rootPosition) || !IsFinite(rootScale)) return;

        // Mouth now uses the native DrawObject attach transform. The previous manual face/body pose-slot probe placed every candidate away from the mouth.
        if (_anchorBoneIndex[0] >= 0)
        {
            if (TryGetNativeAttachedMouthWorld(characterBase, skeleton, out Vector3 nativeMouthWorld))
            {
                _lastMouthAnchor = nativeMouthWorld;
                _hasLastMouthAnchor = true;
                _mouthAnchorSource = $"Native face attachment + lower-lip offset ({_anchorBoneName[0]} + {_anchorSecondaryBoneName[0]})";
                state.MouthAnchor = nativeMouthWorld;
                state.SkeletonAnchorMask |= 1;
            }
            else
            {
                _hasLastMouthAnchor = false;
                _mouthAnchorSource = "Native face attachment unresolved; using body-relative height estimate. " + _mouthAttachmentStatus;
            }
        }
        else
        {
            _hasLastMouthAnchor = false;
        }

        for (int anchor = 1; anchor < 5; anchor++)
        {
            int partialIndex = _anchorPartialSkeleton[anchor];
            int boneIndex = _anchorBoneIndex[anchor];
            if (partialIndex < 0 || boneIndex < 0) continue;
            if (!TryGetPrimaryModelBonePosition(skeleton, partialIndex, boneIndex, out Vector3 modelPosition))
                continue;

            Vector3 worldPosition = rootPosition + Vector3.Transform(modelPosition * rootScale, rotation);
            if (!IsFinite(worldPosition)) continue;
            switch (anchor)
            {
                case 1: state.ChestAnchor = worldPosition; break;
                case 2: state.LeftHandAnchor = worldPosition; break;
                case 3: state.RightHandAnchor = worldPosition; break;
                case 4: state.HemAnchor = worldPosition; break;
            }
            state.SkeletonAnchorMask |= 1 << anchor;
        }
    }

    private bool TrySpawn(int anchor, Kind kind, in PlayerState player)
    {
        if (_raysThisFrame + 2 > MaxRaysPerFrame) return false;
        int slot = -1;
        for (int i = 0; i < MaxDrops; i++) if (!_drops[i].Alive) { slot = i; break; }
        if (slot < 0) return false;

        Vector3 start = AnchorPosition(anchor, player);
        Vector3 velocity = player.Velocity * _inheritVelocity + new Vector3(RandSigned() * _jitter, -Rand() * 0.4f, RandSigned() * _jitter);

        // landing prediction: ray 1 under the start gives a plane; the path is intersected with it analytically,
        // ray 2 samples the ground under that predicted landing, and the path is intersected with that plane (exact on planar slopes)
        _raysThisFrame++;
        _raysTotal++;
        if (!CollisionProbe.TrySampleGroundPoint(start, 0.15f, 12f, 1, out Vector3 hit0, out Vector3 normal0)) return false;
        if (normal0.Y < 0.5f) normal0 = Vector3.UnitY;
        normal0 = Vector3.Normalize(normal0);
        float t1 = PlaneTime(start, velocity, hit0, normal0);
        if (t1 < 0f) t1 = FallTime(start.Y, velocity.Y, hit0.Y);
        Vector3 column = new(start.X + velocity.X * t1, start.Y + velocity.Y * t1 - 0.5f * Gravity * t1 * t1, start.Z + velocity.Z * t1);
        Vector3 hit = hit0, normal = normal0;
        _raysThisFrame++;
        _raysTotal++;
        if (CollisionProbe.TrySampleGroundPoint(column, 1.2f, 4f, 1, out Vector3 hit1, out Vector3 normal1))
        {
            if (normal1.Y < 0.5f) normal1 = Vector3.UnitY;
            hit = hit1;
            normal = Vector3.Normalize(normal1);
        }
        float duration = PlaneTime(start, velocity, hit, normal);
        if (duration < 0f) duration = FallTime(start.Y, velocity.Y, hit.Y);
        if (!float.IsFinite(duration) || duration > 3f) return false;
        float landX = start.X + velocity.X * duration, landZ = start.Z + velocity.Z * duration;
        Vector3 landPoint = new(landX, PlaneHeight(hit, normal, landX, landZ), landZ);

        _drops[slot] = new Drop
        {
            Alive = true,
            Kind = kind,
            P0 = start,
            V0 = velocity,
            T0 = _clock,
            Duration = duration,
            Radius = _dropRadius * (0.8f + 0.4f * Rand()),
            Volume = 0f,
            LandPoint = landPoint,
            LandNormal = normal,
        };
        float r = _drops[slot].Radius;
        _drops[slot].Volume = 4f / 3f * MathF.PI * r * r * r;
        return true;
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
        int count = drop.Kind switch { Kind.Water => 4, Kind.Blood => 3, _ => 1 };
        for (int n = 0; n < count; n++)
        {
            int slot = -1;
            for (int i = 0; i < MaxSplash; i++) if (!_splashes[i].Alive) { slot = i; break; }
            if (slot < 0) return;
            float speed = 0.4f + Rand() * 0.8f;
            _splashes[slot] = new Splash
            {
                Alive = true,
                Kind = drop.Kind,
                P0 = drop.LandPoint + drop.LandNormal * 0.01f,
                V0 = new Vector3(RandSigned() * speed, 0.8f + Rand() * 0.8f, RandSigned() * speed),
                T0 = _clock,
                Life = 0.35f,
                Radius = drop.Radius * 0.4f,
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

    private static float Viscosity(Kind kind) => kind switch { Kind.Water => 0.16f, Kind.Blood => 0.09f, _ => 0.04f };
    private static float MinThickness(Kind kind) => kind switch { Kind.Water => 0.0010f, Kind.Blood => 0.0018f, _ => 0.0030f };
    private static float Evaporation(Kind kind) => kind switch { Kind.Water => 0.00008f, Kind.Blood => 0.00002f, _ => 0.00001f };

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

            if (p.Kind == Kind.Blood || p.Kind == Kind.Slime)
                p.Wet = MathF.Max(0f, p.Wet - dt / MathF.Max(1f, _crustSeconds * (p.Kind == Kind.Slime ? 2f : 1f)));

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
                        if (_showAnchors) DrawAnchors(dl, depthControlVp, viewportPos, viewportSize);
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
            if (_showAnchors) DrawAnchors(dl, vp, viewportPos, viewportSize);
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
            case Kind.Blood: r = 0.55f; g = 0.03f; b = 0.04f; a = 0.95f; break;
            case Kind.Water: r = 0.70f; g = 0.85f; b = 1.00f; a = 0.75f; break;
            default: r = 0.55f; g = 0.85f; b = 0.25f; a = 0.90f; break;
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

    private void DrawDropsAndSplashes(ImDrawListPtr dl, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize,
        Vector3 light, LiquidLabDepthRenderer? depthRenderer)
    {
        _ = light;
        for (int i = 0; i < MaxSplash; i++)
        {
            ref Splash s = ref _splashes[i];
            if (!s.Alive) continue;
            float t = _clock - s.T0;
            Vector3 pos = BallisticPosition(s.P0, s.V0, t);
            Vector2 screen;
            float deviceDepth = 0f;
            bool projected = depthRenderer != null
                ? TryProjectDepthPoint(pos, vp, viewportPos, viewportSize, out screen, out deviceDepth)
                : CollisionProbe.TryProjectWorldPoint(pos, vp, viewportPos, viewportSize, out screen);
            if (!projected) continue;
            KindColor(s.Kind, out float r, out float g, out float b, out float a);
            float fade = 1f - t / s.Life;
            float px = PixelRadius(pos, s.Radius, vp, viewportPos, viewportSize, screen);
            uint color = Pack(r, g, b, a * fade);
            if (depthRenderer != null)
                AddDepthCircle(depthRenderer, screen - viewportPos, deviceDepth, px, color);
            else
                dl.AddCircleFilled(screen, px, color, 8);
        }

        for (int i = 0; i < MaxDrops; i++)
        {
            ref Drop d = ref _drops[i];
            if (!d.Alive) continue;
            float t = _clock - d.T0;
            Vector3 pos = BallisticPosition(d.P0, d.V0, t);
            Vector2 screen;
            float deviceDepth = 0f;
            bool projected = depthRenderer != null
                ? TryProjectDepthPoint(pos, vp, viewportPos, viewportSize, out screen, out deviceDepth)
                : CollisionProbe.TryProjectWorldPoint(pos, vp, viewportPos, viewportSize, out screen);
            if (!projected) continue;
            KindColor(d.Kind, out float r, out float g, out float b, out float a);
            float px = PixelRadius(pos, d.Radius, vp, viewportPos, viewportSize, screen);
            Vector3 earlier = BallisticPosition(d.P0, d.V0, MathF.Max(0f, t - 0.035f));
            if (depthRenderer != null)
            {
                if (TryProjectDepthPoint(earlier, vp, viewportPos, viewportSize, out Vector2 trail, out float trailDepth))
                    AddDepthLine(depthRenderer, trail - viewportPos, trailDepth, screen - viewportPos, deviceDepth,
                        MathF.Max(1f, px * 1.4f), Pack(r, g, b, a * 0.45f));
                AddDepthCircle(depthRenderer, screen - viewportPos, deviceDepth, px, Pack(r, g, b, a));
                AddDepthCircle(depthRenderer, screen - viewportPos + new Vector2(-px * 0.3f, -px * 0.3f), deviceDepth,
                    MathF.Max(0.8f, px * 0.3f), Pack(1f, 1f, 1f, 0.75f));
            }
            else
            {
                if (CollisionProbe.TryProjectWorldPoint(earlier, vp, viewportPos, viewportSize, out Vector2 trail))
                    dl.AddLine(trail, screen, Pack(r, g, b, a * 0.45f), MathF.Max(1f, px * 1.4f));
                dl.AddCircleFilled(screen, px, Pack(r, g, b, a), 10);
                dl.AddCircleFilled(screen + new Vector2(-px * 0.3f, -px * 0.3f), MathF.Max(0.8f, px * 0.3f), Pack(1f, 1f, 1f, 0.75f), 6);
            }
        }
    }

    private void DrawAnchors(ImDrawListPtr dl, in Matrix4x4 vp, Vector2 viewportPos, Vector2 viewportSize)
    {
        if (!_hasFramePlayerState) return;
        PlayerState state = _framePlayerState;
        for (int a = 0; a < 5; a++)
        {
            if (!CollisionProbe.TryProjectWorldPoint(AnchorPosition(a, state), vp, viewportPos, viewportSize, out Vector2 screen, out _)) continue;
            uint col = _anchorOn[a] ? Pack(1f, 1f, 0.3f, 0.95f) : Pack(0.7f, 0.7f, 0.7f, 0.5f);
            dl.AddCircle(screen, 5f, col, 12, 1.5f);
            dl.AddText(screen + new Vector2(7f, -7f), col, AnchorNames[a]);
        }

        if (_showMouthAttachmentDiagnostics && _mouthAttachWorldValid
            && CollisionProbe.TryProjectWorldPoint(_mouthAttachWorld, vp, viewportPos, viewportSize, out Vector2 parentScreen, out _))
        {
            uint parentColor = Pack(0.2f, 0.85f, 1f, 0.95f);
            dl.AddCircle(parentScreen, 4.5f, parentColor, 12, 1.7f);
            dl.AddText(parentScreen + new Vector2(6f, -8f), parentColor, "Face attach");
        }
    }


    // ------------------------------------------------------------------ UI

    private static string KindName(Kind k) => k switch { Kind.Blood => "Blood", Kind.Water => "Water", _ => "Slime" };

    public void Draw()
    {
        ImGui.TextDisabled("Character drips land on BGCollision ground and form persistent world-space pools.");
        ImGui.Checkbox("Overlay on##liq", ref _enabled);
        ImGui.SameLine();
        ImGui.TextDisabled(_status);

        ImGui.Separator();
        if (ImGui.Button($"Mode: {(_mode == Mode.Manual ? "Manual" : "Auto from statuses")}##liqmode")) _mode = _mode == Mode.Manual ? Mode.AutoStatus : Mode.Manual;
        ImGui.SameLine();
        if (_mode == Mode.Manual)
        {
            if (ImGui.Button($"Kind: {KindName(_manualKind)}##liqkind")) _manualKind = (Kind)(((int)_manualKind + 1) % 3);
            ImGui.SameLine();
            ImGui.Checkbox("Dripping##liqdrip", ref _manualDripping);
        }
        else
        {
            EnsureStatusSets();
            ImGui.TextDisabled("Bleeding → blood · Dropsy → water · stacks increase drip rate.");
            if (_statusSetInfo.StartsWith("Status sheet read failed", StringComparison.Ordinal))
                ImGui.TextColored(new Vector4(.95f, .75f, .30f, 1f), _statusSetInfo);
        }
        ImGui.Text($"Now: {(_activeDripping ? "dripping " + KindName(_activeKind) : "idle")}");

        if (ImGui.Button("Burst of 20")) _pendingBurst += 20;
        ImGui.SameLine();
        if (ImGui.Button("Clear pools (fade)")) EvictAllPools(false);
        ImGui.SameLine();
        if (ImGui.Button("Clear instantly")) { EvictAllPools(true); for (int i = 0; i < MaxDrops; i++) _drops[i].Alive = false; for (int i = 0; i < MaxSplash; i++) _splashes[i].Alive = false; }

        if (ImGui.CollapsingHeader("Anchors on the character##liqanch", ImGuiTreeNodeFlags.DefaultOpen))
        {
            for (int a = 0; a < 5; a++)
            {
                ImGui.Checkbox(AnchorNames[a] + "##liqa" + a.ToString(CultureInfo.InvariantCulture), ref _anchorOn[a]);
                ImGui.SameLine();
                ImGui.SliderFloat("drips/s##liqr" + a.ToString(CultureInfo.InvariantCulture), ref _anchorRate[a], 0.2f, 12f, "%.1f");
            }
            ImGui.Checkbox("Show anchor markers##liqshow", ref _showAnchors);
            if (ImGui.Button("Rescan character skeleton##liqskel")) ResetAnchorBoneMap();
            ImGui.TextDisabled("Yellow = active source · gray = disabled.");
            ImGui.TextWrapped(_skeletonStatus);
            ImGui.TextWrapped("Mouth source: " + _mouthAnchorSource);
            ImGui.TextDisabled(_hasLastMouthAnchor
                ? $"Live mouth anchor world position: {_lastMouthAnchor.X:F3}, {_lastMouthAnchor.Y:F3}, {_lastMouthAnchor.Z:F3}"
                : "Mouth is currently using its height-based estimate; no live lip-bone position was accepted.");
            ImGui.TextDisabled("Mouth uses its native attachment transform; other anchors use live poses or height-based estimates.");
            if (ImGui.CollapsingHeader("Mouth attachment diagnostics##liqmouthprobe"))
            {
                ImGui.Checkbox("Show native attachment marker##liqmouthprobe", ref _showMouthAttachmentDiagnostics);
                ImGui.TextWrapped(_mouthAttachmentStatus);
                if (_mouthAttachWorldValid)
                    ImGui.TextDisabled($"Native attachment world position: {_mouthAttachWorld.X:F3}, {_mouthAttachWorld.Y:F3}, {_mouthAttachWorld.Z:F3}");
                ImGui.TextDisabled("The cyan marker is the native world-space attachment transform used for the face partial. Mouth is the live lower-lip offset transformed through that matrix; the resolver tries the face connection first, then its body parent.");
            }
        }

        if (ImGui.CollapsingHeader("Drops and pools##liqphys", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.SliderFloat("Drop radius (yalms)##liqdr", ref _dropRadius, 0.012f, 0.06f, "%.3f");
            ImGui.SliderFloat("Inherit your velocity##liqinh", ref _inheritVelocity, 0f, 1.5f, "%.2f");
            ImGui.SliderFloat("Random spread##liqjit", ref _jitter, 0f, 1f, "%.2f");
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
            ImGui.Text($"drops {_dropsAlive}, splashes {_splashAlive}, pools {_poolsAlive}/{MaxPools}, vertices drawn {_vertsDrawn}");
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
            ImGui.BulletText("Anchors: chest, hands, mouth; report race and mount/emote state if misplaced.");
            ImGui.BulletText("Drops: straight while still, trailing while moving, landing on the visible floor.");
            ImGui.BulletText("Pools: spread, dry, stay world-anchored, and clear on zone change.");
            ImGui.BulletText("Check camera movement, lighting, slopes/stairs, water, and housing.");
            ImGui.BulletText("Test Auto with Bleeding/Dropsy and note CPU time and raycasts/s.");
        }
    }

    private string BuildReport(double present, double error)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("Character Drips report, FPSBooster 0.3.0.103");
        sb.AppendLine($"mode={_mode} kind={_manualKind} activeKind={_activeKind} dripping={_activeDripping} status='{_status}'");
        sb.Append("anchors=");
        for (int a = 0; a < 5; a++) sb.Append(AnchorNames[a]).Append(_anchorOn[a] ? "(on " + _anchorRate[a].ToString("F1", CultureInfo.InvariantCulture) + "/s) " : "(off) ");
        sb.AppendLine();
        sb.AppendLine($"dropRadius={_dropRadius:F3} inherit={_inheritVelocity:F2} spread={_jitter:F2} dryMul={_dryMultiplier:F2} crust={_crustSeconds:F0}s");
        sb.AppendLine($"skeletonAnchors='{_skeletonStatus}'");
        string mouthX = _hasLastMouthAnchor ? _lastMouthAnchor.X.ToString("F3", CultureInfo.InvariantCulture) : "estimate";
        string mouthY = _hasLastMouthAnchor ? _lastMouthAnchor.Y.ToString("F3", CultureInfo.InvariantCulture) : "estimate";
        string mouthZ = _hasLastMouthAnchor ? _lastMouthAnchor.Z.ToString("F3", CultureInfo.InvariantCulture) : "estimate";
        sb.AppendLine($"mouthAnchorSource='{_mouthAnchorSource}' mouthWorld=({mouthX},{mouthY},{mouthZ})");
        sb.AppendLine($"mouthAttachmentStatus='{_mouthAttachmentStatus}' nativeAttachWorld="
            + (_mouthAttachWorldValid
                ? $"({_mouthAttachWorld.X.ToString("F3", CultureInfo.InvariantCulture)},{_mouthAttachWorld.Y.ToString("F3", CultureInfo.InvariantCulture)},{_mouthAttachWorld.Z.ToString("F3", CultureInfo.InvariantCulture)})"
                : "unavailable"));
        sb.AppendLine($"matrix=Live depthOcclusion={_depthOcclusionEnabled} depth2x2={_conservativeDepthSample} depth='{_depthStatus}' light='{_lightStatus}' gloss={_gloss:F2} shininess={_shininess:F0} relief={_relief:F1}");
        sb.AppendLine($"gpuPuddles={_gpuPuddles} (shader failed={_depthRenderer.PuddleShaderFailed}: {_depthRenderer.PuddleStatus}) rimPos={_puddleEdge:F2} rimSoft={_puddleSoft:F2} showRejects={_showDepthRejects}");
        sb.AppendLine($"drops={_dropsAlive} splashes={_splashAlive} pools={_poolsAlive} vertices={_vertsDrawn} updateMs={_updateMs:F3} drawMs={_drawMs:F3} spawnRays/s={_raysPerSecond:F0}");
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
