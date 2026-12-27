using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
namespace DeckTime{
class LiveLoop{
    static void Check(bool v,string what){if(!v)throw new Exception(what);}
    static Socket Local(int port){
        var d=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
        d.ExclusiveAddressUse=true;d.ReceiveBufferSize=512*1024;d.ReceiveTimeout=350;
        d.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        d.Bind(new IPEndPoint(IPAddress.Loopback,port));return d;
    }
    public static void Main(string[] args) {
        using(var sock=Local(0))
        using(var transmitter=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp)){
            var v=Rehearsal.ExactPacket(3,81020,120,1,133);
            transmitter.SendTo(v,sock.LocalEndPoint);
            EndPoint remote=new IPEndPoint(IPAddress.Any,0);
            byte[] d=new byte[65536];SocketFlags flags=0;IPPacketInformation info;
            int n=sock.ReceiveMessageFrom(d,0,d.Length,ref flags,ref remote,out info);
            Update p;Check(ProLink.Parse(d,n,50001,out p)&&p.Position==81020&&info.Interface>0,"packet information");
            Console.WriteLine("WSARecvMsg on isolated IPv4 loopback: packet info interface OK");
        }
        using(var sink=Local(0)){
            var s=new Show();
            using(var demo=new Rehearsal(s,true)){
                for(int i=0;i<8;i++)s.StartFrames[i]=25*3600*(i+1);
                Thread.Sleep(860);
                var plan=new Plan{All=true,Rate=new Rate(1),Art=true};
                var target=(IPEndPoint)sink.LocalEndPoint;
                for(int i=0;i<8;i++)plan.Routes.Add(new Route{Index=i,Stream=i+1,Target=target});
                using(var sender=new Sender(plan,s)){
                    var times=new List<double>[8];var holes=new int[8];var wraps=new int[8];var frames=new int[8];
                    for(int i=0;i<8;i++){times[i]=new List<double>();frames[i]=-1;}
                    var t=Stopwatch.StartNew();bool cut=false,restore=false;int fromLost=0;
                    int duration=args.Length>0?Int32.Parse(args[0]):9000;
                    while(t.ElapsedMilliseconds<duration){
                        if(t.ElapsedMilliseconds>2500&&!cut){demo.Drop(2);cut=true;}
                        if(t.ElapsedMilliseconds>4900&&!restore){demo.Drop(2);restore=true;}
                        if(sender.Error!=null)throw new Exception(sender.Error);
                        byte[] d=new byte[64];if(!sink.Poll(100000,SelectMode.SelectRead))continue;
                        int n=sink.Receive(d);int ch=d[13]-1;
                        Check(n==19&&ch>=0&&ch<8&&d[17]==ch+1&&d[18]==1,"wrong routing");
                        int v=d[14]+25*(d[15]+60*d[16]);int a=frames[ch];
                        if(a>=0&&v!=a+1) {
                            if(v<=a)wraps[ch]++;else holes[ch]+=v-a-1;
                        }
                        if(ch==2&&t.ElapsedMilliseconds>3500&&t.ElapsedMilliseconds<4870)fromLost++;
                        times[ch].Add(t.Elapsed.TotalMilliseconds);frames[ch]=v;
                    }
                    Check(fromLost==0,"sent disconnected route");
                    for(int i=0;i<8;i++){
                        var count=times[i].Count;
                        Console.WriteLine("Time {0:F2}s, stream {1}: {2} received, forward gaps {3}, repeats/backwards {4}",t.Elapsed.TotalSeconds,i+1,count,holes[i],wraps[i]);
                        Check(count>(duration-(i==2?3600:450))/1000.0*24.2,"rate or missing samples");
                        Check(wraps[i]==0,"backwards");
                    }
                }
                byte[] buffer=new byte[64];while(sink.Poll(5000,SelectMode.SelectRead))sink.Receive(buffer);
                var solo=new Plan{All=false,Rate=new Rate(1),Art=true};
                solo.Routes.Add(new Route{Index=-1,Stream=0,Target=target});
                using(var sender=new Sender(solo,s)) {
                    for(int i=7;i>=0;i--){
                        s.Selected=i;var timer=Stopwatch.StartNew();int found=0;
                        while(timer.ElapsedMilliseconds<322){
                            if(!sink.Poll(50000,SelectMode.SelectRead))continue;
                            int n=sink.Receive(buffer);Check(n==19&&buffer[13]==0,"not solo");
                            if(timer.ElapsedMilliseconds>70){Check(buffer[17]==i+1,"stale old route");found++;}
                        }
                        Check(found>=4,"cannot switch");
                        for(int j=0;j<8;j++)Check(s.Decks[j].Read(Clock.Now).Sending,"not all 8 read in solo");
                    }
                }
                while(sink.Poll(3000,SelectMode.SelectRead))sink.Receive(buffer);
                Check(!sink.Poll(270000,SelectMode.SelectRead),"sent after stop");
                Console.WriteLine("SOLO switch 8/8; input clocks 8/8; disconnect suppressed, stop confirmed");
            }
        }
    }
}}

