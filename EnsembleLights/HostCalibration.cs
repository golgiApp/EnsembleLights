using System;
using System.Collections.Generic;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;

namespace EnsembleLights {
    internal sealed class HostCalibration : IDisposable {
        private readonly IGameConfig config;
        private readonly Dictionary<SystemConfigOption,uint> original=new Dictionary<SystemConfigOption,uint>();
        private static readonly SystemConfigOption[] Channels={SystemConfigOption.SoundBgm,SystemConfigOption.SoundSe,SystemConfigOption.SoundVoice,SystemConfigOption.SoundSystem,SystemConfigOption.SoundEnv};
        private readonly Queue<Tuple<double,int>> pending=new Queue<Tuple<double,int>>();
        private readonly ProcessAudio audio;
        private readonly object songKey;
        private readonly double armed;
        private bool muted, captureClosed;
        private OpeningMatch matcher;
        private double origin,deadline;
        public string Status="Opening host audio...";
        public HostCalibration(IGameConfig config,Snapshot song) {
            if(song==null || song.Key==null || song.Clock>=0)throw new InvalidOperationException("Load a song and arm calibration before pressing Play.");
            this.config=config;songKey=song.Key;armed=ProcessAudio.Now;deadline=armed+60000;
            audio=new ProcessAudio((t,p)=>{lock(pending){if(pending.Count<2048)pending.Enqueue(Tuple.Create(t,p));}});
        }
        // Called on the framework thread. A returned value is a successful measurement.
        public int? Tick(Snapshot song,double raw,HashSet<ulong> party) {
            double now=ProcessAudio.Now;
            if(audio.Error!=null)throw new InvalidOperationException("Audio capture failed: "+audio.Error);
            if(now>deadline)throw new TimeoutException("No reliable opening match before timeout.");
            if(song==null || !ReferenceEquals(songKey,song.Key))throw new InvalidOperationException("The loaded song changed.");
            if(!audio.Ready)return null;
            if(!muted){
                if(raw>=0)throw new InvalidOperationException("Playback started before calibration was ready. Arm and wait for Ready.");
                var levels=new Dictionary<SystemConfigOption,uint>();
                foreach(var ch in Channels){
                    uint volume;if(!config.TryGet(ch,out volume))throw new InvalidOperationException("Cannot read "+ch+".");
                    levels[ch]=volume;
                }
                foreach(var pair in levels){
                    if(pair.Value==0)continue;
                    original[pair.Key]=pair.Value;
                    config.Set(pair.Key,0u);
                }
                muted=true;Status="Ready. Press Play in MidiBard at normal speed.";
            }
            if(raw<0){
                if(matcher!=null)throw new InvalidOperationException("Playback stopped before the opening was confirmed.");
                lock(pending)pending.Clear();
                return null;
            }
            if(matcher==null){
                matcher=new OpeningMatch(song.Parts,party);
                if(!matcher.Usable)throw new InvalidOperationException("Use an opening with at least three distinct ensemble attacks.");
                origin=now-raw;deadline=origin+matcher.First+20500;
                Status="Listening for the opening ensemble attacks...";
            } else if(Math.Abs((now-origin)-raw)>300)throw new InvalidOperationException("Playback jumped or changed speed. Use an uninterrupted normal-speed run.");
            lock(pending){
                if(pending.Count==0)return null;
                while(pending.Count>0){var pulse=pending.Dequeue();matcher.Add(pulse.Item1-origin,pulse.Item2);}
            }
            int delay;return matcher.TryEstimate(out delay)?(int?)delay:null;
        }
        public void Dispose(){
            try {
                if(!captureClosed){audio.Dispose();captureClosed=true;}
            } finally {
                foreach(var ch in new List<SystemConfigOption>(original.Keys)){
                    try{config.Set(ch,original[ch]);original.Remove(ch);}catch{ }
                }
            }
            if(original.Count>0)throw new InvalidOperationException("Restoring host volumes: "+string.Join(", ",original.Keys)+".");
        }
    }
}
