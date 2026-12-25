using System;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace FPSBooster;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/fpsbooster";
    private const string ChatPrefix = "[FPSBooster] ";

    public IDalamudPluginInterface PluginInterface { get; }
    public Configuration Config { get; }
    public CullingService Culling { get; }
    public TextureStreamingService TextureStreaming { get; }
    public TextureGpuUploadProbe TextureGpuUpload { get; }
    public NativeTextureHandleProbe NativeTextureHandle { get; }
    public NativeTextureLifecycleProbe NativeTextureLifecycle { get; }
    public NativeProgressiveTexturePreview NativeProgressiveTexturePreview { get; }
    public FluidSimulationProbe FluidSimulation { get; }
    public SceneDepth SceneDepth { get; }
    public CollisionProbe Collision { get; }
    public GroundedFluidProbe GroundedFluid { get; }
    public Fluid3DProbe Fluid3D { get; }
    public PenumbraTextureSourceProbe PenumbraTextureSource { get; }
    public PenumbraAvfxReplacementProbe PenumbraAvfxReplacement { get; }
    public PerformanceProfiler PerformanceProfiler { get; }
    public NativeVfxProbe NativeVfx { get; }
    public TentacleGrabLab TentacleGrabLab { get; }
    public VfxAssetCatalog VfxAssetCatalog { get; }
    public RealDebuffsResearch Research { get; }
    public LiquidLab Liquid { get; }
    public HousingGrassResearch HousingGrass { get; }

    private readonly ICommandManager _cmd;
    private readonly IChatGui _chat;
    private readonly WindowSystem _ws = new("FPSBooster");
    private readonly ConfigWindow _cfgWin;

    public Plugin(
        IDalamudPluginInterface pi, ICommandManager cmd, IChatGui chat,
        IClientState cs, ICondition cond, IFramework fw, IObjectTable ot, IDataManager data, IGameInteropProvider interop, ISigScanner sigScanner, IPluginLog log, ITextureProvider textures)
    {
        PluginInterface = pi;
        _cmd = cmd;
        _chat = chat;

        Config = LoadConfig(pi, log);
        Config.Sanitize();

        Culling = new CullingService(fw, cs, cond, ot, log, Config);
        TextureStreaming = new TextureStreamingService(data);
        TextureGpuUpload = new TextureGpuUploadProbe(pi);
        NativeTextureHandle = new NativeTextureHandleProbe();
        NativeTextureLifecycle = new NativeTextureLifecycleProbe(interop, sigScanner);
        NativeProgressiveTexturePreview = new NativeProgressiveTexturePreview(pi);
        FluidSimulation = new FluidSimulationProbe(pi);
        Collision = new CollisionProbe(ot);
        SceneDepth = new SceneDepth();
        GroundedFluid = new GroundedFluidProbe(FluidSimulation, SceneDepth, ot);
        Fluid3D = new Fluid3DProbe(FluidSimulation, SceneDepth, ot);
        Research = new RealDebuffsResearch(ot, fw, textures, interop, sigScanner, log, SceneDepth);
        Liquid = new LiquidLab(ot, cs, data, Research, SceneDepth, FluidSimulation);
        HousingGrass = new HousingGrassResearch(ot, fw, log, FluidSimulation, SceneDepth);
        PenumbraTextureSource = new PenumbraTextureSourceProbe(pi);
        PenumbraAvfxReplacement = new PenumbraAvfxReplacementProbe(pi, data, ot, fw, log);
        PerformanceProfiler = new PerformanceProfiler(fw, Culling, NativeTextureLifecycle);
        VfxAssetCatalog = new VfxAssetCatalog(data, log);
        NativeVfx = new NativeVfxProbe(data, ot, fw, interop, sigScanner, log, PenumbraAvfxReplacement);
        TentacleGrabLab = new TentacleGrabLab(ot, fw, log, Liquid, interop, sigScanner, data, pi);
        _cfgWin = new ConfigWindow(this);
        _ws.AddWindow(_cfgWin);

        cmd.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Opens settings. Add 'on' or 'off' to toggle culling.",
        });

        pi.UiBuilder.Draw += HousingGrass.DrawOverlay;
        pi.UiBuilder.Draw += _ws.Draw;
        pi.UiBuilder.Draw += GroundedFluid.DrawOverlay;
        pi.UiBuilder.Draw += Fluid3D.DrawOverlay;
        pi.UiBuilder.Draw += Liquid.DrawOverlay;
        pi.UiBuilder.Draw += TentacleGrabLab.DrawOverlay;
        pi.UiBuilder.OpenConfigUi += OpenConfig;
        pi.UiBuilder.OpenMainUi += OpenConfig;
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= HousingGrass.DrawOverlay;
        PluginInterface.UiBuilder.Draw -= _ws.Draw;
        PluginInterface.UiBuilder.Draw -= GroundedFluid.DrawOverlay;
        PluginInterface.UiBuilder.Draw -= Fluid3D.DrawOverlay;
        PluginInterface.UiBuilder.Draw -= Liquid.DrawOverlay;
        PluginInterface.UiBuilder.Draw -= TentacleGrabLab.DrawOverlay;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        PluginInterface.UiBuilder.OpenMainUi -= OpenConfig;
        _cmd.RemoveHandler(CommandName);
        _cfgWin.Shutdown();
        _ws.RemoveAllWindows();
        TentacleGrabLab.Dispose();
        HousingGrass.Dispose();
        Liquid.Dispose();
        Research.Dispose();
        PerformanceProfiler.Dispose();
        VfxAssetCatalog.Dispose();
        NativeVfx.Dispose();
        PenumbraAvfxReplacement.Dispose();
        NativeTextureLifecycle.Dispose();
        NativeProgressiveTexturePreview.Dispose();
        Fluid3D.Dispose();
        GroundedFluid.Dispose();
        SceneDepth.Dispose();
        FluidSimulation.Dispose();
        Collision.Dispose();
        NativeTextureHandle.Dispose();
        PenumbraTextureSource.Clear();
        Config.Save(PluginInterface);
        Culling.Dispose();
        TextureStreaming.Dispose();
        TextureGpuUpload.Dispose();
    }

    private static Configuration LoadConfig(IDalamudPluginInterface pi, IPluginLog log)
    {
        try { return pi.GetPluginConfig() as Configuration ?? new Configuration(); }
        catch (Exception ex)
        {
            log.Warning(ex, "FPSBooster: could not read settings, using defaults.");
            return new Configuration();
        }
    }

    private void OpenConfig() => _cfgWin.IsOpen = true;

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "" or "config" or "settings": _cfgWin.IsOpen = !_cfgWin.IsOpen; break;
            case "on": SetEnabled(true); break;
            case "off": SetEnabled(false); break;
            case "test":
                _cfgWin.IsOpen = true;
                _chat.Print(ChatPrefix + "Hold a test button on the Housing tab to preview culling; release to restore.");
                break;
            default: _chat.Print(ChatPrefix + "Try /fpsbooster, /fpsbooster on or /fpsbooster off."); break;
        }
    }

    private void SetEnabled(bool enabled)
    {
        Config.Enabled = enabled;
        Config.Save(PluginInterface);
        _chat.Print(ChatPrefix + (enabled ? "Culling is on." : "Culling is off."));
    }
}
