using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EnsembleLights {
    // Finds where the game's UI is on screen, so the rig can leave those places free.
    // Only needed with 3D resolution scaling: without it the finished picture itself says where the UI is.
    internal sealed unsafe class UiCutouts {
        public const int Max = 1500;
        private const int MaxNodes = 20000, MaxDepth = 40;
        public readonly List<Vector4> Rects = new List<Vector4>();
        private Vector2 screen;
        private int nodes;

        public static bool ResolutionScaled() {
            var device = Device.Instance();
            var targets = RenderTargetManager.Instance();
            if (device == null || targets == null || targets->DepthStencil == null) return false;
            return targets->DepthStencil->ActualWidth != device->Width || targets->DepthStencil->ActualHeight != device->Height;
        }

        // The screen is black, for example while a zone loads.
        public static bool Faded() {
            var manager = RaptureAtkUnitManager.Instance();
            if (manager == null) return true;
            var middle = manager->GetAddonByName("FadeMiddle"); var black = manager->GetAddonByName("FadeBlack");
            return middle != null && middle->IsVisible || black != null && black->IsVisible;
        }

        public void Update() {
            Rects.Clear(); nodes = 0;
            var device = Device.Instance();
            var manager = RaptureAtkUnitManager.Instance();
            if (device == null || manager == null) return;
            screen = new Vector2(device->Width, device->Height);
            ref var list = ref manager->AtkUnitManager.AllLoadedUnitsList;
            var entries = list.Entries;
            for (int i = 0; i < list.Count && i < entries.Length; i++) {
                var addon = entries[i].Value;
                if (addon == null || !addon->IsVisible || addon->RootNode == null) continue;
                // Names and titles would punch holes all over the rig in a crowd, so the light passes over them.
                if (addon->NameString == "NamePlate") continue;
                var root = addon->RootNode;
                if (!Shown(root)) continue;
                // An ordinary window is solid: one rectangle covers it.
                if (addon->WindowNode != null && Shown((AtkResNode*)addon->WindowNode)) {
                    Add(root->ScreenX, root->ScreenY, root->Width * root->ScaleX, root->Height * root->ScaleY, true);
                    continue;
                }
                Visit(root, Vector2.One, 0);
            }
        }

        private static bool Shown(AtkResNode* node) { return node->IsVisible() && node->Color.A >= 24; }

        private void Visit(AtkResNode* node, Vector2 scale, int depth) {
            if (node == null || depth > MaxDepth || ++nodes > MaxNodes || Rects.Count >= Max || !Shown(node)) return;
            scale *= new Vector2(node->ScaleX, node->ScaleY);
            int type = (int)node->Type;
            if (type >= 1000) {
                var component = ((AtkComponentNode*)node)->Component;
                if (component != null) Siblings(component->UldManager.RootNode, scale, depth + 1);
            } else if (node->Type == NodeType.Image || node->Type == NodeType.NineGrid || node->Type == NodeType.Counter) {
                Add(node->ScreenX, node->ScreenY, node->Width * scale.X, node->Height * scale.Y, false);
            } else if (node->Type == NodeType.Text) Text((AtkTextNode*)node, scale);
            if (type < 1000) Siblings(node->ChildNode, scale, depth + 1);
        }
        private void Siblings(AtkResNode* node, Vector2 scale, int depth) {
            for (; node != null && nodes < MaxNodes; node = node->PrevSiblingNode) { nodes++; Visit(node, scale, depth); }
        }

        // Text boxes are usually much wider than their text.
        private void Text(AtkTextNode* text, Vector2 scale) {
            if (text->NodeText.StringPtr.Value == null || *text->NodeText.StringPtr.Value == 0) return;
            ushort w = 0, h = 0;
            text->GetTextDrawSize(&w, &h, null, 0, -1, false);
            if (w == 0 || h == 0) return;
            int across = (int)text->AlignmentType % 3, down = (int)text->AlignmentType / 3;
            float x = text->ScreenX + (text->Width - w) * scale.X * across * .5f;
            float y = text->ScreenY + (text->Height - h) * scale.Y * down * .5f;
            Add(x - 1, y - 1, w * scale.X + 2, h * scale.Y + 2, false);
        }

        private void Add(float x, float y, float w, float h, bool window) {
            if (!(w > 0 && h > 0) || Rects.Count >= Max) return;
            // Screen-wide pieces are fades and frames, not something to look at.
            if (!window && w > screen.X * .6f && h > screen.Y * .6f) return;
            float right = Math.Min(screen.X, x + w), bottom = Math.Min(screen.Y, y + h);
            x = Math.Max(0, x); y = Math.Max(0, y);
            if (right > x && bottom > y) Rects.Add(new Vector4(x, y, right, bottom));
        }
    }
}
