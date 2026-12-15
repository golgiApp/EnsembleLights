using System;
using System.Collections.Generic;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;

namespace EnsembleLights {
    // Measures how long after its notes arrive this game actually plays them, by listening to the game's own sound
    // while a band starts a song. Other game sounds are silenced only during the measurement, then restored.
    internal sealed class AudienceCalibration : IDisposable {
        private const double WaitMs = 300000, MeasureMs = 25000;
        private static readonly SystemConfigOption[] Channels = { SystemConfigOption.SoundBgm, SystemConfigOption.SoundSe, SystemConfigOption.SoundVoice, SystemConfigOption.SoundSystem, SystemConfigOption.SoundEnv };
        private readonly IGameConfig config;
        private readonly Dictionary<SystemConfigOption, uint> original = new Dictionary<SystemConfigOption, uint>();
        private readonly Queue<Tuple<double, int>> pending = new Queue<Tuple<double, int>>();
        private readonly List<Tuple<double, int>> heard = new List<Tuple<double, int>>();
        private readonly ProcessAudio audio;
        private bool quiet, closed;
        private object key, parts;
        private double origin, deadline;
        public string Status = "Getting ready...";

        public AudienceCalibration(IGameConfig config) {
            this.config = config; deadline = ProcessAudio.Now + WaitMs;
            audio = new ProcessAudio((t, p) => { lock (pending) { if (pending.Count < 2048) pending.Enqueue(Tuple.Create(t, p)); } });
        }

        // Called on the framework thread. A returned value is the measured delay in milliseconds.
        public int? Tick(Audience band) {
            double now = ProcessAudio.Now;
            if (audio.Error != null) throw new InvalidOperationException("Windows would not let the plugin listen to the game's sound: " + audio.Error);
            if (now > deadline) throw new TimeoutException(key == null ? "No band started a song within five minutes." : "The music could not be matched. Try again before the next song, with performance sound turned up.");
            if (!audio.Ready) return null;
            if (key == null) {
                lock (pending) pending.Clear();
                if (!band.Sounding) { quiet = true; Status = "Ready. Waiting for the band to start a song..."; return null; }
                if (!quiet) { Status = "A song is already playing. This will start with the next song."; return null; }
                key = band.Key; origin = now - (Environment.TickCount64 - band.Start); deadline = now + MeasureMs;
                foreach (var ch in Channels) {
                    uint volume;
                    if (!config.TryGet(ch, out volume) || volume == 0) continue;
                    original[ch] = volume; config.Set(ch, 0u);
                }
                Status = "Listening to the start of the song...";
            }
            if (!ReferenceEquals(key, band.Key)) throw new InvalidOperationException("The song stopped too soon. Try again before the next song.");
            bool news = !ReferenceEquals(parts, band.Parts);
            parts = band.Parts;
            lock (pending) while (pending.Count > 0) { var pulse = pending.Dequeue(); if (heard.Count < 2048) heard.Add(pulse); news = true; }
            // Wait for a second packet, so there is enough of the opening to be sure of the match.
            if (!news || now - origin < 4500) return null;
            var matcher = new OpeningMatch(band.Parts, band.Party);
            foreach (var pulse in heard) matcher.Add(pulse.Item1 - origin, pulse.Item2);
            int delay;
            return matcher.TryEstimate(out delay) ? (int?)delay : null;
        }

        public void Dispose() {
            if (!closed) { audio.Dispose(); closed = true; }
            foreach (var ch in new List<SystemConfigOption>(original.Keys)) {
                try { config.Set(ch, original[ch]); original.Remove(ch); } catch { }
            }
            if (original.Count > 0) throw new InvalidOperationException("Restoring your sound settings: " + string.Join(", ", original.Keys) + ".");
        }
    }
}
