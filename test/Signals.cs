using System;
using System.Globalization;
using System.Text;
using System.IO;
using System.Collections.Generic;
using System.Net;
namespace DeckTime {
    class Signals {
        sealed class DumpMidi:IMidi {
            public StreamWriter file;
            public int channel,code;
            public double now;
            public void Quarter(int value){file.WriteLine("{0},{1},{2},{3:X2}{4:X2}",code,channel,now,value&255,(value>>8)&255);}
            public void Locate(Stamp t){file.WriteLine("{0},{1},{2},{3}",code,channel,now,BitConverter.ToString(MidiCode.Locate(t)).Replace("-",""));}
            public void Dispose(){}
        }
        sealed class DumpArt:INetOut {
            public StreamWriter file;
            public int channel,code;
            public double now;
            public void Send(byte[] b,IPEndPoint ip){file.WriteLine("{0},{1},{2},{3}",code,channel,now,BitConverter.ToString(b).Replace("-",""));}
            public void Dispose(){}
        }
        public static void Main(string[] args){
            string dir=args[0];Directory.CreateDirectory(dir);
            using(var q=new StreamWriter(Path.Combine(dir,"midi.csv")))
            using(var a=new StreamWriter(Path.Combine(dir,"art.csv"))){
                for(int code=0;code<4;code++){
                    var rate=new Rate(code);var s=new Show();var p=new Plan{All=true,Midi=true,Art=true,Ltc=true,Rate=rate};
                    var lanes=new OutputLane[8];var midi=new DumpMidi[8];var art=new DumpArt[8];int[] start=new int[8];
                    for(int i=0;i<8;i++){
                        int hour=(3*i+1)%24;
                        start[i]=rate.Parse(hour.ToString("00")+":00:58:00");s.StartFrames[i]=start[i];
                        midi[i]=new DumpMidi{file=q,code=code,channel=i};art[i]=new DumpArt{file=a,code=code,channel=i};
                        var r=new Route{Index=i,Stream=i+1,Target=new IPEndPoint(IPAddress.Loopback,6454)};
                        lanes[i]=new OutputLane(p,s,r,art[i],midi[i]);
                    }
                    WaveSample.Write(Path.Combine(dir,"tone"+code+".wav"),rate,6,8,code==0?44100:48000,start);
                    for(int now=0;now<=6000;now++){
                        for(int i=0;i<8;i++){
                            if(now%30==0||now==0){
                                var b=Rehearsal.ExactPacket(i%4+1,now,120,1,300);
                                Update v;SelfTest.Assert(ProLink.Parse(b,b.Length,50001,out v),"pos parse");s.Decks[i].Feed(v,now,"test"+i);
                            }
                            art[i].now=now;midi[i].now=now;lanes[i].Tick(now);
                        }
                    }
                    Console.WriteLine("{0} each: {1} ARTTIMECODE, {2} QF, {3} FF",code,lanes[0].ArtCount,lanes[0].QuarterCount,lanes[0].LocateCount);
                }
            }
        }
    }
}
