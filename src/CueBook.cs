using System;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
namespace DeckTime {
    // Kind >= 0 is a numeric Resolume preset. -1 is arbitrary OSC, -2 custom RES OSC.
    // Resolved messages are derived on load: never trust a second stored address
    // when the editor shows a quick operation.
    public sealed class SongPoint {
        [XmlAttribute] public int Id,Ms,Kind,Layer=2,Clip=1;
        [XmlAttribute] public string Label="",Value="",Path="",Args="";
        [XmlAttribute] public bool Enabled=true,Repeat;
        [XmlIgnore] public bool Res{get{return Kind!=-1;}}
        public SongPoint Copy(){return (SongPoint)MemberwiseClone();}
        internal void Resolve(int duration) {
            if(Ms<0||Ms>=duration||Id<=0||Id==Int32.MaxValue)throw new FormatException("标记位置应在歌曲范围内。");
            if(Kind< -2||Kind>=ResQuick.Names.Length||Label==null||Label.Length>128||Value==null||
                Value.Length>512||Path==null||Path.Length>512||Args==null||Args.Length>1024)
                throw new FormatException("标记内容或模板不符合要求。");
            Label=TitleText.Clean(Label);
            if(Kind>=0)ResQuick.Build(Kind,Layer,Clip,Value,out Path,out Args);
            if(Path.Length>512||Args.Length>1024)throw new FormatException("OSC 标记参数过长。");
            var ctx=OscContext.Example();ctx.Input=null;var msg=ctx.Create(Path,Args);OscWire.Pack(msg);
        }
        [XmlIgnore]public string Operation{
            get{
                if(Kind<0)return (Res?"RES  ":"OSC  ")+Path;
                string a=ResQuick.Names[Kind];
                if(ResQuick.LayerNeeded(Kind))a+="  L"+Layer;
                if(ResQuick.ClipNeeded(Kind))a+="  C"+Clip;
                return a;
            }
        }
    }

