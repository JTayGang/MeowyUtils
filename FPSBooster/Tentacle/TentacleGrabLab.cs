using Dalamud.Plugin;
using System.Diagnostics;
using System.Text;
using Dalamud.Plugin.Services;
using ControlStruct = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace FPSBooster;

/// Local-only procedural tentacle test. Four roots are sampled once in world space; each Verlet centerline is drawn by TentacleGpuRenderer with the camera read at draw time and depth-tested against FFXIV's reversed-Z scene depth.
public sealed unsafe class TentacleGrabLab : IDisposable
{
    const int RingCount = TentacleCrew.PrimaryCount;
    const int DriverCount = TentacleCrew.DriverCount;
    const int CenterlineNodes = GrabTentacleDriver.CenterlineNodes;

    readonly IObjectTable _objects;
    readonly IFramework _framework;
    readonly IPluginLog _log;
    readonly LiquidLab _liquid;
    readonly TentacleGpuRenderer _gpu;
    readonly TentacleMovementInputLock _movementInputLock;
    readonly TentacleVisualLimbPose _visualLimbPose;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly TentacleCrew _crew = new();
    readonly HandoffSettings _handoff = new();
    readonly GrabTentacleDriver[] _drivers;
    readonly int[] _assignedLimbTargets;
    readonly List<LivePoseBoneChoice> _boneChoices = new();
    readonly List<RuntimeLimbTarget> _limbTargets = new();
    readonly Vector3[] _limbProximal = new Vector3[RingCount], _limbDistal = new Vector3[RingCount];
    readonly bool[] _limbValid = new bool[RingCount];
    Vector3 _groundAround;
    readonly Func<Vector3, Vector3?> _groundSampler;
    readonly Action<int, int> _prepareSkin;
    readonly float[] _girthBoost = new float[DriverCount];   // a relief coils a little wider while it shares a limb with the tentacle it replaces, easing back afterwards
    ArmPose _frameArms;
    float _frameDt;
    float _rootRadius = 2.0f;
    float _activationRadius = 2.8f;
    float _releaseDistance = 5.0f;
    float _baseRadius = 0.065f;
    bool _forceWalkWhileHeld = true;
    bool _lockMovement = true;
    // Whole-body suspension (controller -> body solver -> retargeter, running in the render hook).
    bool _poseCharacter = true;
    readonly HoldConfig _holdConfig = new() { Motion = HoldMotion.Auto };
    readonly TentacleSuspensionSettings _bodySettings = new();
    readonly TentacleBodyShape _bodyShape = new();
    readonly Vector3[] _bodyJoints = new Vector3[TentacleJoints.Count];
    bool _avoidBody = true;
    float _bodyClearance = 1f;
    LegConvention _legConvention = LegConvention.Auto;
    float _skinGirth = 1f, _skinEmbed = 0.22f, _skinTurns = 1.25f, _skinStart = 0.26f, _skinEnd = 0.90f;
    readonly LimbSkinProfile _forearmProfile = LimbSkinProfile.Forearm();
    readonly LimbSkinProfile _shinProfile = LimbSkinProfile.Shin();
    // What the last update decided, formatted only when the tab or the report asks (see RestraintText).
    TentacleVisualLimbPose.HoldStatus? _lastHold;
    int _lastHeld;
    bool _lastStop, _lastSuppressed;
    bool _boneScanAttempted;
    double _lastBoneScanTime;
    bool _running;
    bool _walkOverrideActive;
    bool _walkStateBeforeOverride;
    nint _playerAddress;
    float _lastUpdate;
    string _boneStatus = "Scan the local skeleton to discover forearms and shins automatically.";
    string _status = "Stopped. Roots are captured at spawn and remain fixed in world space.";
    string _renderStatus = "Not drawn yet; the GPU renderer starts with the first frame.";
    string _lastWalkStatus = "Walk override is inactive.";
    bool _disposed;

    readonly TentaclePoseShare _share;
    readonly TailSettings _tailSettings = new();
    bool _skinContact = true, _measureSkin = true, _flatHands = true, _sharePose;
    float _rootDepth = 0.2f;

    public bool IsRunning => _running;
    public string Status => _status;

    public TentacleGrabLab(
        IObjectTable objects,
        IFramework framework,
        IPluginLog log,
        LiquidLab liquid,
        IGameInteropProvider interop,
        ISigScanner sigScanner,
        IDataManager data,
        IDalamudPluginInterface plugin)
    {
        _share = new TentaclePoseShare(plugin, log);
        _objects = objects;
        _framework = framework;
        _log = log;
        _liquid = liquid;
        _gpu = new TentacleGpuRenderer(log);
        _movementInputLock = new TentacleMovementInputLock(interop, sigScanner, log);
        _visualLimbPose = new TentacleVisualLimbPose(objects, interop, sigScanner, log, data);

        _drivers = _crew.Drivers;
        _assignedLimbTargets = _crew.AssignedLimb;
        _groundSampler = SampleGround;
        _prepareSkin = PrepareSkin;
        _framework.Update += OnFrameworkUpdate;
    }

