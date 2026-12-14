using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;

namespace EnsembleLights {
    // Audience mode: turns the bard notes this client's game receives into the same parts the show engine uses.
    // Works for anyone near a performing band: no MIDI file, no MidiBard, no setup.
    // Encoding (matches MidiBard 2 Beta's packet export): 60 slots of 50 ms per packet; 254 and 255 mean no new
    // note (254 is taken as a release); any other value v is the note MIDI v + 24.
    internal sealed class Audience {
        private const double SlotMs = 50, MaxHoldMs = 2000, KeepMs = 120000, EndAfterMs = 6000;
        private sealed class Track { public uint Id; public string Name; public readonly List<NoteEdge> Edges = new List<NoteEdge>(); public int Held = -1; public double HeldAt, LastAt = double.NegativeInfinity; public int LastPitch = -1; }

        private readonly Dictionary<uint, Track> tracks = new Dictionary<uint, Track>();
        private long start, lastPacket, processed;
        public object Key { get; private set; }
        public object RoutingKey { get; private set; }
        private long routingAt;
        public Part[] Parts = new Part[0];
        public readonly HashSet<ulong> Party = new HashSet<ulong>();
        public double Clock = -1;
        public Vector3 Center; public float Yaw; public bool Moved;

        public bool Update(PerformanceListener listener, IObjectTable objects, long now, double offsetMs, uint localId) {
            Moved = false;
            bool changed = false;
            foreach (var p in listener.Recent()) {
                if (p.At <= processed) continue;
                processed = p.At;
                if (p.Performers.Count == 0) continue;
                // A band member's own client keeps using its MidiBard song and host settings.
                if (localId != 0 && p.Performers.Any(f => f.Id == localId)) { Reset(); return false; }
                if (Key == null || p.At - lastPacket > EndAfterMs) { Reset(); Key = new object(); RoutingKey = new object(); start = p.At; routingAt = p.At; }
                lastPacket = p.At;
                foreach (var f in p.Performers) {
                    Track t;
                    if (!tracks.TryGetValue(f.Id, out t)) { t = new Track { Id = f.Id }; tracks[f.Id] = t; RoutingKey = new object(); routingAt = p.At; }
                    double baseMs = p.At - start + offsetMs;
                    for (int s = 0; s < PerformanceListener.Steps; s++) {
                        int v = f.Notes[s];
                        double at = Math.Max(baseMs + s * SlotMs, t.Edges.Count > 0 ? t.Edges[t.Edges.Count - 1].Ms + 1 : 0);
                        if (v == 255 || v == 254) continue;
                        int pitch = v + 24;
                        if (pitch == t.LastPitch && at - t.LastAt <= 75) continue;
                        Release(t, at);
                        t.Edges.Add(new NoteEdge { Ms = at, Pitch = pitch, Velocity = 100, Attack = true });
                        t.Held = pitch; t.HeldAt = at; t.LastAt = at; t.LastPitch = pitch;
                    }
                    double keepFrom = baseMs - KeepMs;
                    int drop = 0; while (drop < t.Edges.Count && t.Edges[drop].Ms < keepFrom) drop++;
                    if (drop > 0) t.Edges.RemoveRange(0, drop);
                }
                changed = true;
            }
            if (Key == null) return false;
            if (now - lastPacket > EndAfterMs) { Reset(); return false; }
            Clock = now - start;
            // Re-read the band's roles every 15 s as more of the music has been heard.
            if (now - routingAt > 15000) { RoutingKey = new object(); routingAt = now; }
            if (changed) Rebuild(objects);
            return Parts.Length > 0;
        }

        private static void Release(Track t, double at) {
            if (t.Held < 0) return;
            t.Edges.Add(new NoteEdge { Ms = Math.Min(at, t.HeldAt + MaxHoldMs), Pitch = t.Held, Velocity = 0, Attack = false });
            t.Held = -1;
        }

        private void Rebuild(IObjectTable objects) {
            var list = new List<Part>();
            Party.Clear();
            Vector3 sum = Vector3.Zero; float sx = 0, sy = 0; int seen = 0;
            foreach (var t in tracks.Values.OrderBy(x => x.Id)) {
                var edges = new List<NoteEdge>(t.Edges);
                if (t.Held >= 0) edges.Add(new NoteEdge { Ms = t.HeldAt + MaxHoldMs, Pitch = t.Held, Velocity = 0, Attack = false });
                try {
                    var o = objects.SearchByEntityId(t.Id);
                    if (o != null) { t.Name = o.Name.TextValue; sum += o.Position; sx += (float)Math.Sin(o.Rotation); sy += (float)Math.Cos(o.Rotation); seen++; }
                } catch { }
                list.Add(new Part { Index = list.Count, Name = t.Name ?? ("Performer " + (list.Count + 1)), Enabled = true, Owners = new ulong[] { t.Id }, Lanes = new[] { new Lane(list.Count + 1, edges) } });
                Party.Add(t.Id);
            }
            Parts = list.ToArray();
            if (seen > 0) {
                var c = sum / seen; float yaw = (float)Math.Atan2(sx, sy);
                if (Vector3.Distance(c, Center) > 4 || Math.Abs(Math.IEEERemainder(yaw - Yaw, 2 * Math.PI)) > .5) { Center = c; Yaw = yaw; Moved = true; }
            }
        }

        public void Reset() { tracks.Clear(); Parts = new Part[0]; Party.Clear(); Key = null; Clock = -1; }
        public int Performers { get { return Parts.Length; } }
    }
}
