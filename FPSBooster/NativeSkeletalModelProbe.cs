using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using Lumina.Excel.Sheets;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;

namespace FPSBooster;

/// <summary>
/// Research-only proof of concept for rendering a skinned 16-bone model through FFXIV's native
/// character renderer. A non-networked BattleCharacter clone receives a temporary Penumbra
/// collection, then its Havok model-space bone transforms are updated each framework tick.
///
/// This intentionally starts with a deterministic animated curve rather than a full rope solver.
/// The goal is to validate model loading, skeleton discovery, transform space, and draw lifecycle
/// before adding physics or porting the technique into RealDebuffs.
/// </summary>
public sealed unsafe class NativeSkeletalModelProbe : IDisposable
{
    private const uint LeashModel = 8146;
    private const int BoneCount = 16;
    private const int TemporaryModPriority = 99;

    private const string GameRoot = "chara/monster/m8146/";
    private const string BodyRoot = GameRoot + "obj/body/b0001/";
    private const string ModelGamePath = BodyRoot + "model/m8146b0001.mdl";
    private const string MaterialGamePath = BodyRoot + "material/v0001/mt_m8146b0001_a.mtrl";
    private const string SkeletonGamePath = GameRoot + "skeleton/s0001/skl_m8146b0001.sklb";
    private const string TextureRoot = BodyRoot + "texture/";

    private sealed record AssetFile(string ResourceName, string GamePath, string FileName, long ExpectedLength, string ExpectedSha256);

    private static readonly AssetFile[] AssetFiles =
    [
        new("FPSBooster.NativeSkeletalModelAssets.m8146b0001.mdl", ModelGamePath, "m8146b0001.mdl", 414340, "B03FC859DF944181F129F0E2C70C66EF69FFB0529CC0FFE3F146EBF741414364"),
        new("FPSBooster.NativeSkeletalModelAssets.mt_m8146b0001_a.mtrl", MaterialGamePath, "mt_m8146b0001_a.mtrl", 2528, "2BCE49E3AC95F30B044D7FB66293AB01F124D73912546EF03EFEDE4D11E1D079"),
        new("FPSBooster.NativeSkeletalModelAssets.skl_m8146b0001.sklb", SkeletonGamePath, "skl_m8146b0001.sklb", 4753, "CE181238D0EB9C1E4F76CA0FA4FA807CB037C7474BFF0F22260BBAAEC89C4C80"),
        new("FPSBooster.NativeSkeletalModelAssets.v01_m8146b0001_id.tex", TextureRoot + "v01_m8146b0001_id.tex", "v01_m8146b0001_id.tex", 4176, "FD5068470152225CCF93D42B0FE7EE934F12F2B801B97C552D7EF550ED00BD4D"),
        new("FPSBooster.NativeSkeletalModelAssets.v01_m8146b0001_m.tex", TextureRoot + "v01_m8146b0001_m.tex", "v01_m8146b0001_m.tex", 5540, "85BE509BE1DF454FE4E3541C0831B51C312013C06E396DAF913061D12FE97773"),
        new("FPSBooster.NativeSkeletalModelAssets.v01_m8146b0001_n.tex", TextureRoot + "v01_m8146b0001_n.tex", "v01_m8146b0001_n.tex", 5540, "DD61AE0FE26E3238E05D1EF7F1768E64EEE08EE0843E65D84C7D984F9E55C6A9"),
    ];

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IObjectTable _objectTable;
    private readonly IDataManager _dataManager;
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly CreateTemporaryCollection _createTemporaryCollection;
    private readonly DeleteTemporaryCollection _deleteTemporaryCollection;
    private readonly AssignTemporaryCollection _assignTemporaryCollection;
    private readonly AddTemporaryMod _addTemporaryMod;
    private readonly RemoveTemporaryMod _removeTemporaryMod;

    private readonly Vector3[] _restPositions = new Vector3[BoneCount];
    private readonly Quaternion[] _restRotations = new Quaternion[BoneCount];
    private readonly Vector3[] _restScales = new Vector3[BoneCount];
    private readonly int[] _boneIndices = new int[BoneCount];

    private ushort? _actorObjectIndex;
    private nint _actorAddress;
    private nint _skeletonAddress;
    private nint _poseSkeletonAddress;
    private HavokPose* _pose;
    private int _posePartial = -1;
    private int _poseSlot = -1;
    private uint _modelCharaRowId;
    private Guid _temporaryCollectionId;
    private string _temporaryModTag = string.Empty;
    private bool _temporaryCollectionCreated;
    private bool _temporaryModAdded;
    private int _actorStage;
    private bool _restPoseCaptured;
    private int _lookRetries;
    private DateTime _stageEnteredUtc;
    private Vector3 _restAxis = Vector3.UnitZ;
    private Vector3 _sideAxis = Vector3.UnitX;
    private float _restLength = 1f;
    private float _elapsed;
    private DateTime _lastUpdateUtc;
    private int _skeletonRetryTicks;
    private bool _disposed;

    private bool _animate = true;
    private float _waveAmplitude = 0.22f;
    private float _sag = 0.32f;
    private float _waveSpeed = 1.2f;
    private float _thickness = 1f;
    private float _actorForwardOffset = 1.8f;
    private string? _copyStatus;
    private string _cutsceneParentStatus = "Not attempted";

