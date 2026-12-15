using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EnsembleLights {
    // The operator window: a live, clickable map of the rig, quick looks and shapes, and track routing you can change mid-song.
    public sealed partial class Plugin {
        private static readonly Vector4 Accent = new Vector4(.85f, .45f, .10f, 1), AccentDim = new Vector4(.35f, .22f, .10f, 1);

        private static uint U32(Vector3 c, float a) {
            c = Vector3.Clamp(c, Vector3.Zero, Vector3.One);
            return (uint)(c.X * 255) | (uint)(c.Y * 255) << 8 | (uint)(c.Z * 255) << 16 | (uint)(Math.Max(0, Math.Min(1, a)) * 255) << 24;
        }
        private static void Tip(string text) { if (ImGui.IsItemHovered()) ImGui.SetTooltip(text); }
        private static bool Pick(string label, bool active, bool suggested, string help) {
            if (active) ImGui.PushStyleColor(ImGuiCol.Button, Accent);
            else if (suggested) ImGui.PushStyleColor(ImGuiCol.Button, AccentDim);
            bool clicked = ImGui.Button(label, Vector2.Zero);
            if (active || suggested) ImGui.PopStyleColor(1);
            Tip(help);
            return clicked;
        }
        private static string F(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
        private static string NoteName(int midi) { return Design.NoteNames[((midi % 12) + 12) % 12] + (midi / 12 - 1); }

        private void Monitor() {
            ImGui.SetNextWindowSize(new Vector2(660, 760), ImGuiCond.FirstUseEver);
            bool visible = ImGui.Begin("Ensemble Lights", ref open, ImGuiWindowFlags.None);
            try {
                if (!visible) return;
                if (!preferences.FlashWarningAnswered && (watching || host)) { WarningScreen(); return; }
                ModeChooser();
                if (watching) { WatchScreen(); return; }
                if (!host) {
                    ImGui.TextWrapped("This client is not running the lights. " + (hostName.Length > 0 ? hostName + "'s client is." : "") + " Only the light host draws the rig, so the other clients in the band stay fast.");
                    HostChooser();
                    return;
                }
                Header();
                if (ImGui.BeginTabBar("tabs", ImGuiTabBarFlags.None)) {
                    if (ImGui.BeginTabItem("Stage", ImGuiTabItemFlags.None)) { StageTab(); ImGui.EndTabItem(); }
                    if (ImGui.BeginTabItem("Colours", ImGuiTabItemFlags.None)) { ColourTab(); ImGui.EndTabItem(); }
                    if (ImGui.BeginTabItem("Tracks", ImGuiTabItemFlags.None)) { TrackTab(); ImGui.EndTabItem(); }
                    if (ImGui.BeginTabItem("Setup", ImGuiTabItemFlags.None)) { SetupTab(); ImGui.EndTabItem(); }
                    ImGui.EndTabBar();
                }
            } finally { ImGui.End(); }
        }

        // ---- Flashing lights warning: shown before any light is drawn ----
        private void WarningScreen() {
            ImGui.TextColored(U32(new Vector3(1, .75f, .3f), 1), "Warning: flashing lights");
            ImGui.Spacing();
            ImGui.TextWrapped("This light show has flashing lights, quick changes in brightness and moving beams. These can cause seizures in people with photosensitive epilepsy, including people who have never had one before.");
            ImGui.Spacing();
            ImGui.TextWrapped("Calm mode takes out the flashes and makes the lights dimmer and slower. It lowers the risk but cannot remove it. If you are photosensitive, the safest choice is to keep the lights off.");
            ImGui.Spacing();
            ImGui.TextWrapped("Stop watching if you feel dizzy or unwell, or notice changes in your vision.");
            ImGui.Spacing();
            float w = Math.Min(190, ImGui.GetContentRegionAvail().X / 3 - 8);
            if (ImGui.Button("Use calm mode", new Vector2(w, 34))) AnswerWarning(true);
            ImGui.SameLine(); if (ImGui.Button("Show full effects", new Vector2(w, 34))) AnswerWarning(false);
            ImGui.SameLine(); if (ImGui.Button("Keep lights off", new Vector2(w, 34))) { if (testing) Test(false); open = false; }
            ImGui.TextWrapped("You can switch calm mode on or off at any time in /elights.");
        }
        private void AnswerWarning(bool calm) { preferences.CalmMode = calm; preferences.FlashWarningAnswered = true; Save(); }
        private void CalmOption() {
            bool calm = preferences.CalmMode;
            if (ImGui.Checkbox("Calm mode: no flashes, dimmer and slower lights", ref calm)) {
                // Going back to the full effects shows the warning again.
                if (calm) preferences.CalmMode = true; else preferences.FlashWarningAnswered = false;
                Changed();
            }
        }

        // The first thing in the window: are you in the audience or in the band?
        private void ModeChooser() {
            float w = Math.Min(220, ImGui.GetContentRegionAvail().X / 2 - 6);
            if (BigPick("I'm watching a band", watching, w)) SetMode("watch");
            ImGui.SameLine();
            if (BigPick("I'm in the band", !watching, w)) SetMode("perform");
            ImGui.Separator();
        }
        private static bool BigPick(string label, bool active, float width) {
            if (active) ImGui.PushStyleColor(ImGuiCol.Button, Accent);
            bool clicked = ImGui.Button(label, new Vector2(width, 34));
            if (active) ImGui.PopStyleColor(1);
            return clicked && !active;
        }
        private void SetMode(string mode) {
            if (localName.Length == 0) return;
            if (testing) Test(false);
            if (preferences.Modes == null) preferences.Modes = new Dictionary<string, string>();
            preferences.Modes[localName] = mode; placed = false; notice = null; nextHostCheck = 0; userOpened = true; audience.Reset(); Changed();
        }

        // ---- Audience: only what changes the viewer's own screen ----
        private void WatchScreen() {
            ImGui.TextWrapped(!preferences.AudienceMode && !testing ? "Lights are off." : testing && audience.Key == null ? "Showing a preview in front of you." : audience.Key != null ? status ?? "" : "No band is playing nearby. The lights appear when one starts playing.");
            bool on = preferences.AudienceMode;
            if (ImGui.Checkbox("Show the lights", ref on)) { preferences.AudienceMode = on; if (!on) audience.Reset(); Changed(); }
            ImGui.SameLine(); if (Pick(testing ? "Stop preview" : "Preview", testing, false, "Show a sample light show in front of you.")) { placed = false; Test(!testing); notice = null; }

            CalmOption();

            ImGui.Separator();
            ImGui.TextUnformatted("Match the lights to the music");
            ImGui.TextWrapped("Press this before the band starts a song, then wait for the song to begin. You only need to do it once, unless the lights seem off later. Your other game sounds go quiet for up to 25 seconds while it listens.");
            if (ImGui.Button(audienceCalibration != null ? "Cancel" : preferences.AudienceCalibrated ? "Match again" : "Match to the music", Vector2.Zero)) {
                if (!preferences.AudienceMode) { preferences.AudienceMode = true; Changed(); }
                ToggleAudienceCalibration();
            }
            if (audienceCalibration != null) ImGui.TextWrapped(audienceCalibration.Status);
            else if (notice != null) ImGui.TextWrapped(notice);
            ImGui.TextUnformatted("By hand:");
            ImGui.SameLine(); if (ImGui.Button("Lights are too early", Vector2.Zero)) { preferences.AudienceOffsetMs = Math.Min(HostDelay.MaxMs, preferences.AudienceOffsetMs + 50); Changed(); }
            ImGui.SameLine(); if (ImGui.Button("Lights are too late", Vector2.Zero)) { preferences.AudienceOffsetMs = Math.Max(-1000, preferences.AudienceOffsetMs - 50); Changed(); }
            ImGui.SameLine(); ImGui.TextUnformatted((int)preferences.AudienceOffsetMs + " ms");

            ImGui.Separator();
            ImGui.TextUnformatted("Your view (changes only your own screen)");
            var v = preferences.Watch;
            if (ImGui.SliderFloat("Size", ref v.Size, .3f, 2.5f, "%.2f", ImGuiSliderFlags.None)) Changed();
            if (ImGui.SliderFloat("Brightness", ref v.Brightness, .2f, 2.5f, "%.2f", ImGuiSliderFlags.None)) Changed();
            AmountOptions(v);
            if (listener.Error != null) ImGui.TextWrapped(listener.Error);
            if (view.Error != null) ImGui.TextWrapped(view.Error);
        }
        private void AmountOptions(ViewOptions v) {
            ImGui.TextUnformatted("Amount of lights");
            string[] names = { "Small", "Medium", "Full" };
            for (int i = 0; i < 3; i++) { ImGui.SameLine(); if (ImGui.RadioButton(names[i] + "##amount", v.Rows == i + 1)) { v.Rows = i + 1; Changed(); } }
            Tip("Small is one row of trusses, medium two, full three.");
            if (ImGui.Checkbox("Show trusses", ref v.Trusses)) Changed();
            ImGui.SameLine(); if (ImGui.Checkbox("Hide lights that are off", ref v.HideUnlit)) Changed();
        }

        private void Header() {
            ImGui.TextUnformatted((song == null ? "" : song + "  |  ") + (status ?? ""));
            // Live badges flash with the music.
            if (songClock >= 0 && !preferences.CalmMode) {
                ImGui.SameLine();
                if (show.BigFlash > .05f) { ImGui.TextColored(U32(new Vector3(1, .95f, .7f), .4f + .6f * show.BigFlash), "  BIG FLASH"); ImGui.SameLine(); }
                if (show.Unison > .05f) { ImGui.TextColored(U32(new Vector3(1, .5f, .9f), .3f + .7f * Math.Max(show.Unison * .5f, show.UnisonFlash)), "  UNISON x" + Math.Max(show.UnisonGroup, show.UnisonMin)); ImGui.SameLine(); }
                if (show.Hit > .05f) { ImGui.TextColored(U32(new Vector3(.6f, .9f, 1), .3f + .7f * show.Hit), "  TUTTI"); ImGui.SameLine(); }
                ImGui.NewLine();
            }
            if (ImGui.Button("Place rig here", Vector2.Zero)) Place(false);
            Tip("Anchor the stage at your feet facing the audience.");
            ImGui.SameLine(); if (ImGui.Button("Turn 180", Vector2.Zero)) Turn();
            Tip("Reverse the stage facing.");
            ImGui.SameLine(); if (ImGui.Button(preferences.RigEnabled ? "Hide rig" : "Show rig", Vector2.Zero)) { preferences.RigEnabled = !preferences.RigEnabled; Changed(); }
            Tip("Toggle visibility of the whole rig.");
            ImGui.SameLine(); if (Pick(testing ? "Stop test" : "Test pattern", testing, false, "Preview the rig using the built-in test song.")) Test(!testing);
            bool allAuto = preferences.AutoLook && preferences.AutoFormation && preferences.AutoBars;
            ImGui.SameLine(); if (Pick("Auto show", allAuto, false, "Toggle automatic formation, bar movement and colour selection together.")) { preferences.AutoLook = preferences.AutoFormation = preferences.AutoBars = !allAuto; Changed(); }
            CalmOption();
            // Light delay: nudge until the flash blocks land on the snare you hear.
            ImGui.TextUnformatted("Light delay");
            ImGui.SameLine(); if (ImGui.Button("-50##delay", Vector2.Zero)) { preferences.LightDelayMs = Math.Max(0, preferences.LightDelayMs - 50); Changed(); }
            Tip("Move the lights 50 ms earlier.");
            ImGui.SameLine(); if (ImGui.Button("-10##delay", Vector2.Zero)) { preferences.LightDelayMs = Math.Max(0, preferences.LightDelayMs - 10); Changed(); }
            Tip("Move the lights 10 ms earlier.");
            ImGui.SameLine(); ImGui.TextUnformatted(((int)preferences.LightDelayMs) + " ms");
            ImGui.SameLine(); if (ImGui.Button("+10##delay", Vector2.Zero)) { preferences.LightDelayMs = Math.Min(HostDelay.MaxMs, preferences.LightDelayMs + 10); Changed(); }
            Tip("Move the lights 10 ms later.");
            ImGui.SameLine(); if (ImGui.Button("+50##delay", Vector2.Zero)) { preferences.LightDelayMs = Math.Min(HostDelay.MaxMs, preferences.LightDelayMs + 50); Changed(); }
            Tip("Delay all lights by another 50 milliseconds.");
            if (ImGui.Button(calibration!=null?"Cancel calibration":preferences.AudioCalibrated?"Recalibrate host audio":"Calibrate host audio",Vector2.Zero))ToggleCalibration();
            Tip("Arm before playback. The host isolates Performance until the opening notes match, then restores its mixer.");
            if(calibration!=null)ImGui.TextWrapped(calibration.Status);
            if (calibration==null && ImGui.Button("Tap first audible note", Vector2.Zero)) CalibrateHost();
            Tip("Start the song at normal speed and click when you hear its first ensemble note. This estimates the host audio delay.");
            if (notice != null) ImGui.TextWrapped(notice);
        }

        private void HostChooser() {
            ImGui.TextUnformatted("Lights run on:");
            string current = preferences.Host ?? "";
            if (ImGui.RadioButton("The party leader's client" + (current.Length == 0 && hostName.Length > 0 ? "  (" + hostName + ")" : ""), current.Length == 0)) { preferences.Host = ""; Changed(); }
            var names = new List<string>(members);
            if (localName.Length > 0 && !names.Contains(localName)) names.Insert(0, localName);
            if (current.Length > 0 && current != "*" && !names.Contains(current)) names.Add(current);
            foreach (var name in names) {
                if (ImGui.RadioButton(name + (name == localName ? "  (this client)" : "") + "##host", current == name)) { preferences.Host = name; Changed(); }
            }
            if (ImGui.RadioButton("Every client (each draws its own copy)", current == "*")) { preferences.Host = "*"; Changed(); }
        }

        // ---- Stage: the clickable rig map ----
        private static readonly string[] ShapeTips = {"Level all trusses.", "Raise the outside ends.", "Raise the centre into a peak.", "Curve upward at the sides.", "Curve upward in the centre.", "Cross the high and low rows.", "Alternate the heights of adjacent trusses.", "Run a travelling wave through the trusses."};
        private static readonly string[] BarTips = {"Aim the bars together.", "Spread the bars outward.", "Alternate the tilt of adjacent bars.", "Roll the tilt across the grid.", "Rotate the bars continuously."};
        private void StageTab() {
            var dl = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            float width = Math.Max(440, ImGui.GetContentRegionAvail().X), height = 300;
            dl.AddRectFilled(origin, origin + new Vector2(width, height), 0xFF140F0C, 6f);
            Func<float, float, Vector2> at = (x, y) => origin + new Vector2((x + 8.2f) / 16.4f * width, height - 26 - y / 9.2f * (height - 40));
            float unit = width / 16.4f;
            // Mother grid and hoist lines.
            dl.AddLine(at(-7, StageRig.MotherHeight), at(7, StageRig.MotherHeight), 0xFF5A5A5A, 3);
            string hovered = null;
            for (int row = Design.Rows - 1; row >= 0; row--) {
                for (int s = 0; s < Design.SticksPerRow; s++) {
                    int g = row * Design.SticksPerRow + s;
                    float x = StageRig.StickX(g), y = StageRig.RowHeight[row] + rig.StickRise[g], th = rig.StickRoll[g];
                    var along = new Vector2((float)Math.Cos(th), (float)Math.Sin(th));
                    var normal = new Vector2(-along.Y, along.X);
                    Func<float, float, Vector2> on = (u, v) => at(x + along.X * u + normal.X * v, y + along.Y * u + normal.Y * v);
                    uint steel = row == 0 ? 0xFF9A9A9Au : row == 1 ? 0xFF7A7A7Au : 0xFF5E5E5Eu;
                    dl.AddLine(on(-1.2f, 0), new Vector2(on(-1.2f, 0).X, at(0, StageRig.MotherHeight).Y), 0xFF3A3A3A, 1);
                    dl.AddLine(on(1.2f, 0), new Vector2(on(1.2f, 0).X, at(0, StageRig.MotherHeight).Y), 0xFF3A3A3A, 1);
                    dl.AddLine(on(-StageRig.StickHalf, 0), on(StageRig.StickHalf, 0), steel, 4);
                    // Pixel bar on the stick face.
                    int bar = Design.BarId(g);
                    bool barOff = preferences.Disabled.Contains(bar);
                    for (int p = 0; p < Design.BarPixels; p++) {
                        float level = barOff ? 0 : Math.Min(1, Lit.Pixel[s * Design.BarPixels + p] + rig.LiveLevel[bar]);
                        var c = on((p - 3.5f) * .3f, .14f);
                        dl.AddRectFilled(c - new Vector2(unit * .12f, 2), c + new Vector2(unit * .12f, 2), U32(Vector3.Lerp(new Vector3(.15f), rig.LiveColor[bar], level), 1));
                    }
                    if (Hotspot("bar" + g, on(0, .14f), new Vector2(unit * 1.25f, 6), bar, barOff)) hovered = "Pixel bar " + (g + 1) + (barOff ? " (off)" : "") + ". Click to switch it " + (barOff ? "on." : "off.");
                    if (row == 0) {
                        int block = Design.BlockId(s);
                        bool blockOff = preferences.Disabled.Contains(block);
                        var bc = on(0, .38f);
                        dl.AddRectFilled(bc - new Vector2(unit * .3f, 3), bc + new Vector2(unit * .3f, 3), U32(Vector3.Lerp(new Vector3(.2f), rig.LiveColor[block], rig.LiveLevel[block]), 1));
                        if (Hotspot("block" + s, bc, new Vector2(unit * .3f, 5), block, blockOff)) hovered = "Flash block " + (s + 1) + (blockOff ? " (off)" : "") + ". Click to switch it " + (blockOff ? "on." : "off.");
                    }
                    for (int h = 0; h < Design.HeadsPerStick; h++) {
                        int key = s * Design.HeadsPerStick + h, id = Design.HeadId(row, key);
                        bool off = preferences.Disabled.Contains(id);
                        var c = on((h - 1) * StageRig.HeadSpacing, -.35f);
                        float r = Math.Max(5, unit * .3f), level = rig.LiveLevel[id];
                        if (level > .05f) dl.AddCircleFilled(c, r * (1.3f + level), U32(rig.LiveColor[id], level * .35f), 16);
                        dl.AddCircleFilled(c, r, U32(Vector3.Lerp(new Vector3(.12f), rig.LiveColor[id], level), 1), 16);
                        dl.AddCircle(c, r, off ? 0xFF3030D0u : 0xFF505050u, 16, off ? 2 : 1);
                        if (off) dl.AddLine(c - new Vector2(r, -r) * .7f, c + new Vector2(r, -r) * .7f, 0xFF3030D0u, 2);
                        if (row == 0 && preferences.ShowNoteNames) dl.AddText(c + new Vector2(-4, r + 2), 0xFFB0B0B0u, Design.NoteNames[key]);
                        if (Hotspot("head" + id, c, new Vector2(r, r), id, off)) hovered = (preferences.ShowNoteNames ? NoteName(show.NoteBase + row * 12 + key) + " head" : "Head " + (row * Design.Keys + key + 1)) + (off ? " (off)" : "") + ". Click to switch it " + (off ? "on." : "off.");
                    }
                }
                if (preferences.ShowNoteNames) dl.AddText(at(-8.1f, StageRig.RowHeight[row] + rig.StickRise[row * Design.SticksPerRow] - .35f), 0xFF909090u, NoteName(show.NoteBase + row * 12));
            }
            for (int i = 0; i < Design.Spots; i++) {
                int id = Design.SpotId(i);
                bool off = preferences.Disabled.Contains(id);
                var c = at(StageRig.SpotX[i], .2f);
                float level = rig.LiveLevel[id];
                if (level > .05f) dl.AddLine(c, c + new Vector2((StageRig.SpotX[i] < 0 ? -1 : 1) * 18 * (.4f + rig.MotionFan), -40), U32(rig.LiveColor[id], level * .8f), 4);
                dl.AddTriangleFilled(c + new Vector2(-7, 6), c + new Vector2(7, 6), c + new Vector2(0, -8), U32(Vector3.Lerp(new Vector3(.2f), rig.LiveColor[id], level), 1));
                if (off) dl.AddLine(c + new Vector2(-7, 6), c + new Vector2(7, -8), 0xFF3030D0u, 2);
                if (Hotspot("spot" + i, c, new Vector2(8, 8), id, off)) hovered = "Deck beam " + (i + 1) + (off ? " (off)" : "") + ". Click to switch it " + (off ? "on." : "off.");
            }
            ImGui.SetCursorScreenPos(origin);
            ImGui.Dummy(new Vector2(width, height));
            if (hovered != null) ImGui.SetTooltip(hovered);

            if (ImGui.Checkbox("Show note names", ref preferences.ShowNoteNames)) Changed();
            // Group switches.
            GroupSwitch("Low row", Enumerable.Range(0, Design.Keys).Select(k => Design.HeadId(0, k)).ToArray()); ImGui.SameLine();
            GroupSwitch("Mid row", Enumerable.Range(0, Design.Keys).Select(k => Design.HeadId(1, k)).ToArray()); ImGui.SameLine();
            GroupSwitch("High row", Enumerable.Range(0, Design.Keys).Select(k => Design.HeadId(2, k)).ToArray()); ImGui.SameLine();
            GroupSwitch("Bars", Enumerable.Range(0, Design.Sticks).Select(Design.BarId).ToArray()); ImGui.SameLine();
            GroupSwitch("Deck beams", Enumerable.Range(0, Design.Spots).Select(Design.SpotId).ToArray()); ImGui.SameLine();
            GroupSwitch("Blocks", Enumerable.Range(0, Design.Blocks).Select(Design.BlockId).ToArray()); ImGui.SameLine();
            if (ImGui.Button("All on", Vector2.Zero)) { preferences.Disabled.Clear(); Changed(); }
            Tip("Enable every fixture in the rig map.");

            ImGui.Separator();
            ImGui.TextUnformatted("Truss shape");
            if (Pick("Auto##shape", preferences.AutoFormation, false, "Let the director select a formation for each musical section.")) { preferences.AutoFormation = true; Changed(); }
            for (int i = 0; i < Design.FormationNames.Length; i++) {
                ImGui.SameLine();
                bool current = (int)cue.Formation == i;
                if (Pick(Design.FormationNames[i] + "##shape", current && !preferences.AutoFormation, current && preferences.AutoFormation, ShapeTips[i])) { preferences.AutoFormation = false; preferences.Formation = i; Changed(); }
            }
            if (ImGui.SliderFloat("Shape change speed", ref preferences.TrussSpeed, .1f, 4f, "%.2f x", ImGuiSliderFlags.None)) Changed();
            Tip("How fast the hoists travel to a new shape. 1x is the original speed.");
            if (Pick(motionPaused ? "Resume motion" : "Pause motion", motionPaused, false, "Hold the current truss positions and beam aims. Notes, colours and flashes keep playing.")) motionPaused = !motionPaused;
            ImGui.SameLine();
            if (ImGui.Checkbox("Vertical wave", ref preferences.VerticalWave)) Changed();
            Tip("Layer a travelling rise and fall onto the selected formation. Wave already includes this motion.");
            ImGui.TextUnformatted("Pixel bars");
            if (Pick("Auto##bars", preferences.AutoBars, false, "Let the director choose the pixel bar movement.")) { preferences.AutoBars = true; Changed(); }
            for (int i = 0; i < Design.BarModeNames.Length; i++) {
                ImGui.SameLine();
                bool current = (int)cue.BarMode == i;
                if (Pick(Design.BarModeNames[i] + "##bars", current && !preferences.AutoBars, current && preferences.AutoBars, BarTips[i])) { preferences.AutoBars = false; preferences.BarMode = i; Changed(); }
            }
            ImGui.Separator();
            Meter("Build (fan)", Lit.Fan, new Vector4(.95f, .6f, .2f, 1)); ImGui.SameLine();
            Meter("Drive", Lit.Ensemble, new Vector4(.4f, .7f, 1, 1)); ImGui.SameLine();
            Meter("Unison", Math.Max(Lit.Unison, Lit.UnisonFlash), new Vector4(1, .45f, .9f, 1));
            ImGui.TextUnformatted(show.Playing + " parts playing  |  tutti hits " + show.Hits + "  |  unison flashes " + show.UnisonFlashes + "  |  big flashes " + show.BigFlashes
                + "  |  section " + (show.Section == 0 ? "quiet" : show.Section == 1 ? "building" : "peak"));
        }
        private static void Meter(string label, float value, Vector4 color) {
            ImGui.PushStyleColor(ImGuiCol.PlotHistogram, color);
            ImGui.ProgressBar(Math.Max(0, Math.Min(1, value)), new Vector2(190, ImGui.GetFrameHeight()), label);
            ImGui.PopStyleColor(1);
        }
        private bool Hotspot(string id, Vector2 center, Vector2 half, int fixture, bool off) {
            ImGui.SetCursorScreenPos(center - half);
            ImGui.InvisibleButton(id, half * 2 + new Vector2(1, 1), ImGuiButtonFlags.None);
            if (ImGui.IsItemClicked()) { if (off) preferences.Disabled.Remove(fixture); else preferences.Disabled.Add(fixture); Changed(); }
            return ImGui.IsItemHovered();
        }
        private void GroupSwitch(string label, int[] ids) {
            bool anyOn = ids.Any(i => !preferences.Disabled.Contains(i));
            if (Pick(label + (anyOn ? "" : " (off)") + "##group", false, !anyOn, "Switch all fixtures in this group " + (anyOn ? "off." : "on."))) {
                foreach (var i in ids) { if (anyOn) preferences.Disabled.Add(i); else preferences.Disabled.Remove(i); }
                Changed();
            }
        }

        // ---- Colours: one click looks, live colour editing ----
        private void ColourTab() {
            bool auto = preferences.AutoLook;
            if (ImGui.Checkbox("Auto colours: change look with the music (cool for ballads, warm for drive)", ref auto)) { preferences.AutoLook = auto; Changed(); }
            var dl = ImGui.GetWindowDrawList();
            for (int i = 0; i < Design.Looks.Length; i++) {
                if (i % 4 != 0) ImGui.SameLine();
                var look = Design.Looks[i];
                var p = ImGui.GetCursorScreenPos();
                var size = new Vector2(150, 52);
                bool current = preferences.AutoLook ? show.AutoLook == i : preferences.Palette == null && preferences.LookIndex == i;
                if (ImGui.InvisibleButton("look" + i, size, ImGuiButtonFlags.None)) {
                    preferences.AutoLook = false; preferences.LookIndex = i; preferences.Palette = null; preferences.ByNote = look.ByNote; Changed();
                }
                bool hover = ImGui.IsItemHovered();
            Tip("Apply this palette and switch off automatic colour selection.");
                dl.AddRectFilled(p, p + size, hover ? 0xFF2A2420u : 0xFF1C1814u, 5f);
                if (current) dl.AddRect(p, p + size, U32(new Vector3(Accent.X, Accent.Y, Accent.Z), 1), 5f, ImDrawFlags.None, 2);
                var chips = new[] { look.Notes, look.Wash, look.Bars, look.Spots, look.Flash };
                for (int c = 0; c < chips.Length; c++) {
                    var q = p + new Vector2(8 + c * 27, 26);
                    if (look.ByNote && c == 0) for (int k = 0; k < 6; k++) dl.AddRectFilled(q + new Vector2(k * 4, 0), q + new Vector2(k * 4 + 4, 18), U32(Design.NoteHue(k * 2), 1));
                    else dl.AddRectFilled(q, q + new Vector2(24, 18), U32(chips[c], 1), 3f);
                }
                dl.AddText(p + new Vector2(8, 6), 0xFFE0E0E0u, look.Name);
            }
            ImGui.Separator();
            ImGui.TextUnformatted("Edit the current look (switches auto colours off)");
            var current2 = preferences.AutoLook ? Design.Looks[show.AutoLook].Copy() : preferences.CurrentLook();
            bool changed = false;
            changed |= ImGui.ColorEdit3("Notes grid", ref current2.Notes, ImGuiColorEditFlags.NoInputs); ImGui.SameLine();
            changed |= ImGui.ColorEdit3("Wash", ref current2.Wash, ImGuiColorEditFlags.NoInputs); ImGui.SameLine();
            changed |= ImGui.ColorEdit3("Bars", ref current2.Bars, ImGuiColorEditFlags.NoInputs); ImGui.SameLine();
            changed |= ImGui.ColorEdit3("Deck beams", ref current2.Spots, ImGuiColorEditFlags.NoInputs); ImGui.SameLine();
            changed |= ImGui.ColorEdit3("Flash", ref current2.Flash, ImGuiColorEditFlags.NoInputs);
            bool byNote = current2.ByNote;
            if (ImGui.Checkbox("Rainbow grid: colour each note C to B by pitch", ref byNote)) { current2.ByNote = byNote; changed = true; }
            if (changed) { preferences.AutoLook = false; preferences.Store(current2); Changed(); }
            ImGui.Separator();
            float brightness = preferences.Brightness, reach = preferences.Reach;
            if (ImGui.SliderFloat("Brightness", ref brightness, .5f, 2.5f, "%.2f", ImGuiSliderFlags.None)) { preferences.Brightness = brightness; Changed(); }
            if (ImGui.SliderFloat("Beam reach", ref reach, .6f, 2.5f, "%.2f", ImGuiSliderFlags.None)) { preferences.Reach = reach; Changed(); }
        }

        // ---- Tracks: who drives what, editable during playback ----
        private void TrackTab() {
            ImGui.TextWrapped("Tick what each track drives. Changes apply instantly and are remembered for this song. Auto: melody lines light the note grid, sustained chords hold the wash, comping and cymbals ripple the bars, kick and bass pulse the deck beams, snare hits the flash blocks.");
            if (parts.Length == 0) { ImGui.TextUnformatted("Load a song in MidiBard, or start the test pattern."); }
            else if (ImGui.BeginTable("tracks", 9, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit, Vector2.Zero, 0)) {
                ImGui.TableSetupColumn("Track", ImGuiTableColumnFlags.None, 0, 0);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.None, 0, 0);
                for (int k = 0; k < 5; k++) ImGui.TableSetupColumn(Design.TargetNames[k], ImGuiTableColumnFlags.None, 0, 0);
                ImGui.TableSetupColumn("Performer", ImGuiTableColumnFlags.None, 0, 0);
                ImGui.TableSetupColumn("Why", ImGuiTableColumnFlags.None, 0, 0);
                ImGui.TableHeadersRow();
                for (int i = 0; i < parts.Length && i < router.Targets.Length; i++) {
                    var part = parts[i];
                    bool active = part.Active(activeParty);
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextUnformatted("T" + (part.Index + 1) + "  " + part.Name + "  (ch " + string.Join("/", part.Lanes.Select(l => l.Channel)) + ")");
                    ImGui.TableSetColumnIndex(1);
                    float pulse = preferences.CalmMode ? (active && songClock >= 0 ? .5f : 0) : Activity(part);
                    var dot = ImGui.GetCursorScreenPos() + new Vector2(7, ImGui.GetFrameHeight() / 2);
                    ImGui.GetWindowDrawList().AddCircleFilled(dot, 5, U32(Vector3.Lerp(new Vector3(.2f), new Vector3(1, .8f, .3f), pulse), 1), 12);
                    if (!preferences.CalmMode && show.UnisonParts.Contains(i) && show.Unison > .05f) ImGui.GetWindowDrawList().AddCircle(dot, 8, U32(new Vector3(1, .45f, .9f), show.Unison), 12, 2);
                    ImGui.Dummy(new Vector2(14, ImGui.GetFrameHeight()));
                    for (int k = 0; k < 5; k++) {
                        ImGui.TableSetColumnIndex(2 + k);
                        var t = Design.Targets[k];
                        bool on = (router.Targets[i] & t) != 0;
                        if (ImGui.Checkbox("##t" + i + "_" + k, ref on)) {
                            router.Set(preferences, parts, i, on ? router.Targets[i] | t : router.Targets[i] & ~t);
                            Changed();
                        }
                    }
                    ImGui.TableSetColumnIndex(7);
                    ImGui.TextUnformatted(active ? "playing" : !part.Enabled ? "disabled" : part.Owners.Length == 0 ? "unassigned" : "outside party");
                    ImGui.TableSetColumnIndex(8);
                    ImGui.TextUnformatted(router.Source[i] ?? "");
                }
                ImGui.EndTable();
            }
            if (parts.Length > 0 && ImGui.Button("Back to auto for this song", Vector2.Zero)) { router.ResetSong(preferences, parts.Length); Changed(); }
            ImGui.Separator();
            ImGui.TextUnformatted("Note grid  (rows " + NoteName(show.NoteBase) + " to " + NoteName(show.NoteBase + 35) + ")");
            if (ImGui.RadioButton("By octave: each row is one octave", !preferences.AllOctaves)) { preferences.AllOctaves = false; Changed(); }
            ImGui.SameLine();
            if (ImGui.RadioButton("Every octave: all C's light together", preferences.AllOctaves)) { preferences.AllOctaves = true; Changed(); }
            ImGui.Separator();
            ImGui.TextUnformatted("Unison flash: tracks playing the same rhythmic figure flash the blocks; a new unison passage opens the whole rig.");
            int need = preferences.UnisonParts;
            if (ImGui.SliderInt("Tracks needed", ref need, 2, 6, "%d", ImGuiSliderFlags.None)) { preferences.UnisonParts = need; Changed(); }
            bool pulseOff = preferences.IgnorePulse;
            if (ImGui.Checkbox("Ignore steady pulses (straight eighths, four on the floor)", ref pulseOff)) { preferences.IgnorePulse = pulseOff; Changed(); }
            if (preferences.Channels.Count > 0) {
                ImGui.Separator();
                ImGui.TextUnformatted("Channel rules (every song): " + string.Join(", ", preferences.Channels.OrderBy(c => c.Key).Select(c => "ch " + c.Key + " " + Describe((Target)c.Value))));
                ImGui.TextUnformatted("Remove one with /elights map <channel> none.");
            }
        }
        private float Activity(Part part) {
            if (songClock < 0 || !part.Active(activeParty)) return 0;
            float best = 0;
            foreach (var lane in part.Lanes) {
                int at = lane.At(songClock);
                if (at < 0) continue;
                int last = lane.LastAttack[at];
                if (lane.HeldAfter[at] > 0) best = Math.Max(best, .5f);
                if (last >= 0) best = Math.Max(best, (float)Math.Exp(-(songClock - lane.Edges[last].Ms) / 150.0));
            }
            return best;
        }


        // ---- Setup ----
        private void SetupTab() {
            float size = preferences.Size;
            if (ImGui.SliderFloat("Rig size", ref size, .3f, 2.5f, "%.2f", ImGuiSliderFlags.None)) { preferences.Size = size; Changed(); }
            AmountOptions(preferences.Stage);
            ImGui.TextWrapped("Stand where the band plays, facing the audience, and press Place rig here. Turn 180 flips it and is remembered for automatic placement. The rig follows MidiBard on its own: load a song and start the ensemble.");
            ImGui.Separator();
            HostChooser();
            ImGui.TextWrapped("Band clients draw the rig only on the host's screen. Audience members with Ensemble Lights see an automatic show driven by the same notes, and cannot change anything here.");
            float delay = preferences.LightDelayMs;
            if (ImGui.SliderFloat("Light delay (ms)", ref delay, 0, HostDelay.MaxMs, "%.0f", ImGuiSliderFlags.None)) { preferences.LightDelayMs = delay; Changed(); }
            ImGui.Separator();
            ImGui.TextUnformatted(string.Format(CultureInfo.InvariantCulture, "Rig cost {0:0.00} ms per frame  |  {1} triangles  |  {2:0} fps", cost, faces, fps));
            if (view.Error != null) ImGui.TextWrapped(view.Error);
            ImGui.TextWrapped("Commands: /elights opens this window. place, turn, test, auto, show, hide, size <0.3-2.5>, map <channel> <notes|wash|bars|spots|flash|none>.");
        }
    }
}
