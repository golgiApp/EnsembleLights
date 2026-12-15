using System;
using System.Collections.Generic;
using System.Linq;

namespace EnsembleLights {
    // Reads the ensemble at three timescales and turns it into lighting intent.
    //   Note:    chromatic grid (Note), pixel ripple (Pixel), deck beam pulses (Spot), snare blocks (Flash).
    //   Phrase:  held harmony (WashHold), group energy, rhythmic unison between tracks (Unison, UnisonFlash).
    //   Section: build (Fan), overall drive (Ensemble), tutti accents (Hit), new unison passages (BigFlash),
    //            and the auto director's truss shape, bar mode and colour look.
    // Everything is derived from the song clock, so a stop, seek or song change resets cleanly.
    internal sealed class Show {
        public const int Rows = Design.Rows, Keys = Design.Keys, Pixels = Design.SticksPerRow * Design.BarPixels, Spots = Design.Spots;

        public readonly float[] Note = new float[Rows * Keys];
        public readonly int[] NotePitch = new int[Rows * Keys];
        public readonly float[] Pixel = new float[Pixels];
        public readonly float[] Spot = new float[Spots];
        public float WashHold, WashPulse, BarHold, SpotHold, Flash;
        public float Hit, Unison, UnisonFlash, BigFlash, Fan, Ensemble;
        public readonly float[] Energy = new float[5];
        public int Playing, Hits, UnisonGroup, UnisonFlashes, BigFlashes, NoteBase = 48;
        public readonly HashSet<int> UnisonParts = new HashSet<int>();
        public double LastHitMs = double.NegativeInfinity;

        // Settings.
        public bool AllOctaves, IgnorePulse = true;
        public int UnisonMin = 3;

        // Auto director output.
        public Formation AutoFormation;
        public BarMode AutoBarMode;
        public int AutoLook;
        public int Section;

        // Tuning, shared with the offline rehearsal.
        public const double HitWindowMs = 90, HitSpacingMs = 450, HitDecayMs = 300, TrailMs = 650, ContrastMs = 1100;
        public const float HitShare = .70f, BusyShare = .5f;
        public const double UnisonWindowMs = 1600, UnisonToleranceMs = 35, UnisonQuietMs = 1500;
        // A big flash needs 4 s without unison before it, and 8 s since the last big flash.
        public const double PassageGapMs = 4000, BigFlashSpacingMs = 8000;
        public const double FormationHoldMs = 16000, SectionHoldMs = 4000;

        private readonly float[] heldTarget = new float[5], density = new float[5];
        private double previous = -1, unisonFlashAt = double.NegativeInfinity, bigFlashAt = double.NegativeInfinity;
        private double lastShared = double.NegativeInfinity, lastUnison = double.NegativeInfinity, newestOnset = double.NegativeInfinity;
        private double sectionSince, formationAt;
        private int pendingSection;
        private readonly int[] cycle = new int[3];
        private float mood;
        private object song;
        private List<double>[] onsetWindows = new List<double>[0];

        public void Clear() {
            Array.Clear(Note, 0, Note.Length); Array.Clear(Pixel, 0, Pixel.Length); Array.Clear(Spot, 0, Spot.Length); Array.Clear(Energy, 0, Energy.Length);
            WashHold = WashPulse = BarHold = SpotHold = Flash = 0;
            Hit = Unison = UnisonFlash = BigFlash = Fan = Ensemble = 0;
            Playing = Hits = UnisonGroup = UnisonFlashes = BigFlashes = 0;
            UnisonParts.Clear();
            LastHitMs = unisonFlashAt = bigFlashAt = lastShared = lastUnison = newestOnset = double.NegativeInfinity;
            previous = -1; sectionSince = 0; formationAt = 0; pendingSection = 0; Section = 0; mood = 0;
            Array.Clear(cycle, 0, cycle.Length);
            AutoFormation = Formation.Flat; AutoBarMode = BarMode.Sheet; AutoLook = 0;
        }