    public string Status { get; private set; } = "Not initialized. Prepare the local model assets, then spawn the test actor.";
    public string Diagnostics { get; private set; } = "No native model test has run.";
    public bool IsSpawned => _actorObjectIndex.HasValue;
    public bool HasResolvedSkeleton => _pose != null && _restPoseCaptured;

    /// <summary>When set, this decides the actor's placement and the bones' shape instead of the built-in test curve.</summary>
    public INativeBoneDriver? Driver { get; set; }

    /// <summary>Increments each time a rest pose is captured from the live skeleton.</summary>
    public int RestPoseVersion { get; private set; }

    /// <summary>Copies the captured rest pose (model space). False until the skeleton has resolved and the rest pose was captured.</summary>
    public bool TryGetRestPose(Span<Vector3> positions, Span<Quaternion> rotations, Span<Vector3> scales)
    {
        if (!HasResolvedSkeleton || positions.Length < BoneCount || rotations.Length < BoneCount || scales.Length < BoneCount)
            return false;
        _restPositions.CopyTo(positions);
        _restRotations.CopyTo(rotations);
        _restScales.CopyTo(scales);
        return true;
    }

    /// <summary>Queues the same spawn the Native Models tab's button does.</summary>
    public void RequestSpawn() => InvokeOnFrameworkThread(Spawn);

    /// <summary>Queues the same removal the Native Models tab's button does.</summary>
    public void RequestRemove() => InvokeOnFrameworkThread(() => RemoveActor());

    public NativeSkeletalModelProbe(
        IDalamudPluginInterface pluginInterface,
        IObjectTable objectTable,
        IDataManager dataManager,
        IFramework framework,
        IPluginLog log)
    {
        _pluginInterface = pluginInterface;
        _objectTable = objectTable;
        _dataManager = dataManager;
        _framework = framework;
        _log = log;
        _createTemporaryCollection = new CreateTemporaryCollection(pluginInterface);
        _deleteTemporaryCollection = new DeleteTemporaryCollection(pluginInterface);
        _assignTemporaryCollection = new AssignTemporaryCollection(pluginInterface);
        _addTemporaryMod = new AddTemporaryMod(pluginInterface);
        _removeTemporaryMod = new RemoveTemporaryMod(pluginInterface);
        _framework.Update += OnFrameworkUpdate;
    }

    public void Draw()
    {
        ImGui.TextDisabled("Experimental native model renderer. This creates a local-only character render object and drives its 16-bone leash skeleton.");
        ImGui.Separator();

        if (!IsSpawned)
        {
            if (ImGui.Button("Prepare assets + spawn native model", new Vector2(250f, 0f)))
                InvokeOnFrameworkThread(Spawn);
            ImGui.SameLine();
            if (ImGui.Button("Prepare assets only"))
                InvokeOnFrameworkThread(() =>
                {
                    if (PrepareAssets(out string directory))
                        Status = "Embedded research assets copied to " + directory;
                });
            if (_temporaryCollectionCreated || _temporaryModAdded)
            {
                if (ImGui.Button("Retry Penumbra cleanup"))
                    InvokeOnFrameworkThread(CleanupPenumbra);
            }
        }
        else
        {
            if (ImGui.Button("Remove native model", new Vector2(180f, 0f)))
                InvokeOnFrameworkThread(() => RemoveActor());
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(.45f, .85f, .45f, 1f), "Native test actor spawned");

            if (_actorStage >= 2 && !_restPoseCaptured)
                ImGui.TextWrapped("If the skeleton does not appear, copy diagnostics and remove/recreate the test actor. This probe intentionally does not request Penumbra redraws because redraws can race the native render path.");
        }

        ImGui.Separator();
        ImGui.Text("Model deformation");
        if (Driver != null)
            ImGui.TextColored(new Vector4(.95f, .8f, .4f, 1f), "Pose driver attached (Tentacle Lab): the curve controls below are ignored until it is switched off.");
        ImGui.Checkbox("Animate curve", ref _animate);
        ImGui.SliderFloat("Wave amplitude", ref _waveAmplitude, 0f, 0.75f, "%.2f yalms");
        ImGui.SliderFloat("Sag", ref _sag, 0f, 1.25f, "%.2f yalms");
        ImGui.SliderFloat("Wave speed", ref _waveSpeed, 0f, 4f, "%.2f");
        ImGui.SliderFloat("Tube thickness", ref _thickness, 0.25f, 2.5f, "%.2fx");
        ImGui.SliderFloat("Offset in front of player", ref _actorForwardOffset, 0.5f, 4f, "%.2f yalms");

        ImGui.Separator();
        ImGui.TextDisabled(Status);
        if (!string.IsNullOrWhiteSpace(_copyStatus))
            ImGui.TextDisabled(_copyStatus);
        if (ImGui.Button("Copy native model diagnostics"))
        {
            ImGui.SetClipboardText(BuildDiagnostics());
            _copyStatus = "Diagnostics copied.";
        }

