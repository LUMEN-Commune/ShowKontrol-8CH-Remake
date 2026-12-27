using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DeckTime {
    // Narrow readers for DeviceSQL track rows and PMAI/PQTZ analysis sections.
    // The metadata path is validated before either a file or a network read.
    interface FilePart { long Size {get;} byte[] Get(long offset,int count); }
    sealed class LocalPart: FilePart, IDisposable {
        readonly FileStream file;
        public static void VerifyLocal(string path) {
            string p=Path.GetFullPath(path);
            if(p.StartsWith(@"\\") || p.IndexOf(':',2)>=0 || p.Length<4)throw new IOException("请选择本地的普通文件。");
            var parts=new Stack<string>();
            for(string x=p; !String.IsNullOrEmpty(x); x=Path.GetDirectoryName(x))parts.Push(x);
            foreach(string x in parts) {
                if((File.GetAttributes(x)&FileAttributes.ReparsePoint)!=0)throw new IOException("不读取链接或重解析点。");
            }
        }
        public LocalPart(string path) { VerifyLocal(path);file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read); }
        public long Size {get{return file.Length;}}
        public byte[] Get(long offset,int count) {
            if(offset<0||count<0||count>4194304||offset+count>Size)throw new EndOfStreamException("分析文件不完整。");
            var b=new byte[count];file.Position=offset;int i=0;
            while(i<count){int n=file.Read(b,i,count-i);if(n<=0)throw new EndOfStreamException();i+=n;}
            return b;
        }
        public void Dispose(){file.Dispose();}
    }
    sealed class TrackEntry {
        public uint Id; public string Title,Path; public int Duration;
        internal uint Page; internal int PageSize,Row;
    }
    // Populated once off the UI thread. The object itself identifies a
    // binding, even when a replacement uses the same path and track IDs.
    class LocalCatalog {
        public int Disc;
        public volatile bool IsCurrent=true;
        public Dictionary<uint,TrackEntry> Entries;
    }
    static class Library {
        const int MaxBeats=200000;
        // Extended envelopes are optional. A broken EXT must not hide a
        // usable DAT preview, and neither file controls grid acceptance.
        internal static WaveData Envelope(TrackEntry entry,Func<string,WaveData> read,Action<string> report){
            if(!SafePath(entry.Path))return null;
            foreach(string path in new[]{entry.Path.Substring(0,entry.Path.Length-4)+".EXT",entry.Path}){
                string kind=path==entry.Path?"DAT":"EXT";
                try{
                    var w=read(path);
                    if(w!=null&&w.Peaks!=null&&w.Peaks.Length>=2)return w;
                    if(kind=="DAT"&&report!=null)report("DAT 未提供预览波形。");
                }catch(Exception ex){
                    if(!(ex is InvalidDataException||ex is IOException||ex is UnauthorizedAccessException||
                        ex is System.Net.Sockets.SocketException||ex is FormatException||ex is OverflowException))throw;
                    if(report!=null&&!(kind=="EXT"&&ex is FileNotFoundException))
                        report(kind+" 波形"+(ex is InvalidDataException||ex is FormatException?"格式异常":"读取失败")+
                            (kind=="EXT"?"，尝试 DAT。":"，可重新读取。"));
                }
            }
            return null;
        }
        public static bool SafePath(string s) {
            return s!=null && s.Length<=200 && Regex.IsMatch(s,@"^/PIONEER/USBANLZ/(?:[0-9A-Za-z_-]{1,48}/){1,4}ANLZ[0-9A-F]{4}\.DAT\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        public static GridData Anlz(FilePart f,string title,int duration,string origin) {
            if(f.Size<28||f.Size>128*1024*1024)throw new InvalidDataException("DAT 文件大小异常。");
            var h=f.Get(0,12);int at=(int)Bytes.U32(h,4);long end=Bytes.U32(h,8);
            if(Bytes.Ascii(h,0,4)!="PMAI"||at<12||at>end||end>f.Size)throw new InvalidDataException("缺少有效的 PMAI 头。");
            for(int k=0;k<128 && at+12<=end;k++) {
                var part=f.Get(at,12);int header=(int)Bytes.U32(part,4),size=(int)Bytes.U32(part,8);
                if(header<12 || size<header || at+(long)size>end)throw new InvalidDataException("DAT 分段长度错误。");
                if(Bytes.Ascii(part,0,4)=="PQTZ") {
                    if(header<24||size>MaxBeats*8+512)throw new InvalidDataException("PQTZ 分段长度错误。");
                    var bytes=f.Get(at+12,size-12);
                    int n=(int)Bytes.U32(bytes,8);
                    if(n<2||n>MaxBeats||n*8>size-header)throw new InvalidDataException("曲目没有可用的节拍分析。");
                    var t=new int[n];var bars=new byte[n];
                    for(int i=0;i<n;i++){
                        int o=header-12+i*8;t[i]=(int)Bytes.U32(bytes,o+4);bars[i]=(byte)Bytes.U16(bytes,o);
                    }
                    return new GridData(t,bars,title,origin,duration*1000.0,Bytes.U16(bytes,header-10)/100.0);
                }
                at+=size;
            }
            throw new InvalidDataException("找不到 PQTZ 节拍网格。");
        }
        static string Field(byte[] page,int row,int index,int end) {
            // Classic Device Library: two 16-bit fields after rating (0x59),
            // then 21 relative offsets starting at 0x5e. Verified against the
            // S04 hardware export, including deleted row slots.
            int p=row+Bytes.L16(page,row+0x5e+2*index);if(p<row+0x88||p>=end)return "";
            int code=page[p];if((code&1)!=0) {
                int count=(code>>1)-1;
                if(count<1||p+count+1>end)return "";
                return TitleText.Decode(page,p+1,count,false);
            }
            if(p+4>end||(code!=64 && code!=144))return "";
            int length=Bytes.L16(page,p+1)-4;
            if(length<1||p+length+4>end||length>1024)return "";
            return TitleText.Decode(page,p+4,length,code==144);
        }
        static TrackEntry Row(byte[] b,uint page,int n,int r){
            int len=b.Length,dataEnd=len-((n+15)/16)*4-n*2;
            int flags=len-4-36*(r/16),bit=r%16;
            if(flags-2-2*bit<40)throw new InvalidDataException("曲目行索引不完整。");
            if((Bytes.L16(b,flags)&(1<<bit))==0)return null;
            int row=40+Bytes.L16(b,flags-2-2*bit);
            if(row+0x88>dataEnd||(b[row]&4)==0)return null;
            uint id=Bytes.L32(b,row+0x48);
            if(id==0)return null;
            string anlz=Field(b,row,14,dataEnd);
            if(!SafePath(anlz))anlz="";
            string name=Field(b,row,17,dataEnd);
            if(String.IsNullOrWhiteSpace(name)){
                string simple=Field(b,row,19,dataEnd);
                if(simple.Length>0&&simple.IndexOfAny(new[]{'/', '\\', ':'})<0) {
                    int ext=simple.LastIndexOf('.');name=ext>0?simple.Substring(0,ext):simple;
                }
            }
            return new TrackEntry{Id=id,Title=TitleText.Clean(name),Path=anlz,Duration=Bytes.L16(b,row+84),
                Page=page,PageSize=len,Row=r};
        }
        // File size and the PDB header alone can coincide on different
        // exports. Re-read the live row before reusing a cached lookup.
        internal static bool SameEntry(FilePart f,TrackEntry old){
            if(old==null||old.Page==0||old.PageSize<512||((long)old.Page+1)*old.PageSize>f.Size)return false;
            byte[] b=f.Get((long)old.Page*old.PageSize,old.PageSize);
            int n=Bytes.L16(b,0x18)&0x1fff;
            if(Bytes.L32(b,4)!=old.Page||Bytes.L32(b,8)!=0||(b[0x1b]&64)!=0||n>old.PageSize/2||old.Row>=n)return false;
            var current=Row(b,old.Page,n,old.Row);
            return current!=null&&current.Id==old.Id&&current.Duration==old.Duration&&current.Title==old.Title&&current.Path==old.Path;
        }
        // Walk the live track table only. Never follow empty/free pages.
        public static Dictionary<uint,TrackEntry> ReadPdb(FilePart f,Func<bool> cancelled,Action<int> progress) {
            if(f.Size<1024||f.Size>2147483647)throw new InvalidDataException("请选择 rekordbox 设备库的 export.pdb。");
            var head=f.Get(0,28);
            int len=(int)Bytes.L32(head,4),count=(int)Bytes.L32(head,8);
            if(Bytes.L32(head,0)!=0||len<512||len>65536||(len&(len-1))!=0||count<1||count>256||28+16*count>len)
                throw new InvalidDataException("不支持此数据库，只读取经典版 Device Library。");
            var table=f.Get(28,16*count);
            uint page=0,last=0;
            for(int k=0;k<count;k++)if(Bytes.L32(table,k*16)==0){
                page=Bytes.L32(table,k*16+8);last=Bytes.L32(table,k*16+12);break;
            }
            var visited=new HashSet<uint>();var result=new Dictionary<uint,TrackEntry>();
            while(true){
                if(cancelled())throw new OperationCanceledException();
                if(page==0||((long)page+1)*len>f.Size || !visited.Add(page)||visited.Count>65536)
                    throw new InvalidDataException("曲目页链无效或过长。");
                byte[] b=f.Get(page*(long)len,len);
                if(Bytes.L32(b,4)!=page||Bytes.L32(b,8)!=0)throw new InvalidDataException("曲目页类型不符。");
                if((b[0x1b]&64)==0) {
                    int n=Bytes.L16(b,0x18)&0x1fff;
                    if(n>len/2)throw new InvalidDataException("曲目页行数异常。");
                    for(int r=0;r<n;r++) {
                        TrackEntry entry=Row(b,page,n,r);
                        if(entry==null)continue;
                        if(result.ContainsKey(entry.Id))throw new InvalidDataException("出现重复的曲目 ID，请检查设备库。");
                        result[entry.Id]=entry;
                        if(result.Count>250000)throw new InvalidDataException("曲目索引超过 25 万条。");
                    }
                }
                if(progress!=null && visited.Count%64==0)progress(result.Count);
                if(page==last)break;
                page=Bytes.L32(b,12);
            }
            if(result.Count==0)throw new InvalidDataException("未找到可用曲目。");
            return result;
        }
        public static GridData FromLocal(string file,uint track) {
            using(var f=new LocalPart(file)){
                if(file.EndsWith(".DAT",StringComparison.OrdinalIgnoreCase))return Anlz(f,"",0,"本地网格");
                if(!String.Equals(Path.GetFileName(file),"export.pdb",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 ANLZxxxx.DAT 或 export.pdb。");
                var dir=new FileInfo(file).Directory;
                if(!dir.Name.Equals("rekordbox",StringComparison.OrdinalIgnoreCase)||dir.Parent==null||
                   !dir.Parent.Name.Equals("PIONEER",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(@"请保留 PIONEER\rekordbox 与 USBANLZ 目录结构。");
                TrackEntry e;
                if(!ReadPdb(f,delegate{return false;},null).TryGetValue(track,out e))throw new InvalidDataException("库中找不到当前曲目 ID。");
                if(!SafePath(e.Path))throw new InvalidDataException("设备库有歌曲信息，但没有分析网格。");
                string path=Path.Combine(dir.Parent.FullName,e.Path.Substring(9).Replace('/','\\'));
                using(var a=new LocalPart(path))return Anlz(a,e.Title,e.Duration,"本地网格");
            }
        }
    }
}

