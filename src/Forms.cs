using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace DeckTime {
    static class Lists {
        public static void KeepAddress(TextBox box) {
            box.Tag=box.Text;
            box.TextChanged+=delegate{
                IPAddress ip;if(TryTarget(box.Text,out ip))box.Tag=ip.ToString();
            };
        }
        public static void PutAddress(TextBox box,string value) {
            IPAddress ip;
            box.Tag=TryTarget(value,out ip)?ip.ToString():"127.0.0.1";
            box.Text=value;
        }
        public static string ReadAddress(TextBox box,bool active) {
            if(active)return box.Text.Trim();
            string previous=(string)box.Tag??"127.0.0.1";
            if(box.Text!=previous)box.Text=previous;
            return previous;
        }
        static bool TryTarget(string text,out IPAddress ip) {
            if(!TryAddress(text,out ip))return false;
            byte first=ip.GetAddressBytes()[0];
            return first>0&&first<224;
        }
        static bool TryAddress(string text,out IPAddress ip) {
            ip=null;var v=text.Trim();var nums=v.Split('.');
            bool digits=nums.Length==4;
            foreach(var part in nums) {
                int n;digits&=Int32.TryParse(part,out n)&&n>=0&&n<256&&n.ToString()==part;
            }
            return digits&&IPAddress.TryParse(v,out ip)&&ip.AddressFamily==AddressFamily.InterNetwork&&!IPAddress.Any.Equals(ip);
        }
        public static IPAddress Address(string text,string goal) {
            IPAddress ip;
            if(!TryAddress(text,out ip))throw new FormatException(goal+" 请输入完整的 IPv4 地址。");
            return ip;
        }
        public static void Fill(ComboBox cb,List<string> text,List<string> ids,string previous) {
            cb.Items.Clear();foreach(string t in text)cb.Items.Add(t);
            int i=ids.IndexOf(previous??"");
            if(i<0&&!String.IsNullOrEmpty(previous)) {cb.Items.Add("原设备不在线 · 请重选");i=cb.Items.Count-1;}
            cb.SelectedIndex=Math.Max(0,i);cb.Tag=previous;
        }
        public static string Get(List<string> keys,ComboBox box) {
            if(box.SelectedIndex<0)return "";
            if(box.SelectedIndex>=keys.Count)return (string)box.Tag??"";
            return keys[box.SelectedIndex];
        }
    }
    sealed class Inventory {
        public readonly List<Nic> Cards;
        public readonly List<string> CardNames=new List<string>{"选择输入网卡"},CardIds=new List<string>{""};
        public readonly List<MidiPortInfo> Midi=new List<MidiPortInfo>();
        public readonly List<string> MidiNames=new List<string>{"未分配"},MidiIds=new List<string>{""};
        public readonly List<AudioChannel> Channels=new List<AudioChannel>();
        public readonly List<string> AudioNames=new List<string>{"未分配"},AudioIds=new List<string>{""};
        public int DeviceCount;
        public string Warning="";
        public Inventory(bool demoOnly) {
            Cards=demoOnly?new List<Nic>():Nic.All();
            IndexCards();
            if(demoOnly)return;
            try{
                foreach(var a in CoreAudio.List()){
                    DeviceCount++;
                    for(int lane=0;lane<a.Channels;lane++) {
                        var ch=new AudioChannel{Device=a,Lane=lane};
                        Channels.Add(ch);AudioIds.Add(a.Key(lane));AudioNames.Add(ch.ToString());
                    }
                }
            }catch(Exception ex){Warning="音频枚举失败 · "+ex.Message;}
            try{foreach(var m in WinMidi.List()){Midi.Add(m);MidiNames.Add(m.Name);MidiIds.Add(m.Key);}}
            catch(Exception ex){Warning+=" MIDI 枚举失败 · "+ex.Message;}
        }
        static string CardKey(Nic n) {
            // Windows interface numbers can change at reboot. The adapter
            // identifier and local IP together identify the chosen endpoint.
            string id=n.Id;
            if(String.IsNullOrWhiteSpace(id)&&n.Mac!=null&&n.Mac.Length>0)
                id="mac:"+BitConverter.ToString(n.Mac);
            return String.IsNullOrWhiteSpace(id)?n.Ip.ToString():n.Ip+"|"+id;
        }
        void IndexCards() {
            CardNames.Clear();CardNames.Add("选择输入网卡");
            CardIds.Clear();CardIds.Add("");
            foreach(var card in Cards){
                CardNames.Add(card+"    #"+card.Index);
                CardIds.Add(CardKey(card));
            }
        }
        // A v1 address without an interface ID is usable only if unique.
        int MatchCard(string key) {
            if(String.IsNullOrEmpty(key))return 0;
            int found=-1;
            for(int i=0;i<Cards.Count;i++) {
                var n=Cards[i];
                if(key!=n.Ip.ToString()&&!String.Equals(key,CardKey(n),StringComparison.OrdinalIgnoreCase))continue;
                if(found>0)return -2;
                found=i+1;
            }
            return found;
        }
        public bool Ambiguous(string key){return MatchCard(key)==-2;}
        public void FillCard(ComboBox cb,string previous,bool outgoing) {
            IndexCards();
            cb.Items.Clear();cb.Items.Add(outgoing?"自动选择  ·  系统路由":CardNames[0]);
            for(int i=1;i<CardNames.Count;i++)cb.Items.Add(CardNames[i]);
            int selected=MatchCard(previous);
            if(selected<0){
                cb.Items.Add(selected==-2?"同 IP 有多张网卡 · 请重选":"原网卡不在线 · 请重选");
                selected=cb.Items.Count-1;
            }
            cb.Tag=previous;cb.SelectedIndex=selected;
        }
        public string ReadCard(ComboBox cb){return Lists.Get(CardIds,cb);}
        public Nic Card(string key) {
            int i=MatchCard(key);
            if(i==-2)throw new Exception("同一地址匹配多张网卡，请按接口名称重新选择。");
            if(i<1)throw new Exception("请选择在线的网络接口。");
            return Cards[i-1];
        }
    }
    sealed class BankForm {
        readonly ComboBox adapter,mode;
        readonly CheckBox grid,approx;
        readonly TextBox filter;
        readonly TextBlock range,hint;
        readonly Canvas panel;
        readonly bool isA;
        public BankForm(Canvas c,bool first) {
            isA=first;
            panel=Ui.Pane(c,first?0:660,83,644,404);
            var b=panel;Ui.Box(b,0,0,644,404,Ui.Panel,Ui.Line,12);
            Ui.Tag(b,isA?"A 组":"B 组",23,23,61,isA?Ui.Green:Ui.Blue,isA?"#173A37":"#1C354E");
            range=Ui.T(b,"",101,22,350,17,Ui.White,true);
            Ui.Bar(b,24,66,596);
            Ui.Chip(b,"读取方式",24,85);
            mode=Ui.Combo(b,new[]{"关闭此组","PRO DJ LINK  ·  直连碟机","PRO DJ LINK  ·  只监听","TCNet  ·  只收时间包","TCNet  ·  声明从节点"},24,111,282,39);
            Ui.Chip(b,"输入网卡",323,85);adapter=Ui.Combo(b,new string[0],323,111,297,39);
            grid=Ui.Switch(b,"读取歌名、波形与网格",24,174,314,true);
            approx=Ui.Switch(b,"无网格时允许 BPM 估算",342,174,274);
            grid.ToolTip="只读设备库标题与 DAT / EXT 波形，2000 系列还读取节拍网格。不会请求歌曲音频。";
            approx.ToolTip="假定恒速且首拍在 0 毫秒。可能差整拍或更多，正式演出建议关闭。";
            Ui.T(b,"TCNet 来源 IP",24,229,158,14,Ui.Text,true);
            filter=Ui.Entry(b,"",167,219,201,38,21);filter.FontSize=14;
            filter.ToolTip="可以填写 192.168.10.5 或 192.168.10.5#8101。两组共用同一 IP 时，分别指定不同的 TCNet 节点号。";
            Ui.T(b,"支持 IP#节点号，可留空",383,228,228,13,Ui.Grey);
            Ui.Box(b,24,278,596,100,Ui.Darker,Ui.Clear,6);
            hint=Ui.Info(b,"",40,295,565,76,14,Ui.Grey,23);
            mode.SelectionChanged+=delegate{Refresh();};
        }
        public void Title(int n) {
            range.Text=(isA?"A1 – A":"B1 – B")+n+"     /     "+n+" 台";
        }
        void Refresh(){
            int i=mode.SelectedIndex;
            grid.IsEnabled=i==1;approx.IsEnabled=i==1||i==2;filter.IsEnabled=i>=3;adapter.IsEnabled=i>0;
            hint.Text=(new[]{
                "此组不占用网络端口。接 8 台时请启用两组，并分别指定输入网卡。",
                "用 7 号观察节点接收状态。两代均可读取歌名。2000 用网格定位，3000 用绝对位置。仅在获准的专用 DJ 网络上启用。",
                "只收发到本机的报文，不声明节点。若只收到发现包和拍点，切换到直连模式以获取状态。",
                "接收 TCNet 3.x 的公开时间包，按 L1–L4 映射。请确认发送方开放了曲内位置和播放状态。",
                "发送 Opt-In，接收时间和已开放的歌名。仅向已声明且允许访问的节点请求标题，不访问受限扩展数据。"
            })[Math.Max(0,i)];
        }
        public void Apply(SourceOptions s,Inventory inv){
            mode.SelectedIndex=s.Mode;inv.FillCard(adapter,s.Card,false);
            filter.Text=s.Filter;grid.IsChecked=s.ReadGrids;approx.IsChecked=s.Approx;Refresh();
        }
        public SourceOptions Read(Inventory inv){
            return new SourceOptions{Mode=mode.SelectedIndex,Card=inv.ReadCard(adapter),Filter=filter.Text.Trim(),
                ReadGrids=grid.IsChecked==true,Approx=approx.IsChecked==true};
        }
        public Bank Build(Inventory inv,int split){
            var s=Read(inv);
            string[] parts=s.Filter.Split('#');int id=-1;
            if(s.Mode>=3 && (parts.Length>2 || parts.Length==2&&(!Int32.TryParse(parts[1],out id)||id<0||id>65535)))throw new FormatException("TCNet 来源应为 IPv4 地址或 IPv4#节点号。");
            return new Bank{First=isA?0:split,Count=isA?split:8-split,Mode=(InMode)s.Mode,AutoGrids=s.ReadGrids,Estimate=s.Approx,
                Nic=s.Mode==0?null:inv.Card(s.Card),TcSource=s.Mode>=3&&s.Filter!=""?Lists.Address(parts[0],"TCNet 来源"):null,TcId=id};
        }
        public void Enable(bool value){panel.IsEnabled=value;}
    }
    sealed class RouteForm {
        readonly TextBox target,stream;
        readonly ComboBox audio,midi;
        readonly TextBlock label,sub;
        readonly Border row;
        readonly int index;
        public RouteForm(Canvas p,int i) {
            index=i;int y=181+i*44;
            row=Ui.Box(p,0,y,1304,42,Ui.Panel,Ui.Clear,5);
            label=Ui.T(p,i==0?"单路":"0"+i,18,y+10,58,15,i==0?Ui.Green:Ui.Text,true);
            sub=Ui.T(p,i==0?"跟随选择":"",81,y+12,104,13,Ui.Grey);
            target=Ui.Entry(p,"127.0.0.1",191,y+5,188,32,15);
            stream=Ui.Entry(p,i.ToString(),395,y+5,74,32,3);
            Ui.KeepInt(stream,0,255);Lists.KeepAddress(target);
            audio=Ui.Combo(p,new string[0],489,y+5,407,32);
            midi=Ui.Combo(p,new string[0],915,y+5,369,32);
        }
        public void State(bool all,bool network,bool sound,bool mtc,int split,bool armed) {
            bool enabled=(index==0)!=all;
            target.IsEnabled=stream.IsEnabled=enabled&&network&&!armed;
            audio.IsEnabled=enabled&&sound&&!armed;midi.IsEnabled=enabled&&mtc&&!armed;
            row.Background=Ui.C(enabled?(index==0?"#112D2B":Ui.Panel):Ui.Darker);
            label.Foreground=Ui.C(enabled?(index==0||index<=split?Ui.Green:Ui.Blue):Ui.Dim);
            sub.Text=index==0?"跟随选择":index<=split?"A"+index:"B"+(index-split);
        }
        public void Apply(LaneOptions r,Inventory inv) {
            Lists.PutAddress(target,r.Target);stream.Text=r.Stream.ToString();
            Lists.Fill(audio,inv.AudioNames,inv.AudioIds,r.Audio);Lists.Fill(midi,inv.MidiNames,inv.MidiIds,r.Midi);
        }
        public LaneOptions Read(Inventory inv,bool active=true){
            return new LaneOptions{Target=Lists.ReadAddress(target,active),Stream=Ui.Int(stream,0,255,"Stream ID",active),
                Audio=Lists.Get(inv.AudioIds,audio),Midi=Lists.Get(inv.MidiIds,midi)};
        }
        public void CopyHost(string value){target.Text=value;}
        public string Host{get{return target.Text.Trim();}}
        public void FirstOutputs(Inventory inv){
            int lane=index==0?1:index;
            if(lane<=inv.Channels.Count)audio.SelectedIndex=lane;
            if(lane<=inv.Midi.Count)midi.SelectedIndex=lane;
        }
        public Route Build(Plan p,Inventory inv) {
            var r=Read(inv,p.Art);var route=new Route {Index=index-1,Stream=r.Stream};
            if(p.Art)route.Target=new IPEndPoint(Lists.Address(r.Target,"ArtTimeCode 目标"),Art.Port);
            if(p.Midi){
                int ix=inv.MidiIds.IndexOf(r.Midi);if(ix>0)route.Midi=inv.Midi[ix-1];
            }
            if(p.Ltc){
                int ix=inv.AudioIds.IndexOf(r.Audio);if(ix>0)route.Audio=inv.Channels[ix-1];
            }
            return route;
        }
    }
    sealed class TrimForm {
        readonly TextBox start,ms,label;
        readonly TextBlock name,source;
        readonly Button pick;
        public TrimForm(Canvas c,int i,Action choose) {
            int y=141+i*54;
            Ui.Box(c,0,y,778,51,Ui.Panel,Ui.Clear,5);
            name=Ui.T(c,"",16,y+15,50,16,Ui.Text,true,true);
            source=Ui.T(c,"",80,y+15,147,14,Ui.Grey,false,true);
            start=Ui.Entry(c,"00:00:00:00",239,y+8,146,35,11);
            ms=Ui.Entry(c,"0",400,y+8,98,35,6);
            label=Ui.Entry(c,"",514,y+8,161,35,48,false);
            pick=Ui.B(c,"选网格",690,y+8,73,35,choose,"dark");pick.FontSize=13;
        }
        public void Apply(BaseTime opt){start.Text=opt.Start;ms.Text=opt.Fine.ToString();label.Text=opt.Label;}
        public BaseTime Read(Rate rate){
            return new BaseTime{Start=rate.Frame(rate.Parse(start.Text)).ToString(),Fine=Ui.Int(ms,-60000,60000,"微调"),Label=label.Text.Trim()};
        }
        public void Show(string text,Reading r,bool isA,bool can){
            Ui.Write(name,text,isA?Ui.Green:Ui.Blue);
            Ui.Write(source,r.Online&&r.Track!=0?r.Source+" / "+r.Slot+" / "+r.Track:"—");
            pick.IsEnabled=can&&r.Online&&r.Track!=0&&r.TrackType==1&&r.Model.IndexOf("2000",StringComparison.OrdinalIgnoreCase)>=0;
        }
    }
}

