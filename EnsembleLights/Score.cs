using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using System.Reflection;
using System.Collections;

namespace EnsembleLights {
    internal sealed class NoteEdge {
        public double Ms;
        public int Pitch, Velocity;
        public bool Attack;
    }

    internal sealed class Lane {
        public int Channel;
        public NoteEdge[] Edges;
        public int[] HeldAfter;
        public int[] LastAttack;
        public int[] AttacksAfter;
        public int MinPitch = 127, MaxPitch = 0;

        // Places a pitch along a pixel bar using this lane's own range, so every part spans the whole bar.
        public int CellOf(int pitch, int cells) {
            if (MaxPitch <= MinPitch) return cells / 2;
            int c = (int)Math.Round((pitch - MinPitch) * (cells - 1) / (double)(MaxPitch - MinPitch));
            return Math.Max(0, Math.Min(cells - 1, c));
        }

        public Lane(int channel, IEnumerable<NoteEdge> edges) {
            Channel = channel;
            Edges = edges.OrderBy(e => e.Ms).ToArray();
            HeldAfter = new int[Edges.Length];
            LastAttack = new int[Edges.Length];
            AttacksAfter = new int[Edges.Length];
            HeldLow = new ulong[Edges.Length];
            HeldHigh = new ulong[Edges.Length];
            int[] pitches = new int[128];
            double[] started = new double[128];
            int held = 0, last = -1, attacks = 0;
            ulong low = 0, high = 0;
            var onsets = new List<double>();
            double sounding = 0, polyphony = 0;
            for (int i = 0; i < Edges.Length; i++) {
                var e = Edges[i];
                if (e.Attack) {
                    if (pitches[e.Pitch] == 0) started[e.Pitch] = e.Ms;
                    pitches[e.Pitch]++; held++; last = i; attacks++;
                    polyphony += held;
                    MinPitch = Math.Min(MinPitch, e.Pitch); MaxPitch = Math.Max(MaxPitch, e.Pitch);
                    PitchSum += e.Pitch;
                    // Chord tones within 20 ms are one rhythmic onset.
                    if (onsets.Count == 0 || e.Ms - onsets[onsets.Count - 1] > 20) onsets.Add(e.Ms);
                }
                else if (pitches[e.Pitch] > 0) {
                    pitches[e.Pitch]--; held--;
                    if (pitches[e.Pitch] == 0) sounding += e.Ms - started[e.Pitch];
                }
                if (pitches[e.Pitch] > 0) { if (e.Pitch < 64) low |= 1UL << e.Pitch; else high |= 1UL << (e.Pitch - 64); }
                else { if (e.Pitch < 64) low &= ~(1UL << e.Pitch); else high &= ~(1UL << (e.Pitch - 64)); }
                HeldAfter[i] = held;
                LastAttack[i] = last;
                AttacksAfter[i] = attacks;
                HeldLow[i] = low; HeldHigh[i] = high;
            }
            Onsets = onsets.ToArray();
            Attacks = attacks;
            MeanDuration = attacks == 0 ? 0 : sounding / attacks;
            MeanPolyphony = attacks == 0 ? 0 : polyphony / attacks;
            if (Edges.Length > 0) Span = Edges[Edges.Length - 1].Ms - Edges[0].Ms;
        }

        // Pitches sounding after each edge, as a 128-bit set.
        public ulong[] HeldLow, HeldHigh;
        // Distinct rhythmic onsets (chords merged), used to compare rhythmic figures across parts.
        public double[] Onsets;
        public int Attacks;
        public double PitchSum, MeanDuration, MeanPolyphony, Span;
        public double MeanPitch { get { return Attacks == 0 ? 60 : PitchSum / Attacks; } }
        public bool Holds(int at, int pitch) {
            if (at < 0) return false;
            return pitch < 64 ? (HeldLow[at] >> pitch & 1) != 0 : (HeldHigh[at] >> (pitch - 64) & 1) != 0;
        }
        public int OnsetAt(double ms) {
            int lo = 0, hi = Onsets.Length;
            while (lo < hi) { int mid = lo + (hi - lo) / 2; if (Onsets[mid] <= ms) lo = mid + 1; else hi = mid; }
            return lo - 1;
        }

        public int At(double ms) {
            int low = 0, high = Edges.Length;
            while (low < high) {
                int mid = low + (high - low) / 2;
                if (Edges[mid].Ms <= ms) low = mid + 1;
                else high = mid;
            }
            return low - 1;
        }
    }

    internal sealed class Part {
        public string Name;
        public int Index;
        public bool Enabled;
        public ulong[] Owners;
        public Lane[] Lanes;
        public bool Active(HashSet<ulong> party) { return Enabled && Owners.Any(party.Contains); }
    }

    internal static class Score {
        // ZuneBard owns its own DryWetMIDI assembly load context.
        public static Lane[][] ReadLanes(Array tracks, object tempo) {
            var assembly = tempo.GetType().Assembly;
            var metric = assembly.GetType("Melanchall.DryWetMidi.Interaction.MetricTimeSpan", true);
            var converter = assembly.GetType("Melanchall.DryWetMidi.Interaction.TimeConverter", true)
                .GetMethods().Single(m => m.Name == "ConvertTo" && m.IsGenericMethodDefinition &&
                    m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(long)).MakeGenericMethod(metric);
            var microseconds = metric.GetProperty("TotalMicroseconds");
            var times = new Dictionary<long,double>();
            var result = new Lane[tracks.Length][];
            for (int i = 0; i < tracks.Length; i++) {
                var groups = new Dictionary<int,List<NoteEdge>>();
                long tick = 0;
                foreach (var e in (IEnumerable)LiveMember.Get(tracks.GetValue(i), "Events")) {
                    tick += (long)LiveMember.Get(e, "DeltaTime");
                    string type = e.GetType().Name;
                    if (type != "NoteOnEvent" && type != "NoteOffEvent") continue;
                    double ms;
                    if (!times.TryGetValue(tick, out ms)) {
                        var time = converter.Invoke(null,new object[]{tick,tempo});
                        times[tick] = ms = (long)microseconds.GetValue(time) / 1000.0;
                    }
                    int channel = int.Parse(LiveMember.Get(e,"Channel").ToString()) + 1;
                    int velocity = int.Parse(LiveMember.Get(e,"Velocity").ToString());
                    List<NoteEdge> edges;
                    if (!groups.TryGetValue(channel,out edges)) groups[channel] = edges = new List<NoteEdge>();
                    edges.Add(new NoteEdge { Ms = ms, Pitch = int.Parse(LiveMember.Get(e,"NoteNumber").ToString()),
                        Velocity = velocity, Attack = type == "NoteOnEvent" && velocity > 0 });
                }
                result[i] = groups.OrderBy(k => k.Key).Select(k => new Lane(k.Key,k.Value)).ToArray();
            }
            return result;
        }
    }
}
