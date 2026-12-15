using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;

namespace EnsembleLights {
    // Audience mode, step 1: listen to the band's notes exactly as this client's game receives them.
    // The game's bard system sends every nearby listener a packet with about 3 seconds of notes for up to 8 performers.
    // This reads a copy after the game has handled it and changes nothing.
    // Layout (from the format MidiBard 2 Beta uses): uint, short, ushort world, then 8 records of
    // { uint entityId, byte noteCount, byte[60] notes, byte[60] tones, byte[3] pad } = 128 bytes each.
    internal sealed class PerformanceListener : IDisposable {
        private delegate long ReceiveDelegate(uint sourceId, IntPtr packet);
        private const string Signature = "4C 8B C2 8B D1 48 8D 0D ?? ?? ?? ?? E9 ?? ?? ?? ?? CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC 40 53 48 83 EC 20 48 8B D9";
        public const int Slots = 8, Steps = 60, Header = 8, Record = 128;

        internal sealed class Performer { public uint Id; public byte Count; public byte[] Notes = new byte[Steps], Tones = new byte[Steps]; }
        internal sealed class Packet { public long At; public int Number; public uint Source; public ushort World; public List<Performer> Performers = new List<Performer>(); }

        private readonly Hook<ReceiveDelegate> hook;
        private readonly object gate = new object();
        private readonly List<Packet> packets = new List<Packet>();
        public readonly string Error;
        public int Received { get; private set; }

        public PerformanceListener(IGameInteropProvider interop) {
            try { hook = interop.HookFromSignature<ReceiveDelegate>(Signature, Detour); hook.Enable(); }
            catch (Exception e) { Error = "Could not find the game's performance receiver: " + e.Message; }
        }

        private long Detour(uint sourceId, IntPtr packet) {
            long result = hook.Original(sourceId, packet);
            try {
                if (packet == IntPtr.Zero) return result;
                var p = new Packet { At = Environment.TickCount64, Source = sourceId, World = (ushort)Marshal.ReadInt16(packet, 6) };
                for (int i = 0; i < Slots; i++) {
                    IntPtr r = packet + Header + i * Record;
                    uint id = (uint)Marshal.ReadInt32(r);
                    if (id == 0 || id == 0xE0000000) continue;
                    var f = new Performer { Id = id, Count = Marshal.ReadByte(r, 4) };
                    Marshal.Copy(r + 5, f.Notes, 0, Steps);
                    Marshal.Copy(r + 5 + Steps, f.Tones, 0, Steps);
                    p.Performers.Add(f);
                }
                lock (gate) { p.Number = Received + 1; packets.Add(p); if (packets.Count > 60) packets.RemoveAt(0); Received++; }
            } catch { }
            return result;
        }

        public Packet[] Recent() { lock (gate) return packets.ToArray(); }
        public void Clear() { lock (gate) packets.Clear(); }

        // Plain-text dump for checking the format by hand.
        public string Save(string folder, Func<uint, string> name) {
            var sb = new StringBuilder();
            Packet[] all = Recent();
            long start = all.Length > 0 ? all[0].At : 0;
            foreach (var p in all) {
                sb.AppendLine("packet +" + (p.At - start) + " ms, source " + p.Source.ToString("X8") + ", world " + p.World);
                foreach (var f in p.Performers)
                    sb.AppendLine("  " + f.Id.ToString("X8") + " " + name(f.Id) + " count " + f.Count + "\n    notes " + BitConverter.ToString(f.Notes) + "\n    tones " + BitConverter.ToString(f.Tones));
            }
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "performance-packets.txt");
            File.WriteAllText(path, sb.ToString());
            return path;
        }

        public void Dispose() { if (hook != null) { hook.Disable(); hook.Dispose(); } }
    }
}
