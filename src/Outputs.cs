using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Globalization;
using System.Runtime.InteropServices;
using System.IO;
namespace DeckTime {
    sealed class Route {
        public int Index,Stream;
        public IPEndPoint Target;
        public AudioChannel Audio;
        public MidiPortInfo Midi;
    }
    sealed class Show {
        public readonly Deck[] Decks=new Deck[8];
        internal readonly OscLogic.PlaybackMemory Playback=new OscLogic.PlaybackMemory();
        public volatile int Selected;
        readonly MediaEpochs mediaA=new MediaEpochs(),mediaB=new MediaEpochs();
        volatile int split;
        public int Split {
            get{return split;}
            set{
                for(int i=0;i<Decks.Length;i++)Decks[i].Discs=i<value?mediaA:mediaB;
                split=value;
            }
        }
        public volatile int FpsIndex=1;
        public volatile int[] StartFrames=new int[8], TrimMs=new int[8];
        public volatile string[] Custom=new string[8];
        volatile SetList cues;
        volatile TitleIndex titles;
        public SetList Cues {get{return cues;}set{cues=value==null?null:value.Bind(Decks);}}
        public TitleIndex Titles {get{return titles;}set{titles=value==null?null:value.Bind(Decks);}}
        public volatile CueBook Book=CueBook.Empty;
        // 0 off, 1 selected, 2 all, independently armed in the OSC session.
        public volatile int BookMode=1;
        public Show(){for(int i=0;i<8;i++)Decks[i]=new Deck(i);Split=4;}
        public void Reset(){foreach(var deck in Decks)deck.Reset();}
        public string Name(int i){return (i<Split?"A"+(i+1):"B"+(i-Split+1));}
        public Reading Raw(int index,double now) {
            Reading r=Decks[index].Read(now);
            var titles=Titles;
            if(titles!=null&&r.HasSong&&!r.TitlePending&&r.Title.Length==0) {
                string t=titles.Find(Split,r);
                if(!String.IsNullOrEmpty(t)){r.Title=t;r.TitleOrigin="歌名表";}
            }
            return r;
        }
        internal Reading SignedOffset(Reading r,Rate rate) {
            int index=r.Index;
            SetList list=Cues;Cue cue=list==null||!r.HasSong||r.UnconfirmedTime?null:list.Find(Split,r);
            if(cue!=null){
                r.Ms+=rate.Ms(cue.Start)+cue.Trim;
                if(cue.Label.Length>0&&!r.TitlePending&&r.Title.Length==0){r.Title=cue.Label;r.TitleOrigin="起码备注";}
            }else r.Ms+=rate.Ms(StartFrames[index])+TrimMs[index];
            return r;
        }
        public Reading Signed(int index,double now,Rate rate){return SignedOffset(Raw(index,now),rate);}
        internal Reading WithOffset(Reading r,Rate rate) {
            r=SignedOffset(r,rate);
            if(r.Ms<0){r.Ms=0;r.Ready=false;r.Reason="预卷";}
            return r;
        }
        public Reading Get(int index,double now,Rate rate){return WithOffset(Raw(index,now),rate);}
    }
    sealed class Plan {
        public bool All,Art,Ltc,Midi,TcOut;
        public IPEndPoint TimeA,TimeB;
        public Rate Rate;
        public Nic Sender;
        public int ToneDb=-18,AudioTrim,MidiTrim,ArtTrim;
        public bool FullLocate=true;
        public readonly List<Route> Routes=new List<Route>();
        public string Summary {
            get {var a=new List<string>();if(Art)a.Add("Art-Net");if(TcOut)a.Add("TCNet");if(Ltc)a.Add("LTC");if(Midi)a.Add("MTC");return String.Join(" + ",a);}
        }
        // The monitor receives Show.Signed, before the common preview's zero clamp.
        public bool HasSignal(Reading r) {
            return r.Sending && ((TcOut&&r.Ms>=0)||(Art&&r.Ms+ArtTrim>=0)||
                                 (Midi&&r.Ms+MidiTrim>=0)||(Ltc&&r.Ms+AudioTrim>=0));
        }
        public void Validate(){
            if(!Art&&!Ltc&&!Midi&&!TcOut)throw new Exception("请勾选至少一种输出。");
            if(TcOut) {
                foreach(var t in All?new[]{TimeA,TimeB}:new[]{TimeA}){
                    if(t==null||t.Address.AddressFamily!=AddressFamily.InterNetwork||t.Address.GetAddressBytes()[0]>=224||
                       t.Address.GetAddressBytes()[0]==0||t.Port!=60001)throw new Exception("请核对 TCNet 时间包的目标 IPv4 地址。");
                    if(Sender!=null&&!Sender.Contains(t.Address))throw new Exception("TCNet 目标与网络出口不在同一子网。");
                }
            }
            if(Routes.Count!=(All?8:1))throw new Exception("输出行数与发送模式不符。");
            if(ToneDb> -6||ToneDb< -42)throw new Exception("LTC 电平应为 −42 至 −6 dBFS。");
            var audio=new HashSet<string>();var midis=new HashSet<string>();var net=new HashSet<string>();
            for(int i=0;i<Routes.Count;i++){
                Route r=Routes[i];string pre=All?"通道 "+(i+1)+" · ":"选中一路 · ";
                if(r.Index!=(All?i:-1))throw new Exception("通道路由次序不一致。");
                if(Art) {
                    if(r.Target==null||r.Target.Address.AddressFamily!=AddressFamily.InterNetwork||r.Target.Address.Equals(IPAddress.Any)||
                        r.Target.Address.GetAddressBytes()[0]>=224||r.Target.Address.GetAddressBytes()[0]==0)
                        throw new Exception(pre+"请填写接收端的单播或定向广播 IPv4 地址。");
                    if(r.Stream<0||r.Stream>255)throw new Exception(pre+"Stream ID 需为 0–255。");
                    if(!net.Add(r.Target+"#"+r.Stream))throw new Exception(pre+"目标 IP 和 Stream ID 与其他路重复。");
                    if(Sender!=null&&!Sender.Contains(r.Target.Address))throw new Exception(pre+"目标不在所选 Art-Net 接口子网。");
                }
                if(Ltc) {
                    var ch=r.Audio;
                    if(ch==null||ch.Lane<0||ch.Lane>=ch.Device.Channels)throw new Exception(pre+"请选择专用声卡输出。");
                    if(!audio.Add(ch.Device.Key(ch.Lane)))throw new Exception(pre+"LTC 声道与其他路重复。");
                }
                if(Midi) {
                    if(r.Midi==null)throw new Exception(pre+"请选择 MIDI 输出端口。");
                    if(!midis.Add(r.Midi.Key))throw new Exception(pre+"MTC 不能共用同一个 MIDI 输出端口。");
                }
            }
        }
    }
    interface INetOut : IDisposable {void Send(byte[] b,IPEndPoint dest);}
    sealed class ArtPort: INetOut {
        readonly Socket socket;
        public ArtPort(Nic nic,bool loopbackOnly,bool bindPort) {
            socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            try{
                socket.ExclusiveAddressUse=true;socket.SendTimeout=45;socket.EnableBroadcast=!loopbackOnly;
                var address=loopbackOnly?IPAddress.Loopback:nic==null?IPAddress.Any:nic.Ip;
                socket.Bind(new IPEndPoint(address,bindPort?Art.Port:0));
                if(nic!=null&&!loopbackOnly)nic.SelectInterface(socket);
            }catch{socket.Dispose();throw;}
        }
        public void Send(byte[] b,IPEndPoint dest){
            if(socket.SendTo(b,dest)!=b.Length)throw new IOException("网络时间码发送不完整。");
        }
        public void Dispose(){socket.Dispose();}
    }
    interface IDeferredClose:IDisposable {bool TryClose();}
    sealed class OutputLane:IDeferredClose {
        // The audio pump and the packet scheduler read at different times.
        // Each must make the same lock decision even if it runs on its own.
        struct SourceLock {
            int index,generation,transport,rewind;
            bool active,waiting;
            double lastTick,lastBase,lastSpeed,waitForEvidence,offset;
            public bool BasisChanged {get;private set;}
            public bool Rewound {get;private set;}
            public bool Accept(Reading r,double now,Rate rate,double appliedOffset,out bool restart) {
                // Rewind evidence survives the interval in which the source
                // is unlocked. A single-beat loop keeps the same beat number.
                // A media change only changes the timebase if the effective
                // cue/channel offset changed (ignore floating-point noise).
                BasisChanged=index!=r.Index||transport!=r.TransportSerial||
                    Math.Abs(offset-appliedOffset)>0.0001;
                Rewound=rewind!=r.RewindSerial;
                restart=!active||BasisChanged||Rewound||generation!=r.Generation;
                if(!r.Sending){active=false;return false;}
                if(restart) {
                    index=r.Index;generation=r.Generation;transport=r.TransportSerial;
                    rewind=r.RewindSerial;offset=appliedOffset;waiting=false;
                }else if(Math.Abs(r.Ms-(lastBase+(now-lastTick)*lastSpeed))>Math.Max(112,3.0/rate.FramesPerMs)) {
                    // A large correction needs a new observation. The timer
                    // alone cannot confirm a stable position.
                    waiting=true;waitForEvidence=r.EvidenceAt;
                }
                lastBase=r.Ms;lastTick=now;lastSpeed=r.Speed;active=true;
                if(waiting&&r.EvidenceAt<=waitForEvidence)return false;
                if(waiting){waiting=false;restart=true;}
                return true;
            }
        }
        readonly Plan settings;readonly Show show;
        readonly byte[] data;readonly Tone tone=new Tone();readonly INetOut net;
        public readonly Route Route;
        readonly IMidi midi;readonly ITryMidi asyncMidi;
        readonly Func<bool> stopping;
        SourceLock audioLock,packetLock;
        int lastGen=-1,part;
        long lastFrame=Int64.MinValue;
        int sentBeat;
        double sentAt,observedAt=Clock.Never,observedMs;
        bool midiActive,locatePending,quarterBusy;
        double nextQuarter;
        Stamp q;
        public long ArtCount,QuarterCount,SampleCount,LocateCount;
        public OutputLane(Plan p,Show s,Route r,INetOut wire,IMidi m,Func<bool> isStopping=null){
            Route=r;settings=p;show=s;data=Art.Template((byte)r.Stream);net=wire;midi=m;
            asyncMidi=m as ITryMidi;stopping=isStopping;
        }
        bool Stopping {get{return stopping!=null&&stopping();}}
        public int Index {get{return Route.Index>=0?Route.Index:show.Selected;}}
        Reading ReadSigned(double now,out double appliedOffset) {
            Reading raw=show.Raw(Index,now);
            Reading r=show.SignedOffset(raw,settings.Rate);
            appliedOffset=r.Ms-raw.Ms;
            return r;
        }
        public void Tick(double now) {
            if(Stopping||(!settings.Art&&!settings.Midi))return;
            Rate rate=settings.Rate;double offset;bool restart;
            Reading r=ReadSigned(now,out offset);
            if(!packetLock.Accept(r,now,rate,offset,out restart))return;
            if(restart)midiActive=false;
            if(packetLock.BasisChanged){lastFrame=Int64.MinValue;observedAt=Clock.Never;}
            if(lastGen!=r.Generation||packetLock.Rewound) {
                // An out-of-order absolute datagram may flag a rewind. The
                // first locked position must still be behind the last locked
                // observation. Grid loops can repeat the very same beat.
                bool backwards=r.Absolute?
                    observedAt!=Clock.Never&&r.EvidenceAt>observedAt&&r.EvidenceMs<observedMs-3:
                    packetLock.Rewound||r.EvidenceAt>sentAt&&r.Beat>0&&r.Beat<sentBeat;
                if(backwards&&lastFrame!=Int64.MinValue&&rate.At(r.Ms+settings.ArtTrim)<lastFrame)
                    lastFrame=Int64.MinValue;
                lastGen=r.Generation;
            }
            // Retain observations between frame boundaries too. A short real
            // seek can land on the same sample used for an older Art frame.
            if(r.Absolute&&r.EvidenceAt>observedAt){observedAt=r.EvidenceAt;observedMs=r.EvidenceMs;}
            if(settings.Art&&r.Ms+settings.ArtTrim>=0&&!Stopping) {
                // Compare unwrapped frame numbers. Only the wire label wraps at
                // 24 h. Late input must never replay labels already submitted.
                long frame=rate.At(r.Ms+settings.ArtTrim);
                if(frame>lastFrame) {
                    Art.Fill(data,rate.Frame(frame));net.Send(data,Route.Target);lastFrame=frame;ArtCount++;
                    sentAt=r.EvidenceAt;sentBeat=r.Beat;
                }
            }
            if(settings.Midi&&!Stopping)TickMidi(now,r.Ms+settings.MidiTrim,r.Speed,rate);
        }
        void TickMidi(double now,double ms,double speed,Rate rate) {
            if(ms<0){midiActive=false;return;}
            if(!midiActive) {
                midiActive=true;locatePending=settings.FullLocate;part=0;nextQuarter=now;quarterBusy=false;
            }
            if(locatePending) {
                // Recompute on every retry so a pending old SysEx cannot cause
                // a stale locate after a second seek or deck switch.
                Stamp current=rate.Frame(rate.At(ms));
                if(asyncMidi==null)midi.Locate(current);
                else if(!asyncMidi.TryLocate(current))return;
                locatePending=false;LocateCount++;nextQuarter=now+5;
            }
            if(now<nextQuarter||Stopping)return;
            double interval=0.25/(rate.FramesPerMs*speed);
            if(now-nextQuarter>Math.Max(2.6*interval,24)) {part=0;nextQuarter=now;}
            // All eight accepted parts encode one instant. A busy device
            // restarts at part zero and never gains credit for rejected data.
            if(part==0)q=rate.Frame(rate.At(ms));
            int msg=MidiCode.Quarter(q,part);
            if(asyncMidi==null)midi.Quarter(msg);
            else if(!asyncMidi.TryQuarter(msg)) {
                part=0;nextQuarter=now;quarterBusy=true;return;
            }
            if(quarterBusy){nextQuarter=now;quarterBusy=false;}
            QuarterCount++;part=(part+1)&7;nextQuarter+=interval;
        }
        public void WriteTone(float[] samples,int channels,int count,int sr,double now,double ahead,double trim,float level) {
            double offset;bool jump;
            Reading r=ReadSigned(now,out offset);
            if(Stopping||!audioLock.Accept(r,now,settings.Rate,offset,out jump)){
                tone.Stop();
                for(int k=Route.Audio.Lane;k<channels*count;k+=channels)samples[k]=0;
                return;
            }
            SampleCount+=tone.Render(samples,Route.Audio.Lane,channels,count,sr,settings.Rate,
                r.Ms+ahead*r.Speed+trim,r.Speed,level,jump);
        }
        public bool TryClose(){
            var deferred=midi as IDeferredClose;
            if(deferred!=null)return deferred.TryClose();
            if(midi!=null)midi.Dispose();return true;
        }
        public void Dispose(){if(!TryClose())throw new IOException("MIDI 端口仍在关闭。");}
    }
    sealed class Sender:IDisposable {
        [DllImport("winmm.dll")]static extern uint timeBeginPeriod(uint p);
        [DllImport("winmm.dll")]static extern uint timeEndPeriod(uint p);
        readonly Show show;
        public readonly Plan Plan;
        readonly ManualResetEvent cancel=new ManualResetEvent(false);
        readonly Thread thread;
        const int StopLimit=1600;
        volatile bool closed,waitExpired,resourcesReleased;
        volatile string fault;
        double requestedAt;
        public bool StopRequested {get{return closed;}}
        public bool StopTimedOut {get{return closed&&!Finished&&(waitExpired||Clock.Now-requestedAt>=StopLimit);}}
        public string Error {
            get {
                string message=fault;
                return StopTimedOut?"停止超时，尚未确认端口释放。"+message:message;
            }
        }
        public volatile bool Running;
        public bool Finished {
            get{return resourcesReleased&&!thread.IsAlive;}
            set{resourcesReleased=value;}
        }
        public volatile int Underflows;
        public long Packets,Quarters,Samples,Times;
        public Sender(Plan p,Show source):this(p,source,false) {}
        public Sender(Plan p,Show source,bool deferStart){
            show=source;Plan=p;Plan.Validate();
            thread=new Thread(Run){IsBackground=true,Name="DeckTime outputs",Priority=ThreadPriority.AboveNormal};
            thread.SetApartmentState(ApartmentState.MTA);
            if(!deferStart)Start();
        }
        public void Start() {
            lock(cancel) {
                if(closed||Finished||(thread.ThreadState&ThreadState.Unstarted)==0)return;
                try{thread.Start();}
                catch{RequestStop();throw;}
            }
        }
        public void RequestStop() {
            if(closed||Finished)return;
            lock(cancel) {
                if(closed||Finished)return;
                requestedAt=Clock.Now;closed=true;Running=false;cancel.Set();
                if((thread.ThreadState&ThreadState.Unstarted)!=0) {
                    cancel.Dispose();Finished=true;
                }
            }
        }
        // Keep the worker and all unreleased handles alive until their owners
        // confirm closure. A busy MIDI header must not delay other releases.
        void Release(List<IDisposable> pending) {
            while(pending.Count>0) {
                for(int i=pending.Count-1;i>=0;i--) {
                    try {
                        var deferred=pending[i] as IDeferredClose;
                        if(deferred==null)pending[i].Dispose();
                        else if(!deferred.TryClose())continue;
                        pending.RemoveAt(i);
                    }catch(Exception ex) {
                        if(fault==null)fault="关闭输出时出现错误。"+ex.Message;
                    }
                }
                if(pending.Count>0)Thread.Sleep(StopTimedOut?100:10);
            }
        }
        void Run() {
            bool timer=false;
            var lanes=new List<OutputLane>();var endpoints=new List<Wasapi>();ArtPort wire=null;TimingNet times=null;
            try{
                if(closed)return;
                var byDevice=new Dictionary<string,List<OutputLane>>();
                if(Plan.Art) {
                    bool local=Plan.Routes.TrueForAll(delegate(Route r){return IPAddress.IsLoopback(r.Target.Address);});
                    bool anyLocal=Plan.Routes.Exists(delegate(Route r){return IPAddress.IsLoopback(r.Target.Address);});
                    wire=new ArtPort(Plan.Sender,local,!anyLocal);
                }
                Func<bool> stopping=delegate{return closed;};
                if(Plan.TcOut&&!closed)times=new TimingNet(Plan,show,stopping);
                foreach(var r in Plan.Routes){
                    if(closed)return;
                    var l=new OutputLane(Plan,show,r,wire,Plan.Midi?new WinMidi(r.Midi,stopping):null,stopping);lanes.Add(l);
                    if(Plan.Ltc) {
                        if(!byDevice.ContainsKey(r.Audio.Device.Id))byDevice.Add(r.Audio.Device.Id,new List<OutputLane>());
                        byDevice[r.Audio.Device.Id].Add(l);
                    }
                }
                foreach(var pair in byDevice) {
                    if(closed)return;
                    var list=pair.Value;
                    endpoints.Add(new Wasapi(list[0].Route.Audio.Device,list,(float)Math.Pow(10,Plan.ToneDb/20.0),Plan.AudioTrim,stopping));
                }
                if(closed)return;
                timer=timeBeginPeriod(1)==0;
                lock(cancel){if(closed)return;Running=true;}
                double last=Clock.Now;
                while(!closed) {
                    double now=Clock.Now;
                    if(now-last>500)throw new IOException("电脑调度中断超过 500 ms，已停发。");
                    last=now;int lost=0;
                    foreach(Wasapi ep in endpoints){if(closed)break;ep.Pump(Clock.Now);lost+=ep.Underruns;}
                    if(times!=null&&!closed){times.Send(now,false);Interlocked.Exchange(ref Times,times.Count);}
                    long art=0,midi=0,sample=0;
                    foreach(OutputLane l in lanes){
                        if(!closed)l.Tick(now);
                        art+=l.ArtCount;midi+=l.QuarterCount;sample+=l.SampleCount;
                    }
                    Interlocked.Exchange(ref Packets,art);Interlocked.Exchange(ref Quarters,midi);Interlocked.Exchange(ref Samples,sample);Underflows=lost;
                    if(cancel.WaitOne(1))break;
                }
            }catch(Exception e) {
                fault=e is SocketException?"网络输出异常 "+((SocketException)e).ErrorCode+"，请检查 6454 端口及网卡。":e.Message;
            }finally{
                RequestStop();
                if(timer)timeEndPeriod(1);
                var pending=new List<IDisposable>();
                pending.AddRange(lanes);
                if(wire!=null)pending.Add(wire);
                if(times!=null)pending.Add(times);
                pending.AddRange(endpoints);
                Release(pending);
                lock(cancel){cancel.Dispose();Finished=true;}
            }
        }
        public void Dispose() {
            RequestStop();
            if(!Finished&&thread!=Thread.CurrentThread&&!thread.Join(StopLimit))waitExpired=true;
        }
    }
}

