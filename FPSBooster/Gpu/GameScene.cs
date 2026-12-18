using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using Vortice.Direct3D11;
using ControlStruct = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;
using SceneCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Camera;
using RenderCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Camera;

namespace FPSBooster;

/// The camera an overlay is drawn with: ViewProjection places geometry on screen and encodes its reversed-Z depth, Position is the eye, ProjectionScaleY (|M22|) turns a world radius into pixels.
internal readonly record struct OverlayCamera(Matrix4x4 ViewProjection, Vector3 Position, float ProjectionScaleY);

/// The game's textures an overlay reads; DepthWidth/DepthHeight are the rendered part of the depth texture, smaller than its allocation under dynamic resolution or upscaling.
internal readonly record struct GameTargets(nint DepthTexture, uint DepthWidth, uint DepthHeight, nint BackBuffer);

/// How every overlay in the plugin reads the game: the camera from Control.ViewProjection and the depth and back buffer from the renderer's own targets, all at draw time. Nothing is hooked, bound or copied, so there is nothing to start or initialise.
internal static unsafe class GameScene
{
    const int EmbeddedSceneCameraOffset = 0x10;

    /// Control.ViewProjectionMatrix read while drawing, with the eye and field of view from the render camera. In game it followed camera movement noticeably better than the render camera's own matrices, so call this from the draw callback.
    public static bool TryCaptureCamera(out OverlayCamera camera, out string status)
    {
        camera = default;
        if (!TryGetSources(out Matrix4x4 viewProjection, out RenderCamera* render, out status))
            return false;

        // Only the eye position and the field of view come from the render camera; neither places anything on screen.
        Matrix4x4 view = render->ViewMatrix;
        view.M44 = 1f;   // affine view: the homogeneous element is not filled in
        Matrix4x4 projection = render->ProjectionMatrix;
        Vector3 position = Matrix4x4.Invert(view, out Matrix4x4 world) ? world.Translation : Vector3.Zero;
        camera = new(viewProjection, position, Abs(projection.M22));
        status = "Control.ViewProjection read at draw time.";
        return true;
    }

    /// The same matrix for overlays that need no depth, with the projection for pixel sizes.
    public static bool TryCaptureProjection(out Matrix4x4 viewProjection, out Matrix4x4 projectionMatrix, out string status)
    {
        projectionMatrix = default;
        if (!TryGetSources(out viewProjection, out RenderCamera* render, out status))
            return false;

        projectionMatrix = render->ProjectionMatrix;
        status = "Control.ViewProjection read at draw time.";
        return true;
    }

    /// The game's depth target and backbuffer, read from the renderer's own structures at draw time; no hook is installed.
    public static bool TryCaptureTargets(out GameTargets targets, out string status)
    {
        targets = default;
        RenderTargetManager* manager = RenderTargetManager.Instance();
        Texture* depth = manager != null ? manager->DepthStencil : null;
        if (depth == null || depth->D3D11Texture2D == null || depth->ActualWidth == 0 || depth->ActualHeight == 0)
        {
            status = "The game's scene depth target is not available yet.";
            return false;
        }

        Device* device = Device.Instance();
        Texture* backBuffer = device != null && device->SwapChain != null ? device->SwapChain->BackBuffer : null;
        targets = new((nint)depth->D3D11Texture2D, depth->ActualWidth, depth->ActualHeight,
            backBuffer != null ? (nint)backBuffer->D3D11Texture2D : 0);
        status = string.Empty;
        return true;
    }

    /// A new COM reference to a game texture; disposing the wrapper releases only that reference.
    public static ID3D11Texture2D Borrow(nint pointer)
    {
        Marshal.AddRef(pointer);
        return new(pointer);
    }

    static bool TryGetSources(out Matrix4x4 viewProjection, out RenderCamera* render, out string status)
    {
        render = null;
        viewProjection = default;
        status = string.Empty;
        try
        {
            ControlStruct* control = ControlStruct.Instance();
            if (control == null)
            {
                status = "Control.Instance() is unavailable.";
                return false;
            }
            viewProjection = control->ViewProjectionMatrix;

            var graphics = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager.Instance();
            if (graphics != null && graphics->CurrentCamera != null)
                render = graphics->CurrentCamera->RenderCamera;
            if (render == null)
            {
                GameCamera* gameCamera = control->CameraManager.GetActiveCamera();
                if (gameCamera != null)
                    render = ((SceneCamera*)((byte*)gameCamera + EmbeddedSceneCameraOffset))->RenderCamera;
            }
            if (render == null)
                status = "No render camera is available.";
            return render != null;
        }
        catch (Exception ex)
        {
            status = "Camera sampling failed: " + ex.Message;
            return false;
        }
    }
}
