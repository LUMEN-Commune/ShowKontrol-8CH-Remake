using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.IO;
using System.Globalization;

namespace DeckTime {
    sealed class OscTrail {
        readonly object gate=new object();
        readonly Queue<string> lines=new Queue<string>();
        public volatile int Revision;
        public string LastAddress="";
        public void Add(string entry){
            lock(gate){
                while(lines.Count>=120)lines.Dequeue();
                lines.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff",CultureInfo.InvariantCulture)+"   "+entry);Revision++;
            }
        }
        public string[] Snapshot(){lock(gate)return lines.ToArray();}
        public void Clear(){lock(gate){lines.Clear();Revision++;LastAddress="";}}
    }
    // Separate socket and worker isolate OSC traffic from LTC and MIDI scheduling.
    sealed class OscSession:IDisposable {
        public readonly OscOptions Config;
        readonly OscTrail log;
        readonly Socket send,listen;
        readonly IPEndPoint tx,res;
        readonly IPAddress allow;
        readonly OscLogic logic;
        readonly Action<Remote,int,int> control;
        readonly Func<bool> awaitingUi;
        readonly Func<int> selectionRevision;
        struct Received {
            public OscMsg Message;
            public int Revision;
        }
        readonly Queue<Received> deferred=new Queue<Received>();
        readonly Thread worker;
        readonly ManualResetEvent stop;
        readonly Queue<Action> actions=new Queue<Action>();
        public volatile bool Closed;
        bool stopReleased;
        public bool Finished {get{return worker==null||!worker.IsAlive;}}
        public volatile string Fault;
        public volatile int TxCount,ResCount,InCount,Ignored,SendErrors;
        double windowAt=Clock.Never,lastWarn=Clock.Never;
        int received,sent;
        readonly Dictionary<string,double> recent=new Dictionary<string,double>();
        readonly Queue<KeyValuePair<string,double>> history=new Queue<KeyValuePair<string,double>>();
        public OscSession(Show model,OscOptions options,OscTrail trail,Action<Remote,int> remote)
            :this(model,options,trail,delegate(Remote command,int i,int revision){
                if(remote!=null)remote(command,i);
            },null,null){}
        internal OscSession(Show model,OscOptions options,OscTrail trail,Action<Remote,int,int> remote,Func<bool> pending,Func<int> revision) {
            Config=options.Copy();Config.Validate(true);log=trail;control=remote;awaitingUi=pending;selectionRevision=revision;
            if(Config.Rx)allow=IPAddress.Parse(Config.Allow);
            if(Config.Tx)tx=new IPEndPoint(IPAddress.Parse(Config.Host),Config.Port);
            if(Config.Res)res=new IPEndPoint(IPAddress.Parse(Config.ResHost),Config.ResPort);
            stop=new ManualResetEvent(false);
            try{
                if(Config.Rx){
                    listen=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                    listen.ExclusiveAddressUse=true;listen.ReceiveBufferSize=128*1024;
                    listen.Bind(new IPEndPoint(IPAddress.Parse(Config.Local),Config.Listen));
                    listen.Blocking=false;
                }
                if(Config.Tx||Config.Res){
                    send=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                    send.SendTimeout=30;send.EnableBroadcast=false;
                    if((tx==null||IPAddress.IsLoopback(tx.Address))&&(res==null||IPAddress.IsLoopback(res.Address)))
                        send.Bind(new IPEndPoint(IPAddress.Loopback,0));
                }
                logic=new OscLogic(model,Config,Transmit,Warning);
                worker=new Thread(Run){IsBackground=true,Name="DeckTime OSC"};worker.Start();
            }catch(Exception ex){
                if(listen!=null)listen.Dispose();if(send!=null)send.Dispose();stop.Dispose();
                throw new IOException("OSC 启动失败，请核对监听地址和 UDP 端口占用。"+ex.Message);
            }
        }
        public void Manual(int channel) {Enqueue(delegate{logic.Manual(channel,null,Clock.Now);});}
        public void TryMessage(bool toRes,OscMsg message){Enqueue(delegate{Transmit(toRes,message);});}
        void Enqueue(Action request){
            lock(actions){if(!Closed&&actions.Count<24)actions.Enqueue(request);}
        }
        void Warning(string s) {
            double now=Clock.Now;
            if(now-lastWarn>500){lastWarn=now;log.Add("!  "+TitleText.Short(s,164));}
        }
        // Feedback is identified by the exact peer (including its UDP port).
        // A separate controller on the same computer may repeat identical
        // packets even during the echo window.
        void Remember(IPEndPoint target,byte[] data){
            if(!Config.Rx||!target.Address.Equals(allow))return;
            double now=Clock.Now;
            while(history.Count>0&&(history.Count>=1024||now-history.Peek().Value>=250)){
                var entry=history.Dequeue();
                double at;
                if(recent.TryGetValue(entry.Key,out at)&&at==entry.Value)recent.Remove(entry.Key);
            }
            string key=target.ToString()+":"+Convert.ToBase64String(data);
            recent[key]=now;
            history.Enqueue(new KeyValuePair<string,double>(key,now));
        }
        bool Reflected(IPEndPoint from,OscMsg msg){
            if(!from.Equals(tx)&&!from.Equals(res))return false;
            string key=from.ToString()+":"+Convert.ToBase64String(OscWire.Pack(msg));
            double at;
            return recent.TryGetValue(key,out at)&&Clock.Now-at<250;
        }
        void Transmit(bool toRes,OscMsg msg){
            if(Closed||send==null||!(toRes?Config.Res:Config.Tx))return;
            // A flood of inbound feedback or periodic position messages cannot
            // exhaust the dedicated event path for authored timeline cues.
            bool priority=logic!=null&&logic.SendingMarker;
            if(!priority&&sent>=550){Ignored++;Warning("普通 OSC 流量超过 550 包/秒，已限流。库标记单独发送。");return;}
            try{
                byte[] packet=OscWire.Pack(msg);
                var target=toRes?res:tx;
                if(Closed)return;
                send.SendTo(packet,target);if(!priority)sent++;
                if(toRes)ResCount++;else TxCount++;
                Remember(target,packet);
                log.Add((toRes?"RES → ":"OUT → ")+target+"   "+msg.Display());
            }catch(Exception ex){SendErrors++;Warning("OSC 发送失败 · "+ex.Message);}
        }
        void Control(Remote command,int index,int revision){
            if(command==Remote.Stop)RequestStop();
            // A selection received before or inside a timecode prompt must
            // not slip through when it reaches either queue. Carry the exact
            // receive revision all the way to the UI callback.
            if(command==Remote.Select&&selectionRevision!=null&&(revision==-1||revision!=selectionRevision())){
                Ignored++;return;
            }
            control(command,index,revision);
        }
        bool Waiting {get{return awaitingUi!=null&&awaitingUi();}}
        void Dispatch(Received item){
            if(Closed)return;
            try{logic.Incoming(item.Message,Clock.Now,delegate(Remote op,int i){Control(op,i,item.Revision);});}
            catch(Exception e){Ignored++;Warning("已忽略无效 OSC 消息 · "+e.Message);}
        }
        void Receive(IPEndPoint from,List<OscMsg> incoming,int revision){
            received+=incoming.Count;
            // Keep each ordinary bundle intact under pressure. A valid stop
            // bypasses both limits and every pending UI action.
            bool limited=received>500||deferred.Count+incoming.Count>128;
            foreach(var msg in incoming){
                if(Closed)break;
                try{
                    if(Reflected(from,msg)){Ignored++;continue;}
                    bool wait=limited||deferred.Count>0||Waiting;
                    if(wait&&Config.LiveRemote){
                        int index;
                        var rule=logic.IncomingRule(msg,out index);
                        if(rule!=null&&rule.Action==Remote.Stop){
                            Control(Remote.Stop,index,revision);
                            InCount++;log.LastAddress=msg.Address;log.Add("IN  ← "+from+"   "+msg.Display());
                            break;
                        }
                    }
                    if(limited){Ignored++;Warning("OSC 接收繁忙，已限制普通映射。");continue;}
                    InCount++;log.LastAddress=msg.Address;log.Add("IN  ← "+from+"   "+msg.Display());
                    var item=new Received{Message=msg,Revision=revision};
                    if(wait)deferred.Enqueue(item);
                    else Dispatch(item);
                }catch(Exception e){Ignored++;Warning("已忽略无效 OSC 消息 · "+e.Message);}
            }
        }
        void Run(){
            var buffer=new byte[OscWire.Limit+1];EndPoint addr=new IPEndPoint(IPAddress.Any,0);
            try{
                while(!Closed){
                    double now=Clock.Now;
                    if(now-windowAt>=1000){windowAt=now;received=sent=0;}
                    for(int j=0;j<12&&!Closed;j++){
                        Action act=null;lock(actions)if(actions.Count>0)act=actions.Dequeue();
                        if(act==null)break;act();
                    }
                    if(listen!=null){
                        for(int k=0;k<24&&!Closed&&listen.Poll(0,SelectMode.SelectRead);k++){
                            int n;
                            try{n=listen.ReceiveFrom(buffer,ref addr);}
                            catch(SocketException e){
                                if(e.SocketErrorCode==SocketError.WouldBlock)break;
                                if(e.SocketErrorCode==SocketError.MessageSize||e.SocketErrorCode==SocketError.ConnectionReset){Ignored++;continue;}
                                throw;
                            }
                            var from=(IPEndPoint)addr;
                            if(!from.Address.Equals(allow)||n>OscWire.Limit){Ignored++;continue;}
                            int revision=selectionRevision==null?0:selectionRevision();
                            try{Receive(from,OscWire.Parse(buffer,n),revision);}
                            catch(Exception e){Ignored++;Warning("已忽略无效 OSC 消息 · "+e.Message);}
                        }
                        // Never block the receiver on WPF. Read and recognize
                        // emergency stops even while selection is pending.
                        for(int j=0;j<64&&!Closed&&deferred.Count>0&&!Waiting;j++)Dispatch(deferred.Dequeue());
                    }
                    if(!Closed&&(Config.Tx||Config.Res))logic.Sample(Clock.Now);
                    if(stop.WaitOne(5))break;
                }
            }catch(Exception ex){if(!Closed){Fault=ex.Message;log.Add("OSC 异常 · "+ex.Message);}}
            finally{
                Closed=true;
                try{if(listen!=null)listen.Dispose();}
                finally{try{if(send!=null)send.Dispose();}finally{ReleaseStop();}}
            }
        }
        public void RequestStop(){
            Closed=true;
            if(stop!=null)lock(stop)if(!stopReleased)stop.Set();
        }
        void ReleaseStop(){
            if(stop!=null)lock(stop)if(!stopReleased){stopReleased=true;stop.Dispose();}
        }
        public void Dispose() {
            RequestStop();
            if(worker!=null&&(worker==Thread.CurrentThread||!worker.Join(1750)))return;
            ReleaseStop();
        }
    }
}

