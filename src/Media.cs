using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections.Generic;
using System.Threading;

namespace DeckTime {
    // Decode an exported dbserver beat-grid reply, for offline interoperability
    // checks and import. No slot impersonation or dbserver query is needed.
    static class DbReply {
        public static GridData Read(byte[] d) {
            if(d==null||d.Length<52||d.Length>3200100||d[0]!=17||Bytes.U32(d,1)!=0x872349ae||
               d[5]!=17||d[10]!=16||Bytes.U16(d,11)!=0x4602||d[13]!=15||
               (d[14]!=4&&d[14]!=5)||d[15]!=20||Bytes.U32(d,16)!=12||
               d[20]!=6||d[21]!=6||d[22]!=6||d[23]!=3||d[32]!=17||
               Bytes.U32(d,33)!=0x2204||d[37]!=17||d[42]!=17||d[47]!=20)
                throw new InvalidDataException("不是完整的 0x4602 节拍网格响应。");
            int len=(int)Bytes.U32(d,48);
            if(len<=0||len>3200020||Bytes.U32(d,43)!=len||d.Length!=52+len+(d[14]==5?5:0)||
               (d[14]==5&&(d[24]!=6||d[len+52]!=17)))throw new InvalidDataException("网格数据长度不匹配。");
            var payload=new byte[len];Buffer.BlockCopy(d,52,payload,0,len);
            return GridData.FromDb(payload);
        }
    }

