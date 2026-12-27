using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DeckTime {
    sealed class WaveData {
        public readonly byte[] Peaks;
        // Time covered by the source peaks. A fixed-width preview has no clock
        // of its own, so only that case can use the device's duration as a hint.
        public readonly int DurationMs;
        public readonly double PeakRateHz;
        public readonly string Origin,Title;
        public bool Estimated {get{return DurationMs<=0||WaveAudio.IsOverview(Origin);}}
        public WaveData(byte[] peaks,int durationMs,string origin,string title,double peakRateHz=0) {
            Peaks=peaks;DurationMs=durationMs;Origin=origin??"";Title=title??"";
            PeakRateHz=peakRateHz;
        }
    }

    // Read-only waveform extraction. No audio device, URL resolver or player.
    static class WaveAudio {
        const int PeakLimit=500000,MaxSeconds=24*60*60;
        internal const int DetailRate=150;
        static int DetailDuration(int count) {
            return (int)((count*1000L+DetailRate/2)/DetailRate);
        }
        internal static bool IsOverview(string origin) {
            return origin=="rekordbox PWAV"||origin=="rekordbox PWV2"||
                origin=="rekordbox PWV4"||origin=="rekordbox PWV6";
        }
        internal static int LegacyDetailDuration(string origin,int count) {
            // The old library omitted the source duration. Detail tags have a
            // known rate unless 1.2 compacted them to the storage limit. PCM,
            // by contrast, could be decoded at several different bin rates.
            if(count<=0||count>=PeakLimit)return 0;
            return origin=="rekordbox PWV3"||origin=="rekordbox PWV5"||origin=="rekordbox PWV7"
                ?DetailDuration(count):0;
        }
        static void CheckStop(Func<bool> stop) {
            if(stop!=null && stop())throw new OperationCanceledException();
        }
        public static WaveData Read(string fullPath,Func<bool> stop,Action<int> progress) {
            CheckStop(stop);
            if(String.IsNullOrWhiteSpace(fullPath))throw new ArgumentException("请选择本地文件。");
            string path=Path.GetFullPath(fullPath);
            if(path.Length<4||path[1]!=':'||path.IndexOf(':',2)>=0||path[2]!='\\')
                throw new IOException("请选择本地的普通文件。");
            DriveType drive=new DriveInfo(path.Substring(0,3)).DriveType;
            if(drive!=DriveType.Fixed && drive!=DriveType.Removable && drive!=DriveType.CDRom && drive!=DriveType.Ram)
                throw new IOException("请从本机磁盘或移动存储设备选择文件。");
            string ext=Path.GetExtension(path).ToUpperInvariant();
            bool analysis=ext==".DAT"||ext==".EXT"||ext==".2EX";
            if(!analysis && ext!=".WAV" && ext!=".MP3" && ext!=".FLAC" && ext!=".M4A")
                throw new InvalidDataException("支持 WAV、MP3、FLAC、M4A 和 rekordbox 分析文件。");
            // Check ancestors before the file so directory links cannot redirect a read.
            for(int i=path.IndexOf('\\',3);i>=0;i=path.IndexOf('\\',i+1))
                if((File.GetAttributes(path.Substring(0,i))&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("不读取链接或重解析点。");
            LocalPart.VerifyLocal(path);
            if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.Offline|FileAttributes.Device))!=0)
                throw new IOException("请选择已保存在本地的普通文件。");
            string title=Path.GetFileNameWithoutExtension(path);
            if(progress!=null)progress(0);
            CheckStop(stop);
            WaveData data;
            if(analysis) {
                using(var file=new LocalPart(path))data=Analysis(file,0,title,stop,progress);
            } else {
                try {data=Decode(path,title,ext.Substring(1),stop,progress);}
                catch(DllNotFoundException e){throw new NotSupportedException("此系统缺少 Windows 媒体功能组件。",e);}
                catch(EntryPointNotFoundException e){throw new NotSupportedException("此系统缺少所需的 Windows 媒体解码接口。",e);}
                catch(COMException e){throw new InvalidDataException("Windows 无法解码该音频，错误码 0x"+e.ErrorCode.ToString("X8")+"。",e);}
            }
            CheckStop(stop);
            if(progress!=null)progress(100);
            return data;
        }

        public static WaveData FromAnalysis(FilePart f,int durationMs,string title) {
            return Analysis(f,durationMs,title,null,null);
        }
        static byte[] ReadBlock(FilePart f,long offset,int count) {
            var data=f.Get(offset,count);
            if(data==null||data.Length!=count)throw new InvalidDataException("分析文件读取不完整。");
            return data;
        }
        // https://djl-analysis.deepsymmetry.org/rekordbox-export-analysis/anlz.html
        // Prefer full-resolution tags over fixed-width overview tags. Scan envelopes
        // only, then read one chosen payload in chunks, even for long recordings.
        static WaveData Analysis(FilePart f,int durationMs,string title,Func<bool> stop,Action<int> progress) {
            if(f==null)throw new ArgumentNullException("f");
            long length=f.Size;
            if(length<12 || length>128*1024*1024)throw new InvalidDataException("分析文件大小异常。");
            byte[] head=ReadBlock(f,0,12);
            long at=Bytes.U32(head,4),end=Bytes.U32(head,8);
            if(Bytes.Ascii(head,0,4)!="PMAI"||at<12||at>end||end>length)throw new InvalidDataException("缺少有效的 PMAI 头。");
            string tag=null;
            int rank=0,count=0,stride=0;
            long offset=0;
            for(int k=0;at<end;k++) {
                CheckStop(stop);
                if(k>=128 || end-at<12)throw new InvalidDataException("分析文件分段异常。");
                byte[] h=ReadBlock(f,at,12);
                long header=Bytes.U32(h,4),size=Bytes.U32(h,8);
                if(header<12||size<header||size>end-at)throw new InvalidDataException("分析分段长度错误。");
                string id=Bytes.Ascii(h,0,4);
                int priority=id=="PWV5"?7:id=="PWV3"?6:id=="PWV7"?5:id=="PWV4"?4:id=="PWV6"?3:id=="PWAV"?2:id=="PWV2"?1:0;
                if(priority>rank) {
                    bool monoPreview=id=="PWAV"||id=="PWV2";
                    int width=id=="PWV5"?2:id=="PWV4"?6:(id=="PWV6"||id=="PWV7")?3:1;
                    if(header<((monoPreview||id=="PWV6")?20:24))throw new InvalidDataException(id+" 波形头不完整。");
                    byte[] meta=ReadBlock(f,at+12,8);
                    long entries=Bytes.U32(meta,monoPreview?0:4);
                    if((!monoPreview && Bytes.U32(meta,0)!=width)||entries>(priority>=5?MaxSeconds*DetailRate:PeakLimit)||entries*width>size-header)
                        throw new InvalidDataException(id+" 波形长度错误。");
                    if(entries>0){tag=id;rank=priority;count=(int)entries;offset=at+header;stride=width;}
                }
                at+=size;
            }
            if(tag==null)return null;
            // Use the count before downsampling. The library's match key is
            // often rounded to whole seconds and must never stretch a detail tag.
            if(rank>=5)durationMs=DetailDuration(count);
            else if(durationMs<0||durationMs>MaxSeconds*1000)durationMs=0;
            byte[] peaks=new byte[Math.Min(count,PeakLimit)];
            int last=0;
            for(int start=0;start<count;) {
                CheckStop(stop);
                int n=Math.Min(count-start,49152/stride);
                byte[] block=ReadBlock(f,offset+(long)start*stride,n*stride);
                for(int j=0,p=0;j<n;j++,p+=stride) {
                    int level;
                    if(tag=="PWV2")level=(block[p]&15)*17;
                    else if(tag=="PWV5")level=(((block[p+1]>>2)&31)*255+15)/31;
                    else if(tag=="PWV4")level=Math.Max(block[p+3],Math.Max(block[p+4],block[p+5]));
                    else if(stride==3)level=Math.Max(block[p],Math.Max(block[p+1],block[p+2]));
                    else level=((block[p]&31)*255+15)/31;
                    int bin=count<=PeakLimit?start+j:(int)((long)(start+j)*peaks.Length/count);
                    if(level>peaks[bin])peaks[bin]=(byte)level;
                }
                start+=n;
                int percent=start*99/count;
                if(progress!=null && percent>last)progress(last=percent);
            }
            double peakRate=rank>=5?(double)peaks.Length*DetailRate/count:0;
            return new WaveData(peaks,durationMs,"rekordbox "+tag,title,peakRate);
        }

        // Decoded samples are interleaved little-endian PCM or IEEE floats. Taking the maximum
        // across channels preserves even anti-phase transients. Bin boundaries
        // use the stream's exact frame clock, independent of packet boundaries.
        sealed class Envelope {
            readonly int rate,channels,bytesPerSample,binsPerSec;
            readonly bool floating;
            readonly byte[] scratch=new byte[65536];
            byte[] values=new byte[4096];
            long frames;
            int scale=1,count;
            public Envelope(int hz,int channels,int bits,long expectedMs,bool floating) {
                if(hz<1000||hz>768000||channels<1||channels>32||
                    (floating?(bits!=32&&bits!=64):(bits!=8&&bits!=16&&bits!=24&&bits!=32)))
                    throw new InvalidDataException("不支持该音频采样格式。");
                this.rate=hz;this.channels=channels;bytesPerSample=bits/8;this.floating=floating;
                // Use nearly all available bins on long recordings. Unknown or
                // underestimated durations are handled by MergePairs while reading.
                binsPerSec=expectedMs>0 && expectedMs<=MaxSeconds*1000L
                    ?(int)Math.Min(DetailRate,PeakLimit*1000L/expectedMs):DetailRate;
            }
            public int DurationMs {get{return (int)((frames*1000+rate/2)/rate);}}
            // The final bin can contain as little as one frame. Its partial
            // length must not change the start time of every preceding bin.
            public double PeakRateHz {get{return (double)binsPerSec/scale;}}
            // A decoder can leave the encoder's preroll and final packet padding
            // in PCM. Trim only when the container describes an unambiguous range
            // and the number of returned frames agrees with it.
            void Trim(long lead,long length) {
                if(lead<0||length<=0||lead+length>frames)return;
                int quantum=rate*scale;
                int first=(int)((lead*binsPerSec+quantum/2)/quantum);
                int keep=(int)((length*binsPerSec+quantum-1)/quantum);
                if(first+keep>count)return;
                Array.Copy(values,first,values,0,keep);
                count=keep;frames=length;
            }
            public void CorrectPadding(string path,string origin,long expected) {
                if(origin!="MP3"&&origin!="M4A")return;
                using(var f=new LocalPart(path)) {
                    if(origin=="MP3")Mp3Padding(f);
                    else if(expected>0 && DurationMs>expected && DurationMs-expected<500)M4aPadding(f,expected);
                }
            }
            void Mp3Padding(FilePart f) {
                if(f.Size<10)return;
                var id=f.Get(0,10);
                long start=0;
                if(Bytes.Ascii(id,0,3)=="ID3") {
                    for(int i=6;i<10;i++){if(id[i]>127)return;start=(start<<7)+id[i];}
                    start+=10;
                }
                if(f.Size-start<192)return;
                var b=f.Get(start,192);
                if(b[0]!=255 || (b[1]&0xe6)!=0xe2)return;
                int version=(b[1]>>3)&3;
                if(version==1)return;
                bool mono=b[3]>>6==3;
                int p=4+(version==3?(mono?17:32):(mono?9:17));
                string tag=Bytes.Ascii(b,p,4);
                if(tag!="Xing"&&tag!="Info")return;
                uint flags=Bytes.U32(b,p+4);
                if((flags&1)==0 || flags>15)return;
                int spf=version==3?1152:576;
                long encoded=(long)Bytes.U32(b,p+8)*spf;
                p+=12+((flags&2)!=0?4:0)+((flags&4)!=0?100:0)+((flags&8)!=0?4:0);
                string encoder=Bytes.Ascii(b,p,4);
                if(encoder!="LAME"&&encoder!="Lavc"&&encoder!="Lavf")return;
                int delay=(b[p+21]<<4)|(b[p+22]>>4),pad=((b[p+22]&15)<<8)|b[p+23];
                // The final 529 samples of decoder latency are part of end_pad.
                long valid=encoded-delay-pad;
                if(pad<529 || valid<=0 || frames<=valid || Math.Abs(frames-encoded)>spf)return;
                Trim(frames-encoded+delay+529,valid);
            }
            // Bound each box walk and stay inside its parent. Complex edit lists
            // and unfamiliar layouts retain the actual decoded duration.
            static bool Box(FilePart f,ref long begin,ref long end,string wanted) {
                for(int i=0;i<128 && end-begin>=8;i++) {
                    var h=f.Get(begin,8);long n=Bytes.U32(h,0);
                    if(n<8 || n>end-begin)return false;
                    if(Bytes.Ascii(h,4,4)==wanted){end=begin+n;begin+=8;return true;}
                    begin+=n;
                }
                return false;
            }
            void M4aPadding(FilePart f,long expected) {
                long a=0,b=f.Size;
                if(!Box(f,ref a,ref b,"moov") || !Box(f,ref a,ref b,"trak"))return;
                long m=a,n=b;
                if(!Box(f,ref m,ref n,"mdia") || !Box(f,ref m,ref n,"mdhd") || n-m<20)return;
                var md=f.Get(m,20);
                if(md[0]!=0 || Bytes.U32(md,12)!=rate)return;
                if(!Box(f,ref a,ref b,"edts") || !Box(f,ref a,ref b,"elst") || b-a<20)return;
                var edit=f.Get(a,20);
                if(edit[0]!=0 || Bytes.U32(edit,4)!=1 || Bytes.U32(edit,16)!=65536)return;
                long lead=Bytes.U32(edit,12),valid=Bytes.U32(md,16)-lead;
                if(lead>8192 || valid<=0 || Math.Abs(valid*1000/rate-expected)>2)return;
                Trim(lead,valid);
            }
            public byte[] Finish() {
                if(count==0)throw new InvalidDataException("文件中没有可解码的音频。");
                Array.Resize(ref values,count);return values;
            }
            void MergePairs() {
                for(int i=0;i<PeakLimit/2;i++)values[i]=Math.Max(values[2*i],values[2*i+1]);
                count=PeakLimit/2;scale*=2;
            }
            public void Add(IntPtr address,int size,Func<bool> stop) {
                int step=channels*bytesPerSample;
                if(size<0 || size>64*1024*1024 || size%step!=0 || address==IntPtr.Zero)
                    throw new InvalidDataException("解码后的音频块无效。");
                if(frames+size/step>(long)MaxSeconds*rate)throw new InvalidDataException("音频时长超过 24 小时。");
                while(size>0) {
                    CheckStop(stop);
                    int chunk=Math.Min(size,scratch.Length/step*step);
                    Marshal.Copy(address,scratch,0,chunk);
                    for(int p=0;p<chunk;) {
                        int bin=(int)(frames*binsPerSec/(rate*scale));
                        if(bin==PeakLimit){MergePairs();bin=count;}
                        if(bin>=values.Length)Array.Resize(ref values,Math.Min(PeakLimit,values.Length*2));
                        if(bin==count)values[count++]=0;
                        long next=((long)(bin+1)*rate*scale+binsPerSec-1)/binsPerSec;
                        int end=Math.Min(chunk,p+(int)(next-frames)*step);
                        int peak=0;
                        if(floating) {
                            double amplitude=0;
                            for(int i=p;i<end;i+=bytesPerSample) {
                                double v=Math.Abs(bytesPerSample==8?BitConverter.ToDouble(scratch,i):BitConverter.ToSingle(scratch,i));
                                if(v>amplitude)amplitude=v;
                            }
                            peak=(int)(Math.Min(amplitude,1)*32768);
                        } else if(bytesPerSample==1) {
                            for(int i=p;i<end;i++)peak=Math.Max(peak,Math.Abs(scratch[i]-128)<<8);
                        } else {
                            // Only the upper 16 bits are needed for an 8-bit envelope.
                            for(int i=p+bytesPerSample-1;i<end;i+=bytesPerSample) {
                                int sample=unchecked((short)((scratch[i]<<8)|scratch[i-1]));
                                peak=Math.Max(peak,Math.Abs(sample));
                            }
                        }
                        int level=(peak*255+16384)>>15;
                        if(level>values[bin])values[bin]=(byte)level;
                        frames+=(end-p)/step;p=end;
                    }
                    address=IntPtr.Add(address,chunk);size-=chunk;
                }
            }
        }

        // Windows Media Foundation, synchronous source reader on the caller's worker.
        // https://learn.microsoft.com/windows/win32/medfound/tutorial--decoding-audio
        const int AllStreams=-2,FirstAudio=-3,Source=-1;
        const int Error=1,EndOfStream=2,FormatChanged=0x20;
        static readonly Guid MajorType=new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        static readonly Guid Audio=new Guid("73647561-0000-0010-8000-00aa00389b71");
        static readonly Guid Subtype=new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        static readonly Guid Pcm=new Guid("00000001-0000-0010-8000-00aa00389b71");
        static readonly Guid FloatAudio=new Guid("00000003-0000-0010-8000-00aa00389b71");
        static readonly Guid Channels=new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        static readonly Guid Rate=new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        static readonly Guid Bits=new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        static readonly Guid Duration=new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved,int flags);
        [DllImport("ole32.dll")] static extern void CoUninitialize();
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);
        [DllImport("mfplat.dll")] static extern int MFStartup(int version,int flags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int MFCreateFile(int access,int mode,int flags,string path,out IntPtr stream);
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out MediaType type);
        [DllImport("mfreadwrite.dll")] static extern int MFCreateSourceReaderFromByteStream(IntPtr stream,IntPtr attrs,out Reader reader);
        [StructLayout(LayoutKind.Explicit,Size=24)] struct PropVariant {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public long Value;
        }
        // Only the slots used below have callable signatures. Unused declarations
        // preserve the vtable order from mfobjects.h and mfreadwrite.h.
        [ComImport,Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Reader {
            void GetStreamSelection();
            void SetStreamSelection(int index,int selected);
            void GetNativeMediaType(int index,int typeIndex,out MediaType type);
            void GetCurrentMediaType(int index,out MediaType type);
            void SetCurrentMediaType(int index,IntPtr reserved,MediaType type);
            void SetCurrentPosition();
            void ReadSample(int index,int flags,out int actual,out int streamFlags,out long stamp,out Sample sample);
            void Flush();void GetServiceForStream();
            [PreserveSig] int GetPresentationAttribute(int index,[In] ref Guid key,out PropVariant value);
        }
        [ComImport,Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface MediaType {
            void GetItem();void GetItemType();void CompareItem();void Compare();
            void GetUINT32([In] ref Guid key,out int value);
            void GetUINT64();void GetDouble();void GetGUID([In] ref Guid key,out Guid value);
            void GetStringLength();void GetString();void GetAllocatedString();void GetBlobSize();
            void GetBlob();void GetAllocatedBlob();void GetUnknown();void SetItem();void DeleteItem();
            void DeleteAllItems();void SetUINT32();void SetUINT64();void SetDouble();
            void SetGUID([In] ref Guid key,[In] ref Guid value);
        }
        [ComImport,Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Sample {
            void GetItem();void GetItemType();void CompareItem();void Compare();void GetUINT32();
            void GetUINT64();void GetDouble();void GetGUID();void GetStringLength();void GetString();
            void GetAllocatedString();void GetBlobSize();void GetBlob();void GetAllocatedBlob();void GetUnknown();
            void SetItem();void DeleteItem();void DeleteAllItems();void SetUINT32();void SetUINT64();
            void SetDouble();void SetGUID();void SetString();void SetBlob();void SetUnknown();
            void LockStore();void UnlockStore();void GetCount();void GetItemByIndex();void CopyAllItems();
            void GetSampleFlags();void SetSampleFlags();void GetSampleTime();void SetSampleTime();
            void GetSampleDuration();void SetSampleDuration();void GetBufferCount();void GetBufferByIndex();
            void ConvertToContiguousBuffer(out MediaBuffer buffer);
        }
        [ComImport,Guid("045fa593-8799-42b8-bc8d-8968c6453507"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface MediaBuffer {
            void Lock(out IntPtr data,out int maximum,out int length);
            void Unlock();
        }
        static void CheckHr(int hr) {if(hr<0)throw new COMException("Media Foundation",hr);}
        static void Release(object obj) {if(obj!=null)Marshal.ReleaseComObject(obj);}
        static int Attribute(MediaType type,Guid key) {int n;type.GetUINT32(ref key,out n);return n;}
        static long ExpectedMs(Reader reader) {
            Guid key=Duration;PropVariant value;
            if(reader.GetPresentationAttribute(Source,ref key,out value)<0)return 0;
            try {
                // VT_UI8: 100-nanosecond presentation units. Some VBR files have
                // estimates only, so this is a progress hint, never an allocation size.
                return value.Type==21 && value.Value>0 ? value.Value/10000:0;
            } finally {PropVariantClear(ref value);}
        }
        static WaveData Decode(string path,string title,string origin,Func<bool> stop,Action<int> progress) {
            int init=CoInitializeEx(IntPtr.Zero,0);
            if(init!=unchecked((int)0x80010106))CheckHr(init); // An existing STA also works.
            bool started=false;
            IntPtr stream=IntPtr.Zero;
            Reader reader=null;
            MediaType requested=null,actual=null,native=null;
            try {
                CheckHr(MFStartup(0x20070,1));started=true; // MFSTARTUP_NOSOCKET
                CheckHr(MFCreateFile(1,0,0,path,out stream)); // Read existing file only
                CheckHr(MFCreateSourceReaderFromByteStream(stream,IntPtr.Zero,out reader));
                reader.SetStreamSelection(AllStreams,0);
                reader.SetStreamSelection(FirstAudio,1);
                Guid key=Subtype,value=Guid.Empty;
                if(origin=="WAV") {
                    reader.GetNativeMediaType(FirstAudio,0,out native);
                    native.GetGUID(ref key,out value);
                }
                if(value==FloatAudio) {
                    // Windows' PCM converter may reject 64-bit IEEE WAV input.
                    reader.SetCurrentMediaType(FirstAudio,IntPtr.Zero,native);
                } else {
                    CheckHr(MFCreateMediaType(out requested));
                    key=MajorType;value=Audio;
                    requested.SetGUID(ref key,ref value);
                    key=Subtype;value=Pcm;
                    requested.SetGUID(ref key,ref value);
                    reader.SetCurrentMediaType(FirstAudio,IntPtr.Zero,requested);
                }
                reader.GetCurrentMediaType(FirstAudio,out actual);
                actual.GetGUID(ref key,out value);
                if(value!=Pcm && value!=FloatAudio)throw new InvalidDataException("无法取得 PCM 音频。");
                long expected=ExpectedMs(reader);
                var envelope=new Envelope(Attribute(actual,Rate),Attribute(actual,Channels),Attribute(actual,Bits),expected,value==FloatAudio);
                int last=0,empty=0;
                while(true) {
                    CheckStop(stop);
                    Sample sample=null;MediaBuffer buffer=null;
                    try {
                        int index,flags;long stamp;
                        reader.ReadSample(FirstAudio,0,out index,out flags,out stamp,out sample);
                        if((flags&Error)!=0)throw new InvalidDataException("读取音频失败。");
                        if((flags&FormatChanged)!=0)throw new InvalidDataException("音频中途改变了采样格式。");
                        if(sample!=null) {
                            sample.ConvertToContiguousBuffer(out buffer);
                            IntPtr data;int maximum,size;
                            buffer.Lock(out data,out maximum,out size);
                            try {
                                if(size>maximum || size<0)throw new InvalidDataException("音频块长度错误。");
                                if(size>0){envelope.Add(data,size,stop);empty=0;}
                            } finally {buffer.Unlock();}
                        }
                        if((flags&EndOfStream)!=0)break;
                        if(++empty>256)throw new InvalidDataException("无法继续解码该音频。");
                    } finally {Release(buffer);Release(sample);}
                    if(progress!=null && expected>0) {
                        int percent=(int)Math.Min(99,envelope.DurationMs*100L/expected);
                        if(percent>last)progress(last=percent);
                    }
                }
                CheckStop(stop);
                envelope.CorrectPadding(path,origin,expected);
                return new WaveData(envelope.Finish(),Math.Max(1,envelope.DurationMs),origin,title,envelope.PeakRateHz);
            } finally {
                Release(actual);Release(requested);Release(native);Release(reader);
                if(stream!=IntPtr.Zero)Marshal.Release(stream);
                if(started)MFShutdown();
                if(init>=0)CoUninitialize();
            }
        }
    }
}
