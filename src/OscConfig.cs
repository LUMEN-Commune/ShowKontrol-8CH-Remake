using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Serialization;

namespace DeckTime {
    public enum Fire { Title,Load,Play,Pause,AirOn,AirOff,Beat,Downbeat,Point,Select,Lost,Manual,Position,FirstPlay }
    public enum Remote { Select,Query,SetTitle,RelayRes,RelayOut,DemoPlay,DemoPause,DemoNext,Stop,Manual }
    public enum SongFilter { Legacy,Exact,Contains,TrackId }
    public class SendMap {
        public bool Enabled=true,Res,Repeat;
        // Scope 0 selected deck, 1 all, 2..9 explicit deck 1..8.
        public int Scope;
        public Fire Event=Fire.Title;
        public string Filter="",Path="/decktime/{deck}/title",Args="s:{title}";
        // A missing mode keeps the original prefix syntax and case folding.
        [System.ComponentModel.DefaultValue(SongFilter.Legacy)]
        public SongFilter FilterMode=SongFilter.Legacy;
        public int PointMs;
        public SendMap Copy(){return (SendMap)MemberwiseClone();}
        bool ById {get{return FilterMode==SongFilter.TrackId||FilterMode==SongFilter.Legacy&&Filter.StartsWith("#",StringComparison.Ordinal);}}
        bool TryTrack(out uint id){
            string digits=FilterMode==SongFilter.Legacy?Filter.Substring(1):Filter;
            return UInt32.TryParse(digits,NumberStyles.None,CultureInfo.InvariantCulture,out id)&&id>0;
        }
        internal void CheckFilter(){
            if(!Enum.IsDefined(typeof(SongFilter),FilterMode)||Filter==null||Filter.Length>384)
                throw new FormatException("请核对歌曲匹配方式和内容。");
            Filter=TitleText.Clean(Filter);
            if(Filter.Length==0)return;
            uint id;
            if(ById&&!TryTrack(out id))throw new FormatException(FilterMode==SongFilter.Legacy?
                "编号请输入 #123。若歌名以 # 开头，请选「完整歌名」。":"曲目 ID 请直接填写正整数，例如 123。");
            if(FilterMode==SongFilter.Legacy&&Filter=="~")throw new FormatException("请在 ~ 后输入要查找的文字，或选「完整歌名」。");
        }
        [XmlIgnore]public bool NeedsName {get{return Args.IndexOf("{title}",StringComparison.Ordinal)>=0||Filter.Length>0&&!ById;}}
        public bool Accepts(int ix,int selected){return Scope==0?selected==ix:Scope==1||Scope==ix+2;}
        internal bool Matches(Reading r){
            if(Filter.Length==0)return true;
            if(ById){uint id;return TryTrack(out id)&&r.Track==id;}
            if(String.IsNullOrEmpty(r.Title))return false;
            if(FilterMode==SongFilter.Exact)return String.Equals(r.Title,Filter,StringComparison.Ordinal);
            if(FilterMode==SongFilter.Contains)return r.Title.IndexOf(Filter,StringComparison.OrdinalIgnoreCase)>=0;
            if(Filter.StartsWith("~",StringComparison.Ordinal))return Filter.Length>1&&r.Title.IndexOf(Filter.Substring(1),StringComparison.OrdinalIgnoreCase)>=0;
            return String.Equals(r.Title,Filter,StringComparison.OrdinalIgnoreCase);
        }
    }
    public class RecvMap {
        public bool Enabled=true;
        public Remote Action=Remote.Select;
        public string Path="/decktime/select",Guard="",Target="",Args="";
        // 0 from address, 1 first argument, 2 selected, 3..10 fixed deck.
        public int Source=1;
        public RecvMap Copy(){return (RecvMap)MemberwiseClone();}
        internal int Match(OscMsg m,int selected) {
            if(!Enabled)return -1;
            int channel=-1;
            int at=Path.IndexOf("{deck}",StringComparison.Ordinal);
            if(at>=0){
                if(m.Address.Length!=Path.Length-5||!m.Address.StartsWith(Path.Substring(0,at),StringComparison.Ordinal)||
                    !m.Address.EndsWith(Path.Substring(at+6),StringComparison.Ordinal))return -1;
                channel=m.Address[at]-'1';if(channel<0||channel>7)return -1;
            }else if(m.Address!=Path)return -1;
            if(Guard.Length!=0){
                if(m.Data.Length<1)return -1;
                // Existing profiles store the default stop guard as "1". Never
                // coerce a string, an Int64 or a rounded floating value into i:1.
                if(Action==Remote.Stop&&Guard=="1"){
                    if(!(m.Data[0] is int)||(int)m.Data[0]!=1)return -1;
                }else{
                    string value=Convert.ToString(m.Data[0],CultureInfo.InvariantCulture);
                    if(Guard=="+") {
                        double n;if(!(m.Data[0] is bool&&(bool)m.Data[0])&&(!Double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||n<=0||Double.IsNaN(n)))return -1;
                    }else if(!String.Equals(Guard,value,StringComparison.OrdinalIgnoreCase))return -1;
                }
            }
            if(Source==1){
                int n;
                if(m.Data.Length==0||!Int32.TryParse(Convert.ToString(m.Data[0],CultureInfo.InvariantCulture),NumberStyles.Integer,CultureInfo.InvariantCulture,out n)||n<1||n>8)return -1;
                channel=n-1;
            }else if(Source==2)channel=selected;
            else if(Source>=3)channel=Source-3;
            return channel<0||channel>7?-1:channel;
        }
    }
    // The cue book is replaced when edited. Count enabled destinations once
    // for this snapshot, outside the OSC worker's timing loop.
    sealed class OscBookSummary {
        public readonly CueBook Book;
        public readonly int Generic,Res,Peak;
        public OscBookSummary(CueBook book){
            Book=book;
            if(book.Active==0)return;
            foreach(var song in book.Songs){
                if(song.EnabledCount==0)continue;
                int left=0,load=0;
                for(int n=0;n<song.Points.Length;n++){
                    var p=song.Points[n];
                    while(left<n&&song.Points[left].Ms<=p.Ms-1000){if(song.Points[left].Enabled)load--;left++;}
                    if(p.Enabled)load++;
                    if(load>Peak)Peak=load;
                }
                foreach(var point in song.Points)if(point.Enabled){
                    if(point.Res)Res++;else Generic++;
                }
            }
        }
        public bool FollowsSelection(int mode,OscOptions config){
            return mode==1&&(Generic>0&&config.Tx||Res>0&&config.Res);
        }
        public void Describe(StringBuilder note,int mode,OscOptions config){
            note.AppendLine("触发库    "+(mode==0?"关闭库触发":mode==1?"选中一路":"全部八路")+
                "    "+Book.Count+" 首    启用 "+(Generic+Res)+" / "+Book.Markers+" 个标记");
            if(mode==0)return;
            if(Peak*(mode==2?8:1)>200)note.AppendLine("注意高密度触发。一首歌最密一秒有 "+Peak+" 条标记，接收设备可能漏掉数据。");
            if(Res>0&&!config.Res)note.AppendLine("RES 目标未启用，库中 "+Res+" 个 RES 标记不发送。");
            if(Generic>0&&!config.Tx)note.AppendLine("通用发送未启用，库中 "+Generic+" 个 OSC 标记不发送。");
        }
    }
    public class OscOptions {
        public string Host="127.0.0.1",Local="127.0.0.1",Allow="127.0.0.1",ResHost="127.0.0.1";
        public int Port=9000,Listen=9001,ResPort=7000;
        public bool Tx=true,Rx=true,Res,LiveRemote,ResText=true,ResThru;
        public bool ResAll,ResFit;
        public const string TextPath=ResQuick.TextPath,SourcePath=ResQuick.SourcePath;
        public string ResPath=TextPath,ResValue="s:{title}";
        public SendMap[] Send=DefaultOut();
        public RecvMap[] Receive=DefaultIn();
        public static SendMap[] DefaultOut(){
            return new[]{
                new SendMap{Scope=1},
                new SendMap{Scope=1,Event=Fire.Play,Path="/decktime/{deck}/playing",Args="i:1"},
                new SendMap{Scope=1,Event=Fire.Pause,Path="/decktime/{deck}/playing",Args="i:0"},
                new SendMap{Scope=1,Event=Fire.AirOn,Path="/decktime/{deck}/onair",Args="i:1"},
                new SendMap{Scope=1,Event=Fire.AirOff,Path="/decktime/{deck}/onair",Args="i:0"},
                new SendMap{Enabled=false,Event=Fire.FirstPlay,Res=true,Path="/composition/layers/1/clips/1/connect",Args="i:1"},
                new SendMap{Enabled=false,Res=true,Event=Fire.Point,PointMs=30000,Path="/composition/layers/1/clips/2/connect",Args="i:1"}
            };
        }
        public static RecvMap[] DefaultIn(){
            return new[]{
                new RecvMap(),
                new RecvMap{Action=Remote.Select,Path="/decktime/{deck}/select",Source=0,Guard="+"},
                new RecvMap{Action=Remote.Query,Path="/decktime/{deck}/query",Source=0,Target="/decktime/{deck}/title",Args="s:{title}"},
                new RecvMap{Action=Remote.SetTitle,Path="/decktime/{deck}/name",Source=0},
                new RecvMap{Action=Remote.DemoPlay,Path="/demo/{deck}/play",Source=0,Guard="+"},
                new RecvMap{Action=Remote.DemoPause,Path="/demo/{deck}/pause",Source=0,Guard="+"},
                new RecvMap{Action=Remote.DemoNext,Path="/demo/{deck}/next",Source=0,Guard="+"},
                new RecvMap{Action=Remote.Manual,Path="/decktime/{deck}/fire",Source=0,Guard="+"},
                new RecvMap{Action=Remote.Stop,Path="/decktime/stop",Source=2,Guard="1"},
                new RecvMap{Enabled=false,Action=Remote.RelayRes,Path="/cue/{deck}",Source=0,Guard="+",Target="/composition/layers/1/clips/{deck}/connect",Args="i:1"}
            };
        }
        public OscOptions Copy(){
            var x=(OscOptions)MemberwiseClone();x.Send=Array.ConvertAll(Send,s=>s.Copy());x.Receive=Array.ConvertAll(Receive,r=>r.Copy());return x;
        }
        public static IPAddress IPv4(string s,string field){
            IPAddress ip;
            if(!IPAddress.TryParse(s,out ip)||ip.AddressFamily!=AddressFamily.InterNetwork||ip.ToString()!=s||
               ip.GetAddressBytes()[0]==0||ip.GetAddressBytes()[0]>=224||ip.GetAddressBytes()[3]==255)
                throw new FormatException(field+" 请使用明确的 IPv4 单播地址。");
            return ip;
        }
        internal static void CheckSubtitle(string path,string value,bool auto){
            if(String.IsNullOrEmpty(path)||value==null||value.Length>1024)throw new FormatException("请核对 RES 的文字格式。");
            OscWire.Pack(OscContext.Example().Create(path,value));
            if(auto&&(!value.Contains("{title}")||!value.StartsWith("s:",StringComparison.Ordinal)))throw new FormatException("RES 歌名需使用带 {title} 的 s: 字符串，如 s:{title}。");
        }
        internal static void CheckSend(SendMap m,int index,OscContext preview){
            try{
                if(m==null||m.Scope<0||m.Scope>9||m.PointMs<0||m.PointMs>=86400000||
                    m.Args==null||m.Args.Length>1024||m.Path==null||!Enum.IsDefined(typeof(Fire),m.Event))
                    throw new FormatException("规则参数有误。");
                m.CheckFilter();
                preview.Input=m.Event==Fire.Manual?OscContext.TestInput():null;
                OscWire.Pack(preview.Create(m.Path,m.Args));
            }catch(Exception e){throw new FormatException("发送规则 "+(index+1)+" · "+e.Message);}
        }
        internal static void CheckReceive(RecvMap m,int index,OscContext preview){
            try{
                if(m==null||m.Source<0||m.Source>10||m.Guard==null||m.Guard.Length>128||m.Path==null||
                    m.Target==null||m.Args==null||m.Args.Length>1024||!Enum.IsDefined(typeof(Remote),m.Action))
                    throw new FormatException("规则参数有误。");
                var a=m.Path.Replace("{deck}","1");
                OscWire.Address(a);
                if(m.Path.Length-a.Length>5||m.Source==0&&!m.Path.Contains("{deck}"))throw new FormatException("用地址选台时需要且只允许一个 {deck}。");
                bool relay=m.Action==Remote.RelayRes||m.Action==Remote.RelayOut;
                if(relay||m.Action==Remote.Query) {
                    if(m.Action==Remote.Query&&m.Target=="")throw new FormatException("请输入查询返回地址。");
                    preview.Input=OscContext.TestInput();OscWire.Pack(preview.Create(m.Target.Length==0?a:m.Target,m.Args));
                }
            }catch(Exception e){throw new FormatException("接收规则 "+(index+1)+" · "+e.Message);}
        }
        public void Validate(bool open){
            // Stored profiles stay fully validated. Opening only consumes
            // enabled paths, including rules for the corresponding output.
            if((!open||Tx)&&(Port<1||Port>65535)||(!open||Rx)&&(Listen<1||Listen>65535)||
                (!open||Res)&&(ResPort<1||ResPort>65535))throw new FormatException("OSC 端口应在 1–65535 范围内。");
            var h=!open||Tx?IPv4(Host,"通用目标"):null;
            var r=!open||Res?IPv4(ResHost,"RES 目标"):null;
            var local=!open||Rx?IPv4(Local,"监听 IP"):null;
            var allow=!open||Rx?IPv4(Allow,"允许来源"):null;
            if(!open||Res&&ResText)CheckSubtitle(ResPath,ResValue,Res&&ResText);
            if(open) {
                if(!Tx&&!Rx&&!Res)throw new FormatException("请至少启用 OSC 发送、接收或 RES 中的一项。");
                if(Rx) {
                    if(IPAddress.IsLoopback(local)!=IPAddress.IsLoopback(allow))throw new FormatException("本机回环与外部来源不能混用。接外部控制器时请选择有线网卡 IP，并明确填写控制器的 IP。");
                    if(!IPAddress.IsLoopback(local)&&!Nic.All().Exists(n=>n.Ip.Equals(local)))throw new FormatException("OSC 监听网卡不在线，请重新选择。");
                    if((Listen==Port&&Tx&&local.Equals(h))||(Listen==ResPort&&Res&&local.Equals(r)))throw new FormatException("OSC 不能把消息发回自己的监听地址，请修改端口。");
                    if(Listen==6454||Listen>=50000&&Listen<=50002||Listen>=60000&&Listen<=60002)
                        throw new FormatException("请为 OSC 选择与 Art-Net、DJ LINK 和 TCNet 不同的端口。");
                }
                if(Res&&ResText&&ResAll&&ResPath.IndexOf("{deck}",StringComparison.Ordinal)<0)
                    throw new FormatException("八路 RES 歌名需要在路径中写入 {deck}，避免各路覆盖同一文本。");
            }
            if(Send==null||Receive==null||Send.Length>128||Receive.Length>128)throw new FormatException("收发规则各最多 128 条。");
            var preview=OscContext.Example();
            for(int i=0;i<Send.Length;i++) {
                var m=Send[i];
                if(!open||m==null||m.Enabled&&(m.Res?Res:Tx))CheckSend(m,i,preview);
            }
            for(int i=0;i<Receive.Length;i++) {
                var m=Receive[i];
                if(!open||m==null||Rx&&m.Enabled)CheckReceive(m,i,preview);
            }
        }
    }
}