    // ONC RPC / NFSv2, restricted to the two documented Pioneer file types.
    // No directory listing, no audio access, no account credentials or writes.
    interface IRpc:IDisposable {
        byte[] Call(uint service,uint ver,uint method,byte[] args);
    }
    sealed class LinkRpc:IRpc {
        readonly Socket socket;
        readonly IPAddress player;
        readonly Func<bool> cancelled;
        readonly Dictionary<uint,int> ports=new Dictionary<uint,int>();
        uint xid=(uint)Environment.TickCount;
        double lastCall=Clock.Never;
        public LinkRpc(Nic nic,IPAddress host,Func<bool> stop) {
            if(!nic.Contains(host)||host.Equals(nic.Ip)||host.Equals(nic.Broadcast)||IPAddress.IsLoopback(host))
                throw new IOException("源碟机不在所选网卡的本地子网。");
            player=host;cancelled=stop;
            socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            try{socket.Bind(new IPEndPoint(nic.Ip,0));nic.SelectInterface(socket);socket.ReceiveTimeout=360;socket.SendTimeout=300;}
            catch{socket.Dispose();throw;}
        }
        public void Dispose(){socket.Dispose();}
        public byte[] Call(uint service,uint ver,uint method,byte[] args) {
            if(cancelled())throw new OperationCanceledException();
            int port=111;
            if(service!=100000) {
                if(!ports.TryGetValue(service,out port)) {
                    var query=new byte[16];Bytes.Set32(query,0,service);Bytes.Set32(query,4,ver);Bytes.Set32(query,8,17);
                    var res=Call(100000,2,3,query);
                    if(res.Length<4)throw new IOException("播放器未返回媒体服务端口。");
                    port=(int)Bytes.U32(res,0);
                    if(port<1024||port>65535)throw new IOException("播放器没有提供可用的网格服务。");
                    ports[service]=port;
                }
            }
            if(!(service==100000&&ver==2&&method==3||service==100005&&ver==1&&method==1||
                 service==100003&&ver==2&&(method==4||method==6)))throw new InvalidOperationException("只允许查询设备库。");
            // AUTH_NONE, no machine/user identity. No retries on access errors.
            var call=new byte[40+args.Length];Bytes.Set32(call,0,++xid);Bytes.Set32(call,8,2);
            Bytes.Set32(call,12,service);Bytes.Set32(call,16,ver);Bytes.Set32(call,20,method);args.CopyTo(call,40);
            var dest=new IPEndPoint(player,port);
            var reply=new byte[8192+256];
            for(int attempt=0;attempt<2;attempt++) {
                if(cancelled())throw new OperationCanceledException();
                if(Clock.Now-lastCall<1.0)Thread.Sleep(1);
                lastCall=Clock.Now;socket.SendTo(call,dest);
                double until=lastCall+400;
                do {
                    EndPoint from=new IPEndPoint(IPAddress.Any,0);int n;
                    try{n=socket.ReceiveFrom(reply,ref from);}catch(SocketException ex){if(ex.SocketErrorCode==SocketError.TimedOut)break;throw;}
                    if(!dest.Equals(from)||n<24||Bytes.U32(reply,0)!=xid||Bytes.U32(reply,4)!=1)continue;
                    if(Bytes.U32(reply,8)!=0||Bytes.U32(reply,16)>400)throw new IOException("碟机没有接受媒体读取请求。");
                    int off=20+(((int)Bytes.U32(reply,16)+3)&~3);
                    if(off+4>n||Bytes.U32(reply,off)!=0)throw new IOException("碟机未提供此媒体读取功能。");
                    var result=new byte[n-off-4];Buffer.BlockCopy(reply,off+4,result,0,result.Length);return result;
                }while(Clock.Now<until&&!cancelled());
            }
            throw new IOException("读取网格超时，可选本地 export.pdb 或 DAT。");
        }
    }
    sealed class DeviceFiles {
        sealed class Part:FilePart{
            readonly IRpc rpc;readonly byte[] handle;readonly long size;
            internal readonly string Identity;
            public Part(IRpc r,byte[] h,long len,byte[] attributes){
                rpc=r;handle=h;size=len;
                // NFS file handle, filesystem/file ID and mtime/ctime. Do
                // not include atime, which can change as a result of reading.
                Identity=BitConverter.ToString(h)+"."+BitConverter.ToString(attributes,72,8)+"."+BitConverter.ToString(attributes,88,16);
            }
            public long Size {get{return size;}}
            public byte[] Get(long offset,int count) {
                if(count<0||count>4194304||offset<0||offset+count>size)throw new IOException("不完整的曲目数据。");
                byte[] result=new byte[count],arg=new byte[44];handle.CopyTo(arg,0);
                for(int i=0;i<count;) {
                    // 1280 matches the public S04 client and avoids IP fragmentation at MTU 1500.
                    int ask=Math.Min(1280,count-i);
                    Bytes.Set32(arg,32,offset+i);Bytes.Set32(arg,36,ask);
                    var res=rpc.Call(100003,2,6,arg);Check(res,76);
                    int have=(int)Bytes.U32(res,72);
                    if(have<=0||have>ask||76+have>res.Length)throw new IOException("节拍数据读取不完整。");
                    Buffer.BlockCopy(res,76,result,i,have);i+=have;
                }
                return result;
            }
        }
        readonly IRpc rpc;readonly byte[] media;
        static byte[] Arg(byte[] h,string name) {
            var b=Encoding.Unicode.GetBytes(name);int start=h==null?0:32;
            var args=new byte[start+4+((b.Length+3)&~3)];
            if(h!=null)h.CopyTo(args,0);Bytes.Set32(args,start,b.Length);b.CopyTo(args,start+4);return args;
        }
        static void Check(byte[] data,int min) {
            if(data.Length<4)throw new IOException("碟机响应不完整。");
            uint status=Bytes.U32(data,0);
            if(status!=0)throw new IOException("设备库只读请求未成功，状态 "+status+"。");
            if(data.Length<min)throw new IOException("设备库回复长度不足。");
        }
        public DeviceFiles(IRpc r,int slot) {
            if(slot!=2&&slot!=3)throw new ArgumentException("仅支持 SD 和 USB。");
            rpc=r;
            var root=r.Call(100005,1,1,Arg(null,slot==2?"/B/":"/C/"));Check(root,36);
            media=new byte[32];Buffer.BlockCopy(root,4,media,0,32);
        }
        public FilePart Open(string path) {
            bool analysis=Library.SafePath(path)||(path!=null&&path.EndsWith(".EXT",StringComparison.OrdinalIgnoreCase)&&Library.SafePath(path.Substring(0,path.Length-4)+".DAT"));
            if(path!="/PIONEER/rekordbox/export.pdb"&&!analysis)throw new IOException("仅允许读取指定的曲目索引、网格和分析波形。");
            var h=(byte[])media.Clone();int len=0;uint fileType=0;byte[] attributes=null;
            foreach(string name in path.Substring(1).Split('/')){
                var r=rpc.Call(100003,2,4,Arg(h,name));Check(r,104);
                Buffer.BlockCopy(r,4,h,0,32);len=(int)Bytes.U32(r,56);fileType=Bytes.U32(r,36);attributes=r;
            }
            if(fileType!=1||len<=0)throw new IOException("播放器返回的目标不是可用的设备库或分析文件。");
            return new Part(rpc,h,len,attributes);
        }
        internal static string Identity(FilePart p){return ((Part)p).Identity;}
        internal WaveData Wave(TrackEntry e,Func<bool> cancelled,Action<string> report){
            return Library.Envelope(e,delegate(string path){
                if(cancelled())throw new OperationCanceledException();
                var f=Open(path);
                if(f.Size>16777216)throw new InvalidDataException("波形文件过大。");
                return WaveAudio.FromAnalysis(f,e.Duration*1000,e.Title);
            },report);
        }
    }

