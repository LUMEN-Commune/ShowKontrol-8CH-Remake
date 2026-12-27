using System;
using System.Threading;
namespace DeckTime {
    // The rehearsal source follows the same parser and per-deck PLL as Ethernet.
    // It produces no UDP messages and never touches a local audio/MIDI port.
    sealed class Rehearsal:IDisposable {
        readonly Show show;
        readonly object gate=new object();
        readonly Thread runner;
        readonly ManualResetEvent cancel=new ManualResetEvent(false);
        public volatile bool Pause;
        public volatile bool Stopped;
        public static readonly string[] Models={"CDJ-3000","CDJ-2000NXS2","CDJ-2000nexus","CDJ-3000","CDJ-2000NXS2","CDJ-3000","CDJ-3000","CDJ-2000nexus"};
        public static readonly string[] Titles={"霓虹海岸","冬夜列车 · Midnight Run","远山来信","光点 04 · 夜航","南方的風","星河以北","潮汐与岛屿 · Live Edit","寻光者"};
        public static readonly string[] Alternate={"天空之下","行星环游","夜色 · 城市灯火","薄雾清晨","漫遊信號","山谷回声","最后一班地铁","晨光 08"};
        readonly bool[] second=new bool[8];
        public static readonly double[] Tempos={128,124,120,136,126,132,118,140};
        static readonly double[] Offsets={72400,34260,97200,18380,110320,55060,142280,28900};
        static readonly int[] Lengths={286,256,341,218,274,320,302,240};
        public static int Duration(int i){return Lengths[i];}
        readonly bool[] muted=new bool[8],dropped=new bool[8],assigned=new bool[8];
        readonly double[] positions=new double[8],statusTime=new double[8],absTime=new double[8],speeds=new double[8];
        readonly int[] prevBeat=new int[8],counter=new int[8];
        readonly GridData[] grids=new GridData[8];
        double last=Clock.Never;
        public Rehearsal(Show model,bool live) {
            show=model;
            for(int i=0;i<8;i++){
                positions[i]=Offsets[i];speeds[i]=1;statusTime[i]=absTime[i]=Clock.Never;
                grids[i]=GridData.Regular((int)(Lengths[i]*Tempos[i]/60)+2,Tempos[i],0,"","演示网格",Lengths[i]*1000);
            }
            if(live){
                runner=new Thread(new ThreadStart(delegate{while(!cancel.WaitOne(3))Advance(Clock.Now);}))
                    {IsBackground=true,Name="DeckTime demo"};runner.Start();
            }
        }
        public static byte[] StatePacket(string name,int player,uint id,int beat,double bpm,double speed,bool play,int seq,bool master,bool air) {
            int size=name.Contains("3000")?512:(name.Contains("NXS2")?292:284);
            var d=ProLink.Header(size,10,name,player,false);
            d[36]=(byte)player; d[39]=(byte)(play?1:0);d[40]=(byte)player;d[41]=3;d[42]=1;Bytes.Set32(d,44,id);
            d[0x7b]=(byte)(play?3:5);d[0x89]=(byte)(132+(play?64:0)+(master?32:0)+(air?8:0));
            d[0x8b]=(byte)(play?250:254);d[0x9d]=(byte)(play?9:1);Bytes.Set32(d,0x8c,(int)Math.Round(speed*1048576));
            Bytes.Set16(d,0x92,(int)Math.Round(bpm*100));Bytes.Set32(d,0xa0,beat);
            d[0xa6]=(byte)((beat-1)%4+1);Bytes.Set32(d,0xc8,seq);return d;
        }
        public static byte[] BeatPacket(string name,int player,int beat,double bpm,double speed) {
            var d=ProLink.Header(96,40,name,player,false);
            d[0x5c]=(byte)((beat-1)%4+1);d[95]=(byte)player;
            Bytes.Set32(d,0x54,(int)(speed*1048576));Bytes.Set16(d,0x5a,(int)(bpm*100));return d;
        }
        public static byte[] ExactPacket(int player,double ms,double bpm,double speed,int seconds) {
            var d=ProLink.Header(60,11,"CDJ-3000",player,false);
            Bytes.Set32(d,36,seconds);Bytes.Set32(d,40,(int)Math.Round(ms));Bytes.Set32(d,44,(int)Math.Round(10000*(speed-1)));
            Bytes.Set32(d,56,(int)Math.Round(bpm*speed*10));return d;
        }
        void Post(int i,byte[] d,int port,double t) {
            Update p;if(ProLink.Parse(d,d.Length,port,out p))show.Decks[i].Feed(p,t,"DEMO "+(i+1));
        }
        public void Advance(double now) {
            lock(gate){
                double dt=last==Clock.Never?0:Math.Max(0,now-last);last=now;
                for(int i=0;i<8;i++) {
                    bool play=!Pause&&!muted[i];double bpm=Tempos[i],speed=speeds[i];
                    if(play)positions[i]=(positions[i]+dt*speed)%(Lengths[i]*1000.0);
                    if(dropped[i])continue;
                    int num=i<show.Split?i+1:i-show.Split+1;
                    int beat=1+(int)Math.Floor(positions[i]*bpm/60000.0);
                    bool beatChange=prevBeat[i]!=beat;
                    int id=(second[i]?2001:1001)+i;
                    if(now-statusTime[i]>=185||beatChange) {
                        Post(i,StatePacket(Models[i],num,(uint)id,beat,bpm,speed,play,++counter[i],i==0||i==show.Split,i==0||i==1||i==show.Split),50002,now);
                        statusTime[i]=now;
                        show.Decks[i].NameFromLibrary((uint)id,num,3,show.Decks[i].SongIdentity,
                            second[i]?Alternate[i]:Titles[i],"演示曲目");
                        if(show.Decks[i].Wave(show.Decks[i].SongIdentity)==null)
                            show.Decks[i].SetWave(show.Decks[i].SongIdentity,RehearsalWave.For(i,second[i],second[i]?Alternate[i]:Titles[i],Lengths[i],Tempos[i]));
                        if(!assigned[i]&&!Models[i].Contains("3000"))assigned[i]=show.Decks[i].Assign((uint)id,num,3,grids[i]);
                    }
                    if(Models[i].Contains("3000")&&now-absTime[i]>=29) {
                        Post(i,ExactPacket(num,positions[i],bpm,speed,Lengths[i]),50001,now);absTime[i]=now;
                    }
                    if(play && beatChange && prevBeat[i]!=0)Post(i,BeatPacket(Models[i],num,beat,bpm,speed),50001,now);
                    prevBeat[i]=beat;
                }
            }
        }
        public void SwitchSong(int i){lock(gate){second[i]=!second[i];positions[i]=0;prevBeat[i]=0;assigned[i]=false;statusTime[i]=absTime[i]=Clock.Never;}}
        public void SetPlay(int i,bool flag){lock(gate){muted[i]=!flag;if(flag&&Pause){for(int k=0;k<8;k++)muted[k]=k!=i;Pause=false;}statusTime[i]=Clock.Never;}}
        public void ToggleAll() {
            lock(gate){Pause=!Pause;for(int i=0;i<8;i++){statusTime[i]=Clock.Never;muted[i]=false;}}
        }
        public void Toggle(int i){lock(gate){muted[i]=!muted[i];statusTime[i]=Clock.Never;}}
        public void GoTo(int i,double ms){lock(gate){positions[i]=Clock.Clamp(ms,0,Lengths[i]*1000-100);prevBeat[i]=0;statusTime[i]=absTime[i]=Clock.Never;}}
        public void Jump(int i,int seconds){lock(gate){positions[i]=Clock.Clamp(positions[i]+seconds*1000.0,0,Lengths[i]*1000-100);prevBeat[i]=0;statusTime[i]=absTime[i]=Clock.Never;}}
        public double SpeedValue(int i){lock(gate){return speeds[i];}}
        public void Speed(int i,double speed){lock(gate){speeds[i]=speed;statusTime[i]=Clock.Never;}}
        public bool Dropped(int i){lock(gate){return dropped[i];}}
        public bool Muted(int i){lock(gate){return muted[i];}}
        public void Drop(int i){lock(gate){dropped[i]=!dropped[i];statusTime[i]=absTime[i]=Clock.Never;assigned[i]=false;prevBeat[i]=0;}}
        public void Dispose(){if(Stopped)return;Stopped=true;cancel.Set();if(runner!=null)runner.Join(500);cancel.Dispose();}
    }
}

