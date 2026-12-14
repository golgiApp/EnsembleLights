using System;
using System.Numerics;

namespace EnsembleLights {
    // What a MIDI track can drive. A track may drive several at once.
    [Flags]
    internal enum Target { None = 0, Notes = 1, Wash = 2, Bars = 4, Spots = 8, Flash = 16 }

    // Truss shapes, after the moving-truss looks Phish's crew name: flat home, V, rooftop, smile, frown, X, stagger, plus a dynamic wave.
    internal enum Formation { Flat, V, Rooftop, Smile, Frown, X, Stagger, Wave }

    // Pixel-bar (TetraX-style) positions: one big sheet, mirrored fan, zigzag, travelling ripple, helicopter spin.
    internal enum BarMode { Sheet, Fan, Zigzag, Ripple, Spin }

    internal sealed class Look {
        public string Name;
        public Vector3 Notes, Wash, Bars, Spots, Flash;
        public bool ByNote, Cool;
        public Look(string name, bool cool, Vector3 notes, Vector3 wash, Vector3 bars, Vector3 spots, Vector3 flash, bool byNote = false) {
            Name = name; Cool = cool; Notes = notes; Wash = wash; Bars = bars; Spots = spots; Flash = flash; ByNote = byNote;
        }
        public Look Copy() { return new Look(Name, Cool, Notes, Wash, Bars, Spots, Flash, ByNote); }
    }

    internal static class Design {
        public static readonly string[] TargetNames = { "Notes", "Wash", "Bars", "Spots", "Flash" };
        public static readonly Target[] Targets = { Target.Notes, Target.Wash, Target.Bars, Target.Spots, Target.Flash };
        public static readonly string[] NoteNames = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        public static readonly string[] FormationNames = { "Flat", "V", "Rooftop", "Smile", "Frown", "X", "Stagger", "Wave" };
        public static readonly string[] BarModeNames = { "Sheet", "Fan", "Zigzag", "Ripple", "Spin" };

        private static Vector3 C(float r, float g, float b) { return new Vector3(r, g, b); }
        // Saturated colours and pastels with little in between, a dirty yellow-white, cool looks for ballads and warm ones for drive.
        public static readonly Look[] Looks = {
            new Look("Deep blue",     true,  C(.20f,.36f,1f),  C(.08f,.14f,.90f), C(.55f,.75f,1f),  C(.88f,.92f,1f),  C(1f,.95f,.85f)),
            new Look("Lavender",      true,  C(.72f,.55f,1f),  C(.36f,.22f,.85f), C(.85f,.70f,1f),  C(.92f,.86f,1f),  C(1f,.95f,.9f)),
            new Look("Sea green",     true,  C(.10f,.92f,.62f),C(.04f,.42f,.55f), C(.55f,1f,.80f),  C(.82f,1f,.92f),  C(.95f,1f,.95f)),
            new Look("Note rainbow",  true,  C(1f,1f,1f),      C(.95f,.55f,.80f), C(.70f,.85f,1f),  C(1f,.97f,.92f),  C(1f,1f,1f), true),
            new Look("Dirty white",   false, C(1f,.90f,.62f),  C(1f,.72f,.30f),  C(1f,.95f,.78f),  C(1f,.92f,.70f),  C(1f,.96f,.85f)),
            new Look("Amber fire",    false, C(1f,.45f,.05f),  C(1f,.18f,.04f),  C(1f,.70f,.20f),  C(1f,.85f,.50f),  C(1f,.95f,.8f)),
            new Look("Magenta teal",  false, C(1f,.15f,.75f),  C(.06f,.68f,.75f), C(1f,.45f,.90f),  C(.40f,1f,.95f),  C(1f,.95f,1f)),
            new Look("Red and white", false, C(1f,.07f,.10f),  C(.80f,0f,.05f),   C(1f,1f,1f),      C(1f,.95f,.90f),  C(1f,1f,1f)),
        };

        // A hue per pitch class for the note-rainbow look.
        public static Vector3 NoteHue(int pitchClass) {
            float h = pitchClass / 12f * 6f;
            int i = (int)h; float f = h - i;
            float q = 1 - f;
            Vector3 c;
            switch (i % 6) {
                case 0: c = C(1, f, 0); break;
                case 1: c = C(q, 1, 0); break;
                case 2: c = C(0, 1, f); break;
                case 3: c = C(0, q, 1); break;
                case 4: c = C(f, 0, 1); break;
                default: c = C(1, 0, q); break;
            }
            return Vector3.Lerp(c, Vector3.One, .18f);
        }

        // Fixture numbering shared by the rig, the engine and the clickable map.
        public const int Rows = 3, Keys = 12, Sticks = 12, SticksPerRow = 4, HeadsPerStick = 3, BarPixels = 8, Spots = 6, Blocks = 4;
        public const int HeadCount = Rows * Keys;
        public const int FixtureCount = HeadCount + Sticks + Spots + Blocks;
        public static int HeadId(int row, int key) { return row * Keys + key; }
        public static int BarId(int stick) { return HeadCount + stick; }
        public static int SpotId(int spot) { return HeadCount + Sticks + spot; }
        public static int BlockId(int block) { return HeadCount + Sticks + Spots + block; }
    }
}