        // ---- Calm mode ----
        // Levels may change by at most this much per second, and never go above CalmCeiling.
        public const float CalmRate = .4f, CalmCeiling = .6f;
        private static float Ease(float value, float target, float dt, float rate) {
            float step = rate * dt, d = target - value;
            return Math.Abs(d) <= step ? target : value + Math.Sign(d) * step;
        }
        // Follows another show without its flashes: hits and flash blocks stay dark and everything else changes slowly.
        public void Soften(Show s, float dt) {
            dt = Math.Min(.1f, Math.Max(0, dt));
            for (int i = 0; i < Note.Length; i++) { Note[i] = Ease(Note[i], s.Note[i] * CalmCeiling, dt, CalmRate); NotePitch[i] = s.NotePitch[i]; }
            for (int i = 0; i < Pixel.Length; i++) Pixel[i] = Ease(Pixel[i], s.Pixel[i] * CalmCeiling * .7f, dt, CalmRate * .5f);
            for (int i = 0; i < Spot.Length; i++) Spot[i] = Ease(Spot[i], s.Spot[i] * CalmCeiling * .7f, dt, CalmRate * .5f);
            WashHold = Ease(WashHold, s.WashHold * CalmCeiling, dt, CalmRate);
            BarHold = Ease(BarHold, s.BarHold * CalmCeiling, dt, CalmRate * .5f);
            SpotHold = Ease(SpotHold, s.SpotHold * CalmCeiling, dt, CalmRate * .5f);
            WashPulse = Flash = Hit = UnisonFlash = BigFlash = 0;
            Fan = Ease(Fan, s.Fan, dt, .05f); Ensemble = Ease(Ensemble, s.Ensemble, dt, .1f); Unison = Ease(Unison, s.Unison, dt, CalmRate);
            NoteBase = s.NoteBase;
        }

        private static float Approach(float value, float target, float dt, float rise, float fall) {
            float tau = target > value ? rise : fall;
            return value + (target - value) * (1 - (float)Math.Exp(-dt / tau));
        }
        private static int Slot(int target) { return target == 1 ? 0 : target == 2 ? 1 : target == 4 ? 2 : target == 8 ? 3 : 4; }

