using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace EnsembleLights {
    internal static class LiveMember {
        public static object Get(object target, string name) {
            if (target == null) return null;
            const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            for (Type t = target.GetType(); t != null; t = t.BaseType) {
                var property = t.GetProperty(name, flags);
                if (property != null) return property.GetValue(target);
                var field = t.GetField(name, flags);
                if (field != null) return field.GetValue(target);
            }
            throw new MissingMemberException(target.GetType().Name, name);
        }
    }

    internal sealed class Snapshot {
        public string Status, Song;
        public Part[] Parts = new Part[0];
        public double Clock = -1;
        // Identity of the loaded score. It changes on every song change, even when display names match.
        public object Key;
    }

    internal sealed class Connection {
        private readonly Func<object> findPlugin;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private long nextSample, nextPluginLookup, nextAssignments;
        private object local, current, chunks;
        private Task<Lane[][]> score;
        private Part[] parts;
        private Snapshot latest = new Snapshot { Status = "Waiting for MidiBard." };
        private long sampledAt;
        public Connection(Func<object> findPlugin) { this.findPlugin = findPlugin; }

        // The song clock is sampled every 30 ms; between samples it advances with the frame timer.
        public double Clock(Snapshot s) {
            if (s.Clock < 0) return -1;
            return s.Clock + Math.Min(60, Math.Max(0, timer.ElapsedMilliseconds - sampledAt));
        }

        public Snapshot Read() {
            long now = timer.ElapsedMilliseconds;
            if (now < nextSample) return latest;
            nextSample = now + 30;
            try {
                if (now >= nextPluginLookup) {
                    local = LiveMember.Get(findPlugin(), "<plugin>P");
                    nextPluginLookup = now + 1000;
                }
                object instance = LiveMember.Get(local,"instance");
                object session = LiveMember.Get(instance,"_playbackSession");
                object playback = LiveMember.Get(session,"Current");
                if (playback == null || !(bool)LiveMember.Get(playback,"IsLoaded")) {
                    Reset();
                    return latest = new Snapshot {Status = instance == null ? "Waiting for MidiBard 2 Beta." : "Waiting for a song in MidiBard."};
                }
                var tracks = (Array)LiveMember.Get(playback,"TrackChunks");
                string name = (string)LiveMember.Get(playback,"DisplayName");
                if (tracks == null) return latest = new Snapshot {Song=name,Status="Loading tracks..."};
                if (!ReferenceEquals(playback,current) || !ReferenceEquals(tracks,chunks)) {
                    current = playback; chunks = tracks; parts = null; nextAssignments = 0;
                    var tempo = LiveMember.Get(playback,"TempoMap");
                    score = Task.Run(() => Score.ReadLanes(tracks,tempo));
                    score.ContinueWith(t => { var observed = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                }
                if (!score.IsCompleted) return latest = new Snapshot {Song=name,Status="Reading loaded tracks..."};
                var lanes = score.GetAwaiter().GetResult();
                if (parts == null || now >= nextAssignments) {
                    var config = LiveMember.Get(playback,"MidiFileConfig");
                    var rows = LiveMember.Get(config,"Tracks") as IEnumerable;
                    if (rows == null) return latest = new Snapshot {Song=name,Status="Waiting for MidiBard assignments..."};
                    var assigned = new Part[lanes.Length];
                    foreach (object row in rows) {
                        int i = (int)LiveMember.Get(row,"Index");
                        if (i < 0 || i >= lanes.Length || assigned[i] != null)
                            throw new InvalidDataException("MidiBard track assignments are changing.");
                        var owners = LiveMember.Get(row,"AssignedCids") as IEnumerable<ulong>;
                        assigned[i] = new Part {Index=i, Name=(string)LiveMember.Get(row,"Name"), Enabled=(bool)LiveMember.Get(row,"Enabled"),
                            Owners=owners == null ? new ulong[0] : owners.ToArray(), Lanes=lanes[i]};
                    }
                    if (assigned.Any(p => p == null)) throw new InvalidDataException("Waiting for complete MidiBard assignments.");
                    parts = assigned; nextAssignments = now + 200;
                }
                bool playing = (bool)LiveMember.Get(playback,"IsRunning");
                double position = playing ? ((TimeSpan)playback.GetType().GetMethod("GetCurrentTimeSpan",Type.EmptyTypes).Invoke(playback,null)).TotalMilliseconds : -1;
                sampledAt = now;
                return latest = new Snapshot {Song=name,Status=playing ? "Playing" : "Loaded",Parts=parts,Clock=position,Key=lanes};
            } catch (Exception e) {
                nextSample = now + 800;
                return latest = new Snapshot {Status="MidiBard playback unavailable: " + e.GetBaseException().Message};
            }
        }
        private void Reset() { current=null; chunks=null; parts=null; score=null; }
    }
}
