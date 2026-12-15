using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Pictomancy;

namespace EnsembleLights {
    // Draws the rig in the game world. Pictomancy compares every pixel with the game's own depth buffer, so characters,
    // walls and props that stand in front of the rig hide it. Everything is submitted as triangles because Pictomancy
    // keeps the order of triangles, and the rig relies on back-to-front order for its own parts.
    internal sealed class StageView : IStageView, IDisposable {
        private const int MaxTriangles = 60000;
        private readonly PctContext context;
        private PctDrawList list;
        private Vector3 origin, right, forward;
        private float scale, pixel;
        private bool cut, drew;
        private readonly UiCutouts cutouts = new UiCutouts();
        public readonly string Error;
        public Vector3 Eye { get; private set; }
        public float Tolerance { get; set; }

        public StageView(IDalamudPluginInterface api) {
            try {
                context = PctService.Initialize(api, new PctOptions {
                    EnableVfxRenderer = false, MaxTriangleVertices = MaxTriangles * 3,
                    MaxFans = 16, MaxStrokeSegments = 64, MaxClipZones = UiCutouts.Max, MaxSpheres = 16, MaxImages = 16, MaxSprites = 16
                });
            } catch (Exception e) { Error = "World drawing could not start: " + e.Message; }
        }

        private Vector3 World(Vector3 p) { return origin + right * p.X + forward * p.Z + Vector3.UnitY * (p.Y * scale); }

        // Always pair with End, also when nothing can be drawn this frame.
        // The picture is always shown in the same frame as the scene it was drawn for, so it stays put while the camera
        // moves. (The library's own "behind the UI" output is one frame late.) underUi keeps it off the game's UI.
        public void Begin(Vector3 center, float yaw, float size, bool underUi) {
            origin = center; scale = size; Tolerance = .05f;
            float sin = (float)Math.Sin(yaw), cos = (float)Math.Cos(yaw);
            forward = new Vector3(sin, 0, cos) * size; right = new Vector3(cos, 0, -sin) * size;
            list = null; drew = false;
            if (context == null || !ReadCamera()) return;
            cut = underUi && UiCutouts.ResolutionScaled();
            list = PctService.Draw(ImGui.GetBackgroundDrawList(), new PctDrawHints { DrawInCutscene = true, UIMask = underUi && !cut ? UIMask.Default : UIMask.None });
        }
        public void End() {
            var l = list; list = null;
            if (l == null) return;
            try {
                // The library keeps unused cut-outs for later frames, so add them only when there is something to cut.
                if (cut && drew) { cutouts.Update(); foreach (var r in cutouts.Rects) l.AddClipZone(new Vector2(r.X, r.Y), new Vector2(r.Z, r.W)); }
            } finally { l.Dispose(); }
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
            if (list == null) return;
            // The graphics card only draws triangles that run clockwise as seen by the camera.
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), Eye - a) > 0) { var p = b; b = c; c = p; uint t = colorB; colorB = colorC; colorC = t; }
            drew = true;
            list.AddTriangleFilled(World(a), World(b), World(c), colorA, colorB, colorC, new PctDxParams { OccludedAlpha = 0, OcclusionTolerance = Tolerance });
        }
        public void Dispose() { End(); if (context != null) context.Dispose(); }
    }
}