        // key identifies the loaded score; targets[i] says what parts[i] drives; clock is the song position in ms, or negative when stopped.
        public void Update(object key, Part[] parts, Target[] targets, HashSet<ulong> party, double clock) {
            if (clock < 0 || parts == null || parts.Length == 0) { Clear(); song = key; return; }
            // A jump back of more than half a second is a seek or restart; small jitter from clock interpolation is not.
            if (!ReferenceEquals(key, song) || clock < previous - 500) { Clear(); song = key; }
            float dt = previous < 0 ? 0 : (float)Math.Min(.1, Math.Max(0, (clock - previous) / 1000));
            previous = clock;

            Array.Clear(Note, 0, Note.Length); Array.Clear(Pixel, 0, Pixel.Length); Array.Clear(Spot, 0, Spot.Length);
            Array.Clear(heldTarget, 0, 5); Array.Clear(density, 0, 5);
            WashPulse = 0; Flash = 0;

            // The bottom grid row starts at the C at or below the lowest note any Notes track plays.
            int lowest = 127;
            for (int i = 0; i < parts.Length; i++)
                if ((targets[i] & Target.Notes) != 0) foreach (var lane in parts[i].Lanes) if (lane.Attacks > 0) lowest = Math.Min(lowest, lane.MinPitch);
            NoteBase = lowest == 127 ? 48 : lowest / 12 * 12;

            int playing = 0, striking = 0, busy = 0;
            float total = 0;
            if (onsetWindows.Length != parts.Length) { onsetWindows = new List<double>[parts.Length]; for (int i = 0; i < parts.Length; i++) onsetWindows[i] = new List<double>(); }
            double newest = double.NegativeInfinity;

            for (int pi = 0; pi < parts.Length; pi++) {
                var part = parts[pi];
                var window = onsetWindows[pi]; window.Clear();
                if (!part.Active(party)) continue;
                var t = targets[pi];
                double partLast = double.NegativeInfinity, partBefore = double.NegativeInfinity;
                foreach (var lane in part.Lanes) {
                    int at = lane.At(clock);
                    if (at < 0) continue;
                    int earlier = lane.At(clock - HitWindowMs);
                    if (earlier >= 0 && lane.LastAttack[earlier] >= 0) partBefore = Math.Max(partBefore, lane.Edges[lane.LastAttack[earlier]].Ms);
                    // Rhythmic figure of this part over the unison window.
                    int o = lane.OnsetAt(clock);
                    for (int k = o; k >= 0 && clock - lane.Onsets[k] <= UnisonWindowMs; k--) window.Add(lane.Onsets[k]);

                    int held = lane.HeldAfter[at], last = lane.LastAttack[at];
                    float pulse = 0;
                    if (last >= 0) {
                        var e = lane.Edges[last];
                        partLast = Math.Max(partLast, e.Ms);
                        pulse = (float)(Math.Exp(-(clock - e.Ms) / 170.0) * (.35 + .65 * e.Velocity / 127.0));
                    }
                    int before = lane.At(clock - 2000);
                    int recent = lane.AttacksAfter[at] - (before < 0 ? 0 : lane.AttacksAfter[before]);
                    total += recent;
                    foreach (var target in Design.Targets) if ((t & target) != 0) density[Slot((int)target)] += recent;

                    if ((t & Target.Notes) != 0) Notes(lane, at, last, clock);
                    if ((t & Target.Wash) != 0) {
                        WashPulse = Math.Max(WashPulse, pulse);
                        // A chord that releases one note keeps the look up while any note in this lane still sounds.
                        if (held > 0) heldTarget[1] = Math.Max(heldTarget[1], Math.Min(1f, .45f + .14f * held));
                    }
                    if ((t & Target.Bars) != 0) {
                        Ripple(lane, last, clock);
                        if (held > 0) heldTarget[2] = Math.Max(heldTarget[2], Math.Min(1f, .35f + .1f * held));
                    }
                    if ((t & Target.Spots) != 0 && last >= 0) {
                        // Low notes light the outer pair of deck beams, high notes the inner pair, mirrored.
                        var e = lane.Edges[last];
                        int pair = lane.CellOf(e.Pitch, 3);
                        Spot[pair] = Math.Max(Spot[pair], pulse); Spot[Spots - 1 - pair] = Math.Max(Spot[Spots - 1 - pair], pulse);
                        if (held > 0) heldTarget[3] = Math.Max(heldTarget[3], .5f);
                    }
                    if ((t & Target.Flash) != 0 && last >= 0) {
                        var e = lane.Edges[last];
                        Flash = Math.Max(Flash, (float)(Math.Exp(-(clock - e.Ms) / 110.0) * (.4 + .6 * e.Velocity / 127.0)));
                    }
                }
                if (window.Count > 1) window.Sort();
                if (window.Count > 0) newest = Math.Max(newest, window[window.Count - 1]);
                if (clock - partLast < 6000) playing++;
                if (clock - partLast <= HitWindowMs) striking++;
                if (clock - partBefore <= ContrastMs) busy++;
            }

            Playing = playing;
            // Tutti hit: most of the band attacking together out of relative space, not every downbeat of a groove.
            if (playing >= 3 && striking >= Math.Max(3, (int)Math.Ceiling(playing * HitShare)) && busy <= playing * BusyShare && clock - LastHitMs > HitSpacingMs) {
                LastHitMs = clock; Hits++;
            }
            Hit = clock < LastHitMs ? 0 : (float)Math.Exp(-(clock - LastHitMs) / HitDecayMs);

            if (newest > newestOnset) { newestOnset = newest; DetectUnison(parts, clock); }
            if (clock - lastUnison > UnisonQuietMs) { UnisonParts.Clear(); UnisonGroup = 0; }
            UnisonFlash = clock < unisonFlashAt ? 0 : (float)Math.Exp(-(clock - unisonFlashAt) / 200);
            BigFlash = clock < bigFlashAt ? 0 : (float)Math.Exp(-(clock - bigFlashAt) / 450);
            Unison = Approach(Unison, UnisonGroup >= UnisonMin ? 1 : 0, dt, .15f, 1.2f);

            WashHold = Approach(WashHold, heldTarget[1], dt, .06f, .45f);
            BarHold = Approach(BarHold, heldTarget[2], dt, .06f, .35f);
            SpotHold = Approach(SpotHold, heldTarget[3], dt, .06f, .4f);
            for (int s = 0; s < 5; s++) Energy[s] = Approach(Energy[s], Math.Min(1f, density[s] / 20f), dt, 1.2f, 2.5f);
            Ensemble = Approach(Ensemble, Math.Min(1f, total / 48f), dt, 1.5f, 3f);
            // The fan follows the ensemble slowly, so only a sustained build widens it.
            Fan = Approach(Fan, Ensemble, dt, 6f, 9f);
            mood = Approach(mood, Ensemble, dt, 30f, 30f);
            Direct(clock);
        }