    public void Draw()
    {
        if (!_running && (!_boneScanAttempted
            || (_limbTargets.Count == 0 && _clock.Elapsed.TotalSeconds - _lastBoneScanTime > 2.0)))
            RefreshBoneChoices();

        ImGui.TextWrapped("Four procedural 3D tentacles with fixed world-space roots. Their generated tube meshes have two raised rows of suction cups, a ribbed dorsal surface, and a tapered green body. Each mesh is projected from world coordinates and composited against FFXIV scene depth, so foreground geometry can hide it.");
        ImGui.Separator();
        DrawRenderingSettings();

        ImGui.Separator();
        ImGui.Text("Automatic forearm / shin detection");
        ImGui.BeginDisabled(_running);
        if (ImGui.Button("Scan local-player skeleton"))
            RefreshBoneChoices();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextDisabled($"{_boneChoices.Count} bones · {_limbTargets.Count}/4 eligible targets");
        ImGui.TextWrapped("Only the four first-pass grab regions are eligible: left/right forearms and left/right shins. Upper arms and thighs are intentionally excluded until a more capable skin/wrap solver is available. Each tentacle claims the nearest available eligible segment.");
        ImGui.TextDisabled("Eligible targets: " + (_limbTargets.Count == 0 ? "none yet" : string.Join(" · ", _limbTargets.ConvertAll(t => t.Definition.Label))));
        ImGui.TextDisabled("Target discovery and LivePose sampling are read-only. The optional render-only body posing below can pose the local character after animation, without changing player world position or physics.");
        ImGui.TextWrapped(_boneStatus);

        ImGui.Separator();
        ImGui.Text("Whole-body suspension (experimental)");
        ImGui.Checkbox("Pose the character: pull, lift, hang or pin it by the held limbs", ref _poseCharacter);
        ImGui.TextWrapped("Runs in a post-animation hook: an 18-segment ragdoll with joint ranges and muscles pins each held wrist or ankle to the point its tentacle is holding. Face, hair, ears and hat skeletons are carried with the head. Holds on one limb tug it; once enough limbs are gripped the player is lifted, or dragged down onto their back. This changes the local render pose only; it does not move GameObject.Position or change movement, hitbox, collision, velocity, or physics. Other plugins that edit the same skeleton pose may conflict.");
        ImGui.TextWrapped("Pose status: " + _visualLimbPose.Status);
        if (_poseCharacter)
        {
            int minSuspend = _holdConfig.MinLimbsToSuspend;
            ImGui.SliderInt("Limbs needed to lift the player##susp", ref minSuspend, 1, 4);
            _holdConfig.MinLimbsToSuspend = minSuspend;
            ImGui.Checkbox("Allow lifting / pinning##susp", ref _holdConfig.EnableSuspension);
            int style = (int)_holdConfig.Style;
            ImGui.RadioButton("Lift and hang##susp", ref style, (int)HoldStyle.Suspend);
            ImGui.SameLine();
            ImGui.RadioButton("Pull down and pin to the ground##susp", ref style, (int)HoldStyle.PinToGround);
            _holdConfig.Style = (HoldStyle)style;
            if (_holdConfig.Style == HoldStyle.PinToGround)
            {
                string[] groundChoices = ["Roll one (see variety)", "Flat", "Legs raised", "Torso raised on the arms", "Hips raised", "Kneeling", "Hands and knees"];
                int ground = (int)_holdConfig.GroundShape;
                if (ImGui.Combo("Ground pose##susp", ref ground, groundChoices, groundChoices.Length)) _holdConfig.GroundShape = (GroundShape)ground;
                ImGui.SliderFloat("Height above the floor (m)##susp", ref _holdConfig.GroundRaise, 0f, 0.12f, "%.3f");
                ImGui.SliderFloat("Hip and chest struggle on the ground##susp", ref _holdConfig.GroundStruggle, 0f, 2f, "%.2f");
                ImGui.TextDisabled("Legs raised needs both ankles held; the other raised and kneeling poses need all four limbs, and some need the arms spread. A pose that cannot be made shows as Flat. Pose variety 0 is always flat unless a pose is chosen here.");
            }
            ImGui.SliderFloat("Height of the lowest body part above the ground##susp", ref _holdConfig.LiftHeight, 0.0f, 1.6f, "%.2f yalms");
            ImGui.SliderFloat("Lift duration##susp", ref _holdConfig.LiftSeconds, 0.8f, 8f, "%.1f s");
            ImGui.SliderFloat("Grip tightening time##susp", ref _holdConfig.GripSeconds, 0.1f, 1.5f, "%.2f s");
            ImGui.SliderFloat("Pre-lift tug toward the tentacle##susp", ref _holdConfig.TugDistance, 0f, 0.8f, "%.2f yalms");
            ImGui.SliderFloat("Limb splay when several are held##susp", ref _holdConfig.Splay, 0f, 1.5f, "%.2f");
            ImGui.SliderFloat("Pose variety##susp", ref _holdConfig.PoseVariety, 0f, 1f, "%.2f");
            ImGui.TextDisabled("0 = always the same pose. Higher rolls a different one for every lift: hanging upright, tilted back onto the back, forward onto the tummy, inverted or on a side, with varied spread, facing and height. Needs three or more limbs held to tilt; with fewer, gravity decides the orientation and only the spread varies.");
            string[] armChoices = ["Auto: mostly spread, sometimes gathered", "Spread (each wrist out to its side)", "Overhead (wrists together above the head)", "Behind the back (wrists tied; needs both ankles)"];
            int arms = (int)_holdConfig.Arms;
            if (ImGui.Combo("Arms when both wrists are held##susp", ref arms, armChoices, armChoices.Length)) _holdConfig.Arms = (ArmPose)arms;
            if (_holdConfig.Arms == ArmPose.Auto)
            {
                ImGui.SliderFloat("Chance of wrists overhead##susp", ref _holdConfig.OverheadChance, 0f, 1f, "%.2f");
                ImGui.SliderFloat("Chance of wrists behind the back (all four limbs held)##susp", ref _holdConfig.BehindBackChance, 0f, 1f, "%.2f");
            }
            ImGui.TextDisabled("Behind the back ties the wrists at the small of the back, in any pose shape. Head down, the legs carry the body; otherwise the coils round the bound forearms also support the back, since bound wrists cannot take weight. It needs both wrists and both ankles; with fewer the arms stay spread.");
            string[] kindChoices = ["Roll one (see variety)", "Upright", "On the back", "On the tummy", "Inverted", "On a side"];
            int kind = _holdConfig.ForceKind is { } k ? (int)k + 1 : 0;
            if (ImGui.Combo("Pose shape (three or more limbs)##susp", ref kind, kindChoices, kindChoices.Length)) _holdConfig.ForceKind = kind == 0 ? null : (LiftArchetype)(kind - 1);
            string[] legChoices = ["Roll one (see variety)", "Apart", "Together", "Tucked (not while hung by the ankles)"];
            int legStyle = (int)_holdConfig.LegStyle;
            if (ImGui.Combo("Leg style (both ankles held)##susp", ref legStyle, legChoices, legChoices.Length)) _holdConfig.LegStyle = (LegStyle)legStyle;
            string[] motionChoices = ["Roll one (see variety)", "Still", "Sway", "Twirl", "Bounce"];
            int motion = (int)_holdConfig.Motion;
            if (ImGui.Combo("Motion while suspended##susp", ref motion, motionChoices, motionChoices.Length)) _holdConfig.Motion = (HoldMotion)motion;
            ImGui.SliderFloat("Motion strength##susp", ref _holdConfig.MotionStrength, 0f, 2f, "×%.2f");
            ImGui.SliderFloat("Move on to a new pose every##susp", ref _holdConfig.AutoRerollSeconds, 0f, 30f, _holdConfig.AutoRerollSeconds > 0f ? "%.0f s" : "off");
            ImGui.InputInt("Pose seed (0 = random every time)##susp", ref _holdConfig.PoseSeed);
            if (ImGui.Button("Roll a new pose now##susp")) _holdConfig.RerollRequest++;
            ImGui.SliderFloat("Muscle strength##susp", ref _bodySettings.Muscle, 0.2f, 2.5f, "×%.2f");
            ImGui.SliderFloat("Struggle##susp", ref _bodySettings.Struggle, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Gravity##susp", ref _bodySettings.Gravity, 1f, 20f, "%.1f");
            ImGui.SliderFloat("Torso limpness##susp", ref _bodySettings.LimpTorso, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Head limpness##susp", ref _bodySettings.LimpHead, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Arm limpness##susp", ref _bodySettings.LimpArms, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Leg limpness##susp", ref _bodySettings.LimpLegs, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Foot limpness##susp", ref _bodySettings.LimpFeet, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Swing damping (torso)##susp", ref _bodySettings.DampTorso, 0.2f, 8f, "%.1f /s");
            ImGui.SliderFloat("Swing damping (limbs)##susp", ref _bodySettings.DampLimbs, 0.2f, 8f, "%.1f /s");
            ImGui.Checkbox("Collide with the ground plane under the player##susp", ref _bodySettings.Floor);
            ImGui.SliderFloat("Shoulder girdle follows the arms##susp", ref _bodySettings.Girdle, 0f, 1.25f, "×%.2f");
            ImGui.SliderFloat("Shoulder skin helper follow##susp", ref _bodySettings.ShoulderHelper, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Knee bone share of the knee bend##susp", ref _bodySettings.KneeBoneShare, 0f, 0.7f, "%.2f");
            ImGui.TextDisabled("Girdle: the clavicles lift and roll back as an arm goes up, and draw back as it reaches behind. Helper: how far n_hkata goes from the clavicle toward the upper arm; 0.5 keeps volume in the deltoid, 1 is the old rigid behaviour.");
            ImGui.Checkbox("Tentacles go round the body##susp", ref _avoidBody);
            if (_avoidBody) ImGui.SliderFloat("Body clearance##susp", ref _bodyClearance, 0.6f, 1.6f, "×%.2f");
            ImGui.TextDisabled("Limpness: 0 = muscles hold the animated pose, 1 = nearly dead weight. Muscle strength scales every joint; Struggle adds bursts of effort against the hold.");
            DrawBodyExtras();
            int legs = (int)_legConvention;
            ImGui.Text("Leg bones");
            ImGui.RadioButton("Auto-detect##legs", ref legs, (int)LegConvention.Auto);
            ImGui.RadioButton("hip a, knee b, ankle c, toe d##legs", ref legs, (int)LegConvention.KneeIsB);
            ImGui.RadioButton("hip a, knee b, (c = calf helper) ankle d, toe e##legs", ref legs, (int)LegConvention.KneeIsBAnkleIsD);
            ImGui.RadioButton("hip a, knee c, ankle d, toe e##legs", ref legs, (int)LegConvention.KneeIsC);
            _legConvention = (LegConvention)legs;
            ImGui.TextDisabled("Auto tries each layout in turn and keeps the first whose measured thigh/shin/foot lengths look like a leg and whose bones form a real parent chain. On a Rue+ skeleton c to d measures a full shin (0.41), so c sits at the knee and d is the ankle. The report prints the choice and the lengths.");
            var hold = _visualLimbPose.GetHoldStatus();
            if (hold == null) ImGui.TextWrapped("Rig: waiting for the first render frame.");
            else if (hold.RigOk) ImGui.TextWrapped("Rig: OK · " + hold.Rig);
            else ImGui.TextWrapped("Rig: NOT RESOLVED, so the character stays in its animation pose. " + hold.Detail);
            if (hold is { RigOk: true }) ImGui.TextWrapped("Suspension: " + hold.Detail);
        }

        ImGui.Separator();
        ImGui.Text("Limb wrap");
        ImGui.SliderFloat("Limb girth##skin", ref _skinGirth, 0.5f, 2.0f, "×%.2f");
        ImGui.SliderFloat("Press into the skin##skin", ref _skinEmbed, 0f, 0.6f, "%.2f of tube radius");
        ImGui.SliderFloat("Coil turns##skin", ref _skinTurns, 0.6f, 3f, "%.2f");
        ImGui.SliderFloat("Coil starts at##skin", ref _skinStart, 0.05f, 0.6f, "%.2f along the segment");
        ImGui.SliderFloat("Coil ends at##skin", ref _skinEnd, 0.5f, 0.97f, "%.2f along the segment");
        ImGui.TextDisabled("Radii come from segment length (so any race or height fits) and taper along the forearm / bulge at the calf. The tube sits slightly inside the skin; the scene-depth composite hides the buried part, which reads as pressing into flesh. The coil follows the posed limb's own roll (the way the character faces, while the body is not being posed) and keeps its start angle and winding, so it does not spin around the limb or flip when the limb inverts. Mesh-measured profiles (parsing the worn .mdl files) are not implemented.");

        ImGui.Separator();
        ImGui.SliderFloat("World root ring radius", ref _rootRadius, 0.8f, 4.0f, "%.2f yalms");
        ImGui.SliderFloat("Reach activation radius", ref _activationRadius, 1.0f, 5.0f, "%.2f yalms");
        ImGui.SliderFloat("Release distance", ref _releaseDistance, 2.0f, 9.0f, "%.2f yalms");
        ImGui.SliderFloat("Tentacle base radius", ref _baseRadius, 0.03f, 0.14f, "%.3f yalms");
        ImGui.Checkbox("Swap far tentacles for closer ones once the player is lifted", ref _handoff.Enabled);
        if (_handoff.Enabled)
        {
            ImGui.SliderFloat("Counts as stretched beyond##handoff", ref _handoff.Distance, 0.6f, 4.0f, "%.2f yalms from the limb");
            ImGui.SliderFloat("Only after the lift reaches##handoff", ref _handoff.MinLift, 0f, 1f, "%.2f");
            ImGui.SliderFloat("New tentacle rises beside the limb by##handoff", ref _handoff.RootOffset, 0.1f, 1.0f, "%.2f yalms");
            ImGui.SliderFloat("Both hold for##handoff", ref _handoff.Overlap, 0.1f, 1.5f, "%.2f s");
            ImGui.SliderInt("Swaps at the same time##handoff", ref _handoff.MaxAtOnce, 1, 4);
            ImGui.TextDisabled($"A new tentacle grows out of the ground beside a lifted limb, wraps it while the far one still holds it, and only then does the far one let go, so the limb is never left unheld. Swaps so far: {_crew.Swaps}, gave up: {_crew.GaveUp}.");
        }
        ImGui.Checkbox("Force walk while at least one tentacle is holding", ref _forceWalkWhileHeld);
        ImGui.TextDisabled("Walking is forced while a tentacle is holding and movement is not being stopped; the previous walking state is restored when movement stops, on release, on stop, and on plugin unload.");

        ImGui.Separator();
        ImGui.Text("Movement restraint");
        int minHalt = _holdConfig.MinLimbsToHalt;
        ImGui.SliderInt("Limbs needed to stop movement##halt", ref minHalt, 1, 4);
        _holdConfig.MinLimbsToHalt = minHalt;
        ImGui.Checkbox("Suppress normal movement input once that many limbs are gripped, or the player is lifted", ref _lockMovement);
        if (_lockMovement)
        {
            ImGui.Checkbox("Also block jumping while held##lock", ref _movementInputLock.BlockJump);
            ImGui.Checkbox("Also keep the character facing the same way while held (the camera still orbits)##lock", ref _movementInputLock.BlockMouseTurn);
            ImGui.TextDisabled($"Jump hook: {(_movementInputLock.JumpBlockAvailable ? "installed" : "not installed yet")}, vetoed {_movementInputLock.VetoedJumps} · turn block: {(_movementInputLock.MouseTurnBlockAvailable ? "installed" : "not installed yet")}, blocked {_movementInputLock.BlockedTurns} turns. Hooks are installed the first time movement is stopped.");
        }
        ImGui.TextDisabled("Enabled by default. Ground input filtering zeros normal movement/turn axes only when the game's ordinary-input gates are active; flight filtering zeros its directional/vertical/turn axes. Knockbacks, server corrections, scripted displacement, teleports, and separate action inputs remain untouched. Stop Tentacle Grab for emergency release.");
        ImGui.TextWrapped("Restraint: " + RestraintText());
        ImGui.TextDisabled("Movement hook: " + _movementInputLock.Status);

        ImGui.Separator();
        bool canStart = _limbTargets.Count > 0 && CanRender;
        ImGui.BeginDisabled(_running || !canStart);
        if (ImGui.Button("Spawn four procedural depth-aware tentacles", new Vector2(300f, 0f)))
            StartTest();
        ImGui.EndDisabled();
        if (_running)
        {
            ImGui.SameLine();
            if (ImGui.Button("Stop / release all"))
                StopTest("Stopped by user; all procedural tentacles were released.");
        }

        ImGui.Separator();
        ImGui.Text("Status");
        ImGui.TextWrapped(_status);
        int holding = 0, reaching = 0;
        int active = 0;
        for (int i = 0; i < DriverCount; i++)
        {
            if (_drivers[i].IsEnabled) active++;
            if (_drivers[i].IsHolding) holding++;
            if (_drivers[i].IsReaching) reaching++;
        }
        ImGui.TextDisabled($"World meshes: {(_running ? active : 0)}/{DriverCount} · reaching: {reaching} · holding: {holding} · swaps: {_crew.Swaps}");
        ImGui.TextDisabled(_lastWalkStatus);
        for (int i = 0; i < DriverCount; i++)
            if (_drivers[i].IsEnabled)
                ImGui.TextDisabled($"{(_crew.IsRelief(i) ? "Relief" : "Tentacle")} {i + 1}: {_drivers[i].Status}");
        ImGui.TextDisabled(_gpu.Status);

        if (ImGui.Button("Copy Tentacle Grab report"))
            ImGui.SetClipboardText(BuildReport());
    }

    // Spawning needs a healthy renderer; a failed one is restarted with the Retry button in its settings.
    bool CanRender => _gpu.Error == null;

    void DrawRenderingSettings()
    {
        ImGui.Text("3D rendering");
        _gpu.DrawSettings("tgrab");
        ImGui.TextWrapped(_renderStatus);
    }

    /// Draws the strands behind the HUD; runs after the other labs' overlays.
    public void DrawOverlay()
    {
        if (_disposed || !_running)
            return;

        var viewport = ImGui.GetMainViewport();
        if (viewport.Size.X <= 1f || viewport.Size.Y <= 1f)
            return;

        _gpu.Begin();
        Span<Vector3> buried = stackalloc Vector3[CenterlineNodes + 2];
        for (int i = 0; i < DriverCount; i++)
        {
            GrabTentacleDriver driver = _drivers[i];
            if (!driver.IsEnabled)
                continue;
            TentacleMath.Bury(driver.Centerline, _rootDepth, buried);
            _gpu.AddStrand(buried, _baseRadius * driver.Presence, driver.IsHolding, driver.Phase);
        }

        _renderStatus = _gpu.TryDraw((float)_clock.Elapsed.TotalSeconds, out string status)
            ? "Active · GPU renderer · reversed-Z scene occlusion."
            : status;
    }

    /// Sets the coil of one tentacle just before it steps toward its limb.
    void PrepareSkin(int driver, int limb)
    {
        RuntimeLimbTarget target = _limbTargets[limb];
        bool shin = target.Definition.Label.Contains("shin", StringComparison.OrdinalIgnoreCase);
        bool left = target.Definition.Label.Contains("left", StringComparison.OrdinalIgnoreCase);
        (float wrapStart, float wrapEnd) = WrapWindow(shin, left, _frameArms);

        // A relief wraps just outside the coil it is taking over from, so the two never pass through each other.
        float boost = _girthBoost[driver] = Lerp(_girthBoost[driver], _crew.IsOverlapping(driver) ? 1f : 0f, 1f - Exp(-6f * _frameDt));
        _drivers[driver].SetSkin(target.Front, shin ? _shinProfile : _forearmProfile, new SkinWrapSettings
        {
            Embed = _skinEmbed, Turns = _skinTurns, StartT = wrapStart, EndT = wrapEnd, Girth = _skinGirth * (1f + 0.22f * boost),
            PhaseRate = 2.0f,
        });
    }

    /// The ground under a horizontal position near the player, or null: a relief tentacle is raised from there.
    Vector3? SampleGround(Vector3 position)
    {
        Vector3 from = new(position.X, _groundAround.Y, position.Z);
        if (!CollisionProbe.TrySampleGroundPoint(from, 3f, 9f, 1, out Vector3 ground, out _))
            return null;

        // Not a roof or a floor far below: it has to be the surface the player is standing on, give or take a step.
        return MathF.Abs(ground.Y - _groundAround.Y) <= 1.5f ? ground : null;
    }

    /// How many tentacles currently hold this limb (a swap briefly has two).
    int Holders(int limb)
    {
        int n = 0;
        for (int i = 0; i < DriverCount; i++)
            if (_drivers[i].IsHolding && _assignedLimbTargets[i] == limb)
                n++;
        return n;
    }

    /// Where along the limb a tentacle coils: with the wrists gathered the forearms are a hand's width apart, so overhead one coil takes the elbow half and the other the wrist half, and bound behind the back both keep to the elbow ends, away from where the wrists meet.
    (float Start, float End) WrapWindow(bool shin, bool left, ArmPose arms)
    {
        if (shin || arms == ArmPose.Spread)
            return (_skinStart, _skinEnd);

        float width = Min(_skinEnd - _skinStart, 0.4f);
        float start = arms == ArmPose.Overhead ? (left ? 0.08f : 0.52f) : 0.06f;
        return (start, start + width);
    }

    void RefreshBoneChoices()
    {
        if (_running)
            return;

        _boneScanAttempted = true;
        _lastBoneScanTime = _clock.Elapsed.TotalSeconds;
        _boneChoices.Clear();
        _limbTargets.Clear();
        Array.Fill(_assignedLimbTargets, -1);
        try
        {
            _boneChoices.AddRange(_liquid.GetAvailablePlayerBoneChoices());
            var namedBones = new List<TentacleLimbBone>(_boneChoices.Count);
            foreach (var choice in _boneChoices)
                namedBones.Add(new TentacleLimbBone(choice.PartialIndex, choice.BoneIndex, choice.PoseSlot, choice.Name));

            foreach (var target in TentacleLimbTargetResolver.Discover(namedBones))
                _limbTargets.Add(new RuntimeLimbTarget(target));

            _boneStatus = _limbTargets.Count > 0
                ? $"LivePose map ready. Automatically detected {_limbTargets.Count} forearm/shin targets; upper arms and thighs are excluded."
                : _boneChoices.Count > 0
                    ? "Skeleton loaded, but no recognized forearm/shin bone pairs were found. This character may use a nonstandard or heavily modified skeleton."
                    : "No live character bones are available yet; make sure the local character is fully loaded.";
        }
        catch (Exception ex)
        {
            _boneStatus = "Automatic limb scan failed: " + ex.GetBaseException().Message;
            _log.Warning(ex, "FPSBooster: Tentacle Grab Lab could not discover body-part targets.");
        }
    }

    void StartTest()
    {
        if (_disposed || _running || !CanRender)
            return;

        RefreshBoneChoices();
        if (_limbTargets.Count == 0)
        {
            _status = "Cannot spawn: no supported forearm/shin segments were discovered on the local skeleton. Copy the report for the detected bone list.";
            return;
        }

        var player = _objects.LocalPlayer;
        if (player == null || player.Address == 0)
        {
            _status = "Cannot spawn: the local player is unavailable.";
            return;
        }

        Vector3 playerPosition = player.Position;
        float playerYaw = player.Rotation;
        if (!TentaclePoseMath.IsFinite(playerPosition) || !float.IsFinite(playerYaw))
        {
            _status = "Cannot spawn: the local-player transform is invalid.";
            return;
        }

        _playerAddress = player.Address;
        _movementInputLock.SetLocked(false);
        float now = (float)_clock.Elapsed.TotalSeconds;
        _crew.Reset();
        for (int i = RingCount; i < DriverCount; i++)
            _drivers[i].Stop();
        for (int i = 0; i < RingCount; i++)
        {
            float angle = playerYaw + i * (Tau / RingCount);
            Vector3 outward = new(Sin(angle), 0f, Cos(angle));
            Vector3 root = playerPosition + outward * _rootRadius;
            if (CollisionProbe.TrySampleGroundPoint(root, 3f, 9f, 1, out Vector3 ground, out _))
                root = ground;
            else
                root.Y = playerPosition.Y;

            float inwardYaw = Atan2(playerPosition.X - root.X, playerPosition.Z - root.Z);
            _drivers[i].Start(root, inwardYaw, i * (Tau / RingCount), now);
        }

        Array.Fill(_assignedLimbTargets, -1);
        _running = true;
        _lastUpdate = now;
        if (_poseCharacter && !_visualLimbPose.EnsureInstalled())
            _boneStatus = "Tentacles are running, but the optional visual limb-pose hook could not be installed: " + _visualLimbPose.Status;
        _status = $"Four procedural tentacles spawned. {_limbTargets.Count} forearm/shin targets were auto-detected; each tentacle acquires a distinct nearby segment. Roots are fixed in world space and meshes use scene depth.";
    }

    void StopTest(string reason)
    {
        if (!_running)
        {
            _visualLimbPose.ClearRequests();
            _movementInputLock.SetLocked(false);
            RestoreWalkStateSafely();
            _status = reason;
            return;
        }

        _running = false;
        _visualLimbPose.ClearRequests();
        // Lets the body finish settling, after which the render hook stops sampling the skeleton altogether.
        _visualLimbPose.SetSuspensionOptions(new TentacleVisualLimbPose.SuspensionOptions
        {
            Enabled = _poseCharacter, Running = false, Hold = _holdConfig.Clone(), Solver = _bodySettings.Clone(), Legs = _legConvention,
            SkinContact = _skinContact, MeasureSkin = _measureSkin, FlatHands = _flatHands,
        });
        _movementInputLock.SetLocked(false);
        for (int i = 0; i < DriverCount; i++)
            _drivers[i].Stop();
        RestoreWalkStateSafely();
        _playerAddress = 0;
        _crew.Reset();
        _status = reason;
    }

    void OnFrameworkUpdate(IFramework _)
    {
        if (_disposed) return;
        UpdateExtras();
        if (!_running) return;

        float now = (float)_clock.Elapsed.TotalSeconds;
        float dt = Math.Clamp(now - _lastUpdate, 0f, 0.1f);
        _lastUpdate = now;

        try
        {
            var player = _objects.LocalPlayer;
            if (player == null || player.Address == 0 || player.Address != _playerAddress)
            {
                StopTest("Local player changed or became unavailable; tentacles and walk override are being released.");
                return;
            }

            // Install the pose hook before sampling: its render callback publishes the posed limbs the coils wrap.
            if (_poseCharacter && !_visualLimbPose.IsAvailable)
                _visualLimbPose.EnsureInstalled();
            PublishSuspensionOptions();
            SampleLimbTargets(player.Rotation);
            Vector3 playerPosition = player.Position;
            bool anyHolding = false;

            ArmPose arms = _poseCharacter ? _visualLimbPose.GetHoldStatus()?.Arms ?? ArmPose.Spread : ArmPose.Spread;

            // With the body posed, the controller in the render hook decides when movement stops (enough limbs gripped,
            // or the player is off the ground). Otherwise only the grip threshold applies.
            TentacleVisualLimbPose.HoldStatus? hold = _poseCharacter ? _visualLimbPose.GetHoldStatus() : null;
            bool lifted = hold is { RigOk: true, Phase: HoldPhase.Rising or HoldPhase.Suspended };

            for (int i = 0; i < RingCount; i++)
            {
                bool valid = i < _limbTargets.Count && _limbTargets[i].IsValid;
                _limbValid[i] = valid;
                _limbProximal[i] = valid ? _limbTargets[i].ProximalWorld : default;
                _limbDistal[i] = valid ? _limbTargets[i].DistalWorld : default;
            }

            // The crew claims limbs, steps every tentacle and, once the player is lifted, swaps far tentacles for closer ones.
            _groundAround = playerPosition;
            _frameArms = arms;
            _frameDt = dt;
            // Strands steer round the posed body. Without posing there is no body snapshot and they behave as before.
            if (_avoidBody && _poseCharacter && _visualLimbPose.TryGetPosedJoints(_playerAddress, _bodyJoints))
            {
                _bodyShape.Build(_bodyJoints, _bodyClearance);
                _crew.Body = _bodyShape;
            }
            else _crew.Body = null;

            anyHolding = _crew.Step(_handoff, dt, now, hold?.Lift ?? 0f, lifted, playerPosition, _limbProximal, _limbDistal, _limbValid,
                _activationRadius, _releaseDistance, _baseRadius, _groundSampler, _prepareSkin);

            int validHeldTargets = 0;
            for (int limb = 0; limb < RingCount; limb++)
                if (_limbValid[limb] && Holders(limb) > 0)
                    validHeldTargets++;

            bool stop = hold is { RigOk: true } ? hold.MovementLocked : validHeldTargets >= Math.Max(1, _holdConfig.MinLimbsToHalt);
            bool wantLock = _lockMovement && stop;
            bool suppressed = wantLock && _movementInputLock.SetLocked(true);
            if (!wantLock)
                _movementInputLock.SetLocked(false);
            _movementInputLock.KeepFacing(player.Address);

            // Walk while a tentacle holds, until movement is actually stopped.
            if (_forceWalkWhileHeld && anyHolding && !suppressed)
                ForceWalkState();
            else
                RestoreWalkState();

            _lastHold = hold;
            _lastHeld = validHeldTargets;
            _lastStop = stop;
            _lastSuppressed = suppressed;

            PublishPoseRequests();
        }
        catch (Exception ex)
        {
            StopTest("Tentacle Grab update failed; all strands were released. " + ex.GetBaseException().Message);
            _log.Warning(ex, "FPSBooster: Tentacle Grab Lab update failed; the test was stopped for safety.");
        }
    }

    /// The parts that carry on whether or not tentacles are out: the tail, and keeping the shared pose current.
    void UpdateExtras()
    {
        try
        {
            _visualLimbPose.SetTail(_tailSettings.Clone());
            if (_tailSettings.Enabled && _tailSettings.Always && !_visualLimbPose.IsAvailable) _visualLimbPose.EnsureInstalled();
            string? pose = _sharePose && _running ? _visualLimbPose.SharePose : null;
            if (pose == null) _share.Clear();
            else _share.Publish(pose, (float)_clock.Elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            _sharePose = false;
            _tailSettings.Always = false;
            _log.Warning(ex, "FPSBooster: tail or pose sharing failed and was turned off.");
        }
    }

    void DrawBodyExtras()
    {
        ImGui.Separator();
        ImGui.Checkbox("Keep the body's surface out of the floor##susp", ref _skinContact);
        if (_skinContact)
        {
            ImGui.Checkbox("Measure it from the models being worn##susp", ref _measureSkin);
            ImGui.TextDisabled("Skin: " + (_measureSkin ? _visualLimbPose.SkinStatus : "rounded shape"));
        }
        ImGui.Checkbox("Lay hands flat, fingers spread, on the ground##susp", ref _flatHands);
        ImGui.SliderFloat("Tentacle roots below ground (m)##susp", ref _rootDepth, 0.02f, 0.6f, "%.2f");
        ImGui.Checkbox("Tail physics##susp", ref _tailSettings.Enabled);
        if (_tailSettings.Enabled)
        {
            ImGui.Checkbox("Also while walking around##susp", ref _tailSettings.Always);
            ImGui.SliderFloat("Tail stiffness##susp", ref _tailSettings.Stiffness, 3f, 30f, "%.1f");
            ImGui.SliderFloat("Tail damping##susp", ref _tailSettings.Damping, 0.5f, 10f, "%.1f");
            ImGui.SliderFloat("Tail weight##susp", ref _tailSettings.Gravity, 0f, 10f, "%.1f");
        }
        ImGui.Checkbox("Show the held pose to sync partners (needs SimpleHeels)##susp", ref _sharePose);
        if (_visualLimbPose.ExtrasFault.Length > 0) ImGui.TextWrapped("Hands, skin, tail and sharing are off after an error: " + _visualLimbPose.ExtrasFault);
        ImGui.TextDisabled("Sent once each time a pose settles, as SimpleHeels LivePose data. Partners see it if their SimpleHeels LivePose module is on. " + _share.Status);
    }

    void PublishSuspensionOptions()
    {
        // Fresh clones every frame: the render thread keeps the reference it read and never sees a half-edited set.
        _visualLimbPose.SetSuspensionOptions(new TentacleVisualLimbPose.SuspensionOptions
        {
            Enabled = _poseCharacter,
            SkinContact = _skinContact, MeasureSkin = _measureSkin, FlatHands = _flatHands, SharePose = _sharePose,
            Hold = _holdConfig.Clone(),
            Solver = _bodySettings.Clone(),
            Legs = _legConvention,
            HoldFacing = _lockMovement && _movementInputLock.BlockMouseTurn,
        });
    }

    void PublishPoseRequests()
    {
        var requests = new TentacleVisualLimbPose.PoseRequest[4];
        if (_running && _poseCharacter)
        {
            for (int tentacle = 0; tentacle < DriverCount; tentacle++)
            {
                if (!_drivers[tentacle].IsHolding)
                    continue;

                int targetIndex = _assignedLimbTargets[tentacle];
                if (targetIndex < 0 || targetIndex >= _limbTargets.Count || targetIndex >= requests.Length)
                    continue;

                string label = _limbTargets[targetIndex].Definition.Label;
                bool isForearm = label.Contains("forearm", StringComparison.OrdinalIgnoreCase);
                bool isLeft = label.StartsWith("Left", StringComparison.OrdinalIgnoreCase);
                requests[targetIndex] = new TentacleVisualLimbPose.PoseRequest(true, isForearm, isLeft, _drivers[tentacle].RootWorld);
            }
        }

        _visualLimbPose.SetRequests(requests);
    }

    string RestraintText()
    {
        if (!_running)
            return "Inactive; Tentacle Grab is not running.";

        string text = _lastHold is { RigOk: true } hold
            ? $"{hold.Phase}: {hold.Gripped} gripped · lift {hold.Lift:P0} · limp {hold.Limp:P0}"
            : $"{_lastHeld}/4 limbs held" + (_poseCharacter ? " (body not posed yet)" : " (body posing is off)");
        if (_lastStop)
        {
            text += _lastSuppressed ? " · movement stopped"
                : _lockMovement ? " · movement should stop, but the input hooks are unavailable"
                : " · movement stop is switched off";
        }
        return text;
    }

    void SampleLimbTargets(float playerYaw)
    {
        int valid = 0;
        var facing = new Vector3(Sin(playerYaw), 0f, Cos(playerYaw));
        bool posed = _poseCharacter && _visualLimbPose.IsAvailable && _visualLimbPose.GetHoldStatus() is not { RigOk: false };
        foreach (RuntimeLimbTarget target in _limbTargets)
        {
            bool isForearm = target.Definition.Label.Contains("forearm", StringComparison.OrdinalIgnoreCase);
            bool isLeft = target.Definition.Label.StartsWith("Left", StringComparison.OrdinalIgnoreCase);
            bool hasStart;
            bool hasEnd;
            string startStatus;
            string endStatus;

            if (posed)
            {
                // Wrap the limb as it is actually posed this frame (after our own changes), with its true roll.
                hasStart = _visualLimbPose.TryGetPosedLimb(_playerAddress, isForearm, isLeft, out WrapLimb posedLimb, out string posedStatus);
                hasEnd = hasStart;
                startStatus = endStatus = posedStatus;
                if (hasStart)
                {
                    target.ProximalWorld = posedLimb.Start;
                    target.DistalWorld = posedLimb.End;
                    target.Front = posedLimb.Front;
                }
            }
            else
            {
                // Nothing is posing the body, so the live bones are the animation, and the coil faces the way the character does.
                hasStart = _liquid.TryGetPlayerBoneWorldPosition(ToLivePoseChoice(target.Definition.Proximal),
                    out target.ProximalWorld, out startStatus);
                hasEnd = _liquid.TryGetPlayerBoneWorldPosition(ToLivePoseChoice(target.Definition.Distal),
                    out target.DistalWorld, out endStatus);
                target.Front = facing;
            }

            target.SegmentLength = 0f;
            target.FailureReason = string.Empty;
            target.IsValid = hasStart && hasEnd;

            if (!hasStart || !hasEnd)
                target.FailureReason = !hasStart ? "base pose: " + startStatus : "base pose: " + endStatus;

            if (target.IsValid)
            {
                target.SegmentLength = Vector3.Distance(target.ProximalWorld, target.DistalWorld);
                target.IsValid = float.IsFinite(target.SegmentLength)
                    && target.SegmentLength >= 0.07f && target.SegmentLength <= 1.35f;
                if (!target.IsValid)
                    target.FailureReason = $"implausible segment length {target.SegmentLength:F3} yalms (expected 0.07–1.35)";
            }

            if (target.IsValid)
                valid++;
        }

        _boneStatus = valid > 0
            ? (posed
                ? $"Automatic targets live: {valid}/{_limbTargets.Count} detected forearm/shin segments sampled from the posed skeleton."
                : $"Automatic targets live: {valid}/{_limbTargets.Count} detected forearm/shin segments sampled through read-only LivePose.")
            : "Waiting for a fresh posed-limb snapshot or valid read-only LivePose bones.";
    }

    static LivePoseBoneChoice ToLivePoseChoice(TentacleLimbBone bone)
        => new(bone.PartialIndex, bone.BoneIndex, bone.PoseSlot, bone.Name);

    sealed class RuntimeLimbTarget
    {
        public TentacleLimbTarget Definition { get; }
        public Vector3 ProximalWorld;
        public Vector3 DistalWorld;
        public Vector3 Front;
        public bool IsValid;
        public float SegmentLength;
        public string FailureReason = string.Empty;

        public RuntimeLimbTarget(TentacleLimbTarget definition) => Definition = definition;
    }

    void ForceWalkState()
    {
        try
        {
            ControlStruct* control = ControlStruct.Instance();
            if (control == null)
            {
                _lastWalkStatus = "Walk override unavailable: Control.Instance() is null.";
                return;
            }

            if (!_walkOverrideActive)
            {
                _walkStateBeforeOverride = control->IsWalking;
                _walkOverrideActive = true;
            }

            control->IsWalking = true;
            _lastWalkStatus = $"Walk override active; previous IsWalking={_walkStateBeforeOverride}.";
        }
        catch (Exception ex)
        {
            _lastWalkStatus = "Walk override failed: " + ex.GetBaseException().Message;
            RestoreWalkState();
        }
    }

    void RestoreWalkStateSafely()
    {
        if (!_walkOverrideActive) return;
        if (_framework.IsInFrameworkUpdateThread)
        {
            RestoreWalkState();
            return;
        }

        try
        {
            if (!_framework.RunOnFrameworkThread(RestoreWalkState).Wait(2000))
                _log.Warning("FPSBooster: timed out waiting for the framework thread to restore Control.IsWalking.");
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: could not schedule walk-state restoration on the framework thread.");
        }
    }

    void RestoreWalkState()
    {
        if (!_walkOverrideActive) return;
        try
        {
            ControlStruct* control = ControlStruct.Instance();
            if (control != null)
                control->IsWalking = _walkStateBeforeOverride;
            _lastWalkStatus = $"Walk override restored (IsWalking={_walkStateBeforeOverride}).";
        }
        catch (Exception ex)
        {
            _lastWalkStatus = "Walk state restore failed: " + ex.GetBaseException().Message;
            _log.Warning(ex, "FPSBooster: could not restore the walk state after Tentacle Grab.");
        }
        finally
        {
            _walkOverrideActive = false;
        }
    }

    public string BuildReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("FPSBooster Tentacle Grab Lab");
        sb.AppendLine($"running={_running}, player=0x{_playerAddress:X}, rootsWorldAnchored=true, tentacles={RingCount}+{DriverCount - RingCount} relief");
        sb.AppendLine($"automaticForearmShinTargets={_limbTargets.Count}/4, availableBones={_boneChoices.Count}");
        sb.AppendLine($"poseCharacter={_poseCharacter}, wrap girth ×{_skinGirth:F2}, embed {_skinEmbed:F2}, turns {_skinTurns:F2}, legConvention={_legConvention}");
        sb.AppendLine($"surface: skin={_skinContact}/{_measureSkin} ({_visualLimbPose.SkinStatus}), flatHands={_flatHands}, rootDepth={_rootDepth:F2}, tail={_tailSettings.Enabled}/{_tailSettings.Always}, share={_sharePose} ({_share.Status}), fault={_visualLimbPose.ExtrasFault}");
        sb.AppendLine($"body: style={_holdConfig.Style}, arms={_holdConfig.Arms}/{_holdConfig.OverheadChance:F2}/{_holdConfig.BehindBackChance:F2}, forceKind={_holdConfig.ForceKind?.ToString() ?? "roll"}, poseVariety={_holdConfig.PoseVariety:F2}, poseSeed={_holdConfig.PoseSeed}, ground={_holdConfig.GroundShape}/{_holdConfig.GroundRaise:F3}/{_holdConfig.GroundStruggle:F2}, muscle={_bodySettings.Muscle:F2}, struggle={_bodySettings.Struggle:F2}, limp(torso,head,arms,legs,feet)={_bodySettings.LimpTorso:F2},{_bodySettings.LimpHead:F2},{_bodySettings.LimpArms:F2},{_bodySettings.LimpLegs:F2},{_bodySettings.LimpFeet:F2}, girdle={_bodySettings.Girdle:F2}, shoulderHelper={_bodySettings.ShoulderHelper:F2}, kneeBoneShare={_bodySettings.KneeBoneShare:F2}, avoidBody={_avoidBody}/{_bodyClearance:F2}");
        var holdReport = _visualLimbPose.GetHoldStatus();
        if (holdReport != null)
        {
            sb.AppendLine($"hold: phase={holdReport.Phase}, gripped={holdReport.Gripped}, lift={holdReport.Lift:F2}, limp={holdReport.Limp:F2}, blend={holdReport.Blend:F2}, movementLocked={holdReport.MovementLocked}, frames={holdReport.Frames}");
            sb.AppendLine($"rig: ok={holdReport.RigOk} {holdReport.Rig}");
            sb.AppendLine($"detail: {holdReport.Detail}");
            sb.AppendLine($"pinLoad(forearmL,forearmR,shinL,shinR)={string.Join(", ", Array.ConvertAll(holdReport.PinLoad, v => v.ToString("F2")))}");
        }
        foreach (var target in _limbTargets)
            sb.AppendLine($"Detected target: {target.Definition.Label} ({target.Definition.Proximal.Name} -> {target.Definition.Distal.Name}); valid={target.IsValid}; segmentLength={target.SegmentLength:F3}; failure={target.FailureReason}");
        if (_limbTargets.Count == 0)
        {
            foreach (var choice in _boneChoices)
                sb.AppendLine($"Bone map: P{choice.PartialIndex}/B{choice.BoneIndex} {choice.Name}");
        }
        for (int i = 0; i < DriverCount; i++)
            if (_drivers[i].IsEnabled)
                sb.AppendLine($"{(_crew.IsRelief(i) ? "Relief" : "Tentacle")} {i + 1} target={(_assignedLimbTargets[i] >= 0 && _assignedLimbTargets[i] < _limbTargets.Count ? _limbTargets[_assignedLimbTargets[i]].Definition.Label : "none")}");
        sb.AppendLine($"activation={_activationRadius:F2}, release={_releaseDistance:F2}, rootRadius={_rootRadius:F2}, baseRadius={_baseRadius:F3}, centerlineNodes={CenterlineNodes}");
        sb.AppendLine($"forceWalkWhileHeld={_forceWalkWhileHeld}, walkOverrideActive={_walkOverrideActive}, previousIsWalking={_walkStateBeforeOverride}, walkStatus={_lastWalkStatus}");
        sb.AppendLine($"lockMovement={_lockMovement}, limbsToStopMovement={_holdConfig.MinLimbsToHalt}, movementInputLocked={_movementInputLock.IsLocked}, restraintStatus={RestraintText()}");
        sb.AppendLine($"movementInputStatus={_movementInputLock.Status}, suppressedWalkFrames={_movementInputLock.SuppressedWalkFrames}, suppressedFlyFrames={_movementInputLock.SuppressedFlyFrames}, blockJump={_movementInputLock.BlockJump}/hooked={_movementInputLock.JumpBlockAvailable}/vetoed={_movementInputLock.VetoedJumps}, blockMouseTurn={_movementInputLock.BlockMouseTurn}/hooked={_movementInputLock.MouseTurnBlockAvailable}/blocked={_movementInputLock.BlockedTurns}");
        sb.AppendLine($"poseHookAvailable={_visualLimbPose.IsAvailable}, poseFrames={_visualLimbPose.PoseFrames}, poseSkippedFrames={_visualLimbPose.SkippedFrames}, poseStatus={_visualLimbPose.Status}");
        sb.AppendLine("Safety: ground movement hook zeros normal directional/turn axes only when both ordinary-input gates pass; flight hook zeros its directional/vertical/turn axes while restraint is active. This is not a server/forced-motion freeze. GameObject.Position/SetPosition, hitbox, collision, velocity, and physics are not modified.");
        sb.AppendLine("Bone status: " + _boneStatus);
        sb.AppendLine("Render status: " + _renderStatus);
        sb.AppendLine($"gameLighting={_gpu.GameLighting}, shadows={_gpu.ShadowStrength:F2}, hudOnTop={_gpu.KeepHudOnTop}");
        sb.AppendLine("GPU renderer: " + _gpu.Status + (_gpu.Error != null ? " STOPPED: " + _gpu.Error : string.Empty));
        sb.AppendLine("Light: " + _gpu.Light.Description);
        sb.AppendLine("Status: " + _status);
        sb.AppendLine($"handoff: enabled={_handoff.Enabled}, distance={_handoff.Distance:F2}, minLift={_handoff.MinLift:F2}, rootOffset={_handoff.RootOffset:F2}, overlap={_handoff.Overlap:F2}s, maxAtOnce={_handoff.MaxAtOnce}; swaps={_crew.Swaps}, attempts={_crew.Attempts}, gaveUp={_crew.GaveUp}, inProgress={_crew.ReliefsInProgress}");
        for (int i = 0; i < DriverCount; i++)
            sb.AppendLine($"{(_crew.IsRelief(i) ? "Relief" : "Tentacle")} {i + 1}: {_drivers[i].Status}; enabled={_drivers[i].IsEnabled}; holding={_drivers[i].IsHolding}; presence={_drivers[i].Presence:F2}");
        sb.AppendLine("Rendering: procedural world-space tube mesh, two raised sucker rows, dorsal ribbing, draw-time Control.ViewProjection, reversed-Z scene-depth composite.");
        sb.AppendLine("Target filter: left/right forearms and left/right shins only; shins use foot j_asi_d -> calf j_asi_c as the two segment endpoints (not a standalone foot target). Upper arms and thighs are excluded; j_asi_e toe/foot extras are unused.");
        sb.AppendLine("Limb wrap: skin-aware coil on the limb's tapered elliptical cross-section (radii from segment length), 24 centerline nodes, per-link rest lengths, reduced bend resistance while holding.");
        sb.AppendLine("Player limb pose: automatic name-based forearm/shin discovery. With body posing on, coils wrap the limb as posed this frame (published by the render hook); otherwise they read the live bones and face the way the character does. The pose layer changes only the local rendered skeleton; GameObject.Position/SetPosition, hitbox, collision, movement, velocity and physics are not written. Other bone-editing plugins may conflict.");
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _framework.Update -= OnFrameworkUpdate;
        _running = false;
        _visualLimbPose.ClearRequests();
        _movementInputLock.SetLocked(false);
        RestoreWalkStateSafely();
        for (int i = 0; i < DriverCount; i++)
            _drivers[i].Stop();
        _movementInputLock.Dispose();
        _visualLimbPose.Dispose();
        _gpu.Dispose();
    }

}
