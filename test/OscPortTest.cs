using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
namespace DeckTime{
class OscPortTest {
    public static int Main(string[] args){
        try{
            int listen;
            using(var probe=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp)){
                probe.ExclusiveAddressUse=true;probe.Bind(new IPEndPoint(IPAddress.Loopback,0));listen=((IPEndPoint)probe.LocalEndPoint).Port;
            }
            var model=new Show();var log=new OscTrail();
            var cfg=new OscOptions{Tx=true,Rx=true,Res=true,ResThru=true,LiveRemote=true,Port=Int32.Parse(args[0]),ResPort=Int32.Parse(args[1]),Listen=listen};
            cfg.Receive[9].Enabled=true;
            cfg.Send=new[]{new SendMap{Event=Fire.Title,Scope=1,Path="/test/{deck}",Args="s:{title} | i:{deck} | f:{bpm} | s:{unit}"},new SendMap{Event=Fire.Play,Scope=1,Path="/play/{deck}",Args="i:1"}};
            using(var demo=new Rehearsal(model,true)){
                Thread.Sleep(180);
                using(var osc=new OscSession(model,cfg,log,delegate(Remote cmd,int ix){
                    if(cmd==Remote.Select)model.Selected=ix;
                    if(cmd==Remote.DemoNext)demo.SwitchSong(ix);
                    if(cmd==Remote.DemoPause)demo.SetPlay(ix,false);
                    if(cmd==Remote.DemoPlay)demo.SetPlay(ix,true);
                })){
                    Console.WriteLine(listen);Console.Out.Flush();
                    var started=Clock.Now;while(Clock.Now-started<9500){
                        if(osc.Fault!=null)throw new Exception(osc.Fault);
                        if(osc.InCount>=7&&model.Selected==5&&osc.ResCount>=5&&osc.TxCount>=10&&osc.Ignored>=1){
                            Thread.Sleep(140);Console.WriteLine("OK "+osc.InCount+" "+osc.ResCount+" "+osc.TxCount+" "+osc.Ignored);return 0;
                        }
                        Thread.Sleep(5);
                    }
                    Console.WriteLine("timeout "+osc.InCount+" "+osc.ResCount+" "+osc.TxCount+" "+osc.Ignored);return 1;
                }
            }
        }catch(Exception ex){Console.WriteLine(ex.Message);return 1;}
    }
}}

