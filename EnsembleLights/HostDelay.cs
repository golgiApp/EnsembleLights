using System;
using System.Collections.Generic;

namespace EnsembleLights {
    // Delay the sampled transport in wall time. Retain song identity through stops and playlist advances.
    internal sealed class HostDelay {
        public const int MaxMs = 10000;
        private struct Entry { public long Time; public Snapshot Song; public double Position; }
        private readonly List<Entry> history = new List<Entry>();
        public double Read(long now, Snapshot song, double position, float delay, out Snapshot source) {
            int n = history.Count;
            if (n == 0 || now - history[n-1].Time >= 12 || !ReferenceEquals(song,history[n-1].Song)) {
                history.Add(new Entry { Time=now, Song=song, Position=position });
            }
            if (history.Count > 1200 || (history.Count > 1 && now-history[0].Time > MaxMs+2000)) {
                int keep = history.FindIndex(e => e.Time >= now-MaxMs-100);
                if (keep>1) history.RemoveRange(0,keep-1);
            }
            source=song;
            if(delay<=0)return position;
            double target=now-Math.Min(MaxMs,delay);
            int lo=0,hi=history.Count;
            while(lo<hi){int mid=lo+(hi-lo)/2;if(history[mid].Time<=target)lo=mid+1;else hi=mid;}
            if(lo==0)return -1;
            Entry left=history[lo-1]; source=left.Song;
            if(left.Position<0)return -1;
            Entry right=lo<history.Count?history[lo]:new Entry{Time=now,Song=song,Position=position};
            double span=right.Time-left.Time, change=right.Position-left.Position;
            if(span>0 && span<200 && ReferenceEquals(left.Song.Key,right.Song.Key) && change>=0 && change<=span*4+20)
                return left.Position+change*(target-left.Time)/span;
            return left.Position;
        }
    }
}
