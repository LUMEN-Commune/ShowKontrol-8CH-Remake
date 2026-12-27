using System;
using System.Text;
using System.IO;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;

namespace DeckTime {
    static class Bytes {
        public static ushort U16(byte[] p,int o) { return (ushort)((p[o]<<8)+p[o+1]); }
        public static uint U32(byte[] p,int o) { return ((uint)U16(p,o)<<16)+U16(p,o+2); }
        public static int L16(byte[] p,int o) { return p[o]|p[o+1]<<8; }
        public static uint L32(byte[] p,int o) { return (uint)L16(p,o)|((uint)L16(p,o+2)<<16); }
        public static void Set16(byte[] p,int o,int x){p[o]=(byte)(x>>8);p[o+1]=(byte)x;}
        public static void Set32(byte[] p,int o,long x){Set16(p,o,(int)(x>>16));Set16(p,o+2,(int)x);}
        public static void SetLE(byte[] p,int o,int x){for(int i=0;i<4;i++)p[o+i]=(byte)(x>>(8*i));}
        public static string Ascii(byte[] p,int from,int size) {
            int n=0;while(n<size && p[from+n]>=32 && p[from+n]<127)n++;
            return Encoding.ASCII.GetString(p,from,n).Trim();
        }
        public static void Text(byte[] p,int offset,int length,string name) {
            var s=Encoding.ASCII.GetBytes(name);Buffer.BlockCopy(s,0,p,offset,Math.Min(s.Length,length));
        }
    }
    enum Kind { None, Online, Status, Beat, Exact, Tc }
    struct Update {
        public Kind Type;
        public string Name;
        public int Number,Source,Slot,TrackType,Mode,Bar,Direction;
        public uint Track,Counter;
        public int Beat;
        public double Speed,Bpm,Position,Total;
        public bool Master,Air,Playing,Emergency;
    }
    static class ProLink {
        public const int Announce=50000, BeatPort=50001, State=50002;
        static readonly byte[] Signature=Encoding.ASCII.GetBytes("Qspt1WmJOL");
        public static bool HasPrefix(byte[] d,int n) {
            if(d==null||n>d.Length||n<36)return false;
            for(int i=0;i<10;i++)if(d[i]!=Signature[i])return false;
            return true;
        }
        public static byte[] Header(int size,int type,string model,int deck,bool hello) {
            byte[] d=new byte[size]; Signature.CopyTo(d,0);d[10]=(byte)type;
            Bytes.Text(d,hello?12:11,20,model);
            if(hello){ d[32]=1; d[33]=2; d[36]=(byte)deck; Bytes.Set16(d,34,size); }
            else { d[31]=(byte)(type==0x0b?2:1);d[32]=(byte)(type==10?4:0);d[33]=(byte)deck;Bytes.Set16(d,34,size-36); }
            return d;
        }
        // Virtual observer, no player-control/status commands. The 0x64 tail
        // matters on networks which include player numbers 5 and 6.
        public static byte[] Hello(byte[] mac,byte[] ip,int peers) {
            if(mac.Length!=6||ip.Length!=4)throw new ArgumentException("需要有 MAC 地址的 IPv4 网卡。");
            byte[] d=Header(54,6,"DeckTime8",7,true);
            d[37]=1; mac.CopyTo(d,38);ip.CopyTo(d,44);
            d[48]=(byte)Math.Max(1,Math.Min(16,peers));d[52]=1;d[53]=0x64;
            return d;
        }
        public static bool Parse(byte[] d,int n,int port,out Update f) {
            f=new Update(); if(!HasPrefix(d,n))return false;
            byte tag=d[10];
            if(port==Announce && tag==6 && n>=54) {
                f.Name=Bytes.Ascii(d,12,20);f.Number=d[36];f.Type=Kind.Online;
                return f.Number>0 && f.Number<=7 && f.Name.Length>0;
            }
            f.Number=d[33];
            if(f.Number<1 || f.Number>6 || (d[31]!=1&&d[31]!=2))return false;
            int rest=Bytes.U16(d,34);
            // Only subtype 1 uses a total-length field. A status datagram
            // cut down from 292 to 256 bytes must not be treated as complete.
            if(rest>n-36 && !(d[32]==1&&rest==n))return false;
            f.Name=Bytes.Ascii(d,11,20);
            if(f.Name.Length==0)return false;
            if(port==State && tag==10 && n>=0xd4) {
                if(d[36]!=f.Number)return false;
                f.Type=Kind.Status;
                f.Source=d[0x28]; f.Slot=d[0x29]; f.TrackType=d[0x2a];f.Track=Bytes.U32(d,0x2c);
                f.Mode=d[0x7b];byte flags=d[0x89];f.Master=(flags&32)!=0; f.Air=(flags&8)!=0;
                f.Speed=(Bytes.U32(d,0x8c)&0xffffff)/1048576.0;
                var v=Bytes.U16(d,0x92);f.Bpm=(v==0xffff?0:v/100.0);
                f.Direction=d[0x9d]; f.Emergency=(d[0xba]!=0 || f.Mode==0x12);
                f.Playing=(f.Mode==3||f.Mode==4||f.Mode==7) && (d[0x8b]&15)!=14 && (flags&64)!=0 &&
                            f.Direction!=1 && f.Direction!=11 && !f.Emergency && f.Speed>0.01 && f.Speed<=2.1;
                uint b=Bytes.U32(d,0xa0); f.Beat=b>1000000?-1:(int)b;
                f.Bar=d[0xa6]>4?0:d[0xa6]; f.Counter=Bytes.U32(d,0xc8);
                return true;
            }
            if(port==BeatPort && tag==0x28 && n>=96) {
                f.Type=Kind.Beat; f.Bar=d[0x5c];
                f.Speed=(Bytes.U32(d,0x54)&0xffffff)/1048576.0;
                int v=Bytes.U16(d,0x5a);f.Bpm=v==65535?0:v/100.0;
                return f.Bar>=1 && f.Bar<=4 && f.Speed>0.01 && f.Speed<=2.1;
            }
            if(port==BeatPort && tag==0x0b && n>=60) {
                f.Type=Kind.Exact;f.Total=Bytes.U32(d,0x24)*1000.0;f.Position=Bytes.U32(d,0x28);
                f.Speed=1+unchecked((int)Bytes.U32(d,0x2c))/10000.0;
                uint v=Bytes.U32(d,0x38);f.Bpm=v==UInt32.MaxValue?0:v/10.0;
                if(f.Bpm>650)f.Bpm=0;
                return f.Total<=86400000 && f.Position<=86400000 && (f.Total==0||f.Position<=f.Total+2000) && f.Speed>=0 && f.Speed<=2.1;
            }
            return false;
        }
    }
    static class TcNet {
        public const int TimingPort=60001;
        public static bool Header(byte[] p,int n) {
            return p!=null && n>=154 && n<=p.Length && p[2]==3 && p[4]==84 && p[5]==67 && p[6]==78 && p[7]==254;
        }
        // A node carries L1-L4 plus logical A/B/M/C. Only the first four
        // correspond to physical Pioneer players; never invent decks 5-8.
        public static bool Read(byte[] b,int n,int ix,out Update f) {
            f=new Update();
            if(!Header(b,n)||ix<0||ix>3)return false;
            f.Number=ix+1; f.Type=Kind.Tc;
            f.Name=Bytes.Ascii(b,8,8);if(f.Name.Length==0) f.Name="TCNet";
            f.Position=Bytes.L32(b,24+4*ix);f.Total=Bytes.L32(b,56+4*ix);
            f.Counter=b[16];f.Bar=b[88+ix];f.Mode=b[96+ix];f.Air=n>=162&&b[154+ix]!=0;
            f.Playing=(f.Mode==3||f.Mode==4||f.Mode==7);
            if(f.Bar>4)f.Bar=0;
            return f.Position<=90000000 && f.Total<=90000000;
        }
    }
    sealed class GridData {
        public readonly int[] Times;
        public readonly byte[] Bars;
        public readonly string Title;
        public readonly string Origin;
        public readonly double Total;
        public readonly double FirstBpm;
        public GridData(int[] t,byte[] b,string title,string origin,double total,double bpm) {
            if(t==null||b==null||t.Length<2||t.Length!=b.Length||t.Length>200000)throw new FormatException("节拍数量无效。");
            for(int i=0;i<t.Length;i++)
                if(t[i]<0||t[i]>86400000||(i>0&&t[i]<=t[i-1])||b[i]<1||b[i]>4)
                    throw new FormatException("节拍网格异常，第 "+(i+1)+" 拍。");
            Times=t;Bars=b;Title=title??"";Origin=origin;Total=total;FirstBpm=bpm;
        }
        public int Count {get{return Times.Length;}}
        public bool Matches(int beat,double trackBpm) {
            if(beat<1||trackBpm<=0)return true;
            if(beat>Count)return false;
            // Check the current region of the grid, including neighbours so
            // that a genuine tempo change at a beat boundary is not rejected.
            for(int j=Math.Max(0,beat-3);j<=Math.Min(Count-2,beat);j++){
                double bpm=60000.0/(Times[j+1]-Times[j]);
                if(Math.Abs(trackBpm-bpm)<=Math.Max(1.5,trackBpm*0.035))return true;
            }
            return false;
        }
        public static GridData Regular(int count,double bpm,double start,string title,string origin,double total) {
            if(bpm<10||bpm>500||start<0||start>3600000||count<2||count>200000)throw new FormatException("恒速网格参数超出可用范围。");
            var t=new int[count];var b=new byte[count];
            for(int j=0;j<count;j++){t[j]=(int)Math.Round(start+j*60000/bpm);b[j]=(byte)(j%4+1);}
            return new GridData(t,b,title,origin,total,bpm);
        }
        public static GridData FromDb(byte[] blob) {
            if(blob.Length<52 || (blob.Length-20)%16!=0 || blob.Length>3200020)throw new InvalidDataException("网络网格长度异常。");
            int n=(blob.Length-20)/16;var a=new int[n];var bars=new byte[n];
            for(int j=0;j<n;j++){int p=20+16*j;bars[j]=(byte)Bytes.L16(blob,p);a[j]=(int)Bytes.L32(blob,p+4);}
            return new GridData(a,bars,"","DB 网格",0,Bytes.L16(blob,22)*0.01);
        }
    }
    struct Reading {
        public int Index,Number,Mode,Beat,Bar,Source,Slot,TrackType,Generation;
        public uint Track;
        public bool Online,Playing,Ready,Master,Air,Estimated,Locked;
        public double Ms,Total,Bpm,Speed,Age,LastBeat,Interval,Timeout;
        // Monotonic receive timestamp and position as of the last observation.
        // Never cross OSC cues from a free-running display guess.
        public double EvidenceAt,EvidenceMs;
        public bool Absolute,Tc,UnconfirmedTime,Markable,TitlePending;
        public int Messages,SongSerial,TransportSerial,MediaEpoch,RewindSerial;
        public bool StatusFresh,Running,HasSong,HasTransport;
        public string Model,Address,Method,Reason,Title,Detail,TitleOrigin;
        public bool Sending {get{return Online&&Playing&&Ready;}}
        public string TrackKey {get{return Source+"."+Slot+"."+TrackType+"."+Track;}}
    }
    // A per-source clock. Network updates, output timers and UI never share mutable arrays.
    sealed partial class Deck {
        readonly object gate=new object();
        readonly int index;
        string model="",owner="",detail="";
        // Keep the most recent talker and the last activity of any other
        // talker. Rejected packets also count as activity during a collision.
        string lastSender="";
        double lastContact=Clock.Never,otherContact=Clock.Never;
        double seen=Clock.Never,lastStatus=Clock.Never,lastAbs=Clock.Never,lastMotion=Clock.Never;
        double reference=Clock.Never,position,rate=1,total,bpm,beatAt=Clock.Never;
        double rawAbs,unlockedUntil=Clock.Never,rawAt=Clock.Never,tcBaseAt=Clock.Never,tcBase;
        double pendingBeatAt=Clock.Never,pausedAt=Clock.Never,cdjLength,tcStatusAt=Clock.Never;
        bool waitingIdentity,lengthConflict;
        int previousBar,beat,mode,generation,number,lockedBeat,messages,rewindSerial;
        struct Observation {
            public double At,Ms,Length;
            public bool Playing;
        }
        Observation confirmedPosition,previousPosition;
        double changedAt=Clock.Never;
        internal bool NeedsIdentity {get{lock(gate)return waitingIdentity;}}
        double interval;
        bool locked,hasAbsolute,isTc,playing,master,air,conflict,estimate,blocked;
        uint lastSeq;
        Update state;
        GridData grid;
        public Deck(int id){index=id;}
        public void AllowEstimate(bool value){lock(gate){estimate=value;}}
        public void Note(string msg){lock(gate){TrackLookup(msg);if(grid==null||grid.Origin=="LINK 网格")detail=msg??"";}}
        public void Block(string why){lock(gate){blocked=true;playing=false;locked=false;detail=why;generation++;}}
        // Status and position use different datagrams. After an ID transition
        // keep the last *confirmed* position, not a candidate already waiting
        // for an ID. Ignore a short tail still continuing that prior timeline.
        void RetirePosition(double now){
            previousPosition=confirmedPosition;
            changedAt=now>=0?now:lastAbs;
            confirmedPosition.At=Clock.Never;
        }
        bool PreviousTail(Update p,double now,bool tc) {
            double gap=now-previousPosition.At;
            if(now-changedAt>120||gap<0||gap>350)return false;
            if(previousPosition.Length>0&&p.Total>0&&p.Total!=previousPosition.Length)return false;
            if(tc&&p.Playing!=previousPosition.Playing)return false;
            double delta=p.Position-previousPosition.Ms;
            return delta>=-45&&delta<=gap*2.4+55;
        }
        void ForgetTiming(){
            reference=lastAbs=lastMotion=rawAt=tcBaseAt=beatAt=Clock.Never;
            pendingBeatAt=pausedAt=tcStatusAt=Clock.Never;
            waitingIdentity=lengthConflict=false;cdjLength=0;
            confirmedPosition.At=Clock.Never;
            position=rawAbs=total=bpm=0; rate=1;previousBar=lockedBeat=beat=0;
            locked=playing=false; grid=null;detail="";unlockedUntil=Clock.Never;generation++;ForgetTitle();
        }
        // A media change revokes metadata but does not imply the player has
        // reloaded. Its next status can still confirm the same transport.
        void ForgetRemovedPosition(){
            confirmedPosition.At=changedAt=Clock.Never;
            reference=lastAbs=lastMotion=rawAt=beatAt=Clock.Never;
            position=rawAbs=total=cdjLength=0;
            locked=playing=lengthConflict=false;
            waitingIdentity=mode!=0&&mode!=2;
            generation++;
        }
        public void Reset(){lock(gate) {
            ForgetTiming();owner=model="";seen=lastStatus=Clock.Never;
            changedAt=Clock.Never;
            lastSender="";lastContact=otherContact=Clock.Never;
            master=air=isTc=conflict=blocked=hasAbsolute=false;mode=number=messages=0;interval=0;state=new Update();lastSeq=0;
        }}
        public bool Assign(uint track,int source,int slot,GridData data) {
            lock(gate) {
                if(track==0||state.Track!=track||state.Source!=source||state.Slot!=slot||hasAbsolute||isTc)return false;
                if(grid!=null&&data!=null&&grid.Origin!="LINK 网格"&&data.Origin=="LINK 网格")return false;
                if(data!=null&&!data.Matches(beat,state.Bpm)){
                    detail="网格与当前 BPM 或拍号不符，请确认介质和曲目 ID。";
                    return false;
                }
                // DAT supplies the grid only. Keep a confirmed library length
                // for this same load and revoke it with its original source.
                ApplyGrid(data);
                detail="";locked=false;lockedBeat=0;generation++;reference=Clock.Never;
                if(data!=null && beat>0 && beat<=data.Count)position=data.Times[beat-1];
                return true;
            }
        }
        double Predicted(double now) {
            if(reference<=Clock.Never/2 || !playing || !locked)return position;
            return Math.Max(0,position+Math.Max(0,now-reference)*rate);
        }
        public bool Feed(Update p,double now,string origin) {
            lock(gate) {
                if(blocked)return false;
                if(origin!=lastSender){otherContact=lastContact;lastSender=origin;}
                lastContact=now;
                if(now-otherContact<5200) {
                    if(!conflict)generation++;
                    conflict=true;playing=false;locked=false;return false;
                }
                // An outage is not a reload. Keep the numbered transport until
                // its next status, even if absolute positions resume first.
                bool anonymous=lastStatus<0&&!isTc;
                if(conflict||owner!=origin||anonymous&&seen>=0&&now-seen>=5200) {
                    Reset();owner=lastSender=origin;lastContact=now;
                }
                if(p.Type==Kind.Tc&&now-lastAbs<300&&((p.Counter-lastSeq)&255)>195)return false;
                if(p.Type==Kind.Status&&p.Counter!=0&&lastSeq!=0&&now-lastStatus<850&&
                   (unchecked((int)(p.Counter-lastSeq))<0||p.Counter==lastSeq&&now-lastStatus<30))return false;
                number=p.Number;seen=now;messages++;if(p.Name.Length>0)model=p.Name;
                if((p.Type==Kind.Exact||p.Type==Kind.Tc)&&lastAbs>=0)interval=now-lastAbs;
                if(p.Type==Kind.Status&&!hasAbsolute&&lastStatus>=0)interval=now-lastStatus;
                switch(p.Type) {
                    case Kind.Online:return true;
                    case Kind.Status:Status(p,now);RefreshBinding();break;
                    case Kind.Beat:OnBeat(p,now);break;
                    case Kind.Exact:Absolute(p,now,false);break;
                    case Kind.Tc:Absolute(p,now,true);break;
                    default:return false;
                }
                return true;
            }
        }
        void Status(Update p,double now) {
            if(p.Counter!=0 && lastSeq!=0 && now-lastStatus<850 && unchecked((int)(p.Counter-lastSeq))<0)return;
            if(p.Counter!=0 && p.Counter==lastSeq && now-lastStatus<30)return;
            bool changed=state.Track!=p.Track||state.Source!=p.Source||state.Slot!=p.Slot||state.TrackType!=p.TrackType;
            bool lost=now-lastStatus>850;
            bool idle=p.Mode==0||p.Mode==2;
            // Numbering a previously anonymous position stream enriches that
            // load. A different numbered record starts a separate transport.
            bool firstId=hasAbsolute&&lastStatus<0&&rawAt>=0&&now-rawAt<250&&!idle;
            if(changed&&!firstId||idle&&mode!=p.Mode) {
                if(hasAbsolute)RetirePosition(now);
                ForgetTiming();
            }
            else if(waitingIdentity&&!lengthConflict)waitingIdentity=false;
            if(!p.Playing&&(p.Mode!=mode||lost))pausedAt=now;
            lastStatus=now;lastSeq=p.Counter; master=p.Master;air=p.Air;mode=p.Mode;state=p;
            hasAbsolute=hasAbsolute || model.IndexOf("3000",StringComparison.OrdinalIgnoreCase)>=0;
            if(hasAbsolute) {
                if(!p.Playing||waitingIdentity) {playing=false;lastMotion=Clock.Never;locked=false;}
                beat=p.Beat;
                if(p.Bar>0)previousBar=p.Bar;
                return;
            }
            bool valid=p.Beat>=1 && p.Beat<=1000000 && p.TrackType==1 && p.Track!=0 && p.Bpm>0 && p.Bpm<600;
            double pred=Predicted(now);
            double period=valid?60000/p.Bpm:500;
            bool jump=valid && (p.Beat<beat||Math.Abs(p.Beat-beat)>Math.Max(1,Math.Ceiling(500.0*p.Speed/period)));
            if(valid&&!lost&&p.Playing&&playing&&p.Beat<beat)rewindSerial++;
            if(!p.Playing||!valid)pendingBeatAt=Clock.Never;
            if(lost||jump||!p.Playing||!valid||(!playing&&p.Playing)) {
                if(locked || jump || p.Playing!=playing)generation++;
                locked=false;lockedBeat=0;
                if(pendingBeatAt<0)beatAt=Clock.Never;
            }
            rate=p.Speed;bpm=p.Bpm*rate;beat=p.Beat;
            playing=p.Playing && valid;
            if(valid) {
                if(!locked)position=AtBeat(beat);
                else {
                    double e=AtBeat(beat);
                    if(pred<e-period*0.65||pred>e+period*1.45) {locked=false;lockedBeat=0;generation++;position=e;}
                    else position=pred;
                }
            } else position=0;
            reference=now;
            // Consume an unmatched downbeat once. A jump or short pause must
            // never turn an already-used timestamp into a fresh anchor.
            if(playing && pendingBeatAt>=0 && now>=pendingBeatAt &&
               now-pendingBeatAt<Math.Min(210,period*0.55/Math.Max(rate,0.1)) &&
               previousBar!=0 && previousBar==p.Bar) {
                if(lockedBeat!=beat&&(grid==null?lockedBeat!=beat+1:beat<=grid.Count&&grid.Bars[beat-1]==previousBar))
                    Anchor(beat,pendingBeatAt,previousBar);
                pendingBeatAt=Clock.Never;
            }
        }
        double AtBeat(int n) {
            if(grid!=null && n>=1 && n<=grid.Count)return grid.Times[n-1];
            return grid==null && estimate && bpm>0 ? Math.Max(0,(n-1)*60000*rate/bpm):0;
        }
        void Anchor(int n,double when,int bar) {
            if(n<1 || (grid==null&&!estimate))return;
            if(grid!=null && (n>grid.Count||grid.Bars[n-1]!=bar||!grid.Matches(n,state.Bpm))) {
                locked=false;lockedBeat=0;detail="拍位或 BPM 与网格不一致";return;
            }
            double exact=AtBeat(n);
            double error=exact-Predicted(when);
            if(locked && Math.Abs(error)<32)position=exact-error*0.55;
            else {if(locked && Math.Abs(error)>100)generation++;position=exact;}
            reference=when;locked=true;lockedBeat=n;
            if(detail=="拍位或 BPM 与网格不一致")detail="";
        }
        void OnBeat(Update p,double now) {
            if(now-beatAt<25)return;
            beatAt=now;previousBar=p.Bar;
            if(hasAbsolute||isTc)return;
            pendingBeatAt=now;
            if(!playing||beat<1||now-lastStatus>800)return;
            int n=beat;
            if(state.Bar>=1&&state.Bar<=4) {
                int step=(p.Bar+4-state.Bar)%4;
                if(step>1 && (bpm<230||step>2)) { locked=false;lockedBeat=0;return; }
                n+=step;
            } else if(locked) n=lockedBeat+1;
            double pred=Predicted(now);
            double period=60000/Math.Max(1,state.Bpm);
            // In a one-beat loop the index never changes. A whole beat of
            // real progress followed by the same downbeat is an actual rewind.
            if(locked&&mode==4&&n==lockedBeat&&pred-AtBeat(n)>=period*0.65) {
                locked=false;generation++;rewindSerial++;
            }
            // A same-bar hot cue may precede its status. Do not apply it to
            // the already locked beat while waiting for the new index.
            if(locked&&(n<=lockedBeat||AtBeat(n)-pred>Math.Max(80,period*0.4))) {
                locked=false;lockedBeat=0;generation++;return;
            }
            position=pred;reference=now;rate=p.Speed;bpm=p.Bpm>0?p.Bpm*rate:state.Bpm*rate;
            Anchor(n,now,p.Bar);
            // In loop mode the predicted next index may actually be a wrap.
            // Only the next status can confirm which index this beat belongs to.
            if(locked&&(mode!=4||n==beat))pendingBeatAt=Clock.Never;
        }
        void WaitForIdentity() {
            if(!waitingIdentity)generation++;
            waitingIdentity=true;locked=playing=false;lastMotion=Clock.Never;
        }
        void CheckIdentity(Update p,double now,bool tc) {
            double known=tc?tcLastKnownLength:cdjLength;
            bool different=known>0&&p.Total>0&&p.Total!=known;
            bool numbered=tc?tcId!=0:lastStatus>=0&&state.Track!=0;
            bool gap=rawAt>=0&&now-rawAt>(tc?350:250);
            bool restart=rawAt>=0&&p.Position<1500&&rawAbs-p.Position>1500;
            if(numbered) {
                // Duration is independent of the current status datagram.
                // Do not replace the confirmed length with zero or a candidate.
                if(p.Total>0)lengthConflict=different;
                bool confirmed=tc?tcStatusAt>rawAt&&now-tcStatusAt<=350:
                                  lastStatus>rawAt&&now-lastStatus<850;
                // A final status from the previous track can land between
                // its last position and an equal-length new track at zero.
                // Require confirmation after that jump unless the status
                // itself followed a time outage or this is a known loop.
                bool confirmedAfterGap=gap&&confirmed&&(tc?tcStatusAt:lastStatus)-rawAt>(tc?350:250);
                bool head=restart&&(tc?p.Mode:mode)!=4&&!confirmedAfterGap;
                if(different||head||gap&&!confirmed||!tc&&now-lastStatus>=850)
                    WaitForIdentity();
            } else if(different||gap&&(restart||now-rawAt>=2200)) {
                // No track numbers are available. A known change still ends
                // the manual title, waveform and cue history of the old load.
                ForgetTiming();
            }
            if(!waitingIdentity&&p.Total>0) {
                if(tc)tcLastKnownLength=p.Total;else cdjLength=p.Total;
            }
        }
        void Absolute(Update p,double now,bool tc) {
            isTc=tc;hasAbsolute=true;
            bool idle=tc?p.Mode==0||p.Mode==2:lastStatus>=0&&(mode==0||mode==2);
            if(!idle&&PreviousTail(p,now,tc))return;
            if(idle) {
                if(tc&&mode!=p.Mode)ForgetTiming();
                p.Position=p.Total=0;p.Playing=false;
            } else CheckIdentity(p,now,tc);
            double dt=now-rawAt,dx=p.Position-rawAbs;
            double old=Predicted(now);
            bool fresh=dt>0&&dt<(tc?350:260);
            bool allow=!waitingIdentity&&!idle&&(tc?p.Playing:(lastStatus<0||now-lastStatus<850&&state.Playing));
            if(tc) {
                lastSeq=p.Counter;
                tcPending=false;
                mode=p.Mode;air=p.Air;
                if(p.Bar!=previousBar)beatAt=now;
                previousBar=p.Bar;
                if(!fresh||!allow||now-tcBaseAt>500||Math.Abs(dx)>180) {
                    tcBaseAt=now;tcBase=p.Position;rate=1;
                } else if(now-tcBaseAt>=115) {
                    double v=(p.Position-tcBase)/(now-tcBaseAt);
                    if(v>0.05 && v<2.18)rate=0.65*rate+0.35*v;
                    tcBaseAt=now;tcBase=p.Position;
                }
            } else {rate=p.Speed;bpm=p.Bpm;}
            bool discontinuity=fresh && (dx< -3 || Math.Abs(dx-dt*rate)>Math.Max(82,dt*1.6));
            if(fresh&&!idle&&!waitingIdentity&&dx< -3)rewindSerial++;
            if(!fresh||discontinuity) {
                generation++;lastMotion=Clock.Never;unlockedUntil=now+(tc?12:20);
            } else if(dx>0 && allow && dx<=dt*2.4+55)lastMotion=now;
            if(!allow||dx< -1||rate<=0.01)lastMotion=Clock.Never;
            bool go=allow && now-lastMotion<Math.Min(128,Math.Max(65,dt*2.65)) && now>=unlockedUntil;
            double d=p.Position-old;
            position=go && playing && Math.Abs(d)<16 && dx>0 ? old+0.5*d : p.Position;
            bool lengthChanged=total!=p.Total;
            rawAbs=p.Position;rawAt=lastAbs=reference=now;total=p.Total;
            if(!idle&&!waitingIdentity){
                confirmedPosition=new Observation{At=now,Ms=p.Position,Length=tc?tcLastKnownLength:cdjLength,Playing=tc?p.Playing:state.Playing};
                if(!tc&&lengthChanged)ResolveMetadata();
            }
            if(playing!=go)generation++;
            playing=locked=go;
        }
        public Reading Read(double now) {
            lock(gate) {
                double age=now-(hasAbsolute?lastAbs:lastStatus);
                bool alive=now-seen<5000 && !blocked && !conflict;
                double timeout=hasAbsolute?(isTc?350:250):850;
                bool recent=age<=timeout&&(!hasAbsolute||isTc||lastStatus<0||now-lastStatus<850);
                bool pending=waitingIdentity||tcPending;
                bool ok=alive&&recent&&locked&&playing&&!pending;
                if(hasAbsolute)ok&=now-lastMotion<150;
                else ok&=now-beatAt<=Clock.Clamp(95000/Math.Max(15,bpm),420,4000) && (grid!=null||estimate);
                string reason;
                if(blocked)reason=detail;
                else if(conflict)reason="机号冲突";
                else if(!alive)reason=seen<0?"等待接入":"已掉线";
                else if(waitingIdentity)reason="等待曲目编号";
                else if(tcPending)reason="等待时间包";
                else if(!isTc&&now-lastStatus<850&&(mode==0||mode==2))reason=mode==2?"加载中":"空闲";
                else if(!recent)reason=hasAbsolute?(lastAbs<0?"等待位置":"位置超时"):(lastStatus<0?"等待状态":"状态超时");
                else if(mode==0 && (!hasAbsolute||isTc||now-lastStatus<850))reason="空闲";
                else if(mode==2)reason="加载中";
                else if(state.Emergency)reason="紧急循环";
                else if(mode==9||mode==10||mode==8||mode==11)reason="搜索 / 按盘";
                else if(!hasAbsolute && (state.TrackType!=1 || beat<0))reason="无可用拍号";
                else if(ok)reason=mode==4?"循环":"播放";
                else if(!playing)reason=mode==6?"CUE":mode==17?"已结束":(state.Direction==1 && mode==3)?"反向 / 按盘":"暂停";
                else if(!hasAbsolute && grid==null && !estimate)reason="等待网格";
                else reason="等待拍点";
                double observedAt=hasAbsolute?rawAt:Math.Max(lastStatus,beatAt);
                double observedMs=hasAbsolute?rawAbs:Predicted(observedAt);
                double value=Predicted(now);
                if(!recent||!ok)value=Predicted(Math.Min(now,reference+(hasAbsolute?100:400)));
                // A loop downbeat can mean either the next index or the
                // first beat of the loop. Keep both the display and the OSC
                // evidence strictly inside the last confirmed interval.
                bool loopEdge=!hasAbsolute&&mode==4&&locked&&pendingBeatAt>=0&&lockedBeat>beat;
                if(loopEdge){
                    double limit=Math.Max(0,AtBeat(lockedBeat)-1);
                    observedMs=Math.Min(observedMs,limit);value=Math.Min(value,limit);
                }
                if(!alive || age>4000)value=0;
                bool hasStatus=alive && !isTc && now-lastStatus<850;
                // If numbered status has existed and drops out on a 3000,
                // a continuing position stream is not evidence of a reload.
                bool statusKnown=!pending&&(hasStatus||alive&&recent&&(isTc||hasAbsolute&&lastStatus<0));
                bool song=alive&&!waitingIdentity&&((isTc&&recent&&mode!=0&&mode!=2)||(hasStatus&&mode!=0&&mode!=2&&state.Track!=0)||
                                   (!isTc&&!hasStatus&&hasAbsolute&&recent&&lastStatus<0));
                bool running=statusKnown&&(isTc?(mode==3||mode==4||mode==7):hasStatus?state.Playing:playing&&recent&&now-lastMotion<150);
                // A beat number alone cannot locate a paused deck within a beat.
                // Absolute pause/cue must have a sample from that pause itself.
                bool paused=hasAbsolute&&(mode==5||mode==6)&&rawAt>=0&&(isTc||rawAt>=pausedAt);
                bool markable=song&&recent&&!pending&&!state.Emergency&&!loopEdge&&
                              (paused||ok&&(hasAbsolute||grid!=null));
                string currentTitle=song?(manualTitle.Length>0?manualTitle:baseTitle):"";
                string origin=currentTitle.Length==0?"":(manualTitle.Length>0?manualOrigin:baseOrigin);
                return new Reading{Index=index,Number=number,Mode=pending?0:mode,Beat=ok && !hasAbsolute && lockedBeat>0&&!loopEdge?lockedBeat:beat,Bar=previousBar,
                    Source=state.Source,Slot=state.Slot,TrackType=state.TrackType,Track=waitingIdentity?0:isTc?tcId:state.Track,
                    SongSerial=songSerial,TransportSerial=transportSerial,StatusFresh=statusKnown,Running=running,HasSong=song,TitleOrigin=origin,HasTransport=!pending&&(hasStatus||isTc&&recent),
                    TitlePending=AwaitingTitle(now),MediaEpoch=DiscEpoch(state.Source,state.Slot),RewindSerial=rewindSerial,
                    EvidenceAt=observedAt,EvidenceMs=observedMs,Absolute=hasAbsolute,Tc=isTc,Markable=markable,
                    UnconfirmedTime=alive&&pending&&(recent||tcPending&&now-tcStatusAt<=350),
                    Online=alive,Playing=playing&&recent&&!pending,Ready=ok,Master=statusKnown&&master,Air=statusKnown&&air,Estimated=!hasAbsolute&&grid==null&&estimate,
                    Locked=locked&&ok,Ms=Math.Max(0,value),Total=total,Bpm=bpm,Speed=rate,Age=age,LastBeat=beatAt,Interval=interval,Messages=messages,Timeout=timeout,
                    Model=model,Address=owner,Reason=reason,Title=currentTitle,Detail=detail,Generation=generation,
                    Method=isTc?"TCNet · ms":hasAbsolute?"绝对位置":grid!=null?grid.Origin:estimate?"BPM 估算":"待网格"};
            }
        }
    }
}

