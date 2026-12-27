using System;
using System.Collections.Generic;
namespace DeckTime {
    sealed partial class OscLogic {
        internal bool SendingMarker {get;private set;}
        // Store a value key, not a mutable point or an entire wave snapshot.
        // Labels are descriptive. Timing or action changes make a new cue.
        internal struct PointKey : IEquatable<PointKey> {
            readonly int id,ms,kind;
            readonly bool repeat;
            readonly string path,args;
            internal PointKey(SongPoint p){id=p.Id;ms=p.Ms;kind=p.Kind;repeat=p.Repeat;path=p.Path;args=p.Args;}
            public bool Equals(PointKey other){
                return id==other.id&&ms==other.ms&&kind==other.kind&&repeat==other.repeat&&path==other.path&&args==other.args;
            }
            public override bool Equals(object obj){return obj is PointKey&&Equals((PointKey)obj);}
            public override int GetHashCode(){return unchecked(id*397^ms);}
        }
        internal sealed class SongMemory {
            internal readonly HashSet<PointKey> Fired=new HashSet<PointKey>();
            internal double High;
        }
        sealed class SongCursor {
            public SongRecord Match;
            public SongMemory History;
            public double PendingStart=Clock.Never;
        }
        readonly SongCursor[] sheet={new SongCursor(),new SongCursor(),new SongCursor(),new SongCursor(),
            new SongCursor(),new SongCursor(),new SongCursor(),new SongCursor()};
        void PlayMarkers(int ix,Reading prev,Reading r,double now,bool firstPlay,bool reset,bool continuous,bool selected,bool justSelected) {
            var c=sheet[ix];var bank=show.Book;int mode=show.BookMode;
            bool on=mode==2||mode==1&&selected;
            bool active=on&&r.StatusFresh&&r.Online&&r.HasSong&&!r.UnconfirmedTime;
            // Moving focus discards the previous cursor before evaluating a
            // genuine first play observed on the newly selected deck.
            if(reset||!active||justSelected&&mode==1){
                c.PendingStart=Clock.Never;c.Match=null;c.History=null;
            }
            if(!active)return;
            if(firstPlay)c.PendingStart=now;
            if(!r.Running||now-c.PendingStart>10000)c.PendingStart=Clock.Never;
            if(c.PendingStart>=0&&!firstPlay&&StaleStart(prev,r,c.PendingStart,now))c.PendingStart=Clock.Never;
            SongRecord row=bank.Match(r);
            // Missing metadata may arrive later. A fully identified song
            // with no match has already missed this start, even if renamed.
            if(c.PendingStart>=0&&!firstPlay&&c.Match!=null&&
                (row==null||row.Name!=c.Match.Name||row.DurationMs!=c.Match.DurationMs))c.PendingStart=Clock.Never;
            if(row==null||row.EnabledCount==0){
                if(!String.IsNullOrEmpty(r.Title)&&CueBook.Length(r)>0)c.PendingStart=Clock.Never;
                c.Match=null;c.History=null;return;
            }
            // Only advance a cue cursor to an observed packet. Frame
            // interpolation continues independently in the timecode outputs.
            r.Ms=r.EvidenceMs;prev.Ms=prev.EvidenceMs;
            bool same=c.Match==row;
            if(!same){
                c.Match=row;
                var songs=lanes[ix].Load.Songs;
                var key=Tuple.Create(row.Name,row.DurationMs);
                if(!songs.TryGetValue(key,out c.History))songs.Add(key,c.History=new SongMemory());
            }
            if(c.PendingStart>=0&&(!r.Absolute||r.Sending)){
                c.PendingStart=Clock.Never;
                // Zero is the start-of-track event. It is never synthesized
                // by merely arming output, switching selection or cue seeking.
                for(int i=0;i<row.Points.Length&&row.Points[i].Ms==0;i++)DispatchPoint(c,row.Points[i],r,now);
            }
            if(!r.Sending||r.Estimated)return;
            SongMemory history=c.History;
            if(r.Ms<history.High){
                // Only rearm the range crossed backwards. A subsequent small
                // backstep must not rearm cues whose position was not passed.
                int start=row.After(r.Ms+120),end=row.After(history.High+120);
                for(int j=start;j<end;j++)if(row.Points[j].Repeat&&row.Points[j].Ms!=0)history.Fired.Remove(new PointKey(row.Points[j]));
            }
            history.High=r.Ms;
            if(!continuous||!same||r.Ms<=prev.Ms)return;
            int stop=row.After(r.Ms);
            for(int n=row.After(prev.Ms);n<stop;n++)DispatchPoint(c,row.Points[n],r,now);
        }
        static bool StaleStart(Reading prev, Reading r, double since, double now){
            if(!r.Running||!r.StatusFresh||!r.Online||r.UnconfirmedTime)return true;
            if(r.Absolute&&now-since>150&&(now-r.EvidenceAt>150||!r.Sending))return true;
            if(prev.EvidenceAt<since||prev.UnconfirmedTime||r.EvidenceAt<=prev.EvidenceAt)return false;
            double dt=r.EvidenceAt-prev.EvidenceAt;
            double delta=r.EvidenceMs-prev.EvidenceMs;
            if(dt>(r.Absolute?150:400)||prev.Sending&&!r.Sending)return true;
            return r.Absolute&&(delta< -20||delta>dt*Math.Max(0.1,Math.Max(r.Speed,prev.Speed))+85)
                ||!r.Absolute&&prev.Beat>0&&(r.Beat<prev.Beat||r.Beat>prev.Beat+2);
        }
        void DispatchPoint(SongCursor c,SongPoint p,Reading r,double now){
            if(!p.Enabled||!(p.Res?config.Res:config.Tx)||!c.History.Fired.Add(new PointKey(p)))return;
            try{
                var ctx=Context(r,"point",now,null);
                SendingMarker=true;
                SendWithFit(p.Res,ctx.Create(p.Path,p.Args));
            }catch(Exception e){Warn("歌曲标记 "+p.Id+" · "+e.Message,now);}
            finally{SendingMarker=false;}
        }
    }