    // One reader per physical network, cached only for the connection.
    sealed class GridWorker:IDisposable {
        sealed class Index {
            public Dictionary<uint,TrackEntry> Tracks;
            public string Signature;
            public long Revision;
        }
        sealed class Job {
            public Deck Deck; public IPAddress Host; public uint Id; public int Source,Slot,Epoch,Serial;public string Key,Match;public bool OnlyTitle,Force;
        }
        readonly Dictionary<string,Index> cache=new Dictionary<string,Index>();
        readonly Dictionary<string,GridData> grids=new Dictionary<string,GridData>();
        readonly Dictionary<string,WaveData> waves=new Dictionary<string,WaveData>();
        readonly Dictionary<string,int> epoch=new Dictionary<string,int>();
        readonly Dictionary<Deck,Job> last=new Dictionary<Deck,Job>();
        readonly HashSet<Deck> refresh=new HashSet<Deck>();
        long revision;
        readonly Queue<Job> jobs=new Queue<Job>();
        readonly AutoResetEvent ready=new AutoResetEvent(false);
        readonly object gate=new object();
        readonly Func<IPAddress,Func<bool>,IRpc> connect;
        readonly Action<string> log;
        readonly Thread worker;
        volatile bool stopping;
        public GridWorker(Nic n,Action<string> note):this(n,note,null){}
        internal GridWorker(Nic n,Action<string> note,Func<IPAddress,Func<bool>,IRpc> factory) {
            connect=factory??delegate(IPAddress host,Func<bool> stop){return new LinkRpc(n,host,stop);};
            log=note;worker=new Thread(Run){IsBackground=true,Name="Device grid reader",Priority=ThreadPriority.BelowNormal};worker.Start();
        }
        int Current(string key){int e;return epoch.TryGetValue(key,out e)?e:0;}
        public void Retry(Deck deck) {lock(gate){last.Remove(deck);refresh.Add(deck);}}
        public void Unmount(int unit,int slot) {
            lock(gate) {
                string unitKey=unit+"."+slot;
                epoch[unitKey]=Current(unitKey)+1;
            }
        }
        public void Request(Deck deck,IPAddress host,Update p) {
            lock(gate) {
                if(stopping)return;
                if(p.Track==0||p.TrackType!=1||(p.Slot!=2&&p.Slot!=3)||p.Mode==0||p.Mode==2) {last.Remove(deck);return;}
                string key=p.Source+"."+p.Slot;
                int serial=deck.SongIdentity;
                int e=Current(key);string match=key+"."+e+"."+host+"."+p.Track+"."+serial;
                Job prev;
                if(last.TryGetValue(deck,out prev)&&prev.Match==match)return;
                // Keep one queued request per deck. Rapid A-B-A changes must
                // not fill the queue with obsolete queries or expose CSV.
                for(int n=jobs.Count;n>0;n--){
                    Job pending=jobs.Dequeue();
                    if(pending.Deck!=deck)jobs.Enqueue(pending);
                }
                var job=new Job{Deck=deck,Host=host,Id=p.Track,Source=p.Source,Slot=p.Slot,Key=key,Epoch=e,
                    Serial=serial,Match=match,Force=refresh.Remove(deck),OnlyTitle=p.Name.IndexOf("3000",StringComparison.OrdinalIgnoreCase)>=0};
                last[deck]=job;deck.LibraryNote(serial,"读取设备库…",true);
                jobs.Enqueue(job);
                ready.Set();
            }
        }
        bool Invalid(Job j) {
            if(stopping)return true;
            Job active;
            lock(gate)if(Current(j.Key)!=j.Epoch||!last.TryGetValue(j.Deck,out active)||active!=j)return true;
            var r=j.Deck.Read(Clock.Now);
            return !r.Online||r.Track!=j.Id||r.Slot!=j.Slot||r.Source!=j.Source||r.SongSerial!=j.Serial||!r.StatusFresh||r.Mode==0||r.Mode==2;
        }
        void LoadWave(Job j,DeviceFiles files,TrackEntry e,string key) {
            if(!Library.SafePath(e.Path)||Invalid(j))return;
            WaveData found;
            if(!j.Force&&waves.TryGetValue(key,out found)){j.Deck.SetWave(j.Serial,found);return;}
            // Keep timecode available before fetching the extended envelope.
            // Never list directories or request user audio from a player.
            var result=files.Wave(e,delegate{return Invalid(j);},delegate(string warning){
                if(!Invalid(j))log("播放器 "+j.Source+" · #"+j.Id+" · "+warning);
            });
            if(result==null||Invalid(j))return;
            if(waves.Count>=32)waves.Clear();
            waves[key]=result;
            if(!j.Deck.SetWave(j.Serial,result))log("播放器 "+j.Source+" · #"+j.Id+" 的波形与当前曲长不符。");
        }
        void Run(){
            try{
                while(!stopping) {
                    Job j;lock(gate)j=jobs.Count>0?jobs.Dequeue():null;
                    if(j==null){ready.WaitOne(500);continue;}
                    bool finished=false;
                    try {
                        if(Invalid(j))continue;
                        GridData data=null;
                        using(var rpc=connect(j.Host,delegate{return Invalid(j);})) {
                            var files=new DeviceFiles(rpc,j.Slot);
                            var pdb=files.Open("/PIONEER/rekordbox/export.pdb");
                            string sig=j.Host+"."+j.Epoch+"."+DeviceFiles.Identity(pdb)+"."+pdb.Size+"."+BitConverter.ToString(pdb.Get(0,28));
                            Index table;TrackEntry entry;
                            if(j.Force||!cache.TryGetValue(j.Key,out table)||table.Signature!=sig||
                                !table.Tracks.TryGetValue(j.Id,out entry)||!Library.SameEntry(pdb,entry)){
                                table=new Index{Signature=sig,Revision=++revision,Tracks=Library.ReadPdb(pdb,delegate{return Invalid(j);},
                                    delegate(int n){j.Deck.LibraryNote(j.Serial,"读取索引 · "+n+" 首",true);})};
                                if(Invalid(j))continue;
                                cache[j.Key]=table;
                            }
                            if(!table.Tracks.TryGetValue(j.Id,out entry))throw new IOException("设备库中没有该曲目 ID。");
                            if(Invalid(j))continue;
                            bool named=j.Deck.DeviceEntry(j.Id,j.Source,j.Slot,j.Serial,entry);
                            string key=j.Key+"."+table.Revision+"."+j.Id;
                            if(j.OnlyTitle||j.Deck.HasManualGrid(j.Serial)){
                                j.Deck.LibraryNote(j.Serial,named?"":"设备库未提供歌名。",false);
                                if(named)log("播放器 "+j.Source+" · 已取得 #"+j.Id+" 的曲名");
                                LoadWave(j,files,entry,key);
                                finished=true;
                                continue;
                            }
                            if(!Library.SafePath(entry.Path))throw new IOException("设备库未提供有效的 DAT 网格位置。");
                            try{
                                var dat=files.Open(entry.Path);
                                string gridKey=key+"."+DeviceFiles.Identity(dat)+"."+dat.Size;
                                if(!grids.TryGetValue(gridKey,out data)){
                                    data=Library.Anlz(dat,entry.Title,entry.Duration,"LINK 网格");
                                    if(grids.Count>=48)grids.Clear();grids[gridKey]=data;
                                }
                                if(!Invalid(j)){
                                    if(j.Deck.LoadGrid(j.Id,j.Source,j.Slot,j.Serial,data))log("播放器 "+j.Source+" · 已读取 #"+j.Id+" 的 "+data.Count+" 个拍点");
                                    else log("网格 #"+j.Id+" 未应用，请核对当前曲目与播放器拍速。");
                                }
                            }finally{if(!Invalid(j))LoadWave(j,files,entry,key);}
                            finished=true;
                        }
                    }catch(OperationCanceledException) {}
                    catch(Exception ex) {if(!stopping&&!Invalid(j)) {j.Deck.LibraryNote(j.Serial,ex.Message,false);log("设备库 #"+j.Id+" · "+ex.Message);finished=true;}}
                    finally{
                        if(!finished||Invalid(j))lock(gate){
                            Job active;
                            if(last.TryGetValue(j.Deck,out active)&&active==j){
                                last.Remove(j.Deck);j.Deck.CancelLookup(j.Serial);
                            }
                        }
                    }
                }
            }finally{ready.Dispose();}
        }
        public void Dispose() { lock(gate){if(stopping)return;stopping=true;ready.Set();}worker.Join(950); }
    }
}

