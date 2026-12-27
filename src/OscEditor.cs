using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace DeckTime {
    // The same editor serves an outgoing OSC rule and a redirected input.
    // The saved path and arguments remain the single source of truth.
    sealed class ResRuleFields {
        readonly Canvas panel;
        readonly ComboBox action;
        readonly TextBox layer,clip,value,path,args;
        readonly TextBlock actionLabel,layerLabel,clipLabel,valueLabel,pathLabel,argsLabel,hint;
        readonly bool receiving;
        bool loading,res;
        int Kind {get{return res?action.SelectedIndex-1:-1;}}
        public bool Quick {get{return Kind>=0;}}
        public ResRuleFields(Canvas host,int top,bool receive){
            receiving=receive;
            panel=Ui.Pane(host,0,top,852,136);
            actionLabel=Ui.T(panel,"RES 动作",22,0,205,13,Ui.Grey,true);
            action=Ui.Combo(panel,new[]{"自定义地址"}.Concat(ResQuick.Names).ToArray(),22,24,207);
            layerLabel=Ui.T(panel,"图层号",244,0,92,13,Ui.Grey,true);
            layer=Ui.Entry(panel,"1",244,24,92,36,10);
            clipLabel=Ui.T(panel,"素材号",351,0,92,13,Ui.Grey,true);
            clip=Ui.Entry(panel,"1",351,24,92,36,10);
            valueLabel=Ui.T(panel,"",458,0,372,13,Ui.Grey,true);
            value=Ui.Entry(panel,"",458,24,372,36,1022,false);
            hint=Ui.T(panel,"",458,32,372,13,Ui.Grey);
            pathLabel=Ui.T(panel,"",22,0,579,13,Ui.Grey,true);
            path=Ui.Entry(panel,"",22,24,808,36,512);
            argsLabel=Ui.T(panel,"",22,73,808,13,Ui.Grey,true);
            args=Ui.Entry(panel,"",22,97,808,36,1024,false);
            action.SelectionChanged+=delegate{
                if(loading)return;
                loading=true;
                try{value.Text="";}finally{loading=false;}
                Layout();
            };
            layer.TextChanged+=delegate{Update();};clip.TextChanged+=delegate{Update();};value.TextChanged+=delegate{Update();};
            Layout();
        }
        public void Load(bool isRes,string address,string arguments,bool enabled){
            loading=true;
            try{
                res=isRes;panel.IsEnabled=enabled;
                path.Text=address;args.Text=arguments;
                int id,l,c;string v;
                if(res&&ResQuick.TryParse(address,arguments,out id,out l,out c,out v)){
                    action.SelectedIndex=id+1;layer.Text=l.ToString();clip.Text=c.ToString();value.Text=v;
                }else{
                    action.SelectedIndex=0;layer.Text=clip.Text="1";value.Text="";
                }
            }finally{loading=false;}
            Layout();
        }
        public void Destination(bool isRes,bool enabled){
            if(isRes!=res)Load(isRes,path.Text,args.Text,enabled);
            else panel.IsEnabled=enabled;
        }
        static void Show(UIElement item,bool on){item.Visibility=on?Visibility.Visible:Visibility.Collapsed;}
        static void Place(FrameworkElement item,int x,int y,int width){
            Canvas.SetLeft(item,x);Canvas.SetTop(item,y);item.Width=width;
        }
        void Layout(){
            int k=Kind;bool quick=k>=0;
            bool l=ResQuick.LayerNeeded(k),c=ResQuick.ClipNeeded(k),v=ResQuick.ValueNeeded(k);
            Show(actionLabel,res);Show(action,res);Show(layerLabel,l);Show(layer,l);Show(clipLabel,c);Show(clip,c);
            Show(valueLabel,v);Show(value,v);Show(hint,quick&&!v);
            int cx=l?351:244,vx=l&&c?458:351;
            clipLabel.Text=k==1?"列号":"素材号";
            Place(clipLabel,cx,0,92);Place(clip,cx,24,92);
            valueLabel.Text=ResQuick.ValueHint(k);
            Place(valueLabel,vx,0,830-vx);Place(value,vx,24,830-vx);Place(hint,vx,32,830-vx);
            hint.Text=k==1?"触发该列中的素材，可能同时切换多个图层。":
                k==2?"停止该图层正在播放的素材。":
                k==6?(receiving?"收到消息时，按所选通道的当前播放进度定位。":"按碟机当前进度定位。连续同步请选择「连续位置」。"):
                "填入图层号和素材号，地址与参数会自动生成。";
            int px=res&&!quick?244:22,pw=quick?627:830-px;
            Place(pathLabel,px,quick?73:0,pw);Place(path,px,quick?97:24,pw);
            Place(argsLabel,quick?664:22,73,quick?166:808);Place(args,quick?664:22,97,quick?166:808);
            path.IsReadOnly=args.IsReadOnly=quick;
            path.FontSize=res?13:16;
            argsLabel.Text=quick?"参数":receiving?"参数    * 保留原类型及数据，{0} 至 {7} 引用入站参数":"参数    多项用 | 隔开，可留空";
            Ui.Write(pathLabel,receiving?"转发或回复地址    转发时留空保留原地址":"OSC 地址",Ui.Grey);
            if(!quick){path.ToolTip=args.ToolTip=null;}
            Update();
        }
        public void Read(out string address,out string arguments){
            int k=Kind;
            if(k<0){address=path.Text.Trim();arguments=args.Text;return;}
            int l=ResQuick.LayerNeeded(k)?Positive(layer,"图层号"):1;
            int c=ResQuick.ClipNeeded(k)?Positive(clip,k==1?"列号":"素材号"):1;
            ResQuick.Build(k,l,c,value.Text,out address,out arguments);
        }
        public static int Positive(TextBox field,string label){
            int n;
            if(!Int32.TryParse(field.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out n)||n<1)
                throw new FormatException(label+"从 1 开始，请输入正整数。");
            return n;
        }
        void Update(){
            if(loading||Kind<0)return;
            try{
                string address,arguments;Read(out address,out arguments);
                path.Text=address;args.Text=arguments;
                Ui.Write(pathLabel,"自动生成的 OSC 地址",Ui.Grey);
            }catch(FormatException e){
                path.Text=args.Text="";Ui.Write(pathLabel,e.Message,Ui.Yellow);
            }
            path.ToolTip=path.Text;args.ToolTip=args.Text;
        }
    }
    sealed partial class ConsoleView {
        void ApplyOsc(OscOptions options){
            oscFill=true;
            try {
                oscDraft=options.Copy();
                txEnable.IsChecked=options.Tx;rxEnable.IsChecked=options.Rx;resEnable.IsChecked=options.Res;
                oscHost.Text=options.Host;oscPort.Text=options.Port.ToString();
                oscLocal.Items.Clear();oscLocal.Items.Add("127.0.0.1");
                foreach(var n in inventory.Cards)if(!oscLocal.Items.Contains(n.Ip.ToString()))oscLocal.Items.Add(n.Ip.ToString());
                if(!oscLocal.Items.Contains(options.Local))oscLocal.Items.Add(options.Local);
                oscLocal.SelectedItem=options.Local;oscListen.Text=options.Listen.ToString();oscAllow.Text=options.Allow;
                remoteLive.IsChecked=options.LiveRemote;
                resHost.Text=options.ResHost;resPort.Text=options.ResPort.ToString();resName.IsChecked=options.ResText;
                resMultiple.IsChecked=options.ResAll;resThru.IsChecked=options.ResThru;
                resFit.IsChecked=options.ResFit;resValue.Text=options.ResValue;LoadResPath(options.ResPath);
                txIndex=options.Send.Length>0?0:-1;rxIndex=options.Receive.Length>0?0:-1;
                LoadRule(0);LoadRule(1);
                if(oscTab<0)oscTab=0;
                SetOscTab(oscTab);
            }finally{oscFill=false;}
        }
        // Invalid partial edits on inactive paths must neither block another
        // endpoint nor replace the last usable value in the saved profile.
        T OscField<T>(bool enabled,T previous,Func<T> read,Action<T> restore,string label){
            try{return read();}
            catch(FormatException){
                if(enabled)throw;
                restore(previous);
                Notice("已恢复停用项「"+label+"」上次的有效设置。");
                return previous;
            }
        }
        int OscPortField(TextBox field,bool enabled,int previous,string label){
            return OscField(enabled,previous,()=>Ui.Int(field,1,65535,label),
                x=>field.Text=x.ToString(CultureInfo.InvariantCulture),label);
        }
        string OscIpField(TextBox field,bool enabled,string previous,string label){
            return OscField(enabled,previous,()=>OscOptions.IPv4(field.Text.Trim(),label).ToString(),
                x=>field.Text=x,label);
        }
        OscOptions ReadOsc(bool active){
            if(osc!=null)return osc.Config.Copy();
            CommitTx(false);CommitRx(false);
            var s=oscDraft.Copy();
            s.Tx=txEnable.IsChecked==true;s.Rx=rxEnable.IsChecked==true;s.Res=resEnable.IsChecked==true;
            s.Local=OscField(s.Rx,s.Local,()=>OscOptions.IPv4((string)oscLocal.SelectedItem,"监听 IP").ToString(),
                x=>oscLocal.SelectedItem=x,"监听 IP");
            s.Allow=OscIpField(oscAllow,s.Rx,s.Allow,"允许来源");
            s.Host=OscIpField(oscHost,s.Tx,s.Host,"通用目标");
            s.ResHost=OscIpField(resHost,s.Res,s.ResHost,"RES 目标");
            s.Port=OscPortField(oscPort,s.Tx,s.Port,"OSC 发送端口");
            s.Listen=OscPortField(oscListen,s.Rx,s.Listen,"OSC 监听端口");
            s.ResPort=OscPortField(resPort,s.Res,s.ResPort,"RES 输入端口");
            s.LiveRemote=remoteLive.IsChecked==true;s.ResAll=resMultiple.IsChecked==true;s.ResText=resName.IsChecked==true;
            s.ResThru=resThru.IsChecked==true;s.ResFit=resFit.IsChecked==true;
            bool subtitle=s.Res&&s.ResText;
            s.ResPath=OscField(subtitle,s.ResPath,delegate{
                string address=ReadResPath();
                OscContext.Example().Create(address,"");
                if(!subtitle&&s.ResAll&&(address!=oscDraft.ResPath||s.ResAll!=oscDraft.ResAll)&&!address.Contains("{deck}"))
                    throw new FormatException("八路 RES 歌名需要在路径中写入 {deck}。");
                return address;
            },delegate(string previous){
                s.ResAll=oscDraft.ResAll;resMultiple.IsChecked=s.ResAll;LoadResPath(previous);
            },"RES 字幕地址");
            s.ResValue=OscField(subtitle,s.ResValue,delegate{
                string value=resValue.Text;
                bool edited=value!=oscDraft.ResValue;
                OscOptions.CheckSubtitle(s.ResPath,value,subtitle||edited&&s.ResText);
                if(edited&&String.IsNullOrWhiteSpace(value))throw new FormatException("RES 字幕格式不能为空。");
                return value;
            },x=>resValue.Text=x,"RES 字幕格式");
            s.Validate(active);
            oscDraft=s.Copy();
            return s;
        }
        void LoadResPath(string path){
            bool before=oscFill;oscFill=true;
            try{
                bool source;int layer,clip;
                bool known=ResQuick.TryTextTarget(path,out source,out layer,out clip);
                bool multiple=resMultiple.IsChecked==true;
                // Preserve the original path if a saved configuration needs
                // manual attention. Never silently change its destination.
                known=known&&multiple==(layer==0||clip==0);
                resPath.Text=path;
                resKind.SelectedIndex=known?(source?1:0):2;
                resLayer.Text=known&&layer>0?layer.ToString():"1";
                resClip.Text=known&&clip>0?clip.ToString():"1";
                resRoute.SelectedIndex=known&&clip==0?1:0;
            }finally{oscFill=before;}
            RefreshResPath();
        }
        string ReadResPath(){
            if(resKind.SelectedIndex==2)return resPath.Text.Trim();
            bool multiple=resMultiple.IsChecked==true;
            int layer=multiple&&resRoute.SelectedIndex==0?0:ResRuleFields.Positive(resLayer,"图层号");
            int clip=multiple&&resRoute.SelectedIndex==1?0:ResRuleFields.Positive(resClip,"素材号");
            return ResQuick.TextTarget(resKind.SelectedIndex==1,layer,clip);
        }
        void RefreshResPath(){
            bool quick=resKind.SelectedIndex!=2,multiple=resMultiple.IsChecked==true;
            resRoute.IsEnabled=quick&&multiple;
            resLayer.IsEnabled=quick&&(!multiple||resRoute.SelectedIndex!=0);
            resClip.IsEnabled=quick&&(!multiple||resRoute.SelectedIndex!=1);
            resLayerRange.Visibility=quick&&multiple&&resRoute.SelectedIndex==0?Visibility.Visible:Visibility.Collapsed;
            resClipRange.Visibility=quick&&multiple&&resRoute.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
            resLayer.Visibility=resLayerRange.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
            resClip.Visibility=resClipRange.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
            resPath.IsReadOnly=quick;
            resAddressLabel.Text=quick?"自动生成的文字地址":"文字地址    可从 RES 的 Edit OSC 复制";
            if(!quick)return;
            try{resPath.Text=ReadResPath();}
            catch(FormatException){resPath.Text="";}
        }
        void OscNav(int index) {
            Guard(delegate{
                if(osc==null){
                    if(oscTab==0)CommitTx(false);
                    if(oscTab==1)CommitRx(false);
                }
                SetOscTab(index);OscLocks();detailTime=0;
            });
        }
        void SetOscTab(int index){
            oscTab=index;
            for(int i=0;i<4;i++){
                oscBodies[i].Visibility=i==oscTab?Visibility.Visible:Visibility.Collapsed;
                Ui.ColorButton(oscNav[i],i==oscTab?"on":"dark");
            }
        }
        static string NumericTarget(string path,string arguments){
            int id,layer,clip;string value;
            if(!ResQuick.TryParse(path,arguments,out id,out layer,out clip,out value))return null;
            string title=ResQuick.Names[id];
            if(ResQuick.LayerNeeded(id))title+="    图层 "+layer;
            if(ResQuick.ClipNeeded(id))title+=(id==1?"    列 ":"    素材 ")+clip;
            if(id==3||id==5)title+="    "+value+"%";
            return title;
        }
        void ListRules(int type){
            var panel=ruleLists[type];panel.Children.Clear();
            int count=type==0?oscDraft.Send.Length:oscDraft.Receive.Length;
            int focus=type==0?txIndex:rxIndex;
            for(int j=0;j<count;j++){
                int n=j;string target,text,path,detail,quick=null;bool enabled;
                if(type==0){
                    var m=oscDraft.Send[j];enabled=m.Enabled;
                    target=m.Res?"RES":"OSC";
                    text=fireNames[(int)m.Event]+"   ·   "+scopeNames[m.Scope];
                    if(m.Filter.Length!=0)text+="   ·   "+filterNames[(int)m.FilterMode]+" "+m.Filter;
                    path=m.Path;detail=m.Path+"   "+m.Args;
                    if(m.Filter.Length!=0)detail=text+"\n"+detail;
                    if(m.Res)quick=NumericTarget(m.Path,m.Args);
                }else{
                    var m=oscDraft.Receive[j];enabled=m.Enabled;target="IN";
                    text=actionNames[(int)m.Action]+"   ·   "+rxNames[m.Source];path=m.Path;
                    detail=path;
                    if(m.Action==Remote.RelayRes){
                        detail+="\n→  "+m.Target+"   "+m.Args;
                        quick=NumericTarget(m.Target,m.Args);
                        if(quick!=null)quick=path+"   →   "+quick;
                    }
                }
                var c=new Canvas{Width=384,Height=57};bool on=focus==j;
                Ui.T(c,(j+1).ToString("00"),8,8,27,14,on?Ui.Green:Ui.Grey,true,true);
                Ui.T(c,text,41,5,271,14,enabled?Ui.White:Ui.Grey,true);
                Ui.T(c,enabled?target:"已停",312,6,61,13,enabled?(target=="RES"?Ui.Blue:Ui.Green):Ui.Dim,true,true,TextAlignment.Right);
                Ui.T(c,quick??path,41,30,332,13,enabled?Ui.Grey:Ui.Dim,false,quick==null);
                var button=new Button{Content=c,Height=61,Margin=new Thickness(1,1,3,2),ToolTip=detail};
                Ui.ColorButton(button,on?"on":"dark");
                button.Click+=delegate {
                    Guard(delegate{
                        if(osc==null){if(type==0)CommitTx(false);else CommitRx(false);}
                        if(type==0)txIndex=n;else rxIndex=n;LoadRule(type);OscLocks();
                    });
                };
                System.Windows.Automation.AutomationProperties.SetName(button,text);panel.Children.Add(button);
            }
            if(count==0)panel.Children.Add(new TextBlock{Text="还没有规则，请点击「新增」。",Foreground=Ui.C(Ui.Grey),Margin=new Thickness(12)});
        }
        void LoadRule(int type){
            bool before=oscFill;oscFill=true;
            try {
                if(type==0){
                    SendMap m=txIndex<0?new SendMap():oscDraft.Send[txIndex];
                    tEnabled.IsChecked=m.Enabled;tEvent.SelectedIndex=(int)m.Event;tDest.SelectedIndex=m.Res?1:0;
                    tScope.SelectedIndex=m.Scope;tPoint.Text=Clock.Duration(m.PointMs);
                    tFilterMode.SelectedIndex=(int)m.FilterMode;tMatch.Text=m.Filter;
                    tRepeat.IsChecked=m.Repeat;txTarget.Load(m.Res,m.Path,m.Args,true);tPreset.SelectedIndex=0;PointControls();
                }else{
                    RecvMap m=rxIndex<0?new RecvMap():oscDraft.Receive[rxIndex];
                    rEnabled.IsChecked=m.Enabled;rAction.SelectedIndex=(int)m.Action;rSource.SelectedIndex=m.Source;
                    rGuard.Text=m.Guard;rPath.Text=m.Path;rxTarget.Load(m.Action==Remote.RelayRes,m.Target,m.Args,true);ReceiveControls();
                }
                ListRules(type);
                int ix=type==0?txIndex:rxIndex;
                double top=scrollRules[type].VerticalOffset;
                if(ix>=0&&(ix*64<top||ix*64>top+320))scrollRules[type].ScrollToVerticalOffset(Math.Max(0,ix*64-160));
            }finally{oscFill=before;}
        }
        void AddRule(int type){
            if(osc!=null)return;
            Guard(delegate{
                if(type==0) {
                    CommitTx(false);var rows=oscDraft.Send.ToList();if(rows.Count>=128)throw new Exception("已达到 128 条规则。");
                    rows.Add(new SendMap{Enabled=false,Event=Fire.Play,Path="/show/{deck}/go",Args="i:1"});oscDraft.Send=rows.ToArray();txIndex=rows.Count-1;
                }else{
                    CommitRx(false);var rows=oscDraft.Receive.ToList();if(rows.Count>=128)throw new Exception("已达到 128 条映射。");
                    rows.Add(new RecvMap{Enabled=false,Action=Remote.RelayRes,Path="/mycue",Source=2,Guard="+",Target="/composition/layers/1/clips/1/connect",Args="i:1"});
                    oscDraft.Receive=rows.ToArray();rxIndex=rows.Count-1;
                }
                LoadRule(type);OscLocks();
            });
        }
        void RemoveRule(int type){
            if(osc!=null)return;int ix=type==0?txIndex:rxIndex;
            if(ix<0||!Ask("移除当前第 "+(ix+1)+" 条"+(type==0?"发送规则":"接收映射")+"？"))return;
            if(type==0){var items=oscDraft.Send.ToList();items.RemoveAt(ix);oscDraft.Send=items.ToArray();txIndex=Math.Min(ix,items.Count-1);}
            else{var items=oscDraft.Receive.ToList();items.RemoveAt(ix);oscDraft.Receive=items.ToArray();rxIndex=Math.Min(ix,items.Count-1);}
            LoadRule(type);OscLocks();
        }
        SendMap TxFields(){
            string path,args;txTarget.Read(out path,out args);
            return new SendMap{Enabled=tEnabled.IsChecked==true,Res=tDest.SelectedIndex==1,Scope=tScope.SelectedIndex,
                Event=(Fire)tEvent.SelectedIndex,FilterMode=(SongFilter)tFilterMode.SelectedIndex,Filter=TitleText.Clean(tMatch.Text),
                PointMs=tEvent.SelectedIndex==(int)Fire.Point?OscContext.TimeMs(tPoint.Text):oscDraft.Send[txIndex].PointMs,
                Repeat=tRepeat.IsChecked==true,Path=path,Args=args};
        }
        void CommitTx(bool validate){
            if(txIndex<0||oscFill||osc!=null)return;
            bool res=tDest.SelectedIndex==1;
            try{
                var m=TxFields();
                OscOptions.CheckSend(m,txIndex,OscContext.Example());
                oscDraft.Send[txIndex]=m;ListRules(0);
            }catch(FormatException){
                if(validate||tEnabled.IsChecked==true&&(res?resEnable:txEnable).IsChecked==true)throw;
                var old=oscDraft.Send[txIndex];
                // Do not revive an enabled rule on a different destination.
                old.Enabled=old.Enabled&&tEnabled.IsChecked==true&&old.Res==res;
                LoadRule(0);Notice("停用的发送规则未填完整，已恢复上次有效设置。");
            }
        }
        void CommitRx(bool validate){
            if(rxIndex<0||oscFill||osc!=null)return;
            try{
                string target,args;rxTarget.Read(out target,out args);
                var m=new RecvMap{Enabled=rEnabled.IsChecked==true,Action=(Remote)rAction.SelectedIndex,
                    Source=rSource.SelectedIndex,Guard=rGuard.Text.Trim(),Path=rPath.Text.Trim(),Target=target,Args=args};
                OscOptions.CheckReceive(m,rxIndex,OscContext.Example());
                oscDraft.Receive[rxIndex]=m;ListRules(1);
            }catch(FormatException){
                if(validate||rEnabled.IsChecked==true&&rxEnable.IsChecked==true)throw;
                var old=oscDraft.Receive[rxIndex];
                old.Enabled=old.Enabled&&rEnabled.IsChecked==true&&old.Action==(Remote)rAction.SelectedIndex;
                LoadRule(1);Notice("停用的接收映射未填完整，已恢复上次有效设置。");
            }
        }
        void PointControls(){
            if(tPoint==null||tEvent==null)return;
            bool on=tEvent.SelectedIndex==(int)Fire.Point;
            tPoint.IsEnabled=tRepeat.IsEnabled=on;
            oscWhen.Text=on?"默认每次装歌只触发一次。大幅跳过、回跳及未锁定时不补发。":
                tEvent.SelectedIndex==(int)Fire.Position?"只跟随已锁定的非估算通道。{pos} 依赖曲目总时长，约每 50 毫秒发送一次。":
                "歌名到达前，装歌、播放和 On Air 事件最多等 10 秒。已错过的时间点不补发。";
        }
        void ReceiveControls(){
            if(rAction==null||rxTarget==null)return;
            var action=(Remote)rAction.SelectedIndex;
            bool through=action==Remote.RelayOut||action==Remote.RelayRes;
            rxTarget.Destination(action==Remote.RelayRes,through||action==Remote.Query);
            inTip.Text=action==Remote.RelayRes?"在「RES 动作」选择素材或整列，填写编号即可。使用 {deck}、原样转发或其他参数时选「自定义地址」。请同时启用接收和 RES 目标。":
                through?"转发地址留空可沿用入站地址。请启用通用 OSC 发送目标。":
                action==Remote.Query?"回复发到配置的通用目标，避免把现场信息返回未配置的地址。":
                action==Remote.SetTitle?"使用一个 UTF-8 字符串作为当前曲目的歌名。留空恢复原名称。不会改写碟机或设备库。":
                action==Remote.Stop?"默认停发命令为 /decktime/stop。条件填 1 时，首参数只接受 OSC 32 位整数 1。须打开「允许远程切台与停发」。不接收远程启动。":
                action==Remote.Select?"通道号从 1 到 8。正在单路送出时，须另开远程切台许可。首参数条件留空可接收无参数消息。":
                "演示播放控制只影响内置演示。手动事件仅调用已启用的手动规则。";
        }
        void PresetRule(int n){
            if(txIndex<0||osc!=null||n<1)return;
            var m=new SendMap{Scope=0};
            switch(n){
                case 1:m.Scope=1;break;
                case 2:case 3:m.Res=true;m.Event=Fire.FirstPlay;ResQuick.Build(n-2,1,1,"",out m.Path,out m.Args);break;
                case 4:m.Res=true;m.Path=ReadResPath();m.Args="s:{title}";break;
                case 5:m.Res=true;m.Event=Fire.Position;ResQuick.Build(6,1,1,"",out m.Path,out m.Args);break;
                case 6:m.Event=Fire.Point;m.PointMs=30000;m.Path="/show/{deck}/cue";m.Args="i:1";break;
                case 7:m.Event=Fire.Manual;m.Path="/show/{deck}/go";m.Args="i:1";break;
            }
            OscOptions.CheckSend(m,txIndex,OscContext.Example());
            oscDraft.Send[txIndex]=m;LoadRule(0);OscLocks();
        }
        void Learn(TextBox box){
            string addr=wireHistory.LastAddress;
            if(addr==""){Notice("先启动接收，操作对端后停下 OSC，再取最近地址。");return;}
            if(box==resPath)LoadResPath(addr);else box.Text=addr;
            if(box==rPath&&rSource.SelectedIndex==0)rSource.SelectedIndex=2;
            Notice("已填入上次收到的 OSC 地址，请核对参数类型。");
        }
    }
}