    sealed partial class Deck {
        WaveData wave;
        public bool SetWave(int serial,WaveData value,LocalCatalog catalog=null){
            lock(gate){
                if(serial!=songSerial||waitingIdentity||blocked||conflict||value==null||value.Peaks==null||value.Peaks.Length<2)return false;
                if(catalog!=null&&(!catalog.IsCurrent||catalog!=bound))return false;
                double expected=hasAbsolute?total:catalog==null?sourceLength:localEntry==null?0:localEntry.Duration*1000.0;
                if(WrongLength(value,expected))return false;
                if(catalog!=null)localWave=value;
                else if(sourceWave==null||sourceWave.Peaks.Length<=value.Peaks.Length)sourceWave=value;
                ResolveMetadata();
                return true;
            }
        }
        public WaveData Wave(int serial){LocalCatalog origin;return Wave(serial,out origin);}
        public WaveData Wave(int serial,out LocalCatalog origin){
            lock(gate){
                origin=null;
                if(waitingIdentity||serial!=songSerial||wave==null||WrongLength(wave,total))return null;
                if(wave==localWave){
                    if(bound==null||!bound.IsCurrent)return null;
                    origin=bound;
                }
                return wave;
            }
        }
        public void SetLibraryLength(int serial,int seconds){
            lock(gate){
                if(serial!=songSerial||waitingIdentity||isTc||hasAbsolute||seconds<=0)return;
                sourceLength=seconds*1000.0;ResolveMetadata();
            }
        }
    }

    static class RehearsalWave {
        static readonly WaveData[] bank=new WaveData[16];
        // Deterministic envelope for rehearsal only. Never used for live inputs.
        public static WaveData For(int ix,bool other,string title,int sec,double tempo){
            int k=ix+(other?8:0);
            lock(bank){
                if(bank[k]!=null)return bank[k];
                var rng=new Random(86+k*143);
                var x=new byte[sec*80];double beat=60.0/tempo;
                double[] levels=new double[128];
                for(int j=0;j<levels.Length;j++){
                    double v=0.46+0.32*rng.NextDouble();
                    if(j%8==5||j%10==0)v*=0.46;
                    if(j%16==3||j%13==4)v*=1.23;
                    levels[j]=v;
                }
                for(int i=0;i<x.Length;i++){
                    double t=i/80.0,b=t/beat;
                    double env=levels[((int)(b/16))%128]*(.81+.16*Math.Cos(.103*b))+0.045;
                    double accent=.52*Math.Exp(-(b%1)*8)+.26*Math.Exp(-((b+.5)%1)*13);
                    double detail=.16+.50*rng.NextDouble()+.10*Math.Sin(11.37*t);
                    double fade=Math.Min(1.0,Math.Min(t,sec-t)/3);
                    if((b+0.3)%64.0>62.2)env*=.14;
                    x[i]=(byte)Math.Min(255,Math.Max(1,(accent+detail)*env*fade*280));
                }
                return bank[k]=new WaveData(x,sec*1000,"模拟波形",title);
            }
        }
    }
}