        private void Notes(Lane lane, int at, int last, double clock) {
            // Held notes glow; fresh attacks flash brighter and fade over about a quarter second.
            for (int p = lane.MinPitch; p <= lane.MaxPitch; p++) if (lane.Holds(at, p)) Light(p, .62f);
            for (int k = last, steps = 0; k >= 0 && steps < 24; k--) {
                var n = lane.Edges[k];
                if (!n.Attack) continue;
                double age = clock - n.Ms;
                if (age > 400) break;
                steps++;
                Light(n.Pitch, (float)(Math.Exp(-age / 220.0) * (.55 + .45 * n.Velocity / 127.0) + .1));
            }
        }
        private void Light(int pitch, float level) {
            int pc = ((pitch % 12) + 12) % 12;
            int row = Math.Max(0, Math.Min(Rows - 1, (pitch - NoteBase) / 12));
            for (int r = 0; r < Rows; r++) {
                if (!AllOctaves && r != row) continue;
                int i = r * Keys + pc;
                if (level > Note[i]) { Note[i] = level; NotePitch[i] = pitch; }
            }
        }
        private void Ripple(Lane lane, int last, double clock) {
            // Pitch runs from the outer ends (low) toward the centre (high) on both halves of the stage, in mirror image.
            const int half = Pixels / 2;
            for (int k = last, steps = 0; k >= 0 && steps < 32; k--) {
                var n = lane.Edges[k];
                if (!n.Attack) continue;
                double age = clock - n.Ms;
                if (age > TrailMs) break;
                steps++;
                int c = lane.CellOf(n.Pitch, half);
                float v = (float)(Math.Exp(-age / 260.0) * (.4 + .6 * n.Velocity / 127.0));
                for (int spread = -1; spread <= 1; spread++) {
                    int a = c + spread; if (a < 0 || a >= half) continue;
                    float w = spread == 0 ? v : v * .35f;
                    if (w > Pixel[a]) Pixel[a] = w;
                    if (w > Pixel[Pixels - 1 - a]) Pixel[Pixels - 1 - a] = w;
                }
            }
        }

        // Rhythmic unison: tracks whose onsets over the last 1.6 s line up within 35 ms.
        // Each shared onset flashes the blocks; the first shared onset of a new unison passage opens the whole rig.
        private void DetectUnison(Part[] parts, double clock) {
            int best = -1, bestSize = 0;
            List<int> bestGroup = null;
            for (int a = 0; a < parts.Length; a++) {
                var wa = onsetWindows[a];
                if (wa.Count < 3 || clock - wa[wa.Count - 1] > 120) continue;
                if (IgnorePulse && Steady(wa)) continue;
                var group = new List<int> { a };
                for (int b = 0; b < parts.Length; b++) if (b != a && onsetWindows[b].Count >= 3 && Same(wa, onsetWindows[b])) group.Add(b);
                if (group.Count > bestSize) { bestSize = group.Count; best = a; bestGroup = group; }
            }
            if (best < 0 || bestSize < UnisonMin) return;
            double onset = onsetWindows[best][onsetWindows[best].Count - 1];
            if (onset <= lastShared + 1) return;
            bool fresh = clock - lastUnison > PassageGapMs && clock - bigFlashAt > BigFlashSpacingMs;
            lastShared = onset; lastUnison = clock;
            UnisonGroup = bestSize; UnisonParts.Clear(); foreach (var g in bestGroup) UnisonParts.Add(g);
            unisonFlashAt = onset; UnisonFlashes++;
            if (fresh) { bigFlashAt = onset; BigFlashes++; }
        }
        private static bool Same(List<double> a, List<double> b) {
            int i = 0, j = 0, matched = 0;
            while (i < a.Count && j < b.Count) {
                double d = a[i] - b[j];
                if (Math.Abs(d) <= UnisonToleranceMs) { matched++; i++; j++; }
                else if (d < 0) i++; else j++;
            }
            return 2.0 * matched / (a.Count + b.Count) >= .85;
        }
        // An even pulse (every gap within 25 % of the others) is a groove, not a figure.
        private static bool Steady(List<double> onsets) {
            double min = double.MaxValue, max = 0;
            for (int i = 1; i < onsets.Count; i++) { double g = onsets[i] - onsets[i - 1]; min = Math.Min(min, g); max = Math.Max(max, g); }
            return max <= min * 1.25;
        }

