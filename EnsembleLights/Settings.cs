using System.Collections.Generic;
using System.Numerics;

namespace EnsembleLights {
    // How much of the rig to draw, and how.
    internal sealed class ViewOptions {
        public float Size = 1, Brightness = 1.3f;
        // Metres added to the height of everything that hangs.
        public float Height;
        public int Rows = 3;
        public bool Trusses = true, HideUnlit;
    }

    internal sealed class Preferences {
        public float Size = 1;
        public bool RigEnabled = true;
        // Turns the automatic placement around when the controller faces the band instead of the audience.
        public bool Flip;
        // v0.4 channel groups (0 Wash, 1 Left bar, 2 Right bar, 3 Rear beams); migrated into Channels on load.
        public Dictionary<int,int> Groups = new Dictionary<int,int>();
        // Reusable channel rules: channel -> Target flags.
        public Dictionary<int,int> Channels = new Dictionary<int,int>();
        // Per-song track choices: "display name |track count" -> track index -> Target flags.
        public Dictionary<string, Dictionary<int,int>> Songs = new Dictionary<string, Dictionary<int,int>>();
        public HashSet<int> Disabled = new HashSet<int>();

        public bool AutoLook = true, AutoFormation = true, AutoBars = true;
        public int LookIndex, Formation, BarMode;
        // Current colours (Notes, Wash, Bars, Spots, Flash as RGB triples) once the user has picked or edited a look.
        public float[] Palette;
        public bool ByNote;

        public bool AllOctaves;
        public float TrussSpeed = 1;
        public bool VerticalWave;
        public int UnisonParts = 3;
        public bool IgnorePulse = true;
        public float Brightness = 1.3f, Reach = 1.25f;
        // Which client draws the rig: "" = the party leader's client, "*" = every client, otherwise a character name.
        public string Host = "";
        // Character name -> "watch" or "perform". Without an entry, clients with MidiBard perform and others watch.
        public Dictionary<string,string> Modes = new Dictionary<string,string>();
        // Row count, trusses and unlit fixtures for the band's own rig (its size and brightness are above).
        public ViewOptions Stage = new ViewOptions();
        // Everything an audience member can change. None of it reaches the performers.
        public ViewOptions Watch = new ViewOptions();
        public bool Welcomed, AudienceCalibrated;
        // No lights are drawn until the flashing lights warning has been answered.
        public bool FlashWarningAnswered;
        // No flashes, slow changes, less brightness, slow movement.
        public bool CalmMode;
        // Sections folded away on the Visuals page.
        public HashSet<string> Folded = new HashSet<string>();
        // Open the window by itself after logging in. /elights opens it either way.
        public bool ShowOnStartup;
        // Background opacity of the /elights window.
        public float WindowOpacity = 1;
        // Note names on the rig map.
        public bool ShowNoteNames = true;
        // Audience mode: draw the show from the bard notes this game receives.
        public bool AudienceMode = true;
        public float AudienceOffsetMs = 0;
        // MidiBard sends notes early to cover instrument and network lag; the lights wait this long so they land with the sound.
        public bool AudioCalibrated;
        public float LightDelayMs = 300;

        public void Migrate() {
            if (Groups == null || Groups.Count == 0) return;
            Target[] old = { Target.Wash, Target.Bars, Target.Bars, Target.Spots };
            foreach (var g in Groups) if (g.Value >= 0 && g.Value < 4 && !Channels.ContainsKey(g.Key)) Channels[g.Key] = (int)old[g.Value];
            Groups.Clear();
        }

        public Look CurrentLook() {
            if (Palette == null || Palette.Length != 15) return Design.Looks[LookIndex % Design.Looks.Length].Copy();
            var v = new Vector3[5];
            for (int i = 0; i < 5; i++) v[i] = new Vector3(Palette[i * 3], Palette[i * 3 + 1], Palette[i * 3 + 2]);
            return new Look("Custom", false, v[0], v[1], v[2], v[3], v[4], ByNote);
        }
        public void Store(Look look) {
            var v = new[] { look.Notes, look.Wash, look.Bars, look.Spots, look.Flash };
            Palette = new float[15];
            for (int i = 0; i < 5; i++) { Palette[i * 3] = v[i].X; Palette[i * 3 + 1] = v[i].Y; Palette[i * 3 + 2] = v[i].Z; }
            ByNote = look.ByNote;
        }
    }
}
