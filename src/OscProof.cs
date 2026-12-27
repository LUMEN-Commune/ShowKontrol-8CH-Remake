using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Diagnostics;
using System.IO;

namespace DeckTime {
    static class OscProof {
        static Socket Sink(){
            Socket s=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            s.ExclusiveAddressUse=true;s.Bind(new IPEndPoint(IPAddress.Loopback,0));return s;
        }
        static int Port(Socket s){return ((IPEndPoint)s.LocalEndPoint).Port;}
        static OscMsg Read(Socket s,string path,string text){
            var b=new byte[OscWire.Limit];var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<1800){
                if(!s.Poll(80000,SelectMode.SelectRead))continue;
                int n=s.Receive(b);var pkt=OscWire.Parse(b,n)[0];
                if(pkt.Address==path&&(text==null||pkt.Data.Length>0&&(string)pkt.Data[0]==text))return pkt;
            }
            throw new IOException("回环未收到 "+path);
        }
        public static string Run(){
            var model=new Show();var history=new OscTrail();int selection=-1;
            string han="夜航，繁體中文 · Live | {deck} 🌊";
            var input=new OscMsg("/check",han,17,0.5f,12345678901L,1.25,true,false,null,new byte[]{1,2,3});
            byte[] buf=OscWire.Pack(input);var parsed=OscWire.Parse(buf,buf.Length)[0];
            SelfTest.Assert(parsed.Tags==",sifhdTFNb"&&(string)parsed.Data[0]==han&&buf.Length%4==0,"OSC 中文 / 类型");
            using(var generic=Sink())using(var res=Sink())using(var source=Sink())using(var demo=new Rehearsal(model,true)){
                int listen;
                do{using(var s=Sink())listen=Port(s);}while(listen>=60000&&listen<=60002||listen>=50000&&listen<=50002);
                var opt=new OscOptions{Res=true,ResThru=true,Port=Port(generic),ResPort=Port(res),Listen=listen,LiveRemote=true};
                var endpoint=new IPEndPoint(IPAddress.Loopback,listen);
                using(var service=new OscSession(model,opt,history,delegate(Remote cmd,int ix){
                    if(cmd==Remote.Select){model.Selected=ix;Interlocked.Exchange(ref selection,ix);}
                })){
                    Read(res,OscOptions.TextPath,Rehearsal.Titles[0]);
                    Read(generic,"/decktime/1/title",Rehearsal.Titles[0]);
                    source.SendTo(OscWire.Pack(new OscMsg("/decktime/select",2)),endpoint);
                    Read(res,OscOptions.TextPath,Rehearsal.Titles[1]);SelfTest.Assert(selection==1,"接收选台");
                    source.SendTo(OscWire.Pack(new OscMsg("/decktime/2/name",han)),endpoint);
                    Read(res,OscOptions.TextPath,han);Read(generic,"/decktime/2/title",han);
                    string path="/composition/layers/3/clips/5/connect";
                    source.SendTo(OscWire.Pack(new OscMsg(path,1)),endpoint);
                    var clip=Read(res,path,null);SelfTest.Assert(clip.Tags==",i"&&(int)clip.Data[0]==1,"RES 转发");
                    SelfTest.Assert(service.SendErrors==0,"发送状态");
                }
                using(var reuse=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp)){
                    reuse.ExclusiveAddressUse=true;reuse.Bind(endpoint);
                }
            }
            return "通过    简繁中文与混排文字、9 种参数、外部选台、歌名反馈、RES 字幕与素材转发、端口释放。仅本机临时端口。";
        }
    }
}

