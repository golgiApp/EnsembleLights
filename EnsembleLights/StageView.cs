using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using SharpDX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;
using GameDevice = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device;

namespace EnsembleLights {
    // Draws the rig in the game world, through RigRenderer. Characters, walls and props in front of the rig hide it.
    internal sealed class StageView : IStageView, IDisposable {
        private readonly RigRenderer renderer;
        private Vector3 origin, right, forward;
        private float scale, pixel;
        private bool active, cut, masked;
        private readonly UiCutouts cutouts = new UiCutouts();
        private IntPtr depthTexture;
        private ShaderResourceView depthView;
        public string Error { get; private set; }
        public Vector3 Eye { get; private set; }
        public float Tolerance { get; set; }

        public unsafe StageView() {
            // The game owns the device, so this wrapper is never disposed.
            try { renderer = new RigRenderer(new Device((IntPtr)GameDevice.Instance()->D3D11Forwarder)); }
            catch (Exception e) { Error = "World drawing could not start: " + e.Message; }
        }

        private Vector3 World(Vector3 p) { return origin + right * p.X + forward * p.Z + Vector3.UnitY * (p.Y * scale); }

        // Always pair with End, also when nothing can be drawn this frame.
        // The picture is shown in the same frame as the scene it was drawn for, so it stays put while the camera moves.
        // underUi keeps it off the game's UI.
        public void Begin(Vector3 center, float yaw, float size, bool underUi) {
            origin = center; scale = size; Tolerance = .05f;
            float sin = (float)Math.Sin(yaw), cos = (float)Math.Cos(yaw);
            forward = new Vector3(sin, 0, cos) * size; right = new Vector3(cos, 0, -sin) * size;
            active = renderer != null && !UiCutouts.Faded() && ReadCamera();
            if (!active) return;
            renderer.Clear();
            cut = underUi && UiCutouts.ResolutionScaled(); masked = underUi && !cut;
        }
        public unsafe void End() {
            if (!active) return;
            active = false;
            if (!renderer.Any) return;
            Texture2D backBuffer = null;
            try {
                var device = GameDevice.Instance();
                var targets = RenderTargetManager.Instance();
                var depth = targets == null ? null : targets->DepthStencil;
                if (device == null || depth == null || depth->D3D11Texture2D == null || device->Width == 0 || device->Height == 0) return;
                if ((IntPtr)depth->D3D11Texture2D != depthTexture) ReadDepthFrom((IntPtr)depth->D3D11Texture2D);
                int width = (int)device->Width, height = (int)device->Height;
                if (cut) { cutouts.Update(); foreach (var r in cutouts.Rects) renderer.Cut(r.X, r.Y, r.Z, r.W, width, height); }
                if (masked && device->SwapChain != null && device->SwapChain->BackBuffer != null && device->SwapChain->BackBuffer->D3D11Texture2D != null) {
                    var pointer = (IntPtr)device->SwapChain->BackBuffer->D3D11Texture2D;
                    Marshal.AddRef(pointer); backBuffer = new Texture2D(pointer);
                }
                var used = new Vector2(depth->AllocatedWidth > 0 ? (float)depth->ActualWidth / depth->AllocatedWidth : 1, depth->AllocatedHeight > 0 ? (float)depth->ActualHeight / depth->AllocatedHeight : 1);
                var matrix = Control.Instance()->ViewProjectionMatrix;
                var picture = renderer.Render(width, height, *(Matrix4x4*)&matrix, depthView, used, backBuffer);
                var at = ImGui.GetMainViewport().Pos;
                ImGui.GetBackgroundDrawList().AddImage(new ImTextureID(picture), at, at + new Vector2(width, height));
                Error = null;
            } catch (Exception e) { Error = "World drawing failed: " + e.Message; }
            finally { if (backBuffer != null) backBuffer.Dispose(); }
        }
        private void ReadDepthFrom(IntPtr pointer) {
            if (depthView != null) depthView.Dispose();
            depthView = null; depthTexture = IntPtr.Zero;
            Marshal.AddRef(pointer);
            using (var texture = new Texture2D(pointer)) {
                var description = new ShaderResourceViewDescription { Format = SharpDX.DXGI.Format.R24_UNorm_X8_Typeless, Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.Texture2D };
                description.Texture2D.MipLevels = 1;
                depthView = new ShaderResourceView(renderer.Device, texture, description);
            }
            depthTexture = pointer;
        }

        private unsafe bool ReadCamera() {
            var control = Control.Instance();
            var camera = control == null ? null : control->CameraManager.GetActiveCamera();
            var render = camera == null ? null : camera->SceneCamera.RenderCamera;
            if (render == null) return false;
            Vector3 eye = render->Origin;
            var d = eye - origin;
            Eye = new Vector3(Vector3.Dot(d, right), d.Y * scale, Vector3.Dot(d, forward)) / (scale * scale);
            // Size of one screen pixel, in stage metres, one stage metre away from the camera.
            float m22 = Math.Abs(render->ProjectionMatrix.M22), height = ImGui.GetIO().DisplaySize.Y;
            pixel = m22 > 0 && height > 0 ? 2 / (m22 * height) : .001f;
            return true;
        }

        public float PixelAt(Vector3 point) { return Vector3.Distance(point, Eye) * pixel; }
        public void Face(Vector3 a, Vector3 b, Vector3 c, uint colorA, uint colorB, uint colorC) {
            if (active) renderer.Triangle(World(a), World(b), World(c), colorA, colorB, colorC, Tolerance);
        }
        public void Dispose() {
            active = false;
            if (depthView != null) depthView.Dispose();
            if (renderer != null) renderer.Dispose();
        }
    }
}
