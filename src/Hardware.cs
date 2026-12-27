using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.IO;

namespace DeckTime {
    sealed class MidiPortInfo {
        public int Index;public string Name,Key;
        public override string ToString(){return Name;}
    }
    interface IMidi:IDisposable {void Quarter(int message);void Locate(Stamp time);}
    // Synchronous IMidi implementations accept every call or throw.
    // A driver with transient backpressure reports each actual submission.
    interface ITryMidi:IMidi {bool TryQuarter(int message);bool TryLocate(Stamp time);}
    sealed class WinMidi:ITryMidi,IDeferredClose {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Caps {
            public ushort mid,pid;public uint version;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string name;
            public ushort type,voices,notes,channels;public uint caps;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Header {
            public IntPtr message;public uint length,written;
            public IntPtr user;public uint flags;public IntPtr next,reserved;public uint offset;
            public IntPtr x0,x1,x2,x3,x4,x5,x6,x7;
        }
        [DllImport("winmm.dll")]static extern uint midiOutGetNumDevs();
        [DllImport("winmm.dll")]static extern uint midiOutGetDevCapsW(UIntPtr device,out Caps caps,uint size);
        [DllImport("winmm.dll")]static extern uint midiOutOpen(out IntPtr handle,uint index,IntPtr callback,IntPtr instance,uint flags);
        [DllImport("winmm.dll")]static extern uint midiOutShortMsg(IntPtr h,uint message);
        [DllImport("winmm.dll")]static extern uint midiOutPrepareHeader(IntPtr h,IntPtr p,uint size);
        [DllImport("winmm.dll")]static extern uint midiOutLongMsg(IntPtr h,IntPtr p,uint size);
        [DllImport("winmm.dll")]static extern uint midiOutUnprepareHeader(IntPtr h,IntPtr p,uint size);
        [DllImport("winmm.dll")]static extern uint midiOutClose(IntPtr h);
        // One port owns each prepared header until Unprepare returns success.
        internal interface IPort {
            uint Short(uint message);
            uint Prepare(IntPtr p,uint size);
            uint Long(IntPtr p,uint size);
            uint Unprepare(IntPtr p,uint size);
            uint Close();
        }
        sealed class Port:IPort {
            readonly IntPtr handle;
            public Port(MidiPortInfo info) {
                MidiPortInfo actual=List().Find(delegate(MidiPortInfo v){return v.Key==info.Key&&v.Index==info.Index;});
                if(actual==null)throw new IOException("MIDI 端口已变化，请刷新设备。");
                Ok(midiOutOpen(out handle,(uint)info.Index,IntPtr.Zero,IntPtr.Zero,0));
            }
            public uint Short(uint message){return midiOutShortMsg(handle,message);}
            public uint Prepare(IntPtr p,uint size){return midiOutPrepareHeader(handle,p,size);}
            public uint Long(IntPtr p,uint size){return midiOutLongMsg(handle,p,size);}
            public uint Unprepare(IntPtr p,uint size){return midiOutUnprepareHeader(handle,p,size);}
            public uint Close(){return midiOutClose(handle);}
        }
        public static List<MidiPortInfo> List() {
            var entries=new List<MidiPortInfo>();var counts=new Dictionary<string,int>();
            for(uint i=0;i<midiOutGetNumDevs();i++) {
                Caps c;if(midiOutGetDevCapsW((UIntPtr)i,out c,(uint)Marshal.SizeOf(typeof(Caps)))!=0)continue;
                if(String.IsNullOrEmpty(c.name)||c.name.IndexOf("Microsoft GS Wavetable",StringComparison.OrdinalIgnoreCase)>=0)continue;
                int copy;counts.TryGetValue(c.name,out copy);counts[c.name]=++copy;
                entries.Add(new MidiPortInfo{Index=(int)i,Name=c.name+(copy==1?"":" ["+copy+"]"),Key=c.name+"|"+c.mid+"|"+c.pid+"|"+copy});
            }
            return entries;
        }
        static readonly uint Size=(uint)Marshal.SizeOf(typeof(Header));
        const uint StillPlaying=65,NotReady=67;
        IPort port;
        readonly Func<bool> stopping;
        bool Stopping {get{return stopping!=null&&stopping();}}
        IntPtr header,mem;
        bool pending;
        double issued,busySince=Clock.Never;
        static void Ok(uint status){if(status!=0)throw new IOException("MIDI 输出错误 "+status+"，请检查端口或其他程序的占用。");}
        public WinMidi(MidiPortInfo info,Func<bool> isStopping=null):this(delegate{return new Port(info);},isStopping) {}
        internal WinMidi(Func<IPort> open,Func<bool> isStopping=null) {
            stopping=isStopping;
            try {header=Marshal.AllocHGlobal((int)Size);mem=Marshal.AllocHGlobal(10);port=open();}
            catch {Dispose();throw;}
        }
        bool Done(bool closing){
            if(!pending)return true;
            uint result=port.Unprepare(header,Size);
            if(result==StillPlaying||result==NotReady) {
                if(!closing&&Clock.Now-issued>1500)throw new IOException("MIDI 定位消息发送超时。");
                return false;
            }
            Ok(result);pending=false;return true;
        }
        bool Accepted(uint result){
            if(result==NotReady||result==StillPlaying) {
                if(busySince==Clock.Never)busySince=Clock.Now;
                if(Clock.Now-busySince>1500)throw new IOException("MIDI 端口持续忙碌，消息未提交。");
                return false;
            }
            Ok(result);busySince=Clock.Never;return true;
        }
        public bool TryQuarter(int message){
            return !Stopping&&Done(false)&&!Stopping&&Accepted(port.Short((uint)message));
        }
        public bool TryLocate(Stamp time){
            if(Stopping||!Done(false)||Stopping)return false;
            var data=MidiCode.Locate(time);Marshal.Copy(data,0,mem,data.Length);
            var h=new Header{message=mem,length=(uint)data.Length,written=(uint)data.Length};
            Marshal.StructureToPtr(h,header,false);
            uint result=port.Prepare(header,Size);
            if(result!=0)return Accepted(result);
            pending=true;issued=Clock.Now;
            return !Stopping&&Accepted(port.Long(header,Size));
        }
        public void Quarter(int message){if(!TryQuarter(message))throw new IOException("MIDI 端口忙，分片未提交。");}
        public void Locate(Stamp time){if(!TryLocate(time))throw new IOException("MIDI 端口忙，定位未提交。");}
        public bool TryClose(){
            if(!Done(true))return false;
            if(port!=null) {
                uint result=port.Close();
                if(result==StillPlaying||result==NotReady)return false;
                Ok(result);port=null;
            }
            if(mem!=IntPtr.Zero){Marshal.FreeHGlobal(mem);mem=IntPtr.Zero;}
            if(header!=IntPtr.Zero){Marshal.FreeHGlobal(header);header=IntPtr.Zero;}
            return true;
        }
        public void Dispose(){if(!TryClose())throw new IOException("MIDI 驱动尚未释放定位消息或端口。");}
    }
    [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]class Devices {}
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices {
        void EnumAudioEndpoints(int flow,int mask,out IEndpoints list);
        void GetDefaultAudioEndpoint(int flow,int role,out IEndpoint device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)]string id,out IEndpoint d);
    }
    [ComImport,Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEndpoints { void Count(out uint count);void Item(uint n,out IEndpoint d); }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEndpoint {
        void Activate(ref Guid iid,uint ctx,IntPtr prm,[MarshalAs(UnmanagedType.IUnknown)]out object instance);
        void OpenPropertyStore(int mode,out IProps props);
        void GetId([MarshalAs(UnmanagedType.LPWStr)]out string id);
        void GetState(out int state);
    }
    [StructLayout(LayoutKind.Sequential)]struct PropKey {public Guid set;public int index;}
    [StructLayout(LayoutKind.Explicit,Size=24)]struct Val { [FieldOffset(0)]public ushort kind;[FieldOffset(8)]public IntPtr text; }
    [ComImport,Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProps {
        void GetCount(out uint c);void GetAt(uint i,out PropKey key);void GetValue(ref PropKey key,out Val v);
    }
    [ComImport,Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudio {
        void Initialize(int mode,uint flags,long duration,long periodicity,IntPtr format,IntPtr session);
        void BufferSize(out uint frames);
        void GetStreamLatency(out long ticks);
        void Padding(out uint frames);
        [PreserveSig]int IsFormatSupported(int mode,IntPtr fmt,out IntPtr closest);
        void Mix(out IntPtr fmt);
        void Period(out long def,out long min);
        void Start();void Stop();void Reset();
        void SetEventHandle(IntPtr handle);
        void Service(ref Guid id,[MarshalAs(UnmanagedType.IUnknown)]out object result);
    }
    [ComImport,Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRender { void GetBuffer(uint frames,out IntPtr p);void ReleaseBuffer(uint frames,uint flags); }
    sealed class AudioInfo{
        public string Id,Name;public int Rate,Channels,Bits;public bool Floating;
        public string Key(int channel){return Id+"|"+channel;}
        public override string ToString() {return Name+" · "+Channels+"ch · "+(Rate/1000.0)+"k";}
    }
    sealed class AudioChannel {
        public AudioInfo Device; public int Lane;
        public override string ToString(){return "OUT "+(Lane+1).ToString("00")+"   "+Device.Name;}
    }
    static class CoreAudio {
        [DllImport("ole32.dll")]static extern int PropVariantClear(ref Val value);
        public static void Release(object obj){if(obj!=null && Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);}
        public static string GetName(IEndpoint d){
            IProps props;d.OpenPropertyStore(0,out props);try{
                var key=new PropKey{set=new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),index=14};
                Val v;props.GetValue(ref key,out v);
                try{return v.kind==31?Marshal.PtrToStringUni(v.text):"音频输出";}finally{PropVariantClear(ref v);}
            }finally{Release(props);}
        }
        public static IAudio Client(IEndpoint device){
            Guid g=typeof(IAudio).GUID;object c;device.Activate(ref g,23,IntPtr.Zero,out c);return (IAudio)c;
        }
        public static AudioInfo ReadFormat(IntPtr p){
            int tag=(ushort)Marshal.ReadInt16(p),count=Marshal.ReadInt16(p,2),hz=Marshal.ReadInt32(p,4),bits=Marshal.ReadInt16(p,14);
            if(tag==65534 && Marshal.ReadInt16(p,16)>=22)tag=Marshal.ReadInt32(p,24);
            if(!((tag==3&&bits==32)||(tag==1&&(bits==16||bits==24||bits==32)))||
               count<1||count>64||hz<32000||hz>384000||Marshal.ReadInt16(p,12)!=count*bits/8)
                throw new IOException("声卡共享格式不支持，请选 48 kHz PCM 输出。");
            return new AudioInfo{Channels=count,Rate=hz,Bits=bits,Floating=tag==3};
        }
        public static List<AudioInfo> List(){
            var result=new List<AudioInfo>();
            IDevices enumerator=(IDevices)new Devices(); IEndpoints all=null;
            try{
                enumerator.EnumAudioEndpoints(0,1,out all); uint count;all.Count(out count);
                for(uint i=0;i<count;i++){
                    IEndpoint d=null;IAudio audio=null;IntPtr p=IntPtr.Zero;
                    try{
                        all.Item(i,out d);string id;d.GetId(out id);string name=GetName(d);
                        audio=Client(d);audio.Mix(out p);
                        AudioInfo entry=ReadFormat(p);entry.Id=id;entry.Name=name;result.Add(entry);
                    }catch(COMException){}catch(IOException){}
                    finally {if(p!=IntPtr.Zero)Marshal.FreeCoTaskMem(p);Release(audio);Release(d);}
                }
            }finally{Release(all);Release(enumerator);}
            return result;
        }
    }
    // Each WASAPI endpoint gets a single interleaved stream. Non-routed
    // channels are always filled with digital silence. No default fallback.
    sealed class Wasapi:IDisposable {
        readonly AudioInfo info;
        IAudio client;IRender render;
        uint size;bool running;
        float[] samples;byte[] pcm;
        readonly List<OutputLane> lanes;
        readonly float level;
        readonly double trim;
        readonly Func<bool> stopping;
        bool Stopping {get{return stopping!=null&&stopping();}}
        public int Underruns;
        public Wasapi(AudioInfo target,List<OutputLane> assigned,float gain,double ms,Func<bool> isStopping=null) {
            lanes=assigned;level=gain;trim=ms;info=target;stopping=isStopping;
            IDevices e=(IDevices)new Devices();IEndpoint d=null;IntPtr fmt=IntPtr.Zero;
            try{
                e.GetDevice(info.Id,out d);client=CoreAudio.Client(d);client.Mix(out fmt);
                AudioInfo actual=CoreAudio.ReadFormat(fmt);
                if(info.Channels!=actual.Channels||info.Bits!=actual.Bits||info.Rate!=actual.Rate||info.Floating!=actual.Floating)
                    throw new IOException("声卡通道或格式已改变，请刷新设备。");
                client.Initialize(0,0,400000,0,fmt,IntPtr.Zero);
                client.BufferSize(out size);if(size<32||size>info.Rate)throw new IOException("声卡缓冲区长度无效。");
                Guid id=typeof(IRender).GUID;object service;client.Service(ref id,out service);render=(IRender)service;
                samples=new float[size*info.Channels];
                if(!info.Floating)pcm=new byte[samples.Length*info.Bits/8];
            }catch{Dispose();throw;}
            finally{if(fmt!=IntPtr.Zero)Marshal.FreeCoTaskMem(fmt);CoreAudio.Release(d);CoreAudio.Release(e);}
        }
        public void Pump(double now) {
            uint padding;client.Padding(out padding);
            if(padding>size||Stopping)return;
            uint count=size-padding;if(count<info.Rate/800)return;
            if(running&&padding==0)Underruns++;
            int n=(int)count*info.Channels;Array.Clear(samples,0,n);
            double lookahead=padding*1000.0/info.Rate;
            foreach(OutputLane lane in lanes)lane.WriteTone(samples,info.Channels,(int)count,info.Rate,now,lookahead,trim,level);
            if(!info.Floating) {
                int bytes=info.Bits/8;double scale=(1L<<(info.Bits-1))-1;
                for(int i=0;i<n;i++){
                    int x=(int)(samples[i]*scale);for(int j=0;j<bytes;j++)pcm[bytes*i+j]=(byte)(x>>(j*8));
                }
            }
            if(Stopping)return;
            IntPtr p;render.GetBuffer(count,out p);
            try{
                if(info.Floating)Marshal.Copy(samples,0,p,n);else Marshal.Copy(pcm,0,p,n*(info.Bits/8));
            }finally{render.ReleaseBuffer(count,Stopping?2u:0u);}
            if(!running&&!Stopping){client.Start();running=true;}
        }
        public void Dispose() {
            if(client!=null&&running)try{client.Stop();client.Reset();}catch(COMException){}
            running=false;CoreAudio.Release(render);render=null;
            CoreAudio.Release(client);client=null;
        }
    }
}