    public sealed class SongRecord {
        [XmlAttribute] public string Name="",Origin="";
        // DurationMs is solely the matching key and the editable timeline.
        // Keep the source clock with its peaks even if the key is changed.
        [XmlAttribute] public int DurationMs;
        [XmlAttribute,System.ComponentModel.DefaultValue(0)] public int WaveDurationMs;
        [XmlAttribute,System.ComponentModel.DefaultValue(0d)] public double PeakRateHz;
        [XmlAttribute,System.ComponentModel.DefaultValue(false)] public bool WaveEstimated;
        public byte[] Peaks;
        [XmlElement("Cue")] public SongPoint[] Points=new SongPoint[0];
        [XmlIgnore] public int EnabledCount;
        [XmlIgnore] public int NextId=1;
        [XmlIgnore] public string LengthText{get{return Clock.Duration(DurationMs);}}
        void PrepareWave() {
            if(Origin==null||Origin.Length>90)throw new FormatException("波形来源无效。");
            if(Peaks!=null&&Peaks.Length>500000)throw new FormatException("波形点数异常。");
            if(WaveDurationMs<0||WaveDurationMs>86400000)throw new FormatException("波形原始时长无效。");
            if(!(PeakRateHz>=0&&PeakRateHz<=WaveAudio.DetailRate))throw new FormatException("波形峰值频率无效。");
            if(Peaks==null||Peaks.Length==0) {
                if(WaveDurationMs!=0||WaveEstimated||PeakRateHz!=0)throw new FormatException("缺少与波形时长对应的峰值。");
                return;
            }
            if(WaveDurationMs==0) {
                // Freeze the old reference time *before* Retitle changes the
                // matching duration. Never guess a PCM rate from a file name.
                WaveDurationMs=WaveAudio.LegacyDetailDuration(Origin,Peaks.Length);
                if(WaveDurationMs==0){WaveDurationMs=DurationMs;WaveEstimated=true;}
                else PeakRateHz=WaveAudio.DetailRate;
            }
            if(WaveAudio.IsOverview(Origin))WaveEstimated=true;
            if(PeakRateHz>0) {
                // Allow one partial peak, plus one sample (at most 1 ms) and
                // the half-ms rounding of the stored duration.
                double expected=WaveDurationMs*PeakRateHz/1000;
                double tolerance=1.5*PeakRateHz/1000+1e-8;
                if(expected>Peaks.Length+tolerance||expected<Peaks.Length-1-tolerance)
                    throw new FormatException("波形峰值频率与时长不符。");
            }
        }
        internal void Prepare() {
            Name=TitleText.Clean(Name);
            if(Name==""||DurationMs<1||DurationMs>86400000)throw new FormatException("曲目需要真实歌名和有效时长。");
            PrepareWave();
            if(Points==null)Points=new SongPoint[0];
            var ids=new HashSet<int>();EnabledCount=0;NextId=1;
            foreach(var cue in Points){
                if(cue==null||!ids.Add(cue.Id))throw new FormatException("一首歌中出现重复标记 ID。");
                cue.Resolve(DurationMs);
                if(cue.Enabled)EnabledCount++;
                NextId=Math.Max(NextId,cue.Id+1);
            }
            Array.Sort(Points,Compare);
        }
        static int Compare(SongPoint a,SongPoint b){int t=a.Ms.CompareTo(b.Ms);return t!=0?t:a.Id.CompareTo(b.Id);}
        // Return the first marker strictly after 'at'. Equal-time groups fire in ID order.
        public int After(double at) {
            int low=0,high=Points.Length;
            while(low<high){int mid=low+(high-low)/2;if(Points[mid].Ms<=at)low=mid+1;else high=mid;}
            return low;
        }
        public SongRecord WithPoint(SongPoint point,int remove) {
            var value=(SongRecord)MemberwiseClone();
            var markers=new List<SongPoint>(Points.Length+1);
            foreach(var item in Points)if(item.Id!=remove&&(point==null||item.Id!=point.Id))markers.Add(item);
            if(point!=null) {
                point=point.Copy();point.Resolve(DurationMs);markers.Add(point);
                value.NextId=Math.Max(NextId,point.Id+1);
            }
            value.Points=markers.ToArray();Array.Sort(value.Points,Compare);value.EnabledCount=markers.Count(x=>x.Enabled);
            return value;
        }
        public SongRecord Retitle(string name,int duration) {
            var c=(SongRecord)MemberwiseClone();c.PrepareWave();c.Name=TitleText.Clean(name);c.DurationMs=duration;
            if(c.Name==""||duration<=0||duration>86400000||Points.Any(t=>t.Ms>=duration))
                throw new FormatException("请核对曲名与时长。缩短时长不能越过已有标记。");
            return c;
        }
        internal SongRecord WithWave(WaveData wave){
            if(wave==null)throw new ArgumentNullException("wave");
            return WithWave(wave.Peaks,wave.Origin,wave.DurationMs,wave.PeakRateHz);
        }
        public SongRecord WithWave(byte[] peaks,string origin,int waveDurationMs=0,double peakRateHz=0){
            var c=(SongRecord)MemberwiseClone();
            c.Peaks=peaks;c.Origin=origin;c.WaveDurationMs=waveDurationMs;c.PeakRateHz=peakRateHz;c.WaveEstimated=false;
            c.PrepareWave();return c;
        }
    }
    [XmlRoot("DeckTimeLibrary")]
    public sealed class BookDisk {
        [XmlAttribute]public int Version=1;
        [XmlElement("Track")]public SongRecord[] Songs=new SongRecord[0];
    }
    sealed class CueBook {
        public readonly SongRecord[] Songs;
        public readonly int Count,Markers,Active;
        readonly Dictionary<string,Dictionary<int,SongRecord>> index=new Dictionary<string,Dictionary<int,SongRecord>>(StringComparer.Ordinal);
        public static readonly CueBook Empty=new CueBook(new SongRecord[0]);
        public CueBook(params SongRecord[] songs) {
            Songs=songs;Count=songs.Length;
            foreach(var record in songs){
                if(record==null||String.IsNullOrEmpty(record.Name)||record.DurationMs<=0||record.Points==null)throw new InvalidDataException("库内曲目无效。");
                Dictionary<int,SongRecord> table;
                if(!index.TryGetValue(record.Name,out table))index[record.Name]=table=new Dictionary<int,SongRecord>();
                if(table.ContainsKey(record.DurationMs))throw new InvalidDataException("相同曲名与时长已在库内。请编辑原曲或更改名称。");
                table[record.DurationMs]=record;
                Markers+=record.Points.Length;Active+=record.EnabledCount;
            }
        }
        public SongRecord Find(string title,int ms){
            Dictionary<int,SongRecord> byLength;SongRecord row;
            if(ms<=0||String.IsNullOrEmpty(title)||!index.TryGetValue(title,out byLength))return null;
            return byLength.TryGetValue(ms,out row)?row:null;
        }
        public static int Length(Reading r){return r.Total>0&&r.Total<=86400000?(int)Math.Round(r.Total):0;}
        public SongRecord Match(Reading r){return r.HasSong&&r.Online?Find(r.Title,Length(r)):null;}
        public CueBook Replace(SongRecord old,SongRecord value){
            var next=new List<SongRecord>(Songs);
            if(old==null&&value!=null)next.Add(value);
            else{
                int pos=next.IndexOf(old);
                if(pos<0)throw new InvalidOperationException("库已改变，请重新选择曲目。");
                if(value==null)next.RemoveAt(pos);else next[pos]=value;
            }
            return new CueBook(next.ToArray());
        }
        static readonly XmlSerializer serializer=new XmlSerializer(typeof(BookDisk));
        const long MaxXml=512L*1024*1024;
        static string Hash(Stream s){
            s.Position=0;using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(s)).Replace("-","");
        }
        public static CueBook Read(string path,out string hash){
            LocalPart.VerifyLocal(path);
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(stream.Length>MaxXml)throw new InvalidDataException("触发库过大，建议按演出分库。");
                hash=Hash(stream);stream.Position=0;
                var readerSettings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxXml};
                int trackCount=0,pointCount=0;
                using(var pre=XmlReader.Create(stream,readerSettings)){
                    while(pre.Read()){
                        if(pre.NodeType!=XmlNodeType.Element)continue;
                        bool valid=pre.NamespaceURI==""&&(pre.Depth==0&&pre.LocalName=="DeckTimeLibrary"||
                            pre.Depth==1&&pre.LocalName=="Track"||pre.Depth==2&&(pre.LocalName=="Peaks"||pre.LocalName=="Cue"));
                        if(!valid||pre.GetAttribute("nil","http://www.w3.org/2001/XMLSchema-instance")!=null)throw new InvalidDataException("触发库包含未知节点或空项。");
                        if(pre.Depth==0&&pre.GetAttribute("Version")!="1")throw new InvalidDataException("无法识别触发库版本。");
                        if(pre.LocalName=="Track")trackCount++;
                        if(pre.LocalName!="Cue")continue;
                        pointCount++;
                        int kind;
                        if(pre.GetAttribute("Id")==null||pre.GetAttribute("Ms")==null||pre.GetAttribute("Enabled")==null||
                           !Int32.TryParse(pre.GetAttribute("Kind"),NumberStyles.Integer,CultureInfo.InvariantCulture,out kind)||
                           kind>=0&&ResQuick.LayerNeeded(kind)&&pre.GetAttribute("Layer")==null||
                           kind>=0&&ResQuick.ClipNeeded(kind)&&pre.GetAttribute("Clip")==null||
                           kind<0&&(pre.GetAttribute("Path")==null||pre.GetAttribute("Args")==null))
                            throw new InvalidDataException("触发标记缺少动作、启用状态、时间或目标。");
                    }
                }
                stream.Position=0;
                using(var r=XmlReader.Create(stream,readerSettings)){
                    var data=(BookDisk)serializer.Deserialize(r);
                    if(data.Songs==null)data.Songs=new SongRecord[0];
                    if(data.Version!=1||data.Songs.Length!=trackCount||data.Songs.Where(t=>t!=null&&t.Points!=null).Sum(t=>t.Points.Length)!=pointCount)
                        throw new InvalidDataException("触发库版本或标记数量不一致。");
                    foreach(var row in data.Songs){if(row==null)throw new FormatException("空白歌曲条目。");row.Prepare();}
                    return new CueBook(data.Songs);
                }
            }
        }
        // Classic .NET Framework may reject a valid library path when the
        // recovery suffix is appended. Shorten only the *filename*, never the
        // digest comparisons or the same-volume atomic replacement.
        internal static string RecoveryPath(string file,string hash) {
            string folder=Path.Combine(Path.GetDirectoryName(file),"DeckTime-Recovery");
            const string suffix=".dt8lib";
            string leaf=Path.GetFileNameWithoutExtension(file)+"-"+hash+suffix;
            if(folder.Length+1+leaf.Length<260)return Path.Combine(folder,leaf);
            int space=259-folder.Length-1-suffix.Length;
            if(space<16||folder.Length>=248)
                throw new PathTooLongException("所在目录太深，无法建立歌曲库恢复点。请选择较短的本地目录另存。");
            return Path.Combine(folder,hash.Substring(0,Math.Min(space,hash.Length))+suffix);
        }
        public string Save(string requested,string expected) {
            string file=Path.GetFullPath(requested),dir=Path.GetDirectoryName(file);
            if(!file.EndsWith(".dt8lib",StringComparison.OrdinalIgnoreCase)||String.IsNullOrEmpty(dir))throw new IOException("请选择 .dt8lib 文件。");
            LocalPart.VerifyLocal(dir);
            bool exists=File.Exists(file);
            if(exists&&String.IsNullOrEmpty(expected))throw new IOException("文件已存在。请先打开它再保存，或使用新的库名。");
            if(!exists&&!String.IsNullOrEmpty(expected))throw new IOException("原库已移走，请另存为新文件。");
            if(exists){
                LocalPart.VerifyLocal(file);
                using(var check=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))if(expected!=Hash(check))throw new IOException("磁盘上的库已改变。请另存，避免覆盖其他人修改。");
            }
            string backup=exists?RecoveryPath(file,expected):null;
            string tmp=Path.Combine(dir,dir.Length<205?".dt8-writing-"+Guid.NewGuid().ToString("N")+".tmp":Path.GetRandomFileName());
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                using(var x=XmlWriter.Create(stream,new XmlWriterSettings{Indent=true,Encoding=new UTF8Encoding(false),NewLineHandling=NewLineHandling.Entitize}))
                    serializer.Serialize(x,new BookDisk{Songs=Songs});
                stream.Flush(true);
            }
            string after;
            CueBook test=Read(tmp,out after);
            if(test.Count!=Count||test.Markers!=Markers||test.Active!=Active)throw new IOException("写入复读不一致。原库已保留。");
            for(int i=0;i<Count;i++){
                var row=Songs[i];var saved=test.Songs[i];
                if(row.DurationMs!=saved.DurationMs||row.WaveDurationMs>0&&
                    (row.WaveDurationMs!=saved.WaveDurationMs||row.PeakRateHz!=saved.PeakRateHz||
                     row.WaveEstimated!=saved.WaveEstimated||row.Peaks.Length!=saved.Peaks.Length))
                    throw new IOException("波形时长或峰值复读不一致。原库已保留。");
            }
            if(exists){
                var backupDir=Path.GetDirectoryName(backup);
                if(!Directory.Exists(backupDir))Directory.CreateDirectory(backupDir);
                LocalPart.VerifyLocal(backupDir);
                if(File.Exists(backup)){
                    LocalPart.VerifyLocal(backup);
                    using(var same=File.OpenRead(backup))if(Hash(same)!=expected)throw new IOException("历史恢复文件冲突。");
                }else File.Copy(file,backup,false);
                using(var old=File.OpenRead(backup))if(Hash(old)!=expected)throw new IOException("恢复点检查未通过。");
                LocalPart.VerifyLocal(file);
                using(var again=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))if(Hash(again)!=expected)throw new IOException("文件在保存前改变，已中止。");
                File.Replace(tmp,file,null);
            }else File.Move(tmp,file);
            using(var verify=File.OpenRead(file))if(Hash(verify)!=after)throw new IOException("触发库落盘校验失败。");
            return after;
        }
    }
}

