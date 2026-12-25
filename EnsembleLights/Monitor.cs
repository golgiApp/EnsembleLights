using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace EnsembleLights {
    // The /elights window, with its own frame and look. Audience members get one short page; the band's light host gets a page per job:
    // Setup, Visuals and Tracks.
    public sealed partial class Plugin {
        // ---- Look of the window ----
        private static readonly Vector4 Accent = new Vector4(.42f, .78f, .72f, 1), AccentHover = new Vector4(.52f, .85f, .79f, 1), AccentDim = new Vector4(.20f, .37f, .40f, 1);
        private static readonly Vector4 Ink = new Vector4(.06f, .12f, .15f, 1), Muted = new Vector4(.66f, .71f, .80f, 1), Heading = new Vector4(.62f, .88f, .83f, 1);
        private static readonly KeyValuePair<ImGuiCol, Vector4>[] Theme = {
            Paint(ImGuiCol.WindowBg, .118f, .141f, .200f), Paint(ImGuiCol.ChildBg, 0, 0, 0, 0), Paint(ImGuiCol.PopupBg, .16f, .19f, .265f), Paint(ImGuiCol.Border, .23f, .27f, .37f),
            Paint(ImGuiCol.Text, .91f, .93f, .97f), Paint(ImGuiCol.Separator, .23f, .27f, .37f),
            Paint(ImGuiCol.FrameBg, .175f, .208f, .29f), Paint(ImGuiCol.FrameBgHovered, .21f, .25f, .345f), Paint(ImGuiCol.FrameBgActive, .24f, .285f, .39f),
            Paint(ImGuiCol.Button, .205f, .245f, .34f), Paint(ImGuiCol.ButtonHovered, .26f, .31f, .42f), Paint(ImGuiCol.ButtonActive, .31f, .37f, .49f),
            Paint(ImGuiCol.Header, .175f, .208f, .29f), Paint(ImGuiCol.HeaderHovered, .21f, .25f, .345f), Paint(ImGuiCol.HeaderActive, .24f, .285f, .39f),
            Paint(ImGuiCol.SliderGrab, .27f, .56f, .55f), Paint(ImGuiCol.SliderGrabActive, .34f, .66f, .64f), Paint(ImGuiCol.CheckMark, .48f, .85f, .78f),
            Paint(ImGuiCol.ScrollbarBg, 0, 0, 0, 0), Paint(ImGuiCol.ScrollbarGrab, .25f, .30f, .41f), Paint(ImGuiCol.ScrollbarGrabHovered, .31f, .37f, .49f), Paint(ImGuiCol.ScrollbarGrabActive, .36f, .42f, .55f),
            Paint(ImGuiCol.ResizeGrip, .20f, .24f, .33f), Paint(ImGuiCol.ResizeGripHovered, .34f, .62f, .60f), Paint(ImGuiCol.ResizeGripActive, .42f, .78f, .72f),
            Paint(ImGuiCol.TableHeaderBg, 0, 0, 0, 0), Paint(ImGuiCol.TableRowBg, 0, 0, 0, 0), Paint(ImGuiCol.TableRowBgAlt, .55f, .65f, .90f, .05f),
        };
        private static readonly KeyValuePair<ImGuiCol, Vector4>[] TitleColours = {
            Paint(ImGuiCol.TitleBg, .083f, .102f, .150f), Paint(ImGuiCol.TitleBgActive, .125f, .155f, .225f), Paint(ImGuiCol.TitleBgCollapsed, .083f, .102f, .150f),
        };
        private static KeyValuePair<ImGuiCol, Vector4> Paint(ImGuiCol what, float r, float g, float b, float a = 1) { return new KeyValuePair<ImGuiCol, Vector4>(what, new Vector4(r, g, b, a)); }
        // Everything is sized from the font, so it follows Dalamud's global scale.
        private static float S { get { return ImGui.GetFontSize() / 17f; } }

        // Hand-drawn shapes have to follow the opacity in Dalamud's own window menu themselves.
        private static uint Shade(uint c) { return (c & 0xFFFFFFu) | (uint)((c >> 24) * Math.Max(0, Math.Min(1, ImGui.GetStyle().Alpha))) << 24; }
        private static uint U32(Vector3 c, float a) {
            a *= ImGui.GetStyle().Alpha;
            c = Vector3.Clamp(c, Vector3.Zero, Vector3.One);
            return (uint)(c.X * 255) | (uint)(c.Y * 255) << 8 | (uint)(c.Z * 255) << 16 | (uint)(Math.Max(0, Math.Min(1, a)) * 255) << 24;
        }
        private static void Tip(string text) { if (ImGui.IsItemHovered()) ImGui.SetTooltip(text); }
        private static string NoteName(int midi) { return Design.NoteNames[((midi % 12) + 12) % 12] + (midi / 12 - 1); }

        // ---- Building blocks: every page is made of sections, and every control sits in the same column ----
        private static void Section(string title) {
            ImGui.Dummy(new Vector2(1, 4 * S));
            ImGui.PushStyleColor(ImGuiCol.Text, Heading); ImGui.TextUnformatted(title); ImGui.PopStyleColor(1);
            // A thin line runs from the title to the edge.
            var min = ImGui.GetItemRectMin(); var max = ImGui.GetItemRectMax();
            float y = (float)Math.Round((min.Y + max.Y) / 2) + 1, right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
            if (right > max.X + 12 * S) ImGui.GetWindowDrawList().AddLine(new Vector2(max.X + 12 * S, y), new Vector2(right, y), U32(new Vector3(.25f, .30f, .41f), 1), 1);
        }
        // A section that folds when its title is clicked, and stays that way.
        private bool Fold(string title) {
            if (preferences.Folded == null) preferences.Folded = new HashSet<string>();
            bool shown = !preferences.Folded.Contains(title);
            ImGui.Dummy(new Vector2(1, 4 * S));
            var p = ImGui.GetCursorScreenPos(); float w = ImGui.GetContentRegionAvail().X, h = ImGui.GetTextLineHeight() + 6 * S;
            if (ImGui.InvisibleButton("fold" + title, new Vector2(w, h), ImGuiButtonFlags.None)) { if (shown) preferences.Folded.Add(title); else preferences.Folded.Remove(title); Changed(); }
            bool over = ImGui.IsItemHovered(); Tip(shown ? "Click to fold" : "Click to open");
            var dl = ImGui.GetWindowDrawList(); uint ink = over ? Shade(0xFFFAF4F0u) : U32(new Vector3(Heading.X, Heading.Y, Heading.Z), 1);
            var c = p + new Vector2(5 * S, h / 2); float r = 4 * S;
            if (shown) dl.AddTriangleFilled(c + new Vector2(-r, -r * .6f), c + new Vector2(r, -r * .6f), c + new Vector2(0, r * .8f), ink);
            else dl.AddTriangleFilled(c + new Vector2(-r * .6f, -r), c + new Vector2(r * .8f, 0), c + new Vector2(-r * .6f, r), ink);
            dl.AddText(p + new Vector2(16 * S, 3 * S), ink, title);
            float x = p.X + 28 * S + ImGui.CalcTextSize(title).X, y = (float)Math.Round(p.Y + h / 2) + 1;
            if (p.X + w > x) dl.AddLine(new Vector2(x, y), new Vector2(p.X + w, y), U32(new Vector3(.25f, .30f, .41f), 1), 1);
            return shown;
        }
        private static void Note(string text) { ImGui.PushStyleColor(ImGuiCol.Text, Muted); ImGui.TextWrapped(text); ImGui.PopStyleColor(1); }
        private static void Row(string label) {
            ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(label);
            ImGui.SameLine(150 * S); ImGui.SetNextItemWidth(Math.Max(120 * S, Math.Min(330 * S, ImGui.GetContentRegionAvail().X)));
        }
        private bool Slide(string label, ref float value, float min, float max, string format, string help) {
            Row(label);
            bool changed = ImGui.SliderFloat("##" + label, ref value, min, max, format, ImGuiSliderFlags.None);
            Tip(help);
            if (changed) Changed();
            return changed;
        }
        private static bool Pick(string label, bool active, bool suggested, string help, float width = 0) {
            if (active) { ImGui.PushStyleColor(ImGuiCol.Button, Accent); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentHover); ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentHover); ImGui.PushStyleColor(ImGuiCol.Text, Ink); }
            else if (suggested) ImGui.PushStyleColor(ImGuiCol.Button, AccentDim);
            bool clicked = ImGui.Button(label, new Vector2(width, 0));
            if (active) ImGui.PopStyleColor(4); else if (suggested) ImGui.PopStyleColor(1);
            Tip(help);
            return clicked;
        }
        // Puts the next button on the same line if it fits, otherwise starts a new line under the first one.
        private static void Flow(string nextLabel, float column) {
            int hidden = nextLabel.IndexOf("##", StringComparison.Ordinal);
            float width = ImGui.CalcTextSize(hidden < 0 ? nextLabel : nextLabel.Substring(0, hidden)).X + ImGui.GetStyle().FramePadding.X * 2;
            float end = ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width;
            if (end < ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X) ImGui.SameLine();
            else { ImGui.Dummy(Vector2.Zero); ImGui.SameLine(column); }
        }
        private static void Dot(bool on) {
            var p = ImGui.GetCursorScreenPos() + new Vector2(6 * S, ImGui.GetTextLineHeight() / 2 + ImGui.GetStyle().FramePadding.Y);
            ImGui.GetWindowDrawList().AddCircleFilled(p, 5 * S, on ? Shade(0xFF6BC46Bu) : Shade(0xFF6A6560u), 16);
            ImGui.Dummy(new Vector2(14 * S, ImGui.GetFrameHeight())); ImGui.SameLine();
        }

        private int page;
        private const float StripHeight = 46, MenuWidth = 116;
        private readonly WindowSystem windows = new WindowSystem("EnsembleLights");
        private readonly MainWindow window;
        private bool open { get { return window.IsOpen; } set { window.IsOpen = value; } }
        // Opens the window and unfolds it if it was minimised.
        private void Reveal() { window.IsOpen = true; window.Unfold = true; }

        // A standard Dalamud window: the title bar, minimise, pin, click-through and close all come from Dalamud.
        private sealed class MainWindow : Window {
            private readonly Plugin plugin;
            internal bool Unfold;
            internal MainWindow(Plugin plugin) : base("Ensemble Lights###EnsembleLightsWindow", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse) {
                this.plugin = plugin;
                Size = new Vector2(740, 620); SizeCondition = ImGuiCond.FirstUseEver;
                SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(640, 360), MaximumSize = new Vector2(4000, 4000) };
            }
            public override void PreDraw() {
                float opacity = Math.Max(.3f, Math.Min(1, plugin.preferences.WindowOpacity));
                BgAlpha = opacity;
                if (Unfold) { ImGui.SetNextWindowCollapsed(false, ImGuiCond.Always); Unfold = false; }
                foreach (var c in Theme) ImGui.PushStyleColor(c.Key, c.Value);
                foreach (var c in TitleColours) ImGui.PushStyleColor(c.Key, new Vector4(c.Value.X, c.Value.Y, c.Value.Z, opacity));
                ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 8 * S);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
            }
            public override void PostDraw() { ImGui.PopStyleVar(2); ImGui.PopStyleColor(Theme.Length + TitleColours.Length); }
            public override void Draw() {
                // Set here, not before the window starts, so the title bar keeps its normal size.
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 5) * S);
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8) * S);
                ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(7, 3) * S);
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 7 * S);
                ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 7 * S);
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 7 * S);
                try { plugin.Frame(); } finally { ImGui.PopStyleVar(6); }
            }
        }

        private void Frame() {
            bool warning = !preferences.FlashWarningAnswered && (watching || host);
            float top = ImGui.GetCursorPosY() - ImGui.GetStyle().WindowPadding.Y;
            if (!warning) { ModeStrip(top); top += StripHeight * S; }
            bool menu = !warning && !watching && host;
            if (menu) Menu(top);
            ImGui.SetCursorPos(new Vector2(menu ? MenuWidth * S : 1, top));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(18, 8) * S);
            // Leave the rounded corners of the window free.
            bool shown = ImGui.BeginChild("content" + (warning ? "warning" : watching ? "watch" : !host ? "other" : MenuNames[page]), ImGui.GetWindowSize() - ImGui.GetCursorPos() - new Vector2(2, 12 * S), false, ImGuiWindowFlags.AlwaysUseWindowPadding);
            ImGui.PopStyleVar(1);
            try {
                if (!shown) return;
                if (warning) WarningScreen();
                else if (watching) WatchScreen();
                else if (!host) OtherClientScreen();
                else if (page == 0) SetupPage();
                else if (page == 1) VisualsPage();
                else TrackPage();
            } finally { ImGui.EndChild(); }
        }

        // Under the title bar: the audience/band switch, beside small light beams in the colours of the current look.
        private void ModeStrip(float top) {
            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetWindowPos() + new Vector2(0, top); float w = ImGui.GetWindowSize().X, h = StripHeight * S, button = 112 * S;
            var look = cue.Look;
            if (look != null) {
                var beams = new[] { look.Wash, look.Notes, look.Bars, look.Notes, look.Wash };
                for (int i = 0; i < beams.Length; i++) {
                    var lamp = p + new Vector2(w - (230 - i * 46) * S, 0);
                    float lean = (i - 2) * 7 * S;
                    dl.AddQuadFilled(lamp + new Vector2(-3 * S, 0), lamp + new Vector2(3 * S, 0), lamp + new Vector2(lean + 17 * S, h), lamp + new Vector2(lean - 17 * S, h), U32(beams[i], .16f));
                }
            }
            dl.AddLine(p + new Vector2(0, h), p + new Vector2(w, h), U32(new Vector3(.23f, .27f, .37f), 1), 1);
            ImGui.SetCursorPos(new Vector2(10 * S, top + (h - ImGui.GetFrameHeight()) / 2));
            if (Pick("Watching", watching, false, "I'm in the audience: see the lights for a band playing near me.", button) && !watching) SetMode("watch");
            ImGui.SameLine(0, 4 * S);
            if (Pick("In the band", !watching, false, "I'm performing: run the light show for my own band.", button) && watching) SetMode("perform");
        }

        private static readonly string[] MenuNames = { "Setup", "Visuals", "Tracks" };
        private static readonly string[] MenuTips = { "Switch the show on, place the rig and set the timing.", "Everything you see: colours, shape, size and single lights.", "Choose what each track lights up." };
        private void Menu(float top) {
            var dl = ImGui.GetWindowDrawList(); var p = ImGui.GetWindowPos();
            float w = MenuWidth * S, h = 36 * S;
            for (int i = 0; i < MenuNames.Length; i++) {
                ImGui.SetCursorPos(new Vector2(10 * S, top + 12 * S + i * (h + 4 * S)));
                var at = ImGui.GetCursorScreenPos(); var size = new Vector2(w - 14 * S, h);
                if (ImGui.InvisibleButton("page" + i, size, ImGuiButtonFlags.None)) page = i;
                bool over = ImGui.IsItemHovered(); Tip(MenuTips[i]);
                if (page == i) {
                    dl.AddRectFilled(at, at + size, U32(new Vector3(.19f, .255f, .33f), 1), 7 * S);
                    dl.AddRectFilled(at + new Vector2(0, 9 * S), at + new Vector2(3 * S, h - 9 * S), U32(new Vector3(Accent.X, Accent.Y, Accent.Z), 1), 2 * S);
                } else if (over) dl.AddRectFilled(at, at + size, U32(new Vector3(.155f, .185f, .26f), 1), 7 * S);
                dl.AddText(at + new Vector2(14 * S, (h - ImGui.GetFontSize()) / 2), page == i || over ? Shade(0xFFFAF4F0u) : Shade(0xFFD0BDB0u), MenuNames[i]);
            }
        }
        private void OtherClientScreen() {
            Section("This client is not showing the lights");
            ImGui.TextWrapped(hostName.Length > 0 ? hostName + "'s client is showing them." : "Another client is showing them.");
            Note("Only one band client draws the rig, so the others stay fast.");
            HostChooser();
        }

        // ---- Flashing lights warning: shown before any light is drawn ----
        private void WarningScreen() {
            Section("Warning: flashing lights");
            ImGui.TextWrapped("This light show has flashing lights, quick changes in brightness and moving beams. These can cause seizures in people with photosensitive epilepsy, including people who have never had one before.");
            ImGui.Spacing();
            ImGui.TextWrapped("Calm mode takes out the flashes and makes the lights dimmer and slower. It lowers the risk but cannot remove it. If you are photosensitive, the safest choice is to keep the lights off.");
            ImGui.Spacing();
            ImGui.TextWrapped("Stop watching if you feel dizzy or unwell, or notice changes in your vision.");
            ImGui.Spacing();
            float w = (ImGui.GetContentRegionAvail().X - 2 * ImGui.GetStyle().ItemSpacing.X) / 3;
            if (ImGui.Button("Use calm mode", new Vector2(w, 36 * S))) AnswerWarning(true);
            ImGui.SameLine(); if (ImGui.Button("Show full effects", new Vector2(w, 36 * S))) AnswerWarning(false);
            ImGui.SameLine(); if (ImGui.Button("Keep lights off", new Vector2(w, 36 * S))) { if (testing) Test(false); open = false; }
            Note("You can switch calm mode on or off at any time in /elights.");
        }
        private void AnswerWarning(bool calm) { preferences.CalmMode = calm; preferences.FlashWarningAnswered = true; Save(); }
        private void CalmOption() {
            bool calm = preferences.CalmMode;
            if (ImGui.Checkbox("Calm mode", ref calm)) {
                // Going back to the full effects shows the warning again.
                if (calm) preferences.CalmMode = true; else preferences.FlashWarningAnswered = false;
                Changed();
            }
            Tip("No flashes, dimmer lights and slower movement, on this PC only.");
        }

        private void SetMode(string mode) {
            if (localName.Length == 0) return;
            if (testing) Test(false);
            if (preferences.Modes == null) preferences.Modes = new Dictionary<string, string>();
            preferences.Modes[localName] = mode; placed = false; notice = null; nextHostCheck = 0; userOpened = true; audience.Reset(); Changed();
        }

        // ---- Audience: only what changes the viewer's own screen ----
        private void WatchScreen() {
            Section("The show");
            Dot(audience.Key != null && preferences.AudienceMode);
            ImGui.AlignTextToFramePadding();
            ImGui.TextWrapped(!preferences.AudienceMode && !testing ? "The lights are off." : testing && audience.Key == null ? "Showing a preview in front of you." : audience.Key != null ? status ?? "" : "Waiting for a band to start playing near you.");
            bool on = preferences.AudienceMode;
            if (ImGui.Checkbox("Show the lights", ref on)) { preferences.AudienceMode = on; if (!on) audience.Reset(); Changed(); }
            ImGui.SameLine(); CalmOption();
            ImGui.SameLine(); if (Pick(testing ? "Stop preview" : "Preview", testing, false, "Show a sample light show in front of you.")) { placed = false; Test(!testing); notice = null; }

            Section("Match the lights to the music");
            Note("Press this before the band starts a song, then wait for the song to begin. Once is enough, unless the lights seem off later. Your other game sounds go quiet for up to 25 seconds while it listens.");
            if (ImGui.Button(audienceCalibration != null ? "Cancel" : preferences.AudienceCalibrated ? "Match again" : "Match to the music", Vector2.Zero)) {
                if (!preferences.AudienceMode) { preferences.AudienceMode = true; Changed(); }
                ToggleAudienceCalibration();
            }
            if (audienceCalibration != null) ImGui.TextWrapped(audienceCalibration.Status);
            else if (notice != null) ImGui.TextWrapped(notice);
            Row("Or by hand");
            if (ImGui.Button("Lights are early", Vector2.Zero)) { preferences.AudienceOffsetMs = Math.Min(HostDelay.MaxMs, preferences.AudienceOffsetMs + 50); Changed(); }
            Tip("Makes the lights 50 ms later.");
            ImGui.SameLine(); if (ImGui.Button("Lights are late", Vector2.Zero)) { preferences.AudienceOffsetMs = Math.Max(-1000, preferences.AudienceOffsetMs - 50); Changed(); }
            Tip("Makes the lights 50 ms earlier.");
            ImGui.SameLine(); ImGui.TextUnformatted((int)preferences.AudienceOffsetMs + " ms");

            Section("Your view");
            Note("These change only your own screen.");
            var v = preferences.Watch;
            Slide("Brightness", ref v.Brightness, .2f, 2.5f, "%.2f", "How bright the beams are.");
            RigSize(ref v.Size, v);
            OpacitySlider();
            if (listener.Error != null) ImGui.TextWrapped(listener.Error);
            if (view.Error != null) ImGui.TextWrapped(view.Error);
        }
        private void OpacitySlider() {
            float percent = preferences.WindowOpacity * 100;
            if (Slide("Window opacity", ref percent, 30, 100, "%.0f%%", "How solid the background of this window is. Text and buttons stay easy to read.")) preferences.WindowOpacity = Math.Max(.3f, Math.Min(1, percent / 100));
            if (ImGui.Checkbox("Display on startup", ref preferences.ShowOnStartup)) Changed();
            Tip("Opens this window by itself when you log in. /elights opens it any time.");
        }
        private void RigSize(ref float size, ViewOptions v) {
            Slide("Rig size", ref size, .3f, 2.5f, "%.2f", "Size of the whole rig. 1.00 is the normal size.");
            Slide("Rig height", ref v.Height, -1f, 10f, "%+.1f m", "Raises or lowers everything that hangs. The floor beams stay on the ground.");
            if (v.Height != 0) { ImGui.SameLine(); if (ImGui.Button("Reset##height", Vector2.Zero)) { v.Height = 0; Changed(); } }
            Row("Amount of lights");
            string[] names = { "Small", "Medium", "Full" }, tips = { "One row of trusses.", "Two rows of trusses.", "All three rows of trusses." };
            for (int i = 0; i < 3; i++) { if (i > 0) ImGui.SameLine(); if (Pick(names[i] + "##amount", v.Rows == i + 1, false, tips[i])) { v.Rows = i + 1; Changed(); } }
            Row("Show");
            if (ImGui.Checkbox("Trusses", ref v.Trusses)) Changed();
            ImGui.SameLine(); bool unlit = !v.HideUnlit;
            if (ImGui.Checkbox("Lights that are off", ref unlit)) { v.HideUnlit = !unlit; Changed(); }
        }

        private void Delay(int step) { preferences.LightDelayMs = Math.Max(0, Math.Min(HostDelay.MaxMs, preferences.LightDelayMs + step)); Changed(); }

        // ---- Visuals: everything that changes how the show looks, on one page ----
        private void VisualsPage() {
            ImGui.Dummy(new Vector2(1, 2 * S));
            bool auto = preferences.AutoLook && preferences.AutoFormation && preferences.AutoBars;
            if (ImGui.Checkbox("Auto show", ref auto)) { preferences.AutoLook = preferences.AutoFormation = preferences.AutoBars = auto; Changed(); }
            Tip("Shapes, bar movement and colours follow the music. Choosing any of them yourself turns that part of it off.");
            ImGui.SameLine(); if (Pick(testing ? "Stop test" : "Test pattern", testing, false, "Play the built-in test song to see the rig without the band.")) Test(!testing);

            if (Fold("Colours and brightness")) ColourSection();
            if (Fold("Shape and movement")) ShapeSection();
            if (Fold("Size and height")) RigSize(ref preferences.Size, preferences.Stage);
            if (Fold("Switch lights on or off")) LightsSection();
            ImGui.Dummy(new Vector2(1, 6 * S));
        }

        private static readonly string[] ShapeTips = {"Level all trusses.", "Raise the outside ends.", "Raise the centre into a peak.", "Curve upward at the sides.", "Curve upward in the centre.", "Cross the high and low rows.", "Alternate the heights of adjacent trusses.", "Run a travelling wave through the trusses."};
        private static readonly string[] BarTips = {"Aim the bars together.", "Spread the bars outward.", "Alternate the tilt of adjacent bars.", "Roll the tilt across the grid.", "Rotate the bars continuously."};
        private void ShapeSection() {
            Row("Truss shape");
            if (Pick("Auto##shape", preferences.AutoFormation, false, "The shape follows the music.")) { preferences.AutoFormation = true; Changed(); }
            for (int i = 0; i < Design.FormationNames.Length; i++) {
                string label = Design.FormationNames[i] + "##shape";
                Flow(label, 150 * S);
                bool current = (int)cue.Formation == i;
                if (Pick(label, current && !preferences.AutoFormation, current && preferences.AutoFormation, ShapeTips[i])) { preferences.AutoFormation = false; preferences.Formation = i; Changed(); }
            }
            Slide("Truss speed", ref preferences.TrussSpeed, .1f, 4f, "%.2f x", "How fast the trusses move to a new shape. 1.00 is normal.");
            Row("Movement");
            if (ImGui.Checkbox("Extra wave", ref preferences.VerticalWave)) Changed();
            Tip("Adds a slow rise and fall to any shape.");
            ImGui.SameLine(); ImGui.Checkbox("Hold still", ref motionPaused);
            Tip("Freezes the trusses and beams where they are. Notes, colours and flashes keep playing.");
            Row("Pixel bars");
            if (Pick("Auto##bars", preferences.AutoBars, false, "The bars follow the music.")) { preferences.AutoBars = true; Changed(); }
            for (int i = 0; i < Design.BarModeNames.Length; i++) {
                string label = Design.BarModeNames[i] + "##bars";
                Flow(label, 150 * S);
                bool current = (int)cue.BarMode == i;
                if (Pick(label, current && !preferences.AutoBars, current && preferences.AutoBars, BarTips[i])) { preferences.AutoBars = false; preferences.BarMode = i; Changed(); }
            }
        }

        private void LightsSection() {
            Note("Click a light in the picture, or use the group buttons under it. A red line means it is off.");
            var dl = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            float width = ImGui.GetContentRegionAvail().X, height = 290 * S;
            dl.AddRectFilled(origin, origin + new Vector2(width, height), Shade(0xFF261A15u), 8 * S);
            Func<float, float, Vector2> at = (x, y) => origin + new Vector2((x + 8.2f) / 16.4f * width, height - 26 - y / 9.2f * (height - 40));
            float unit = width / 16.4f;
            // Mother grid and hoist lines.
            dl.AddLine(at(-7, StageRig.MotherHeight), at(7, StageRig.MotherHeight), Shade(0xFF5A5A5Au), 3);
            string hovered = null;
            for (int row = Design.Rows - 1; row >= 0; row--) {
                for (int s = 0; s < Design.SticksPerRow; s++) {
                    int g = row * Design.SticksPerRow + s;
                    float x = StageRig.StickX(g), y = StageRig.RowHeight[row] + rig.StickRise[g], th = rig.StickRoll[g];
                    var along = new Vector2((float)Math.Cos(th), (float)Math.Sin(th));
                    var normal = new Vector2(-along.Y, along.X);
                    Func<float, float, Vector2> on = (u, v) => at(x + along.X * u + normal.X * v, y + along.Y * u + normal.Y * v);
                    uint steel = row == 0 ? Shade(0xFF9A9A9Au) : row == 1 ? Shade(0xFF7A7A7Au) : Shade(0xFF5E5E5Eu);
                    dl.AddLine(on(-1.2f, 0), new Vector2(on(-1.2f, 0).X, at(0, StageRig.MotherHeight).Y), Shade(0xFF3A3A3Au), 1);
                    dl.AddLine(on(1.2f, 0), new Vector2(on(1.2f, 0).X, at(0, StageRig.MotherHeight).Y), Shade(0xFF3A3A3Au), 1);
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
                        dl.AddCircle(c, r, off ? Shade(0xFF3030D0u) : Shade(0xFF505050u), 16, off ? 2 : 1);
                        if (off) dl.AddLine(c - new Vector2(r, -r) * .7f, c + new Vector2(r, -r) * .7f, Shade(0xFF3030D0u), 2);
                        if (row == 0 && preferences.ShowNoteNames) dl.AddText(c + new Vector2(-4, r + 2), Shade(0xFFB0B0B0u), Design.NoteNames[key]);
                        if (Hotspot("head" + id, c, new Vector2(r, r), id, off)) hovered = (preferences.ShowNoteNames ? NoteName(show.NoteBase + row * 12 + key) + " head" : "Head " + (row * Design.Keys + key + 1)) + (off ? " (off)" : "") + ". Click to switch it " + (off ? "on." : "off.");
                    }
                }
                if (preferences.ShowNoteNames) dl.AddText(at(-8.1f, StageRig.RowHeight[row] + rig.StickRise[row * Design.SticksPerRow] - .35f), Shade(0xFF909090u), NoteName(show.NoteBase + row * 12));
            }
            for (int i = 0; i < Design.Spots; i++) {
                int id = Design.SpotId(i);
                bool off = preferences.Disabled.Contains(id);
                var c = at(StageRig.SpotX[i], .2f);
                float level = rig.LiveLevel[id];
                if (level > .05f) dl.AddLine(c, c + new Vector2((StageRig.SpotX[i] < 0 ? -1 : 1) * 18 * (.4f + rig.MotionFan), -40), U32(rig.LiveColor[id], level * .8f), 4);
                dl.AddTriangleFilled(c + new Vector2(-7, 6), c + new Vector2(7, 6), c + new Vector2(0, -8), U32(Vector3.Lerp(new Vector3(.2f), rig.LiveColor[id], level), 1));
                if (off) dl.AddLine(c + new Vector2(-7, 6), c + new Vector2(7, -8), Shade(0xFF3030D0u), 2);
                if (Hotspot("spot" + i, c, new Vector2(8, 8), id, off)) hovered = "Floor beam " + (i + 1) + (off ? " (off)" : "") + ". Click to switch it " + (off ? "on." : "off.");
            }
            ImGui.SetCursorScreenPos(origin);
            ImGui.Dummy(new Vector2(width, height));
            if (hovered != null) ImGui.SetTooltip(hovered);
            Row("Groups");
            Func<IEnumerable<int>, int[]> ids = x => x.ToArray();
            GroupSwitch("Low row", ids(Enumerable.Range(0, Design.Keys).Select(k => Design.HeadId(0, k))), true);
            GroupSwitch("Middle row", ids(Enumerable.Range(0, Design.Keys).Select(k => Design.HeadId(1, k))), false);
            GroupSwitch("High row", ids(Enumerable.Range(0, Design.Keys).Select(k => Design.HeadId(2, k))), false);
            GroupSwitch("Pixel bars", ids(Enumerable.Range(0, Design.Sticks).Select(Design.BarId)), false);
            GroupSwitch("Floor beams", ids(Enumerable.Range(0, Design.Spots).Select(Design.SpotId)), false);
            GroupSwitch("Flash blocks", ids(Enumerable.Range(0, Design.Blocks).Select(Design.BlockId)), false);
            Row("Picture");
            if (ImGui.Checkbox("Note names", ref preferences.ShowNoteNames)) Changed();
            ImGui.SameLine(); if (ImGui.Button("Switch everything on", Vector2.Zero)) { preferences.Disabled.Clear(); Changed(); }
        }
        private bool Hotspot(string id, Vector2 center, Vector2 half, int fixture, bool off) {
            ImGui.SetCursorScreenPos(center - half);
            ImGui.InvisibleButton(id, half * 2 + new Vector2(1, 1), ImGuiButtonFlags.None);
            if (ImGui.IsItemClicked()) { if (off) preferences.Disabled.Remove(fixture); else preferences.Disabled.Add(fixture); Changed(); }
            return ImGui.IsItemHovered();
        }
        private void GroupSwitch(string label, int[] ids, bool first) {
            bool anyOn = ids.Any(i => !preferences.Disabled.Contains(i));
            if (!first) Flow(label, 150 * S);
            if (Pick(label + "##group", anyOn, false, anyOn ? "On. Click to switch this group off." : "Off. Click to switch this group on.")) {
                foreach (var i in ids) { if (anyOn) preferences.Disabled.Add(i); else preferences.Disabled.Remove(i); }
                Changed();
            }
        }

        private void ColourSection() {
            bool auto = preferences.AutoLook;
            if (ImGui.Checkbox("Auto colours: cool colours for slow songs, warm for lively ones", ref auto)) { preferences.AutoLook = auto; Changed(); }
            var dl = ImGui.GetWindowDrawList();
            float gap = ImGui.GetStyle().ItemSpacing.X, width = (ImGui.GetContentRegionAvail().X - 3 * gap) / 4;
            var size = new Vector2(width, 54 * S);
            for (int i = 0; i < Design.Looks.Length; i++) {
                if (i % 4 != 0) ImGui.SameLine();
                var look = Design.Looks[i];
                var p = ImGui.GetCursorScreenPos();
                bool current = preferences.AutoLook ? show.AutoLook == i : preferences.Palette == null && preferences.LookIndex == i;
                if (ImGui.InvisibleButton("look" + i, size, ImGuiButtonFlags.None)) {
                    preferences.AutoLook = false; preferences.LookIndex = i; preferences.Palette = null; preferences.ByNote = look.ByNote; Changed();
                }
                bool hover = ImGui.IsItemHovered();
                dl.AddRectFilled(p, p + size, hover ? Shade(0xFF58402Fu) : Shade(0xFF4A352Cu), 5 * S);
                if (current) dl.AddRect(p, p + size, U32(new Vector3(Heading.X, Heading.Y, Heading.Z), 1), 5 * S, ImDrawFlags.None, 2 * S);
                dl.AddText(p + new Vector2(9, 6) * S, Shade(0xFFEDE8E6u), look.Name);
                var chips = new[] { look.Notes, look.Wash, look.Bars, look.Spots, look.Flash };
                float chip = (width - 18 * S) / chips.Length;
                for (int c = 0; c < chips.Length; c++) {
                    var q = p + new Vector2(9 * S + c * chip, 30 * S);
                    if (look.ByNote && c == 0) for (int k = 0; k < 6; k++) dl.AddRectFilled(q + new Vector2(k * (chip - 3 * S) / 6, 0), q + new Vector2((k + 1) * (chip - 3 * S) / 6, 15 * S), U32(Design.NoteHue(k * 2), 1));
                    else dl.AddRectFilled(q, q + new Vector2(chip - 3 * S, 15 * S), U32(chips[c], 1), 3 * S);
                }
            }
            Note("Or click a colour to change it yourself. This turns Auto off.");
            var mine = preferences.AutoLook ? Design.Looks[show.AutoLook].Copy() : preferences.CurrentLook();
            bool changed = false;
            changed |= ImGui.ColorEdit3("Notes", ref mine.Notes, ImGuiColorEditFlags.NoInputs); ImGui.SameLine();
            changed |= ImGui.ColorEdit3("Wash", ref mine.Wash, ImGuiColorEditFlags.NoInputs); ImGui.SameLine();
            changed |= ImGui.ColorEdit3("Bars", ref mine.Bars, ImGuiColorEditFlags.NoInputs); ImGui.SameLine();
            changed |= ImGui.ColorEdit3("Floor beams", ref mine.Spots, ImGuiColorEditFlags.NoInputs); ImGui.SameLine();
            changed |= ImGui.ColorEdit3("Flash", ref mine.Flash, ImGuiColorEditFlags.NoInputs);
            bool byNote = mine.ByNote;
            if (ImGui.Checkbox("Rainbow: a different colour for each note", ref byNote)) { mine.ByNote = byNote; changed = true; }
            if (changed) { preferences.AutoLook = false; preferences.Store(mine); Changed(); }
            Slide("Brightness", ref preferences.Brightness, .2f, 2.5f, "%.2f", "How bright the beams are.");
            Slide("Beam length", ref preferences.Reach, .6f, 2.5f, "%.2f", "How far the beams reach.");
        }

        // ---- Tracks: who drives what, editable during playback ----
        private void TrackPage() {
            Section("What each track lights up");
            if (parts.Length == 0) Note("Load a song in MidiBard, or start the test pattern on the Visuals page.");
            else {
                Note("Changes apply at once and are remembered for this song. Point at a track to see why it was set that way.");
                if (ImGui.BeginTable("tracks", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit, Vector2.Zero, 0)) {
                    ImGui.TableSetupColumn("Track", ImGuiTableColumnFlags.WidthStretch, 0, 0);
                    for (int k = 0; k < 5; k++) ImGui.TableSetupColumn(Columns[k], ImGuiTableColumnFlags.None, 0, 0);
                    ImGui.TableSetupColumn("Performer", ImGuiTableColumnFlags.None, 0, 0);
                    ImGui.TableHeadersRow();
                    for (int i = 0; i < parts.Length && i < router.Targets.Length; i++) TrackRow(i);
                    ImGui.EndTable();
                }
                if (ImGui.Button("Back to auto for this song", Vector2.Zero)) { router.ResetSong(preferences, parts.Length); Changed(); }
            }

            Section("Note lights");
            Row("Each row shows");
            if (ImGui.RadioButton("One octave", !preferences.AllOctaves)) { preferences.AllOctaves = false; Changed(); }
            Tip("The low row is " + NoteName(show.NoteBase) + " to " + NoteName(show.NoteBase + 11) + ", and each row above is an octave higher.");
            ImGui.SameLine(); if (ImGui.RadioButton("Every octave", preferences.AllOctaves)) { preferences.AllOctaves = true; Changed(); }
            Tip("All C's light together, all D's together, and so on.");

            Section("Flash when tracks play together");
            Row("Tracks needed");
            int need = preferences.UnisonParts;
            if (ImGui.SliderInt("##unison", ref need, 2, 6, "%d", ImGuiSliderFlags.None)) { preferences.UnisonParts = need; Changed(); }
            Tip("How many tracks must play the same rhythm before the flash blocks fire.");
            Row("Steady beats");
            bool pulseOff = preferences.IgnorePulse;
            if (ImGui.Checkbox("Ignore", ref pulseOff)) { preferences.IgnorePulse = pulseOff; Changed(); }
            Tip("Stops plain repeated beats from setting off the flashes.");
            if (preferences.Channels.Count > 0) {
                Section("Channel rules for every song");
                ImGui.TextWrapped(string.Join(", ", preferences.Channels.OrderBy(c => c.Key).Select(c => "channel " + c.Key + ": " + Describe((Target)c.Value))));
                Note("Remove one with /elights map <channel> none.");
            }
        }
        private static readonly string[] Columns = { "Notes", "Wash", "Bars", "Floor", "Flash" };
        private static string Capital(string s) { return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }
        private void TrackRow(int i) {
            var part = parts[i];
            bool active = part.Active(activeParty);
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            float pulse = preferences.CalmMode ? (active && songClock >= 0 ? .5f : 0) : Activity(part);
            var dot = ImGui.GetCursorScreenPos() + new Vector2(7 * S, ImGui.GetFrameHeight() / 2);
            ImGui.GetWindowDrawList().AddCircleFilled(dot, 4 * S, U32(Vector3.Lerp(new Vector3(.3f), new Vector3(.95f, .7f, .35f), pulse), 1), 12);
            ImGui.Dummy(new Vector2(14 * S, ImGui.GetFrameHeight())); ImGui.SameLine();
            ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(part.Index + 1 + "  " + part.Name);
            Tip("Channel " + string.Join("/", part.Lanes.Select(l => l.Channel)) + "\n" + Capital(router.Source[i] ?? ""));
            for (int k = 0; k < 5; k++) {
                ImGui.TableSetColumnIndex(1 + k);
                var t = Design.Targets[k];
                bool on = (router.Targets[i] & t) != 0;
                if (ImGui.Checkbox("##t" + i + "_" + k, ref on)) { router.Set(preferences, parts, i, on ? router.Targets[i] | t : router.Targets[i] & ~t); Changed(); }
            }
            ImGui.TableSetColumnIndex(6);
            ImGui.AlignTextToFramePadding();
            ImGui.PushStyleColor(ImGuiCol.Text, Muted);
            ImGui.TextUnformatted(active ? "Playing" : !part.Enabled ? "Disabled" : part.Owners.Length == 0 ? "Nobody" : "Not in party");
            ImGui.PopStyleColor(1);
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

        // ---- Setup: switch the show on, place it, time it, and choose who draws it ----
        private void SetupPage() {
            Section("The show");
            Dot(songClock >= 0);
            ImGui.AlignTextToFramePadding();
            ImGui.TextWrapped((string.IsNullOrEmpty(song) ? "" : song + "  -  ") + (status ?? ""));
            bool on = preferences.RigEnabled;
            if (ImGui.Checkbox("Show the lights", ref on)) { preferences.RigEnabled = on; Changed(); }
            ImGui.SameLine(); CalmOption();

            Section("Position");
            Note("Stand where the band plays, face the audience, then place the rig.");
            if (ImGui.Button("Place rig here", Vector2.Zero)) Place(false);
            ImGui.SameLine(); if (ImGui.Button("Turn around", Vector2.Zero)) Turn();
            Tip("Turns the rig 180 degrees and remembers it.");

            Section("Timing");
            Note("If the lights run ahead of the sound, add delay. Calibrating measures it for you: press it before you start a song.");
            Row("Light delay");
            foreach (int step in new[] { -50, -10 }) { if (ImGui.Button(step + "##delay", Vector2.Zero)) Delay(step); Tip("Lights " + -step + " ms earlier."); ImGui.SameLine(); }
            ImGui.TextUnformatted((int)preferences.LightDelayMs + " ms");
            foreach (int step in new[] { 10, 50 }) { ImGui.SameLine(); if (ImGui.Button("+" + step + "##delay", Vector2.Zero)) Delay(step); Tip("Lights " + step + " ms later."); }
            Row("Measure it");
            if (ImGui.Button(calibration != null ? "Cancel" : preferences.AudioCalibrated ? "Calibrate again" : "Calibrate", Vector2.Zero)) ToggleCalibration();
            Tip("Press before playback. Other game sounds go quiet until the opening notes are matched, then return.");
            if (calibration == null) {
                ImGui.SameLine(); if (ImGui.Button("Tap first note", Vector2.Zero)) CalibrateHost();
                Tip("Start a song and click when you hear its first note.");
            } else ImGui.TextWrapped(calibration.Status);
            if (notice != null) { ImGui.Spacing(); ImGui.TextWrapped(notice); }

            HostChooser();
            Section("This window");
            OpacitySlider();
            ImGui.Spacing();
            if (ImGui.CollapsingHeader("Commands", ImGuiTreeNodeFlags.None)) Note("/elights opens this window. You can add: place, turn, test, auto, show, hide, size <0.3-2.5>, or map <channel> <notes|wash|bars|spots|flash|none>.");
            if (ImGui.CollapsingHeader("Technical details", ImGuiTreeNodeFlags.None)) {
                ImGui.TextUnformatted(string.Format(CultureInfo.InvariantCulture, "{0:0.00} ms per frame, {1} triangles, {2:0} fps", cost, faces, fps));
                ImGui.TextUnformatted(show.Playing + " parts playing, section: " + (show.Section == 0 ? "quiet" : show.Section == 1 ? "building" : "peak"));
                ImGui.TextUnformatted("Band hits " + show.Hits + ", unison flashes " + show.UnisonFlashes + ", big flashes " + show.BigFlashes);
            }
            if (view.Error != null) ImGui.TextWrapped(view.Error);
        }
        private void HostChooser() {
            Section("Which client shows the lights");
            string current = preferences.Host ?? "";
            string leader = "Party leader" + (current.Length == 0 && hostName.Length > 0 ? " (" + hostName + ")" : "");
            var names = new List<string>(members);
            if (localName.Length > 0 && !names.Contains(localName)) names.Insert(0, localName);
            if (current.Length > 0 && current != "*" && !names.Contains(current)) names.Add(current);
            Func<string, string> label = name => name + (name == localName ? " (this client)" : "");
            Row("Client");
            if (ImGui.BeginCombo("##host", current.Length == 0 ? leader : current == "*" ? "Every client" : label(current), ImGuiComboFlags.HeightLargest)) {
                if (ImGui.Selectable(leader + "##leader", current.Length == 0)) { preferences.Host = ""; Changed(); }
                foreach (var name in names) if (ImGui.Selectable(label(name) + "##client", current == name)) { preferences.Host = name; Changed(); }
                if (ImGui.Selectable("Every client##all", current == "*")) { preferences.Host = "*"; Changed(); }
                Tip("Each client draws its own copy, which is slow with many clients.");
                ImGui.EndCombo();
            }
        }
    }
}