        // Auto director: picks a truss shape, bar mode and colour look per musical section.
        // Sections are energy bands held for 4 s; shapes change at most every 16 s, on a section change or a new unison passage.
        private static readonly Formation[][] Shapes = {
            new[] { Formation.Flat, Formation.Smile, Formation.Stagger },
            new[] { Formation.V, Formation.Rooftop, Formation.Smile, Formation.Stagger },
            new[] { Formation.X, Formation.Wave, Formation.Frown, Formation.V },
        };
        private static readonly int[] CoolLooks = { 0, 1, 2, 3 }, WarmLooks = { 4, 5, 6, 7 };
        private void Direct(double clock) {
            int band = Ensemble < .28f ? 0 : Ensemble < .58f ? 1 : 2;
            if (band != pendingSection) { pendingSection = band; sectionSince = clock; }
            bool newSection = pendingSection != Section && clock - sectionSince >= SectionHoldMs;
            bool newPassage = BigFlash > .99f;
            if (newSection) Section = pendingSection;
            if ((newSection || newPassage) && clock - formationAt >= FormationHoldMs) {
                formationAt = clock;
                var list = Shapes[Section];
                AutoFormation = list[cycle[Section]++ % list.Length];
                // Bars hold a position per section and only move on these changes; Ripple is the one gentle moving look.
                AutoBarMode = Section == 0 ? BarMode.Sheet : Section == 1 ? (cycle[Section] % 2 == 0 ? BarMode.Fan : BarMode.Zigzag) : (cycle[Section] % 2 == 0 ? BarMode.Ripple : BarMode.Fan);
                var looks = mood < .4f ? CoolLooks : WarmLooks;
                AutoLook = looks[(cycle[0] + cycle[1] + cycle[2]) % looks.Length];
            }
        }

        // A 32-second synthetic band for checking placement, scale and readability without MidiBard.
        public static Part[] DemoParts() {
            var piano = new List<NoteEdge>(); var guitar = new List<NoteEdge>(); var lead = new List<NoteEdge>(); var drums = new List<NoteEdge>();
            var bass = new List<NoteEdge>(); var snare = new List<NoteEdge>(); var horn = new List<NoteEdge>();
            Action<List<NoteEdge>,double,double,int,int> note = (list, start, length, pitch, velocity) => {
                list.Add(new NoteEdge { Ms = start, Pitch = pitch, Velocity = velocity, Attack = true });
                list.Add(new NoteEdge { Ms = start + length, Pitch = pitch, Velocity = 0, Attack = false });
            };
            const double beat = 500;
            int[] roots = { 48, 53, 55, 50 };
            int[] riff = { 0, 3, 5, 7 };
            for (int bar = 0; bar < 16; bar++) {
                double t = bar * 4 * beat;
                int r = roots[bar % 4];
                foreach (int i in new[] { 0, 4, 7, 12 }) note(piano, t, 4 * beat - 20, r + i, 80);
                for (int s = 0; s < 8; s++) note(guitar, t + s * beat / 2, beat / 2 - 30, r + 12 + new[] { 0, 4, 7, 12, 16, 12, 7, 4 }[s], 70);
                if (bar < 8) for (int s = 0; s < 8; s++) note(lead, t + s * beat / 2, beat / 2 - 40, 60 + (bar * 3 + s * 5) % 36, 90);
                int hits = bar < 8 ? 4 : 8;
                for (int s = 0; s < hits; s++) note(drums, t + s * 4 * beat / hits, 80, 36, bar < 8 ? 70 : 110);
                note(snare, t + beat, 80, 38, 100); note(snare, t + 3 * beat, 80, 38, 100);
                if (bar < 8) { note(bass, t, beat * 1.5, r - 12, 100); note(bass, t + beat * 2, beat, r - 5, 90); }
                // Bars 8-15: horn, bass and lead play the same syncopated figure.
                if (bar >= 8) foreach (double off in new[] { 0, .75, 1.5, 2.5 }) {
                    int p = riff[(int)(off * 2) % 4];
                    note(horn, t + off * beat, 200, 72 + p, 120); note(bass, t + off * beat + 3, 200, 36 + p, 120); note(lead, t + off * beat - 4, 200, 84 + p, 120);
                }
            }
            Func<string,int,int,List<NoteEdge>,Part> part = (name, index, channel, edges) =>
                new Part { Name = name, Index = index, Enabled = true, Owners = new ulong[] { 0 }, Lanes = new[] { new Lane(channel, edges) } };
            return new[] { part("Piano", 0, 1, piano), part("Electric Guitar", 1, 2, guitar), part("Flute", 2, 3, lead), part("Bass Drum", 3, 10, drums),
                           part("Snare Drum", 4, 10, snare), part("Bass", 5, 5, bass), part("Trumpet", 6, 6, horn) };
        }
        public const double DemoLengthMs = 32000;
    }
}