        if (ImGui.TreeNode("Implementation notes"))
        {
            ImGui.BulletText("Uses the ModelChara row matching Type=3, Model=8146, Base=1, Variant=1.");
            ImGui.BulletText("The probe requests removal of Penumbra's cutscene-parent link before setting the clone world transform.");
            ImGui.BulletText("A per-object Penumbra temporary collection is assigned on one update; model look is applied and drawing enabled on the next.");
            ImGui.BulletText("Copied player customization, equipment, and weapon model data are cleared before loading the monster model.");
            ImGui.BulletText("Only j_leash_00 through j_leash_15 on the test clone are written. No source-player bones are modified.");
            ImGui.BulletText("Current motion is deterministic curve deformation, not Grabby & Slappy's full rope physics solver.");
            ImGui.BulletText("Penumbra redraw is intentionally not exposed: a redraw can race the native render path, so remove/recreate the test actor if the skeleton does not load.");
            ImGui.BulletText("This test model/asset set is for local research only; asset redistribution rights are not established.");
            ImGui.TreePop();
        }
    }

    public string BuildDiagnostics()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("FPSBooster Native Skeletal Model Probe");
        sb.AppendLine("Status: " + Status);
        sb.AppendLine($"Spawned: {IsSpawned}, actorObjectIndex={_actorObjectIndex?.ToString() ?? "none"}, actorAddress=0x{_actorAddress:X}");
        sb.AppendLine($"ModelChara row={_modelCharaRowId} (monster model=8146, base=1, variant=1)");
        sb.AppendLine($"Temporary collection={_temporaryCollectionId}, created={_temporaryCollectionCreated}, modAdded={_temporaryModAdded}, tag='{_temporaryModTag}'");
        sb.AppendLine($"Actor stage={_actorStage}, stageEntered={_stageEnteredUtc:O}, lookRetries={_lookRetries}");
        sb.AppendLine("Cutscene-parent IPC: " + _cutsceneParentStatus);
        sb.AppendLine($"Skeleton=0x{_skeletonAddress:X}, partial={_posePartial}, poseSlot={_poseSlot}, poseResolved={_pose != null}");
        sb.AppendLine($"Rest captured={_restPoseCaptured}, axis={_restAxis}, side={_sideAxis}, length={_restLength:F4}");
        sb.AppendLine($"Pose driver: {(Driver == null ? "none (built-in test curve)" : Driver.GetType().Name)}, restPoseVersion={RestPoseVersion}");
        sb.AppendLine($"Curve: animate={_animate}, amplitude={_waveAmplitude:F3}, sag={_sag:F3}, speed={_waveSpeed:F3}, thickness={_thickness:F3}, forwardOffset={_actorForwardOffset:F3}");
        sb.AppendLine("Bone indices:");
        for (int i = 0; i < BoneCount; i++)
            sb.AppendLine($"  j_leash_{i:00}: {_boneIndices[i]}");
        sb.AppendLine("Assets:");
        string assetDirectory = GetAssetDirectory();
        foreach (var asset in AssetFiles)
            sb.AppendLine($"  {asset.GamePath} => {Path.Combine(assetDirectory, asset.FileName)} ({File.Exists(Path.Combine(assetDirectory, asset.FileName))})");
        sb.AppendLine("Last update: " + (_lastUpdateUtc == DateTime.MinValue ? "none" : _lastUpdateUtc.ToString("O")));
        return sb.ToString();
    }

    private void Spawn()
    {
        if (_disposed || _actorObjectIndex.HasValue)
            return;

        var player = _objectTable.LocalPlayer;
        if (player == null || player.Address == 0)
        {
            Status = "The local player is unavailable. Enter the world before spawning the native model.";
            return;
        }

        if (!TryGetModelCharaRowId(out _modelCharaRowId))
        {
            Status = "Could not find the ModelChara row for Type=3, Model=8146, Base=1, Variant=1.";
            return;
        }

        if (!PrepareAssets(out string assetDirectory))
            return;

        if (!PreparePenumbra(assetDirectory))
            return;

        try
        {
            ClientObjectManager* manager = ClientObjectManager.Instance();
            if (manager == null)
            {
                Status = "ClientObjectManager is unavailable.";
                CleanupPenumbra();
                return;
            }

            uint newIndex = manager->CreateBattleCharacter(uint.MaxValue, 0);
            if (newIndex == uint.MaxValue || newIndex > ushort.MaxValue)
            {
                Status = "No free native character object slot is available.";
                CleanupPenumbra();
                return;
            }

            ushort objectIndex = (ushort)newIndex;
            _actorObjectIndex = objectIndex;
            GameCharacter* clone = (GameCharacter*)manager->GetObjectByIndex(objectIndex);
            if (clone == null)
            {
                manager->DeleteObjectByIndex(objectIndex, 0);
                _actorObjectIndex = null;
                Status = "CreateBattleCharacter returned an index, but GetObjectByIndex returned null.";
                CleanupPenumbra();
                return;
            }

            // Record the native identity immediately. If any later initialization step throws,
            // cleanup can verify the same pointer still occupies this object-table slot.
            _actorAddress = (nint)clone;

            var source = (GameCharacter*)player.Address;
            clone->CharacterSetup.CopyFromCharacter(source, CharacterSetupContainer.CopyFlags.Position);
            // Match the reference's initial model-look assignment before unparenting, but keep
            // drawing disabled until the temporary collection is assigned and the look is applied again.
            ApplyModelLook(clone);
            clone->TargetableStatus = 0;

            // Grabby & Slappy explicitly removes Penumbra's temporary cutscene-parent relationship
            // after copying the local player's setup. Without this, the clone can inherit/follow
            // the source character's parent instead of behaving as an independent world object.
            TryDetachPenumbraCutsceneParent(clone->ObjectIndex);

            clone->SetPosition(player.Position.X, player.Position.Y, player.Position.Z);
            clone->SetRotation(player.Rotation);

            _actorStage = 0;
            _stageEnteredUtc = DateTime.UtcNow;
            _lookRetries = 0;
            _skeletonAddress = 0;
            _pose = null;
            _restPoseCaptured = false;
            Array.Fill(_boneIndices, -1);
            _lastUpdateUtc = DateTime.MinValue;
            Status = $"Native object {objectIndex} created. Penumbra collection assignment is queued for the next framework update...";
            _log.Information("FPSBooster: native skeletal model object {ObjectIndex} created; model row {ModelRowId}; Penumbra collection {CollectionId}.", objectIndex, _modelCharaRowId, _temporaryCollectionId);
        }
        catch (Exception ex)
        {
            string failure = "Native model spawn failed: " + ex.Message;
            _log.Error(ex, "FPSBooster: native skeletal model spawn failed.");
            RemoveActor(failure);
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (_disposed || !_actorObjectIndex.HasValue)
            return;

        DateTime now = DateTime.UtcNow;
        float dt = _lastUpdateUtc == DateTime.MinValue
            ? 1f / 60f
            : Math.Clamp((float)(now - _lastUpdateUtc).TotalSeconds, 1f / 240f, 1f / 20f);
        _lastUpdateUtc = now;

        try
        {
            var player = _objectTable.LocalPlayer;
            if (player == null || player.Address == 0)
            {
                RemoveActor("Local player became unavailable; the native test actor was removed.");
                return;
            }

            ClientObjectManager* manager = ClientObjectManager.Instance();
            if (manager == null)
                return;

            GameCharacter* actor = (GameCharacter*)manager->GetObjectByIndex(_actorObjectIndex.Value);
            if (actor == null)
            {
                _actorObjectIndex = null;
                _actorAddress = 0;
                ResetPoseState();
                Status = "Native actor disappeared from ClientObjectManager. Spawn again to retry.";
                CleanupPenumbra();
                return;
            }

            // Do not adopt whatever might have been recycled into our old object-table slot.
            // The original clone address is an identity guard; if it no longer matches, leave
            // the new object untouched and tear down only this probe's Penumbra resources.
            if (_actorAddress != 0 && (nint)actor != _actorAddress)
            {
                _actorObjectIndex = null;
                _actorAddress = 0;
                ResetPoseState();
                Status = "The native object slot was recycled before the test actor was removed; the replacement object was left untouched.";
                CleanupPenumbra();
                return;
            }

            _actorAddress = (nint)actor;

            // Stage 0: assign the isolated temporary collection. Do not set ModelCharaId in the
            // same update; Grabby & Slappy deliberately separates these operations by a tick.
            if (_actorStage == 0)
            {
                PenumbraApiEc assignmentResult = _assignTemporaryCollection.Invoke(
                    _temporaryCollectionId,
                    actor->ObjectIndex,
                    forceAssignment: true);
                if (assignmentResult is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged))
                {
                    RemoveActor($"Penumbra.AssignTemporaryCollection returned {assignmentResult}. The actor was removed.");
                    return;
                }

                _actorStage = 1;
                _stageEnteredUtc = now;
                Status = "Temporary collection assigned. Applying the custom model on the next framework update...";
                return;
            }

            // Stage 1: apply a clean monster model look and enable native drawing.
            if (_actorStage == 1)
            {
                ApplyModelLook(actor);
                actor->EnableDraw();
                _actorStage = 2;
                _stageEnteredUtc = now;
                Status = "Custom ModelChara look applied and drawing enabled. Waiting for CharacterBase/skeleton...";
                return;
            }

            // The game can overwrite a requested model during its first setup pass. Retry the
            // model look a bounded number of times, matching the reference plugin's guard.
            if (actor->ModelContainer.ModelCharaId != _modelCharaRowId)
            {
                actor->DisableDraw();
                if (++_lookRetries > 5)
                {
                    RemoveActor($"The game did not retain ModelChara row {_modelCharaRowId} after five retries. The test actor was removed.");
                    return;
                }

                ApplyModelLook(actor);
                actor->EnableDraw();
                _stageEnteredUtc = now;
                Status = $"ModelChara was overwritten by the game; reapplying look ({_lookRetries}/5)...";
                return;
            }

            Vector3 playerPosition = player.Position;
            float playerRotation = player.Rotation;
            Vector3 forward = Vector3.Transform(Vector3.UnitZ,
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, playerRotation));
            Vector3 actorPosition = playerPosition + forward * _actorForwardOffset;
            float actorYaw = playerRotation;
            if (Driver != null && Driver.TryGetPlacement(out Vector3 drivenPosition, out float drivenYaw)
                && IsFinite(drivenPosition) && float.IsFinite(drivenYaw))
            {
                actorPosition = drivenPosition;
                actorYaw = drivenYaw;
            }

            actor->SetPosition(actorPosition.X, actorPosition.Y, actorPosition.Z);
            actor->SetRotation(actorYaw);

            UpdateModelPose(actor, dt);
        }
        catch (Exception ex)
        {
            Status = "Native model update failed: " + ex.Message;
            _log.Warning(ex, "FPSBooster: native skeletal model update failed.");
        }
    }

    private void ApplyModelLook(GameCharacter* actor)
    {
        if (actor == null)
            return;

        actor->DisableDraw();
        actor->ModelContainer.ModelCharaId = checked((int)_modelCharaRowId);
        actor->ModelContainer.ModelSkeletonId = 0;

        // This model is a monster, not a customized player. Clear the copied appearance data
        // exactly as the reference plugin does before asking the game to build its CharacterBase.
        actor->DrawData.CustomizeData = default;
        Span<FFXIVClientStructs.FFXIV.Client.Game.Character.EquipmentModelId> equipment = actor->DrawData.EquipmentModelIds;
        equipment.Clear();
        Span<FFXIVClientStructs.FFXIV.Client.Game.Character.DrawObjectData> weapons = actor->DrawData.WeaponData;
        for (int i = 0; i < Math.Min(2, weapons.Length); i++)
            weapons[i].ModelId = default;
    }

    private void UpdateModelPose(GameCharacter* actor, float dt)
    {
        if (actor == null || actor->DrawObject == null)
        {
            Status = "Waiting for the native model draw object to load...";
            return;
        }

        CharacterBase* characterBase = (CharacterBase*)actor->DrawObject;
        Skeleton* skeleton = characterBase->Skeleton;
        if (skeleton == null)
        {
            Status = "CharacterBase is loaded, but its skeleton is not ready yet.";
            return;
        }

        if ((nint)skeleton != _skeletonAddress)
        {
            ResetPoseState();
            _skeletonAddress = (nint)skeleton;
            Status = "New model skeleton detected; resolving j_leash_00 through j_leash_15...";
        }

        if (_pose == null && (++_skeletonRetryTicks % 15 == 1))
            TryResolveBonePose(skeleton);

        if (_pose == null)
            return;

        // Reacquire the Havok pose from the current partial skeleton every update. The reference
        // plugin calls MinionPose from its per-frame leash update; do not assume a cached pose
        // wrapper remains current even while the outer Skeleton pointer is unchanged.
        if (skeleton->PartialSkeletons == null || _posePartial < 0
            || _posePartial >= (int)skeleton->PartialSkeletonCount || _poseSlot < 0 || _poseSlot > 3)
        {
            ResetPoseState();
            Status = "The selected partial skeleton or pose slot is no longer valid; resolving again.";
            return;
        }

        var selectedPartial = &skeleton->PartialSkeletons[_posePartial];
        HavokPose* currentPose = selectedPartial->GetHavokPose(_poseSlot);
        if (currentPose == null || currentPose->Skeleton == null
            || (nint)currentPose->Skeleton != _poseSkeletonAddress)
        {
            _pose = null;
            _poseSkeletonAddress = 0;
            _restPoseCaptured = false;
            Array.Fill(_boneIndices, -1);
            Status = "The Havok pose/skeleton changed; resolving leash bones again.";
            TryResolveBonePose(skeleton);
            return;
        }

        _pose = currentPose;
        if (!_restPoseCaptured && !CaptureRestPose())
            return;

        _elapsed += dt;
        if (Driver != null)
            ApplyDrivenPose(dt);
        else
            ApplyCurvePose();
        Status = $"Native model active · 16/16 bones resolved · partial {_posePartial}, pose slot {_poseSlot} · rest length {_restLength:F2} yalms.";
    }

    private bool TryResolveBonePose(Skeleton* skeleton)
    {
        if (skeleton == null || skeleton->PartialSkeletons == null)
            return false;

        int partialCount = Math.Min((int)skeleton->PartialSkeletonCount, 32);
        for (int partialIndex = 0; partialIndex < partialCount; partialIndex++)
        {
            var partial = &skeleton->PartialSkeletons[partialIndex];
            for (int slot = 0; slot < 4; slot++)
            {
                HavokPose* candidate = partial->GetHavokPose(slot);
                if (candidate == null || candidate->Skeleton == null
                    || candidate->Skeleton->Bones.Data == null || candidate->Skeleton->Bones.Length < BoneCount)
                    continue;

                var indices = new int[BoneCount];
                Array.Fill(indices, -1);
                int boneCount = Math.Min(candidate->Skeleton->Bones.Length, 2048);
                for (int boneIndex = 0; boneIndex < boneCount; boneIndex++)
                {
                    string? name;
                    try
                    {
                        name = candidate->Skeleton->Bones[boneIndex].Name.String;
                    }
                    catch
                    {
                        continue;
                    }
                    if (string.IsNullOrEmpty(name))
                        continue;
                    for (int target = 0; target < BoneCount; target++)
                    {
                        if (indices[target] < 0 && string.Equals(name, $"j_leash_{target:00}", StringComparison.OrdinalIgnoreCase))
                            indices[target] = boneIndex;
                    }
                }

                bool allFound = true;
                for (int i = 0; i < BoneCount; i++)
                    allFound &= indices[i] >= 0;

                if (!allFound)
                    continue;

                Array.Copy(indices, _boneIndices, BoneCount);
                _pose = candidate;
                _poseSkeletonAddress = (nint)candidate->Skeleton;
                _posePartial = partialIndex;
                _poseSlot = slot;
                Status = $"Resolved all 16 leash bones in partial skeleton {partialIndex}, pose slot {slot}. Capturing the model's rest pose...";
                _log.Information("FPSBooster: resolved native test skeleton bones in partial {PartialIndex}, pose slot {PoseSlot}.", partialIndex, slot);
                return true;
            }
        }

        Status = $"Model skeleton loaded, but no single partial/pose slot contains all 16 j_leash bones (scanned {partialCount} partial skeletons, slots 0–3).";
        return false;
    }

    private bool CaptureRestPose()
    {
        if (_pose == null)
            return false;

        for (int i = 0; i < BoneCount; i++)
        {
            var transform = _pose->AccessBoneModelSpace(_boneIndices[i], HavokPose.PropagateOrNot.DontPropagate);
            if (transform == null)
            {
                Status = $"AccessBoneModelSpace returned null for leash bone {i:00}.";
                return false;
            }

            _restPositions[i] = new Vector3(transform->Translation.X, transform->Translation.Y, transform->Translation.Z);
            Quaternion rotation = new(transform->Rotation.X, transform->Rotation.Y, transform->Rotation.Z, transform->Rotation.W);
            float rotationLengthSquared = rotation.LengthSquared();
            _restRotations[i] = float.IsFinite(rotationLengthSquared) && rotationLengthSquared > 1e-8f
                ? Quaternion.Normalize(rotation)
                : Quaternion.Identity;
            _restScales[i] = new Vector3(transform->Scale.X, transform->Scale.Y, transform->Scale.Z);
            if (!IsFinite(_restPositions[i]) || !IsFinite(_restScales[i]))
            {
                Status = $"Leash bone {i:00} has a non-finite rest transform.";
                return false;
            }
        }

        Vector3 axis = _restPositions[BoneCount - 1] - _restPositions[0];
        _restLength = axis.Length();
        if (!float.IsFinite(_restLength) || _restLength < 0.001f)
        {
            Status = "The leash rest-pose endpoints are coincident or invalid; cannot derive the model's bone axis.";
            return false;
        }

        _restAxis = axis / _restLength;
        Vector3 side = Vector3.Cross(_restAxis, Vector3.UnitY);
        if (side.LengthSquared() < 0.0001f)
            side = Vector3.Cross(_restAxis, Vector3.UnitX);
        if (side.LengthSquared() < 0.0001f)
            side = Vector3.UnitZ;
        _sideAxis = Vector3.Normalize(side);
        _restPoseCaptured = true;
        RestPoseVersion++;
        Diagnostics = BuildDiagnostics();
        return true;
    }

    private void ApplyCurvePose()
    {
        if (_pose == null || !_restPoseCaptured)
            return;

        Span<Vector3> points = stackalloc Vector3[BoneCount];
        Span<Quaternion> rotations = stackalloc Quaternion[BoneCount];
        for (int i = 0; i < BoneCount; i++)
        {
            float t = i / (float)(BoneCount - 1);
            Vector3 straight = Vector3.Lerp(_restPositions[0], _restPositions[BoneCount - 1], t);
            float envelope = MathF.Sin(MathF.PI * t);
            float wave = _animate ? MathF.Sin(t * MathF.PI * 2f + _elapsed * _waveSpeed) * _waveAmplitude * envelope : 0f;
            float sag = _sag * 4f * t * (1f - t);
            points[i] = straight + _sideAxis * wave - Vector3.UnitY * sag;
        }

        for (int i = 0; i < BoneCount; i++)
        {
            Vector3 tangent;
            if (i == 0) tangent = points[1] - points[0];
            else if (i == BoneCount - 1) tangent = points[i] - points[i - 1];
            else tangent = points[i + 1] - points[i - 1];

            if (tangent.LengthSquared() < 1e-8f)
                tangent = _restAxis;
            tangent = Vector3.Normalize(tangent);
            Quaternion delta = FromToRotation(_restAxis, tangent);
            rotations[i] = Quaternion.Normalize(delta * _restRotations[i]);
        }

        // The test curve scales the first two local axes by the thickness slider, exactly as before this method was split.
        Span<Vector3> scales = stackalloc Vector3[BoneCount];
        for (int i = 0; i < BoneCount; i++)
            scales[i] = new Vector3(_restScales[i].X * _thickness, _restScales[i].Y * _thickness, _restScales[i].Z);

        WriteBones(points, rotations, scales);
    }

    /// <summary>Asks the attached driver for the 16 bone transforms and writes them; a non-finite answer is dropped, never written.</summary>
    private void ApplyDrivenPose(float dt)
    {
        var driver = Driver;
        if (driver == null || _pose == null || !_restPoseCaptured)
            return;

        Span<Vector3> points = stackalloc Vector3[BoneCount];
        Span<Quaternion> rotations = stackalloc Quaternion[BoneCount];
        Span<Vector3> scales = stackalloc Vector3[BoneCount];
        if (!driver.Solve(dt, _restPositions, _restRotations, _restScales, points, rotations, scales))
            return;

        for (int i = 0; i < BoneCount; i++)
        {
            float rotationLengthSquared = rotations[i].LengthSquared();
            if (!IsFinite(points[i]) || !IsFinite(scales[i])
                || !float.IsFinite(rotationLengthSquared) || rotationLengthSquared < 0.5f || rotationLengthSquared > 2f)
                return;
        }

        WriteBones(points, rotations, scales);
    }

    /// <summary>Writes model-space transforms to the 16 leash bones, without propagating to children (every bone is written).</summary>
    private void WriteBones(ReadOnlySpan<Vector3> points, ReadOnlySpan<Quaternion> rotations, ReadOnlySpan<Vector3> scales)
    {
        if (_pose == null || !_restPoseCaptured)
            return;

        for (int i = 0; i < BoneCount; i++)
        {
            var transform = _pose->AccessBoneModelSpace(_boneIndices[i], HavokPose.PropagateOrNot.DontPropagate);
            if (transform == null)
                continue;

            transform->Translation.X = points[i].X;
            transform->Translation.Y = points[i].Y;
            transform->Translation.Z = points[i].Z;
            transform->Translation.W = 1f;
            transform->Rotation.X = rotations[i].X;
            transform->Rotation.Y = rotations[i].Y;
            transform->Rotation.Z = rotations[i].Z;
            transform->Rotation.W = rotations[i].W;
            transform->Scale.X = scales[i].X;
            transform->Scale.Y = scales[i].Y;
            transform->Scale.Z = scales[i].Z;
            transform->Scale.W = 1f;
        }
    }

    private static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.9999f)
            return Quaternion.Identity;
        if (dot < -0.9999f)
        {
            Vector3 axis = Vector3.Cross(from, Vector3.UnitX);
            if (axis.LengthSquared() < 0.0001f)
                axis = Vector3.Cross(from, Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }

        Vector3 cross = Vector3.Cross(from, to);
        float s = MathF.Sqrt((1f + dot) * 2f);
        float inverse = 1f / s;
        return Quaternion.Normalize(new Quaternion(cross.X * inverse, cross.Y * inverse, cross.Z * inverse, s * 0.5f));
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private bool PrepareAssets(out string directory)
    {
        directory = GetAssetDirectory();
        try
        {
            Directory.CreateDirectory(directory);
            Assembly assembly = Assembly.GetExecutingAssembly();
            foreach (var asset in AssetFiles)
            {
                string path = Path.Combine(directory, asset.FileName);
                if (File.Exists(path) && FileMatchesExpected(asset, path))
                    continue;

                using Stream? source = assembly.GetManifestResourceStream(asset.ResourceName);
                if (source == null)
                {
                    Status = $"Embedded native-model asset '{asset.ResourceName}' is missing from the assembly.";
                    return false;
                }

                using var buffer = new MemoryStream();
                source.CopyTo(buffer);
                byte[] bytes = buffer.ToArray();
                string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
                if (bytes.LongLength != asset.ExpectedLength || !string.Equals(sha256, asset.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    Status = $"Embedded asset '{asset.FileName}' failed integrity validation (length={bytes.LongLength}, SHA-256={sha256}).";
                    return false;
                }

                File.WriteAllBytes(path, bytes);
            }

            Status = $"Prepared {AssetFiles.Length} native model assets in {directory}.";
            return true;
        }
        catch (Exception ex)
        {
            Status = "Could not prepare native model assets: " + ex.Message;
            _log.Warning(ex, "FPSBooster: native model asset preparation failed.");
            return false;
        }
    }


    private static bool FileMatchesExpected(AssetFile asset, string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != asset.ExpectedLength)
                return false;

            using FileStream stream = File.OpenRead(path);
            string actualHash = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(actualHash, asset.ExpectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private bool PreparePenumbra(string assetDirectory)
    {
        try
        {
            if (!_temporaryCollectionCreated)
            {
                // The generated IPC wrapper returns the new GUID through its out parameter;
                // don't assume the wrapper itself returns a success bool.
                _createTemporaryCollection.Invoke("FPSBooster", "Native Skeletal Model POC", out Guid collectionId);
                if (collectionId == Guid.Empty)
                {
                    Status = "Penumbra could not create an isolated temporary collection.";
                    return false;
                }
                _temporaryCollectionId = collectionId;
                _temporaryCollectionCreated = true;
            }

            if (_temporaryModAdded)
                return true;

            var mappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var asset in AssetFiles)
                mappings[asset.GamePath] = Path.Combine(assetDirectory, asset.FileName);

            _temporaryModTag = "FPSBooster.NativeSkeletalModel." + Guid.NewGuid().ToString("N");
            PenumbraApiEc result = _addTemporaryMod.Invoke(
                _temporaryModTag,
                _temporaryCollectionId,
                mappings,
                string.Empty,
                TemporaryModPriority);

            if (result != PenumbraApiEc.Success)
            {
                Status = "Penumbra.AddTemporaryMod returned " + result + ".";
                _temporaryModTag = string.Empty;
                CleanupPenumbra();
                return false;
            }

            _temporaryModAdded = true;
            Status = $"Penumbra temporary mod prepared with {mappings.Count} model/material/skeleton/texture mappings.";
            return true;
        }
        catch (Exception ex)
        {
            Status = "Penumbra setup failed: " + ex.Message;
            _log.Warning(ex, "FPSBooster: Penumbra native-model setup failed.");
            CleanupPenumbra();
            return false;
        }
    }

    private void TryDetachPenumbraCutsceneParent(int objectIndex)
    {
        // The reference DLL uses Dalamud's generic IPC subscriber rather than a Penumbra.Api
        // wrapper for this API. It tries the versioned key first and the legacy key second.
        foreach (string ipcName in new[] { "Penumbra.SetCutsceneParentIndex.V5", "Penumbra.SetCutsceneParentIndex" })
        {
            try
            {
                ICallGateSubscriber<int, int, int> subscriber = _pluginInterface.GetIpcSubscriber<int, int, int>(ipcName);
                int result = subscriber.InvokeFunc(objectIndex, -1);
                _cutsceneParentStatus = $"{ipcName}: result={result}";
                Status = $"Penumbra cutscene-parent IPC invoked (result {result}); inspect the clone position if it still follows another object.";
                return;
            }
            catch (Exception ex)
            {
                _log.Debug("FPSBooster: IPC {IpcName} was unavailable while detaching the native model: {Message}", ipcName, ex.Message);
            }
        }

        _cutsceneParentStatus = "No supported Penumbra.SetCutsceneParentIndex IPC was available.";
        Status = "Created clone, but Penumbra's cutscene-parent IPC was unavailable. The model may still work; inspect its position if it follows another actor.";
        _log.Warning("FPSBooster: could not clear the native model's Penumbra cutscene-parent link.");
    }

    private bool TryGetModelCharaRowId(out uint rowId)
    {
        rowId = 0;
        try
        {
            foreach (var row in _dataManager.GetExcelSheet<ModelChara>())
            {
                // Match the exact row-selection rule recovered from GrabbySlappy 0.1.375.
                if (Convert.ToInt32(row.Type) != 3
                    || Convert.ToUInt32(row.Model) != LeashModel
                    || Convert.ToInt32(row.Base) != 1
                    || Convert.ToInt32(row.Variant) != 1)
                    continue;
                rowId = row.RowId;
                return rowId != 0;
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: could not resolve the native test ModelChara row.");
        }
        return false;
    }

    private void RemoveActor(string? statusAfterRemoval = null)
    {
        bool recycledSlot = false;
        try
        {
            if (_actorObjectIndex.HasValue)
            {
                ClientObjectManager* manager = ClientObjectManager.Instance();
                if (manager == null)
                {
                    Status = "ClientObjectManager is unavailable; keeping the temporary Penumbra resources until actor deletion can be confirmed.";
                    return;
                }

                GameCharacter* current = (GameCharacter*)manager->GetObjectByIndex(_actorObjectIndex.Value);
                if (current != null)
                {
                    // The object table slot may have been recycled. Never delete a different
                    // character merely because it now occupies our old index.
                    if (_actorAddress != 0 && (nint)current != _actorAddress)
                    {
                        recycledSlot = true;
                        Status = "The native object slot was recycled; leaving the new object untouched and cleaning up this probe's temporary collection.";
                    }
                    else
                        manager->DeleteObjectByIndex(_actorObjectIndex.Value, 0);
                }
            }
        }
        catch (Exception ex)
        {
            Status = "Native actor deletion failed; keeping temporary Penumbra resources for safety: " + ex.Message;
            _log.Warning(ex, "FPSBooster: deleting the native model actor failed; cleanup was deferred.");
            return;
        }

        _actorObjectIndex = null;
        _actorAddress = 0;
        _actorStage = 0;
        ResetPoseState();
        Status = statusAfterRemoval
            ?? (recycledSlot
                ? "The native object slot was recycled; the new object was left untouched and the temporary collection was cleaned up."
                : "Native model actor removed.");
        CleanupPenumbra();
    }

    private void CleanupPenumbra()
    {
        if (_temporaryModAdded)
        {
            try
            {
                PenumbraApiEc result = _removeTemporaryMod.Invoke(_temporaryModTag, _temporaryCollectionId, TemporaryModPriority);
                if (result is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing)
                {
                    _temporaryModAdded = false;
                    _temporaryModTag = string.Empty;
                }
                else
                {
                    Status = $"Penumbra.RemoveTemporaryMod returned {result}; the generated test assets were retained.";
                    return;
                }
            }
            catch (Exception ex)
            {
                Status = "Could not remove the Penumbra temporary model mod: " + ex.Message;
                _log.Warning(ex, "FPSBooster: native-model temporary mod cleanup failed.");
                return;
            }
        }

        if (_temporaryCollectionCreated)
        {
            try
            {
                PenumbraApiEc deleteResult = _deleteTemporaryCollection.Invoke(_temporaryCollectionId);
                if (deleteResult is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing))
                {
                    // Keep the identifiers so a later cleanup attempt can retry instead of
                    // silently forgetting a temporary collection that Penumbra may still own.
                    Status = $"Penumbra.DeleteTemporaryCollection returned {deleteResult}; cleanup state was retained.";
                    return;
                }

                _temporaryCollectionCreated = false;
                _temporaryCollectionId = Guid.Empty;
            }
            catch (Exception ex)
            {
                // Keep the identifiers so a later cleanup attempt can retry instead of silently
                // forgetting a temporary collection that Penumbra may still own.
                _log.Warning(ex, "FPSBooster: deleting the native-model temporary collection failed; cleanup state was retained.");
            }
        }
    }

    private void ResetPoseState()
    {
        _skeletonAddress = 0;
        _poseSkeletonAddress = 0;
        _pose = null;
        _posePartial = -1;
        _poseSlot = -1;
        _skeletonRetryTicks = 0;
        _restPoseCaptured = false;
        _restLength = 1f;
        _restAxis = Vector3.UnitZ;
        _sideAxis = Vector3.UnitX;
        Array.Fill(_boneIndices, -1);
    }

    private string GetAssetDirectory()
        => Path.Combine(_pluginInterface.GetPluginConfigDirectory(), "NativeSkeletalModel");

    private void InvokeOnFrameworkThread(System.Action action)
    {
        if (_framework.IsInFrameworkUpdateThread)
            action();
        else
            _ = _framework.RunOnFrameworkThread(action);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Driver = null;
        _framework.Update -= OnFrameworkUpdate;

        // Native object-manager and Penumbra mutations belong on the framework thread. Queue one
        // cleanup operation instead of scheduling it and then racing a second off-thread delete.
        try
        {
            if (_framework.IsInFrameworkUpdateThread)
                RemoveActor();
            else
                _ = _framework.RunOnFrameworkThread(() => RemoveActor());
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: native model cleanup could not be queued during disposal.");
        }
    }
}
