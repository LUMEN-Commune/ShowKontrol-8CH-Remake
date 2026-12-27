using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.IO;
using System.Globalization;
using System.Threading;
namespace DeckTime{
sealed class OscTests{
    static int assertions;
    static void Check(bool pass,string msg){assertions++;if(!pass)throw new Exception(msg);}
    static void Reject(Action fn,string name){bool bad=false;try{fn();}catch(Exception){bad=true;}Check(bad,name);}
    static Update Status(int id,int seq,bool playing,bool air) {
        byte[] raw=Rehearsal.StatePacket("CDJ-3000",1,(uint)id,5,123,1,playing,seq,false,air);
        Update p;Check(ProLink.Parse(raw,raw.Length,50002,out p),"status");return p;
    }
    static void Pos(Deck deck,double ms,double now) {
        byte[] raw=Rehearsal.ExactPacket(1,ms,123,1,360);
        Update p;Check(ProLink.Parse(raw,raw.Length,50001,out p),"position");deck.Feed(p,now,"fixture");
    }
    static void Events(){
        var s=new Show();var d=s.Decks[0];var count=new Dictionary<string,int>();
        var tx=new List<SendMap>();
        foreach(Fire e in new[]{Fire.FirstPlay,Fire.Load,Fire.Title,Fire.Play,Fire.Pause,Fire.AirOn,Fire.AirOff,Fire.Lost,Fire.Select,Fire.Point}) {
            tx.Add(new SendMap{Event=e,Path="/"+e.ToString(),Args="s:{title}",PointMs=1300,Filter="~中文"});count["/"+e.ToString()]=0;
        }
        tx.Add(new SendMap{Event=Fire.Point,PointMs=1300,Repeat=true,Path="/repeat",Args="s:{title}"}); count["/repeat"]=0;
        tx.Add(new SendMap{Event=Fire.Point,PointMs=3000,Path="/skip",Args="s:{title}"});count["/skip"]=0;
        tx.Add(new SendMap{Event=Fire.Load,Filter="#41",Path="/number",Args="i:{id}"});count["/number"]=0;
        var c=new OscOptions{Send=tx.ToArray()};c.Validate(false);
        var logic=new OscLogic(s,c,(isres,m)=>{count[m.Address]++;},msg=>{throw new Exception(msg);});
        // Already loaded and playing at arming. No false playback transition.
        d.Feed(Status(40,1,true,false),0,"fixture");Pos(d,0,0);
        d.NameFromLibrary(40,1,3,d.SongIdentity,"中文零号","本地库");logic.Sample(0);
        Check(count["/Title"]==1&&count["/Play"]==0&&count["/Load"]==0,"opening baseline");
        int old=d.SongIdentity;
        d.Feed(Status(41,2,true,true),20,"fixture");Pos(d,1000,20);logic.Sample(20);
        Check(count["/number"]==1&&count["/Load"]==0,"load by ID before title");
        Check(!d.NameFromLibrary(40,1,3,old,"错误歌曲","设备库"),"wrong track");
        Check(d.NameFromLibrary(41,1,3,d.SongIdentity,"繁體中文 | Live {title}","设备库"),"metadata");
        for(int t=40;t<=440;t+=20){Pos(d,980+t,t);logic.Sample(t);}
        Check(count["/Play"]==1&&count["/FirstPlay"]==1&&count["/Load"]==1&&count["/AirOn"]==1,"delayed title exactly once");
        Check(count["/Point"]==1&&count["/repeat"]==1,"forward crossing");
        d.Feed(Status(41,3,false,false),450,"fixture");logic.Sample(450);
        d.Feed(Status(41,4,true,true),500,"fixture");Pos(d,1000,500);logic.Sample(500);
        for(int t=520;t<=960;t+=20){Pos(d,500+t,t);logic.Sample(t);}
        Check(count["/Pause"]==1&&count["/Play"]==2&&count["/FirstPlay"]==1,"pause / resume");
        Check(count["/AirOn"]==2&&count["/AirOff"]==1,"air edges");
        Check(count["/Point"]==1&&count["/repeat"]==2,"repeat policy");
        Pos(d,29000,990);logic.Sample(990);Pos(d,29030,1020);logic.Sample(1020);
        Check(count["/skip"]==0&&count["/Play"]==2,"no catch-up on seek");
        logic.Sample(2600);logic.Sample(2680);Check(count["/Lost"]==1,"lost edge");
        d.Feed(Status(41,5,true,true),2700,"fixture");Pos(d,30100,2700);logic.Sample(2700);
        Check(count["/Play"]==2&&count["/FirstPlay"]==1&&count["/Load"]==1&&count["/Title"]==2,"no re-trigger on resume link");
        old=d.SongIdentity;
        d.Feed(Status(99,6,true,false),2800,"fixture");d.Feed(Status(41,7,true,false),2820,"fixture");
        Check(!d.NameFromLibrary(41,1,3,old,"旧请求","本地库"),"A-B-A epoch");
        Check(d.Read(2820).Title=="","clear stale title on track change");
        Console.WriteLine("PASS  delayed CJK title, ID and title filters, cue crossing/rearm, seek gap, pause, reconnect, A-B-A");
    }
    static byte[] TC(int type){var b=new byte[type==254?162:type==5?300:548];b[0]=19;b[2]=3;b[3]=5;b[4]=84;b[5]=67;b[6]=78;b[7]=(byte)type;b[17]=2;return b;}
    static void Metadata(){
        var s=new Show();var ip=IPAddress.Parse("192.0.2.5");var a=new Bank{First=0,Count=4,Nic=new Nic{Index=4,Ip=IPAddress.Parse("192.0.2.99"),Mask=IPAddress.Parse("255.255.255.0")},Mode=InMode.TcListen};
        using(var g=new BankReader(a,s.Decks,delegate{},0)){
            byte[] t=TC(254);t[96]=t[97]=3;Bytes.SetLE(t,24,12405);Bytes.SetLE(t,28,87023);g.Digest(t,t.Length,60001,ip,0);
            byte[] status=TC(5);Bytes.SetLE(status,50,1234);Bytes.SetLE(status,54,999);
            g.Digest(status,status.Length,60000,ip,6);
            Check(s.Decks[0].Read(7).Track==0,"TIME-only bank ignored another bank's status traffic");
            // No socket is opened. Emulate a joined bank for the separate metadata tests.
            a.Mode=InMode.TcJoin;
            g.Digest(status,status.Length,60000,ip,12);
            var meta=TC(200);meta[24]=4;meta[25]=1;Bytes.SetLE(meta,543,1234);
            string title="繁體歌名 霓虹海岸 · Sunset 2026";
            Encoding.Unicode.GetBytes(title).CopyTo(meta,285);g.Digest(meta,548,65023,ip,14);
            Check(s.Decks[0].Read(15).Title==title&&s.Decks[0].Read(15).Track==1234,"TC 3.5 UTF16");
            byte[] m2=TC(200);m2[3]=4;m2[24]=4;m2[25]=2;Bytes.SetLE(m2,543,999);
            Encoding.UTF8.GetBytes("夜色，回聲").CopyTo(m2,285);g.Digest(m2,548,65023,ip,18);
            Check(s.Decks[1].Read(20).Title=="夜色，回聲","TC 3.4 UTF8");
            Bytes.SetLE(status,50,1235);g.Digest(status,status.Length,60000,ip,40);g.Digest(meta,548,65023,ip,50);
            Check(s.Decks[0].Read(60).Title==""&&g.Meta==2,"delayed old TC packet rejected");
            Bytes.SetLE(meta,543,1235);g.Digest(meta,548,65023,ip,70);
            t[16]=1;g.Digest(t,162,60001,ip,73);
            Check(s.Decks[0].Read(75).Title==title&&g.Meta==3,"right TC id");
            t[96]=0;t[16]=2;g.Digest(t,162,60001,ip,80);
            Check(s.Decks[0].Read(82).Title=="","TC empty reset");
            byte[] req=BankReader.AskTitle(TC(2),4);
            Check(req.Length==26&&req[7]==20&&req[24]==4&&req[25]==4,"TC request 20/4");
        }
        string[] names={"孤岛","夜航 · Legacy","未命名「测试」🌊","风，云　光","繁體 | 雙語 {deck}"};
        foreach(string n in names)foreach(bool wide in new[]{true,false}){
            byte[] bytes=(wide?Encoding.Unicode:Encoding.UTF8).GetBytes(n+"\0padding");
            Check(TitleText.Decode(bytes,0,bytes.Length,wide)==n,"unicode "+wide);
        }
        var csv=TitleIndex.Parse(new[]{"Bank,Source,Slot,TrackID,Title","A,1,3,7,\"风,云与\"\"雨\"\"\"","B,1,3,7,漫遊之城"},"test");
        Check(csv.Find(4,new Reading{Track=7,Source=1,Slot=3,Index=0})=="风,云与\"雨\"","csv quoting");
        Check(csv.Find(4,new Reading{Track=7,Source=1,Slot=3,Index=4})=="漫遊之城","bank title");
        Reject(delegate{TitleIndex.Parse(new[]{"A,1,3,7,甲","A,1,3,7,乙"},"file");},"duplicate key");
        Console.WriteLine("PASS  TCNet 3.4/3.5 layer metadata and title request, Unicode / quoted CSV / source isolation");
    }
    static void Wire(string dest){
        var tests=new[]{new OscMsg("/test",1,-35,128.25f,"中文歌名",true,false,null),new OscMsg("/song",7.125,-1234567891011L,new byte[]{7,2,1}),new OscMsg("/empty")};
        foreach(var t in tests){
            var d=OscWire.Pack(t);var m=OscWire.Parse(d,d.Length)[0];
            Check(m.Address==t.Address&&m.Tags==t.Tags&&OscWire.Pack(m).SequenceEqual(d),"wire roundtrip");
            for(int n=0;n<d.Length;n++){int size=n;Reject(delegate{OscWire.Parse(d,size);},"truncated");}
        }
        byte[] b=Encoding.ASCII.GetBytes("#bundle\0").Concat(new byte[]{0,0,0,0,0,0,0,1}).ToArray();
        foreach(var m in tests){var x=OscWire.Pack(m);b=b.Concat(new byte[]{0,0,0,(byte)x.Length}).Concat(x).ToArray();}
        Check(OscWire.Parse(b,b.Length).Count==3,"bundle");
        b[14]=1;Reject(delegate{OscWire.Parse(b,b.Length);},"future bundle");
        var p=new OscOptions();p.Host="127.0.0.1";p.Port=p.Listen;
        Reject(delegate{p.Validate(true);},"self-loop");p.Port=9000;
        p.Res=true;p.ResAll=true;Reject(delegate{p.Validate(true);},"one shared subtitle address");
        p.ResPath=OscOptions.TextPath.Replace("layers/1","layers/{deck}");p.Validate(true);
        Check(OscContext.TimeMs("02:03.456")==123456&&OscContext.TimeMs("01:00:00.100")==3600100,"clock parser");
        Reject(delegate{OscContext.TimeMs("01:99");},"bad cue time");
        var ctx=OscContext.Example();var r=ctx.Raw;r.Title="星河 | 中文 {deck}";ctx.Raw=r;
        var packet=ctx.Create("/title/{deck}","s:{title} | f:{bpm} | i:{deck} | s:{unit}");
        Check(packet.Data.Length==4&&packet.Tags==",sfis"&&(string)packet.Data[0]==r.Title,"literal title");
        var config=new Setup{Osc=p};p.Send[1].Filter="~中文";p.Receive[3].Path="/a/{deck}/title";
        string path=Path.Combine(dest,"custom.dt8");config.Save(path);
        var q=Setup.Load(path);
        Check(q.Osc.ResAll&&q.Osc.Send[1].Filter=="~中文"&&q.Osc.Receive[3].Path=="/a/{deck}/title"&&q.Osc.Receive.Length==10,"save config");
        File.WriteAllBytes(Path.Combine(dest,"title.osc"),OscWire.Pack(packet));
        Console.WriteLine("PASS  OSC framing, immediate bundle, no self-loop, saved custom mappings / title literals");
    }
    static void Incoming(){
        var s=new Show();var c=new OscOptions{Res=true,ResThru=true,ResText=false};
        var relay=c.Receive[9];relay.Enabled=true;
        List<OscMsg> net=new List<OscMsg>(),res=new List<OscMsg>();
        int did=0;
        var logic=new OscLogic(s,c,(isRes,msg)=>(isRes?res:net).Add(msg),delegate{});
        using(var demo=new Rehearsal(s,false)){
            for(int i=0;i<=1000;i+=5)demo.Advance(i);
            Action<Remote,int> control=delegate(Remote a,int x){did++;if(a==Remote.Select)s.Selected=x;};
            logic.Incoming(new OscMsg("/decktime/select",8),1001,control);
            Check(s.Selected==7,"deck 8");
            logic.Incoming(new OscMsg("/decktime/0/select",1),1002,control);
            logic.Incoming(new OscMsg("/decktime/1/select",0),1003,control);
            Check(did==1,"reject invalid deck and release");
            logic.Incoming(new OscMsg("/decktime/8/name","簡繁中文 · 你好"),1010,control);
            logic.Incoming(new OscMsg("/decktime/8/query"),1011,control);
            Check(net.Count==1&&(string)net[0].Data[0]=="簡繁中文 · 你好","OSC rename & reply");
            logic.Incoming(new OscMsg("/cue/4",1),1012,control);
            Check(res.Count==1&&res[0].Address=="/composition/layers/1/clips/4/connect"&&(int)res[0].Data[0]==1,"remap");
            logic.Incoming(new OscMsg("/composition/columns/3/connect",1),1013,control);
            Check(res.Count==2&&res[1].Address=="/composition/columns/3/connect","through");
            logic.Incoming(new OscMsg("/not-a-command","ignore"),1014,control);
            logic.Incoming(new OscMsg("/decktime/stop",1),1015,control);
            Check(res.Count==2&&net.Count==1&&did==1,"no blanket relay; no remote stop default");
            c.LiveRemote=true;logic.Incoming(new OscMsg("/decktime/stop",1),1016,control);
            Check(did==2,"explicit stop enabled");
            c.ResText=true;c.ResAll=true;c.ResPath=OscOptions.TextPath.Replace("layers/1/","layers/{deck}/");
            res.Clear();logic.Sample(1020);logic.Sample(1025);Check(res.Count==8,"initial 8 titles only once");
            Check(res.Select(o=>o.Address).Distinct().Count()==8,"8 distinct text layers");
            demo.SwitchSong(4);demo.Advance(1030);logic.Sample(1031);
            Check(res.Count==9&&(string)res[8].Data[0]==Rehearsal.Alternate[4],"one track changes");
        }
        Console.WriteLine("PASS  OSC control, rename/query, remap, explicit forwarding, eight layers and one-deck title changes");
    }
    public static int Main(string[] args){
        try{
            Directory.CreateDirectory(args[0]);Wire(args[0]);Events();Metadata();Incoming();Console.WriteLine(OscProof.Run());
            Console.WriteLine("PASS "+assertions+" additional checks");return 0;
        }catch(Exception ex){Console.WriteLine("FAIL "+ex.GetType().Name+" "+ex.Message);return 1;}
    }
}}

