using System;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Threading;
namespace DeckTime{
class TimeLoop {
    static void Check(bool b,string msg){if(!b){Console.WriteLine("FAIL "+msg);throw new Exception(msg);}}
    static void Main(){
        using(var dest=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp)){
            dest.ExclusiveAddressUse=true;dest.Bind(new IPEndPoint(IPAddress.Loopback,0));dest.ReceiveTimeout=1100;
            var feedback=new Show();var tx=new Show();
            var card=new Nic{Index=1,Ip=IPAddress.Loopback,Mask=IPAddress.Parse("255.0.0.0")};
            Bank a=new Bank{First=0,Count=4,Nic=card,Mode=InMode.TcListen,TcSource=IPAddress.Loopback,TcId=8101};
            Bank b=new Bank{First=4,Count=4,Nic=card,Mode=InMode.TcListen,TcSource=IPAddress.Loopback,TcId=8102};
            Bank.Check(a,b);
            using(var demo=new Rehearsal(tx,false))
            using(var ar=new BankReader(a,feedback.Decks,delegate{},0))
            using(var br=new BankReader(b,feedback.Decks,delegate{},0)) {
                var groups=new BankReader[]{ar,br};int cnt=0;
                for(int i=0;i<8;i++)tx.StartFrames[i]=(i+1)*25*3600;
                var opts=new Plan{All=true,Rate=new Rate(1),TcOut=true,TimeA=(IPEndPoint)dest.LocalEndPoint,TimeB=(IPEndPoint)dest.LocalEndPoint};
                byte[] pkt=new byte[256];
                using(var time=new TimingNet(opts,tx)){
                    for(int t=0;t<6500;t+=5){
                        demo.Advance(t);if(t<1000)continue;
                        time.Send(t,false);
                        if(t%20==0) {
                            for(int node=0;node<2;node++) {
                                int length=dest.Receive(pkt);cnt++;
                                Check(length==162 && pkt[2]==3&&pkt[7]==254 &&BitConverter.ToUInt16(pkt,0)==8101+node,"type & length");
                                NetworkInput.Dispatch(groups,1,60001,IPAddress.Loopback,pkt,length,t);
                                for(int x=0;x<4;x++){
                                    int id=node*4+x;
                                    Check(pkt[108+x*6]==1+id,"SMPTE offset");
                                    Check(pkt[96+x]==3 && pkt[107+x*6]!=0 && pkt[106+x*6]==25,"state");
                                    var refTime=tx.Decks[id].Read(t).Ms;
                                    Check(Math.Abs(refTime-BitConverter.ToUInt32(pkt,24+x*4))<1,"raw position");
                                    if(t>1100) {
                                        var back=feedback.Decks[id].Read(t);
                                        Check(back.Sending&&Math.Abs(refTime-back.Ms)<12,"decoder vs source "+id);
                                    }
                                }
                            }
                        }
                    }
                }
                for(int k=0;k<2;k++){int len=dest.Receive(pkt);Check(len==162&&pkt[107]==0&&pkt[96]!=3,"notify stop");}
                opts.All=false;
                using(var time=new TimingNet(opts,tx)){
                    for(int i=0;i<8;i++){
                        tx.Selected=i;int now=6500+20*i;demo.Advance(now);time.Send(now,false);
                        int n=dest.Receive(pkt);
                        if(i>0){
                            Check(n==162&&pkt[96]==2&&pkt[107]==0,"solo reset before a source change "+i);
                            int resetSeq=pkt[16];
                            n=dest.Receive(pkt);
                            Check(pkt[16]==((resetSeq+1)&255),"unique sequence after solo transition "+i);
                        }
                        Check(n==162&&pkt[108]==i+1&&pkt[107]==2&&pkt[97]==0&&pkt[98]==0&&pkt[99]==0,"solo "+i);
                    }
                }
                Check(dest.Receive(pkt)==162&&pkt[107]==0,"solo stop");
                Console.WriteLine(cnt+" loopback TCNet 3.5 packets / 2 overlapping-IP node IDs / 8 layers, raw and offset times, solo selections 8/8, stop OK");
            }
        }
    }
}}

