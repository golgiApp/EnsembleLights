using System;
using System.Collections.Generic;
using System.Linq;

namespace EnsembleLights {
    internal sealed class OpeningMatch {
        private sealed class Beat { public double Time; public int Mask; }
        private readonly List<Beat> score = new List<Beat>();
        private readonly List<Beat> heard = new List<Beat>();
        public readonly double First;
        public bool Usable { get { return score.Count>=3; } }

        public OpeningMatch(Part[] parts, HashSet<ulong> party) {
            var opening=parts.Where(p=>p.Active(party)).SelectMany(p=>p.Lanes)
                .SelectMany(l=>l.Edges.Where(e=>e.Attack).Take(64)
                .Select(e=>new Beat{Time=e.Ms,Mask=l.Channel==10?0:1<<(e.Pitch%12)})).OrderBy(b=>b.Time);
            foreach(var beat in opening){
                if(score.Count>0){
                    double gap=beat.Time-score[score.Count-1].Time;
                    if(gap<45){score[score.Count-1].Mask|=beat.Mask;continue;}
                    if(gap<130)continue;
                    if(score.Count==6 || beat.Time-score[0].Time>10000)break;
                }
                score.Add(beat);
            }
            First=score.Count==0?0:score[0].Time;
        }
        public void Add(double ms,int pitch){
            if(ms<First-40 || ms>First+20000)return;
            heard.Add(new Beat{Time=ms,Mask=pitch<0?0:1<<pitch});
        }
        private static bool Compatible(Beat a,Beat b){return a.Mask==0 || (a.Mask&b.Mask)!=0;}
        public bool TryEstimate(out int delay) {
            delay=0;
            if(!Usable)return false;
            foreach(var start in heard){
                double offset=start.Time-First;
                if(offset < -35 || offset>HostDelay.MaxMs || !Compatible(score[0],start))continue;
                var matches=new List<double>{offset};
                for(int n=1;n<score.Count;n++){
                    double best=double.PositiveInfinity;
                    foreach(var pulse in heard){
                        double lag=pulse.Time-score[n].Time;
                        if(Compatible(score[n],pulse) && Math.Abs(lag-offset)<=55 && Math.Abs(lag-offset)<Math.Abs(best-offset))best=lag;
                    }
                    if(!double.IsInfinity(best))matches.Add(best);
                }
                if(matches.Count>=3 && matches.Count*2>=score.Count){
                    matches.Sort();delay=(int)Math.Max(0,Math.Min(HostDelay.MaxMs,Math.Round(matches[matches.Count/2]/10)*10));return true;
                }
            }
            return false;
        }
    }
}
