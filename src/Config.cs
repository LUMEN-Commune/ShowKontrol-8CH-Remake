using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using System.Xml.Serialization;
using System.IO;
using System.Text;
using System.Net;

namespace DeckTime {
    public class SourceOptions {
        public int Mode=1;
        public string Card="",Filter="";
        public bool ReadGrids=true,Approx;
    }
    public class LaneOptions {
        public string Target="127.0.0.1",Audio="",Midi="";
        public int Stream;
    }
    public class BaseTime {
        public string Start="00:00:00:00",Label="";
        public int Fine;
    }
    public class Setup {
        public OscOptions Osc=new OscOptions{ResFit=true};
        // A new workspace follows the selected deck. In older v1 files an
        // absent scope means that library actions were never authorized.
        int bookMode=1;
        bool scopeSpecified;
        public int BookMode {get{return bookMode;}set{bookMode=value;scopeSpecified=true;}}
        [XmlIgnore] public bool MissingBookMode {get;private set;}
        public int Version=1,Split=4,RateIndex=1,Selected;
        public bool All,Art=true,Ltc,Midi,Locate=true,TcOut;
        public string TimeA="127.0.0.1",TimeB="127.0.0.1";
        public int Gain=-18,ArtTrim,SoundTrim,MidiTrim;
        public string OutCard="";
        public SourceOptions A=new SourceOptions(),B=new SourceOptions();
        public LaneOptions[] Routes=new LaneOptions[9];
        public BaseTime[] Base=new BaseTime[8];
        public Setup() {
            for(int i=0;i<9;i++)Routes[i]=new LaneOptions{Stream=i};
            for(int i=0;i<8;i++)Base[i]=new BaseTime();
        }
        public void Check() {
            if(Osc==null)Osc=new OscOptions();Osc.Validate(false);
            if(TimeA==null||TimeB==null||TimeA.Length>15||TimeB.Length>15)throw new FormatException("TCNet 目标 IP 格式无效。");
            if(Version!=1||BookMode<0||BookMode>2||Split<4||Split>6||RateIndex<0||RateIndex>3||Selected<0||Selected>=8||
               A==null||B==null||A.Mode<0||B.Mode<0||A.Mode>4||B.Mode>4||
               Routes==null||Routes.Length!=9||Base==null||Base.Length!=8||
               Gain< -42||Gain> -6||ArtTrim< -2000||ArtTrim>2000||SoundTrim< -2000||SoundTrim>2000||MidiTrim< -2000||MidiTrim>2000)
                throw new FormatException("配置版本、通道数或补偿设置异常。");
            var rate=new Rate(RateIndex);
            foreach(var t in Base) {
                if(t==null||t.Fine< -60000||t.Fine>60000||t.Label==null||t.Label.Length>48)throw new FormatException("起码、备注或偏移无效。");
                rate.Parse(t.Start);
            }
            foreach(var r in Routes){
                if(r==null||r.Stream<0||r.Stream>255||r.Target==null||r.Target.Length>64||r.Audio==null||r.Midi==null)
                    throw new FormatException("无效的路由信息。");
            }
        }
        public void Save(string path) {
            Check();var x=new XmlSerializer(typeof(Setup));
            using(var data=new MemoryStream()){
                using(var w=XmlWriter.Create(data,new XmlWriterSettings{Encoding=new UTF8Encoding(false),Indent=true}))x.Serialize(w,this);
                if(data.Length>8*1024*1024)throw new FormatException("配置文件超过 8 MiB。");
                using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))data.WriteTo(file);
            }
        }
        public static Setup Load(string path) {
            LocalPart.VerifyLocal(path);var x=new XmlSerializer(typeof(Setup));
            using(var f=File.OpenRead(path)){
                if(f.Length>8*1024*1024)throw new IOException("配置文件超过 8 MiB。");
                using(var r=XmlReader.Create(f,new XmlReaderSettings{XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=8388608})){
                    var setup=(Setup)x.Deserialize(r);
                    if(!setup.scopeSpecified){setup.BookMode=0;setup.MissingBookMode=true;}
                    setup.Check();return setup;
                }
            }
        }
    }
    sealed class Cue {
        public int Start,Trim;public string Label;
    }
    sealed class SetList {
        readonly Dictionary<string,Cue> rules=new Dictionary<string,Cue>(StringComparer.Ordinal);
        public int Count {get{return rules.Count;}}
        public string Name;
        public string[] Raw;
        MediaScope scope;
        public SetList Bind(Deck[] decks){
            if(scope!=null)return this;
            var copy=(SetList)MemberwiseClone();copy.scope=new MediaScope(decks);return copy;
        }
        public SetList WithRate(Rate rate){var other=Parse(Raw,Name,rate);other.scope=scope;return other;}
        public static SetList Parse(string[] lines,string name,Rate rate) {
            var result=new SetList{Name=name,Raw=lines};
            if(lines.Length>25001)throw new FormatException("曲目表上限 25,000 条。");
            for(int i=0;i<lines.Length;i++) {
                var row=lines[i].Trim();
                if(row.Length==0||row[0]=='#'||row.StartsWith("Bank,",StringComparison.OrdinalIgnoreCase))continue;
                var col=row.Split(new[]{','},7);
                int src,slot,kind,trim;uint track;
                string bank=col[0].Trim().ToUpperInvariant();
                if(col.Length!=7 || (bank!="A"&&bank!="B")||
                   !Int32.TryParse(col[1],out src)||src<1||!Int32.TryParse(col[2],out slot)||(slot!=2&&slot!=3&&slot!=4)||src>(slot==4?255:6)||
                   !UInt32.TryParse(col[3],out track)||track==0||!Int32.TryParse(col[5],out trim)||trim< -60000||trim>60000||col[6].Length>64)
                    throw new FormatException("曲目表第 "+(i+1)+" 行无效。需要组、来源机号、介质槽、曲目 ID、起码、微调毫秒、备注。");
                kind=1;
                string key=bank+"."+src+"."+slot+"."+kind+"."+track;
                if(result.rules.ContainsKey(key))throw new FormatException("曲目表第 "+(i+1)+" 行的曲目键重复。");
                result.rules.Add(key,new Cue{Start=rate.Parse(col[4]),Trim=trim,Label=col[6].Trim()});
            }
            if(result.Count==0)throw new FormatException("未读到有效曲目。");
            return result;
        }
        public static SetList Load(string path,Rate rate) {
            LocalPart.VerifyLocal(path);
            if(new FileInfo(path).Length>5*1024*1024)throw new FormatException("曲目表超过 5 MiB。");
            return Parse(File.ReadAllLines(path,new UTF8Encoding(false,true)),Path.GetFileName(path),rate);
        }
        public Cue Find(int split,Reading r) {
            if(r.Track==0||r.TrackType!=1||!MediaScope.Allows(scope,split,r))return null;
            Cue c;return rules.TryGetValue((r.Index<split?"A.":"B.")+r.TrackKey,out c)?c:null;
        }
    }
}

