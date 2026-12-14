using System;
using System.Collections.Generic;
using System.Linq;

namespace EnsembleLights {
    // Auto show: decides which lights each track drives from what the track plays.
    //   Kick drum, bass          -> Spots (deck beams pulse with the low end)
    //   Snare                    -> Flash (blocks hit on the backbeat)
    //   Hats, cymbals, toms      -> Bars  (pixel shimmer)
    //   Sustained chords         -> Wash  (the grid glows under held harmony)
    //   Short chords / comping   -> Bars  (pitch ripples along the pixel bars)
    //   Melodic lines            -> Notes (the chromatic grid shows every note)
    internal sealed class Role {
        public Target Targets;
        public string Reason;
    }

    internal static class Roles {
        private static bool Has(string name, params string[] words) {
            if (name == null) return false;
            string n = name.ToLowerInvariant();
            return words.Any(w => n.Contains(w));
        }

        public static Role[] Auto(Part[] parts) {
            var roles = new Role[parts.Length];
            var pitched = new List<int>();
            for (int i = 0; i < parts.Length; i++) {
                var p = parts[i];
                var lanes = p.Lanes.Where(l => l.Attacks > 0).ToArray();
                if (lanes.Length == 0) { roles[i] = new Role { Targets = Target.None, Reason = "no notes" }; continue; }
                double attacks = lanes.Sum(l => l.Attacks);
                double pitch = lanes.Sum(l => l.PitchSum) / attacks;
                double poly = lanes.Sum(l => l.MeanPolyphony * l.Attacks) / attacks;
                double length = lanes.Sum(l => l.MeanDuration * l.Attacks) / attacks;
                bool percussion = lanes.All(l => l.Channel == 10) || Has(p.Name, "drum", "perc", "kick", "snare", "cymbal", "hat", "tom", "bongo", "conga", "timpani", "cowbell", "shaker");
                if (percussion) {
                    if (Has(p.Name, "kick", "bass drum", "bd") || (!Has(p.Name, "snare", "cymbal", "hat", "tom", "bongo") && pitch <= 37.5))
                        roles[i] = new Role { Targets = Target.Spots, Reason = "kick drum" };
                    else if (Has(p.Name, "snare", "sd", "clap") || (pitch > 37.5 && pitch <= 40.5))
                        roles[i] = new Role { Targets = Target.Flash, Reason = "snare" };
                    else roles[i] = new Role { Targets = Target.Bars, Reason = "cymbals and toms" };
                    continue;
                }
                bool bassName = Has(p.Name, "bass") && !Has(p.Name, "bass drum");
                if (bassName || (pitch < 50 && poly < 1.4)) { roles[i] = new Role { Targets = Target.Spots, Reason = "bass line" }; continue; }
                if (poly >= 1.7 && length >= 450) { roles[i] = new Role { Targets = Target.Wash, Reason = "sustained chords" }; pitched.Add(i); continue; }
                if (poly >= 1.7) { roles[i] = new Role { Targets = Target.Bars, Reason = "rhythm chords" }; pitched.Add(i); continue; }
                roles[i] = new Role { Targets = Target.Notes, Reason = "melody" };
                pitched.Add(i);
            }
            // Every show needs something on the chromatic grid and something holding the wash.
            if (!roles.Any(r => r != null && (r.Targets & Target.Notes) != 0) && pitched.Count > 0) {
                int lead = pitched.OrderByDescending(i => parts[i].Lanes.Sum(l => l.PitchSum) / Math.Max(1, parts[i].Lanes.Sum(l => l.Attacks))).First();
                roles[lead].Targets |= Target.Notes; roles[lead].Reason += ", highest part on the grid";
            }
            if (!roles.Any(r => r != null && (r.Targets & Target.Wash) != 0) && pitched.Count > 0) {
                int pad = pitched.OrderByDescending(i => parts[i].Lanes.Where(l => l.Attacks > 0).Select(l => l.MeanDuration).DefaultIfEmpty(0).Max()).First();
                roles[pad].Targets |= Target.Wash; roles[pad].Reason += ", longest notes hold the wash";
            }
            return roles;
        }
    }

    // Resolves each track's targets: per-song choice > channel rule > auto role.
    internal sealed class Router {
        private object key;
        private string song;
        private Role[] auto = new Role[0];
        public Target[] Targets = new Target[0];
        public string[] Source = new string[0];

        public Role[] AutoRoles { get { return auto; } }

        public void Update(object scoreKey, string songName, Part[] parts, Preferences prefs) {
            if (!ReferenceEquals(scoreKey, key) || auto.Length != parts.Length) {
                key = scoreKey; auto = Roles.Auto(parts);
            }
            song = songName;
            if (Targets.Length != parts.Length) { Targets = new Target[parts.Length]; Source = new string[parts.Length]; }
            Dictionary<int,int> chosen = null;
            if (songName != null) prefs.Songs.TryGetValue(SongKey(songName, parts.Length), out chosen);
            for (int i = 0; i < parts.Length; i++) {
                int value;
                if (chosen != null && chosen.TryGetValue(parts[i].Index, out value)) { Targets[i] = (Target)value; Source[i] = "set for this song"; continue; }
                var mapped = Target.None;
                foreach (var lane in parts[i].Lanes) if (prefs.Channels.TryGetValue(lane.Channel, out value)) mapped |= (Target)value;
                if (mapped != Target.None) { Targets[i] = mapped; Source[i] = "channel rule"; continue; }
                Targets[i] = auto[i].Targets; Source[i] = "auto: " + auto[i].Reason;
            }
        }

        public static string SongKey(string name, int tracks) { return name + " |" + tracks; }

        public void Set(Preferences prefs, Part[] parts, int i, Target value) {
            if (song == null) return;
            var k = SongKey(song, parts.Length);
            Dictionary<int,int> chosen;
            if (!prefs.Songs.TryGetValue(k, out chosen)) prefs.Songs[k] = chosen = new Dictionary<int,int>();
            chosen[parts[i].Index] = (int)value;
        }
        public void ResetSong(Preferences prefs, int tracks) { if (song != null) prefs.Songs.Remove(SongKey(song, tracks)); }
    }
}
