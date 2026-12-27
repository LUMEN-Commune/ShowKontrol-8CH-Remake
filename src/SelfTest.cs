using System;
using System.IO;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace DeckTime {
    static class SelfTest {
        public static void Assert(bool pass,string label) {if(!pass)throw new Exception("验证失败 · "+label);}
        internal sealed class CounterMidi:IMidi {
            public readonly List<int> Q=new List<int>();
            public readonly List<Stamp> F=new List<Stamp>();
            public void Quarter(int message){Q.Add(message);}
            public void Locate(Stamp time){F.Add(time);}
            public void Dispose(){}
        }
        public static string Run(){
            var rate=new Rate(1);
            Assert(rate.Frame(25*3600+25*62+23).ToString()=="01:01:02:23","25 fps");
            var drop=new Rate(2);
            Assert(drop.Frame(1800).ToString()=="00:01:00;02"&&drop.Frame(17982).ToString()=="00:10:00;00","跳帧");
            var ltc=new byte[10];Ltc.Encode(ltc,rate.Frame(rate.Parse("01:23:45:12")));
            Assert(ltc[0]==2&&ltc[1]==1&&ltc[2]==5&&ltc[4]==3&&ltc[5]==2&&ltc[6]==1&&ltc[8]==252&&ltc[9]==191,"LTC BCD");
            // Fixed vector from the published absolute-position diagram.
            // It intentionally uses 02 at 1f instead of a legacy beat header.
            byte[] cdj={
                0x51,0x73,0x70,0x74,0x31,0x57,0x6d,0x4a,0x4f,0x4c,0x0b,0x43,0x44,0x4a,0x2d,0x33,
                0x30,0x30,0x30,0,0,0,0,0,0,0,0,0,0,0,0,2,
                0,3,0,0x18,0,0,1,0x2c,0,1,0xe2,0x40,0xff,0xff,0xff,0x38,
                0,0,0,0,0,0,0,0,0,0,4,0xb2};
            Update sample;Assert(ProLink.Parse(cdj,60,50001,out sample)&&sample.Name=="CDJ-3000"&&sample.Number==3&&
                sample.Position==123456&&sample.Total==300000&&Math.Abs(sample.Speed-.98)<1e-6&&sample.Bpm==120.2,"3000 固定报文");
            var show=new Show();
            int packets=0;
            using(var demo=new Rehearsal(show,false))
            using(var sink=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp))
            using(var wire=new ArtPort(null,true,false)) {
                sink.Bind(new IPEndPoint(IPAddress.Loopback,0));sink.ReceiveTimeout=800;
                var p=new Plan{Art=true,Midi=true,Ltc=true,Rate=rate,All=true};
                var lanes=new OutputLane[8];var mid=new CounterMidi[8];var device=new AudioInfo{Id="test",Channels=8,Rate=48000};
                for(int i=0;i<8;i++) {
                    var r=new Route{Index=i,Target=(IPEndPoint)sink.LocalEndPoint,Stream=i+1,Audio=new AudioChannel{Device=device,Lane=i},Midi=new MidiPortInfo{Key=i.ToString()}};
                    p.Routes.Add(r);mid[i]=new CounterMidi();
                    lanes[i]=new OutputLane(p,show,r,wire,mid[i]);
                }
                p.Validate();
                var dest=new float[480*8];var b=new byte[100];
                for(int t=0;t<=2200;t+=5){
                    demo.Advance(t);
                    if(t<1600)continue;
                    foreach(var l in lanes) {
                        var reading=show.Get(l.Index,t,rate);
                        Assert(reading.Sending,"第 "+(l.Index+1)+" 路锁定");
                        long prior=l.ArtCount;l.Tick(t);
                        if(l.ArtCount>prior) {
                            int n=sink.Receive(b);
                            var tc=rate.Frame(rate.At(reading.Ms));
                            Assert(n==19&&b[8]==0&&b[9]==151&&b[13]==l.Index+1&&b[14]==tc.F&&b[15]==tc.S&&b[16]==tc.M&&b[18]==1,"UDP 回环");packets++;
                        }
                        if(t%10==0)l.WriteTone(dest,8,480,48000,t,0,0,0.125f);
                    }
                }
                for(int i=0;i<8;i++){
                    Assert(mid[i].Q.Count>=48 && mid[i].F.Count==1,"MTC "+i);
                    for(int j=0;j<mid[i].Q.Count;j++)Assert((mid[i].Q[j]&255)==241 && (mid[i].Q[j]>>12)==j%8,"MTC 顺序");
                    Assert(Math.Abs(dest[i])>0.1&&lanes[i].SampleCount>26000,"LTC "+i);lanes[i].Dispose();
                    Assert(!show.Decks[i].Read(3400).Sending,"断线停发 "+i);
                }
            }
            Assert(packets>=112&&packets<=144,"UDP 包数量");
            OscProof.Run();
            return "自检通过    ·    8 路同时锁定\n"+packets+" 个 ArtTimeCode 包已在本机回环接收。\nLTC 波形、MTC 分片、失联停发与 DF 边界正常。\nOSC 中文收发、选台、RES 字幕与素材消息回环正常。\n\n未使用外部设备。现场延时、RES 画面及硬件解码需另测。";
        }
    }
}

