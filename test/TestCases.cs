using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
namespace DeckTime {
sealed class Tests {
    static int tests=0;
    static void Check(bool ok,string label){tests++;if(!ok){Console.WriteLine("FAIL: "+label);throw new Exception(label);}}
    static void Reject(Action action,string text) {
        bool failed=false;try{action();}catch(Exception){failed=true;}
        Check(failed,text);
    }
    static Update Read(byte[] d,int port) {
        Update r;if(!ProLink.Parse(d,d.Length,port,out r))throw new Exception("parse");return r;
    }
    static void Times() {
        foreach(int code in new[]{0,1,2,3}) {
            var r=new Rate(code);
            for(int i=0;i<r.Day;i+=79)Check(r.Parse(r.Frame(i).ToString())==i,"rate "+code);
            Check(r.Frame(r.Day).ToString()==r.Frame(0).ToString(),"roll");
            Check(r.Frame(-1).ToString()==r.Frame(r.Day-1).ToString(),"negative");
            for(int h=0;h<24;h++)for(int m=0;m<60;m++) {
                int f=m%10==0||code!=2?0:2;
                string txt=h.ToString("00")+":"+m.ToString("00")+":00:"+f.ToString("00");
                int count=r.Parse(txt);
                var last=r.Frame(count-1);
                Check(last.F==r.Nominal-1&&last.S==59,"minute boundary "+txt);
            }
        }
        var rate=new Rate(2);
        Reject(delegate{rate.Parse("00:01:00;01");},"DF invalid");
        Reject(delegate{rate.Parse("00:60:00:00");},"time invalid");
        Reject(delegate{rate.Parse("00:00:00:30");},"frame invalid");
        Reject(delegate{rate.Parse("24:00:00:01");},"day invalid");
        Reject(delegate{rate.Parse("03:56:23:-1");},"negative frame");
        Check(rate.Frame(107892).ToString()=="01:00:00;00","hour");
        Console.WriteLine("TC: all minute boundaries, 24h roll, 4 rates OK");
    }
    static byte[] Tc(int time,int seq,int active) {
        var b=new byte[162];b[0]=2;b[2]=3;b[3]=5;Bytes.Text(b,4,3,"TCN");b[7]=254;Bytes.Text(b,8,8,"TEST");b[16]=(byte)seq;
        for(int j=0;j<4;j++) {
            Bytes.SetLE(b,24+j*4,time+j*1000);Bytes.SetLE(b,56+j*4,180000);
            b[96+j]=(byte)(j==active?5:3);b[154+j]=(byte)(j*50);b[88+j]=(byte)(j+1);
        }
        return b;
    }
    static void Rx(){
        var ip=IPAddress.Parse("192.0.2.44");
        var s=new Show();
        var log=new Action<string>(delegate{});
        var nicA=new Nic{Ip=ip,Index=31,Mask=IPAddress.Parse("255.255.255.0")};
        var nicB=new Nic{Ip=ip,Index=42,Mask=IPAddress.Parse("255.255.255.0")};
        var a=new Bank{Mode=InMode.Listen,Nic=nicA,Count=4,First=0};
        var b=new Bank{Mode=InMode.Listen,Nic=nicB,Count=4,First=4};
        Bank.Check(a,b);b.Nic=nicA;Reject(delegate{Bank.Check(a,b);},"duplicate nic");b.Nic=nicB;
        var sender=IPAddress.Parse("192.0.2.99");
        for(int split=4;split<=6;split++){
            a.Count=split;b.Count=8-split;b.First=split;
            using(var ar=new BankReader(a,s.Decks,log,0))
            using(var br=new BankReader(b,s.Decks,log,0)){
                var groups=new BankReader[]{ar,br};
                for(int k=0;k<30;k++)for(int i=0;i<8;i++){
                    int pn=(i<split?i:i-split)+1;
                    int ix=i<split?31:42;
                    var who=IPAddress.Parse("192.0.2."+(100+pn));
                    byte[] z=Rehearsal.ExactPacket(pn,10000*i+k*30,100+i,1,300);
                    Check(NetworkInput.Dispatch(groups,ix,50001,who,z,z.Length,k*30)==1,"iface only");
                    Check(NetworkInput.Dispatch(groups,14,50001,who,z,z.Length,k*30)==0,"other iface");
                }
                for(int i=0;i<8;i++) {
                    Reading r=s.Decks[i].Read(900);Check(r.Sending && Math.Abs(r.Ms-10000*i-900)<1,"simultaneous "+i);
                    Check(r.Bpm==100+i,"bpm"+i);
                }
                byte[] conflict=Rehearsal.ExactPacket(1,42,120,1,300);
                NetworkInput.Dispatch(groups,31,50001,sender,conflict,60,928);
                Check(!s.Decks[0].Read(930).Sending&&s.Decks[split].Read(930).Sending,"channel conflict");
                Check(!s.Decks[split].Read(1300).Sending,"timeout");
            }
            s.Reset();
        }
        a.Mode=b.Mode=InMode.TcListen;a.Count=b.Count=4;b.First=4;
        b.Nic=a.Nic;a.TcSource=IPAddress.Parse("192.0.2.10");b.TcSource=IPAddress.Parse("192.0.2.11");
        Bank.Check(a,b);
        using(var ar=new BankReader(a,s.Decks,log,0))
        using(var br=new BankReader(b,s.Decks,log,0)){
            var groups=new BankReader[]{ar,br};
            for(int k=0;k<40;k++) {
                foreach(var bank in new[]{a,b}) {
                    byte[] z=Tc(4000+bank.First*1000+k*20,k,3);
                    Check(NetworkInput.Dispatch(groups,31,60001,bank.TcSource,z,162,k*20)==1,"TC address match");
                }
            }
            for(int i=0;i<8;i++) {
                var r=s.Decks[i].Read(790);
                Check(r.Sending==(i%4!=3),"TC run/pause");
                Check(Math.Abs(r.Ms-(4780+i*1000))<=11,"TC ms");
                Check(r.Bar==i%4+1&&r.Air==(i%4!=0),"TC bar and onair");
            }
        }
        Console.WriteLine("8-way isolated input: 4+4 / 5+3 / 6+2, duplicate IDs+IP across NICs, actual collision, 2 TCNet nodes OK");
    }
    static void Transport(){
        Deck d=new Deck(0);string peer="TEST";
        var b=Rehearsal.ExactPacket(1,1500,120,.92,150);
        var p=Read(b,50001);
        Check(p.Position==1500&&Math.Abs(p.Speed-.92)<1e-8&&Math.Abs(p.Bpm-110.4)<.01,"exact fields");
        d.Feed(p,0,peer);Check(!d.Read(0).Sending,"not on one sample");
        d.Feed(Read(Rehearsal.ExactPacket(1,1528,120,.92,150),50001),30,peer);Check(d.Read(32).Sending,"abs lock");
        for(int i=2;i<10;i++)d.Feed(Read(Rehearsal.ExactPacket(1,1528,120,.92,150),50001),30*i,peer);
        Check(!d.Read(275).Sending,"abs paused even with no status");
        d.Feed(Read(Rehearsal.ExactPacket(1,20000,120,1,150),50001),300,peer);Check(!d.Read(300).Sending,"abs seek gating");
        d.Feed(Read(Rehearsal.ExactPacket(1,20030,120,1,150),50001),330,peer);Check(d.Read(335).Sending&&d.Read(335).Ms>20030,"abs recover");
        d.Feed(Read(Rehearsal.ExactPacket(1,20000,120,1,150),50001),360,peer);Check(!d.Read(360).Sending,"reverse pause");
        d.Reset();var sta=Rehearsal.StatePacket("CDJ-2000NXS2",1,42,5,120,1,true,1,true,true);
        d.Feed(Read(sta,50002),0,peer);d.Feed(Read(Rehearsal.BeatPacket("CDJ-2000NXS2",1,6,120,1),50001),50,peer);
        Check(!d.Read(55).Sending,"no grid fail closed");
        Check(!d.Assign(42,1,3,GridData.Regular(1000,145,70,"","local",0)),"wrong grid with same ID");
        Check(!d.Read(55).Sending,"mismatch stops");
        Check(!d.Assign(43,1,3,GridData.Regular(1000,120,70,"","local",0)),"old reply");
        Check(d.Assign(42,1,3,GridData.Regular(1000,120,70,"","local",0)),"current reply");
        d.Feed(Read(Rehearsal.StatePacket("CDJ-2000NXS2",1,42,6,120,1,true,2,true,true),50002),68,peer);
        Reading r=d.Read(100);
        Check(r.Sending&&r.Master&&r.Air&&Math.Abs(r.Ms-2620)<1,"grid phase");
        d.Feed(Read(Rehearsal.StatePacket("CDJ-2000NXS2",1,42,6,120,1,false,3,true,true),50002),117,peer);Check(!d.Read(117).Sending,"explicit stop");
        d.Feed(Read(Rehearsal.StatePacket("CDJ-2000NXS2",1,44,6,120,1,true,4,true,true),50002),150,peer);Check(!d.Read(151).Sending,"change clears");
        d.AllowEstimate(true);
        d.Feed(Read(Rehearsal.BeatPacket("CDJ-2000NXS2",1,7,120,1),50001),300,peer);
        Check(d.Read(310).Sending&&d.Read(310).Estimated,"manual estimate");
        var em=Rehearsal.StatePacket("CDJ-2000NXS2",1,44,7,120,1,true,5,true,true);em[0xba]=1;
        d.Feed(Read(em,50002),330,peer);Check(!d.Read(335).Sending,"emergency");
        Check(!d.Read(7100).Online,"offline");
        var hello=ProLink.Hello(new byte[6],new byte[]{192,0,2,31},5);
        Check(hello.Length==54&&hello[0x24]==7&&hello[53]==100&&hello[47]==31,"observer fields");
        Console.WriteLine("NXS grid, track/cue/emergency, opt-in estimate, 3000 pause/seek/reverse OK");
    }
    static void Routing(string directory) {
        var s=new Setup();s.All=true;s.Routes[7].Stream=141;s.Base[3].Label="示例 04";s.Base[3].Start="01:00:00:00";
        string f=Path.Combine(directory,"配置.dt8");s.Save(f);var back=Setup.Load(f);
        Check(back.All&&back.Routes.Length==9&&back.Routes[7].Stream==141&&back.Base[3].Label=="示例 04","configuration roundtrip");
        Reject(delegate{s.Save(f);},"protect files");
        var rate=new Rate(1);
        var list=SetList.Parse(new[]{"Bank,Source,Slot,TrackID,Start,TrimMs,Label","A,1,3,1,01:00:00:00,-20,Example","B,1,3,1,04:00:00:00,100,Other"},"csv",rate);
        Check(list.Find(4,new Reading{Index=4,Source=1,Slot=3,TrackType=1,Track=1}).Start==360000,"CSV scopes");
        Check(list.Find(4,new Reading{Index=3,Source=1,Slot=2,TrackType=1,Track=1})==null,"CSV other slot");
        var plan=new Plan{All=true,Midi=true,Ltc=true,Art=true,Rate=rate};
        for(int j=0;j<8;j++)plan.Routes.Add(new Route{Index=j,Stream=j+1,Target=new IPEndPoint(IPAddress.Loopback,6454),
            Audio=new AudioChannel{Device=new AudioInfo{Id="device",Channels=8},Lane=j},Midi=new MidiPortInfo{Key="port"+j}});
        plan.Validate();
        plan.Routes[7].Stream=1;Reject(plan.Validate,"duplicate stream");plan.Routes[7].Stream=8;
        plan.Routes[7].Audio.Lane=0;Reject(plan.Validate,"duplicate LTC");plan.Routes[7].Audio.Lane=7;
        plan.Routes[7].Midi.Key="port0";Reject(plan.Validate,"duplicate MTC");
        Console.WriteLine("Save/open config, track map, duplicate port prevention OK");
    }
    static void Truncated(){
        byte[][] all={Rehearsal.StatePacket("CDJ-2000NXS2",1,1,1,120,1,true,1,true,true),
            Rehearsal.BeatPacket("CDJ-2000nexus",2,3,121,1),Rehearsal.ExactPacket(4,1093,122,1,155),
            ProLink.Hello(new byte[6],new byte[]{192,0,2,31},2)};
        Update u;
        for(int k=0;k<4;k++){
            byte[] d=all[k];int port=k==0?50002:k==3?50000:50001;
            for(int n=0;n<d.Length;n++)Check(!ProLink.Parse(d,n,port,out u),"truncated "+k+"/"+n);
            d[0]=0;Check(!ProLink.Parse(d,d.Length,port,out u),"magic");
        }
    }
    public static void Main(string[] a){
        string dir=a[0];Directory.CreateDirectory(dir);
        Times();Rx();Transport();Routing(dir);Truncated();Console.WriteLine("PASS "+tests+" assertions.");
    }
}}

