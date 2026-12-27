using System;
using System.IO;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace DeckTime {
    sealed class Nic {
        public int Index;public IPAddress Ip,Mask,Broadcast;public string Name,Id;public byte[] Mac;
        public static List<Nic> All(){
            var nics=new List<Nic>();
            foreach(var n in NetworkInterface.GetAllNetworkInterfaces()){
                if(n.OperationalStatus!=OperationalStatus.Up||n.NetworkInterfaceType==NetworkInterfaceType.Loopback||
                   n.NetworkInterfaceType==NetworkInterfaceType.Tunnel||!n.Supports(NetworkInterfaceComponent.IPv4))continue;
                try{
                    var prop=n.GetIPProperties();var ipv4=prop.GetIPv4Properties();
                    foreach(var item in prop.UnicastAddresses) {
                        if(item.Address.AddressFamily!=AddressFamily.InterNetwork||item.IPv4Mask==null||IPAddress.IsLoopback(item.Address))continue;
                        var ip=item.Address.GetAddressBytes();var m=item.IPv4Mask.GetAddressBytes();
                        byte[] b=new byte[4];for(int i=0;i<4;i++)b[i]=(byte)(ip[i]|~m[i]);
                        nics.Add(new Nic{Index=ipv4.Index,Name=n.Name,Id=n.Id,Ip=item.Address,Mask=item.IPv4Mask,
                            Broadcast=new IPAddress(b),Mac=n.GetPhysicalAddress().GetAddressBytes()});
                    }
                }catch(NetworkInformationException){}
            }
            return nics;
        }
        public bool Contains(IPAddress host) {
            if(host==null||host.AddressFamily!=AddressFamily.InterNetwork)return false;
            byte[] ip=Ip.GetAddressBytes(),a=host.GetAddressBytes(),m=Mask.GetAddressBytes();
            if(a[0]>=224||a[0]==0)return false;
            for(int i=0;i<4;i++)if(((ip[i]^a[i])&m[i])!=0)return false;
            return true;
        }
        public void SelectInterface(Socket s) {
            if(Index>0 && !IPAddress.IsLoopback(Ip))s.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,IPAddress.HostToNetworkOrder(Index));
        }
        public override string ToString(){return Name+"   ·   "+Ip;}
    }
    enum InMode { None, Link, Listen, TcListen, TcJoin }
    sealed class Bank {
        public Nic Nic;
        public int First,Count;
        public InMode Mode;
        public bool AutoGrids,Estimate;
        public IPAddress TcSource;
        public int TcId=-1;
        public bool Tc {get{return Mode==InMode.TcListen||Mode==InMode.TcJoin;}}
        public string Label{get{return First==0?"A":"B";}}
        public bool Accepts(int iface,int port,IPAddress addr) {
            return Mode!=InMode.None && Nic!=null && iface==Nic.Index && Nic.Contains(addr) &&
                (Tc ? (Mode==InMode.TcListen?port==TcNet.TimingPort:port>=60000) && (TcSource==null||addr.Equals(TcSource)) : port>=50000&&port<=50002 && !addr.Equals(Nic.Ip));
        }
        public int Map(int unit){return unit<1||unit>Count?-1:First+unit-1;}
        public static void Check(Bank a,Bank b){
            if(a.Mode==InMode.None&&b.Mode==InMode.None)throw new Exception("请至少选择一个输入组。");
            if(a.Mode!=InMode.None&&b.Mode!=InMode.None&&a.Nic.Index==b.Nic.Index) {
                if(!(a.Tc&&b.Tc&&a.TcSource!=null&&b.TcSource!=null&&(!a.TcSource.Equals(b.TcSource)||(a.TcId>=0&&b.TcId>=0&&a.TcId!=b.TcId))))
                    throw new Exception("两组碟机要接入不同的物理网卡或 VLAN 接口。两个 TCNet 节点共网时，请分别填写来源 IP 或 IP#节点号。");
            }
            if(a.Mode!=InMode.None&&b.Mode!=InMode.None&&a.Nic.Index!=b.Nic.Index&&a.Nic.Ip.Equals(b.Nic.Ip)&&
               (a.Mode==InMode.Link||a.Mode==InMode.TcJoin||b.Mode==InMode.Link||b.Mode==InMode.TcJoin))
                throw new Exception("两个活动输入接口的本机 IPv4 地址相同。请给电脑两张网卡使用不同地址，以便正确发送在线声明。");
            foreach(var g in new[]{a,b}){
                if(g.Mode==InMode.None)continue;
                if(g.Count>4&&g.Tc)throw new Exception("每个 TCNet 节点只映射 L1–L4 四个实体层，请改用 4 + 4。");
                if(g.Tc && g.TcSource!=null && !g.Nic.Contains(g.TcSource))throw new Exception(g.Label+" 组 TCNet 来源不在所选子网。");
                if(g.Mode==InMode.Link && (g.Nic.Mac.Length!=6||g.Nic.Ip.Equals(g.Nic.Broadcast)))throw new Exception(g.Label+" 组需要支持广播的有线网卡。");
            }
        }
    }
    sealed partial class BankReader: IDisposable {
        public readonly Bank Config;
        readonly Deck[] decks;
        // Other players on this LAN can own the drives used by a mapped
        // deck. Verify their status without routing them to an output lane.
        readonly Deck[] sources=new Deck[7];
        readonly IPAddress[] peers=new IPAddress[7];
        readonly double[] lastPeer=new double[7];
        readonly IPAddress[] observed=new IPAddress[7];
        readonly string[] hardware=new string[7];
        readonly double[] activity=new double[7],mountStatus=new double[7];
        readonly bool[,] awaitingMount=new bool[7,4],usedMedia=new bool[7,4];
        readonly MediaEpochs mediaEpoch;
        public int MediaEpoch(int unit,int slot){if(unit<1||unit>6||(slot!=2&&slot!=3))return -1;lock(gate)return mediaEpoch.Get(unit,slot);}
        internal bool BindCatalog(Reading at,LocalCatalog b){
            lock(gate){
                if(stopped||Config.Tc||!b.IsCurrent||at.Source<1||at.Source>6||(at.Slot!=2&&at.Slot!=3)||
                    b.Disc!=mediaEpoch.Get(at.Source,at.Slot)||awaitingMount[at.Source,at.Slot]||
                    decks[at.Index].SongIdentity!=at.SongSerial)return false;
                usedMedia[at.Source,at.Slot]=true;
                for(int i=Config.First;i<Config.First+Config.Count;i++)decks[i].BindCatalog(at.Source,at.Slot,b);
                return true;
            }
        }
        readonly Action<string> note;
        readonly Socket send;
        readonly int tcListen,nodeId;
        readonly GridWorker media;
        readonly double started=Clock.Now;
        readonly object gate=new object();
        double next,tcSeen=Clock.Never;
        string tcIdentity;
        bool stopped,sent;
        int sequence;
        public long Status,Beats,Exact,Presence,Ticks,Rejected;
        public string Info="";
        void Log(string message){note(Config.Label+" 组 · "+message);}
        public BankReader(Bank c,Deck[] all,Action<string> log,int listen) {
            Config=c;decks=all;note=log;tcListen=listen;mediaEpoch=decks[c.First].Discs;
            nodeId=1+(int)(BitConverter.ToUInt16(Guid.NewGuid().ToByteArray(),0)%65534);
            for(int i=0;i<mountStatus.Length;i++)mountStatus[i]=Clock.Never;
            for(int u=1;u<sources.Length;u++)sources[u]=u<=c.Count?decks[c.First+u-1]:new Deck(-1);
            for(int i=0;i<c.Count;i++){
                decks[c.First+i].Discs=mediaEpoch;
                decks[c.First+i].AllowEstimate(c.Estimate);
                decks[c.First+i].AutoLibrary(c.Mode==InMode.Link&&c.AutoGrids,c.Count);
            }
            if(c.Mode==InMode.Link||c.Mode==InMode.TcJoin) {
                send=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                try{
                    send.EnableBroadcast=true;send.SendTimeout=180;send.Bind(new IPEndPoint(c.Nic.Ip,0));c.Nic.SelectInterface(send);
                    if(c.Mode==InMode.Link && c.AutoGrids)media=new GridWorker(c.Nic,Log);
                }catch{send.Dispose();throw;}
                next=started+(c.Tc?50:3200);
                Info=c.Tc?"TCNet 从节点":"先监听 3.2 秒";
            }else Info="只监听";
        }
        void Halt(string reason) {
            stopped=true;Info=reason;Log(reason);
            for(int i=0;i<Config.Count;i++)decks[Config.First+i].Block(reason);
        }
        public void Digest(byte[] data,int n,int port,IPAddress sender,double now) {
            lock(gate) {
                if(stopped)return;
                if(Config.Tc){ReadTc(data,n,port,sender,now);return;}
                Update p;if(!ProLink.Parse(data,n,port,out p)){Rejected++;return;}
                int unit=p.Number;
                if(unit==7 && p.Type==Kind.Online && Config.Mode==InMode.Link) {Halt("7 号观察节点已占用，已停止本组");return;}
                if(!p.Name.StartsWith("CDJ-",StringComparison.OrdinalIgnoreCase)) {Rejected++;return;}
                if(unit<1||unit>=sources.Length){Rejected++;return;}
                int ix=Config.Map(unit);
                if(ix<0&&p.Type!=Kind.Online&&p.Type!=Kind.Status){Rejected++;return;}
                Deck source=sources[unit];
                if(p.Type==Kind.Online){
                    byte[] ip=sender.GetAddressBytes();for(int i=0;i<4;i++)if(ip[i]!=data[44+i]){Rejected++;return;}
                }
                ExpireSources(now);
                if(p.Type==Kind.Online) {
                    Presence++;
                    if(peers[unit]!=null&&!peers[unit].Equals(sender)&&now-lastPeer[unit]<5100){
                        Halt("同组存在重复的 "+unit+" 号碟机");return;
                    }
                    string mac=BitConverter.ToString(data,38,6);
                    if(hardware[unit]!=null&&hardware[unit]!=mac){
                        RetireSource(unit,"来源机已更换");
                        source.Reset();
                    }
                    hardware[unit]=mac;
                    peers[unit]=sender;lastPeer[unit]=now;
                }
                if(p.Type==Kind.Status)Status++;else if(p.Type==Kind.Exact)Exact++;else if(p.Type==Kind.Beat)Beats++;
                if(!source.Feed(p,now,sender.ToString()))return;
                if(observed[unit]!=null&&!observed[unit].Equals(sender))RetireSource(unit,"来源地址已更换");
                observed[unit]=sender;activity[unit]=now;
                if(p.Type!=Kind.Status)return;
                mountStatus[unit]=now;
                ObserveMount(unit,3,data[0x6f]==0);
                ObserveMount(unit,2,data[0x73]==0);
                if(ix<0)return;
                if(p.Source<1||p.Source>6||(p.Slot!=2&&p.Slot!=3)||awaitingMount[p.Source,p.Slot])return;
                if(p.TrackType==1&&p.Track!=0)usedMedia[p.Source,p.Slot]=true;
                if(media!=null&&p.Source>=1&&p.Source<=Config.Count&&peers[p.Source]!=null&&now-lastPeer[p.Source]<5200&&
                    (p.Name.Contains("2000")||p.Name.Contains("3000"))&&sent)
                    media.Request(decks[ix],peers[p.Source],p);
            }
        }
        void ObserveMount(int unit,int slot,bool mounted){
            if(mounted){
                awaitingMount[unit,slot]=false;usedMedia[unit,slot]=true;
            }else if(usedMedia[unit,slot]){
                // A remote deck may have loaded the medium before we ever
                // received status from the owner. Its first "empty" counts.
                MediaGone(unit,slot);
            }else awaitingMount[unit,slot]=true;
        }
        // A player can keep sending announcements while its media status is
        // missing. Never let that mask a long gap in the source's own reports.
        void ExpireSources(double now){
            for(int u=1;u<sources.Length;u++){
                if(observed[u]!=null&&now-activity[u]>=5200)RetireSource(u,"来源机离线");
                else if(mountStatus[u]>=0&&now-mountStatus[u]>=5200)RetireMedia(u,"介质状态超时");
            }
        }
        void RetireMedia(int unit,string reason){
            for(int s=2;s<=3;s++)if(usedMedia[unit,s])MediaGone(unit,s,reason);
            mountStatus[unit]=Clock.Never;
        }
        void RetireSource(int unit,string reason){
            RetireMedia(unit,reason);
            peers[unit]=observed[unit]=null;hardware[unit]=null;
        }
        void MediaGone(int unit,int slot,string reason="介质已卸载"){
            mediaEpoch.Advance(unit,slot);
            awaitingMount[unit,slot]=true;usedMedia[unit,slot]=false;
            if(media!=null)media.Unmount(unit,slot);
            for(int i=Config.First;i<Config.First+Config.Count;i++)decks[i].ClearMedia(unit,slot,false);
            if(!stopped)Log(unit+" 号机 "+(slot==2?"SD":"USB")+" · "+reason+"，旧绑定及该槽的表项已停用，请核对后重新载入。");
        }
        public bool Retry(int index) {
            if(media==null||stopped||index<Config.First||index>=Config.First+Config.Count)return false;
            media.Retry(decks[index]);return true;
        }
        byte[] NodePacket(bool leave,double now) {
            var b=new byte[leave?28:68];
            Bytes.SetLE(b,0,nodeId);b[2]=3;b[3]=5;Bytes.Text(b,4,3,"TCN");b[7]=(byte)(leave?3:2);Bytes.Text(b,8,8,"DECK8-"+Config.Label);
            b[16]=(byte)(sequence++);b[17]=4;b[18]=8;
            Bytes.SetLE(b,20,(int)((now*1000)%1000000));b[24]=(byte)(now-tcSeen<2000?1:0);b[26]=(byte)tcListen;b[27]=(byte)(tcListen>>8);
            if(!leave) {
                int sec=(int)((now-started)/1000)%43200;b[28]=(byte)sec;b[29]=(byte)(sec>>8);
                Bytes.Text(b,32,16,"DeckTime");Bytes.Text(b,48,16,"DeckTime 8");b[64]=1;
            }
            return b;
        }
        public void Heartbeat(double now) {
            lock(gate){
                if(stopped)return;
                if(!Config.Tc)ExpireSources(now);
                if(send==null||now<next)return;
                int count=0;
                for(int u=1;u<peers.Length;u++)if(peers[u]!=null&&now-lastPeer[u]<5200)count++;
                if(!Config.Tc&&count==0){next=now+300;Info="等待碟机广播";return;}
                try{
                    var d=Config.Tc?NodePacket(false,now):ProLink.Hello(Config.Nic.Mac,Config.Nic.Ip.GetAddressBytes(),count+1);
                    var address=Config.Tc && Config.TcSource!=null?Config.TcSource:Config.Nic.Broadcast;
                    send.SendTo(d,new IPEndPoint(address,Config.Tc?60000:50000));
                    if(Config.Tc)GetNames(now);
                    if(!sent)Log(Config.Tc?"已发送 TCNet 从节点声明":"已发送 7 号观察节点心跳");
                    next=now+(Config.Tc?1000:1500);sent=true;Info=Config.Tc?"TCNet 从节点":"观察节点 7";
                }catch(Exception ex){Halt("心跳发送失败 · "+ex.Message);}
            }
        }
        public void Dispose() {
            lock(gate){
                stopped=true;
                if(!Config.Tc)for(int u=1;u<=6;u++)RetireMedia(u,"连接已关闭");
                for(int i=Config.First;i<Config.First+Config.Count;i++)decks[i].AutoLibrary(false);
                if(send!=null) {
                    if(Config.Tc&&sent)try{send.SendTo(NodePacket(true,Clock.Now),new IPEndPoint(Config.TcSource??Config.Nic.Broadcast,60000));}catch(SocketException){}
                    send.Dispose();
                }
            }
            if(media!=null)media.Dispose();
        }
    }
    sealed class NetworkInput:IDisposable {
        readonly List<Socket> sockets=new List<Socket>();
        readonly List<Thread> threads=new List<Thread>();
        readonly List<BankReader> groups=new List<BankReader>();
        readonly Action<string> log;
        readonly ManualResetEvent quit=new ManualResetEvent(false);
        volatile bool closed;
        public string Fault;
        public string Stats {
            get {
                var info=new List<string>();
                foreach(var r in groups)info.Add(r.Config.Label+"   "+r.Info+"    "+(r.Config.Tc?"TIME "+r.Ticks+"    歌名 "+r.Meta:
                    "发现 "+r.Presence+"    状态 "+r.Status+"    拍点 "+r.Beats+"    位置 "+r.Exact)+"    忽略 "+r.Rejected);
                return String.Join(Environment.NewLine,info);
            }
        }
        public int MediaEpoch(Reading r){
            foreach(var g in groups)if(r.Index>=g.Config.First&&r.Index<g.Config.First+g.Config.Count)
                return g.MediaEpoch(r.Source,r.Slot);
            return -1;
        }
        public bool BindCatalog(Reading r,LocalCatalog b){
            foreach(var g in groups)if(r.Index>=g.Config.First&&r.Index<g.Config.First+g.Config.Count)return g.BindCatalog(r,b);
            return false;
        }
        public bool Retry(int index) {
            foreach(var g in groups)if(g.Retry(index))return true;
            return false;
        }
        internal static Socket Open(int port) {
            Socket socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            try {
                socket.ExclusiveAddressUse=true;socket.ReceiveBufferSize=512*1024;
                socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
                socket.Bind(new IPEndPoint(IPAddress.Any,port));return socket;
            }catch{socket.Dispose();throw;}
        }
        void Add(int port){
            try{sockets.Add(Open(port));}
            catch(SocketException e){throw new IOException("UDP "+port+" 无法绑定，检查占用端口的同类程序。系统错误 "+e.ErrorCode);}
        }
        public NetworkInput(Bank a,Bank b,Deck[] decks,Action<string> reporter){
            Bank.Check(a,b);log=reporter;
            try {
                if(a.Mode==InMode.Link||a.Mode==InMode.Listen||b.Mode==InMode.Link||b.Mode==InMode.Listen) {
                    Add(50000);Add(50001);Add(50002);
                }
                if(a.Tc||b.Tc)Add(60001);
                int port=0;
                if(a.Mode==InMode.TcJoin||b.Mode==InMode.TcJoin) {
                    Add(60000);Add(60002);
                    for(int i=65023;i<65055;i++)try{sockets.Add(Open(i));port=i;break;}catch(SocketException){}
                    if(port==0)throw new IOException("TCNet 没有可用的单播监听端口。");
                }
                foreach(var g in new[]{a,b})if(g.Mode!=InMode.None)groups.Add(new BankReader(g,decks,log,port));
                foreach(var socket in sockets) {
                    var captured=socket;var t=new Thread(new ThreadStart(delegate{Receive(captured);}));
                    t.IsBackground=true;t.Name="Input "+socket.LocalEndPoint;threads.Add(t);t.Start();
                }
                var pulse=new Thread(new ThreadStart(delegate{
                    while(!quit.WaitOne(60))foreach(var g in groups)g.Heartbeat(Clock.Now);
                })){IsBackground=true,Name="Network presence"};
                threads.Add(pulse);pulse.Start();
            }catch{Dispose();throw;}
        }
        public static int Dispatch(IList<BankReader> list,int iface,int port,IPAddress addr,byte[] d,int n,double now) {
            int hits=0;
            foreach(var g in list)if(g.Config.Accepts(iface,port,addr)){g.Digest(d,n,port,addr,now);hits++;}
            return hits;
        }
        void Receive(Socket socket){
            try {
                int port=((IPEndPoint)socket.LocalEndPoint).Port;byte[] d=new byte[65536];
                EndPoint remote=new IPEndPoint(IPAddress.Any,0);
                while(!closed) {
                    IPPacketInformation info;SocketFlags flags=SocketFlags.None;
                    int n=socket.ReceiveMessageFrom(d,0,d.Length,ref flags,ref remote,out info);
                    if(n<24||closed)continue;
                    Dispatch(groups,info.Interface,port,((IPEndPoint)remote).Address,d,n,Clock.Now);
                }
            }catch(Exception e){if(!closed){Fault="输入中断 · "+e.Message;log(Fault);}}
        }
        public void Dispose(){
            if(closed)return;closed=true;quit.Set();foreach(var s in sockets)s.Dispose();
            foreach(var t in threads)if(t.IsAlive)t.Join(450);
            foreach(var g in groups)g.Dispose();
            quit.Dispose();
        }
    }
}

