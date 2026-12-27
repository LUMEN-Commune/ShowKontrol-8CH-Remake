using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Globalization;

namespace DeckTime {
    sealed partial class ConsoleView {
        volatile OscSession osc;
        readonly OscTrail wireHistory=new OscTrail();
        Border oscLed,oscLight;
        OscOptions oscDraft=new OscOptions();
        readonly Button[] oscNav=new Button[4];
        readonly Canvas[] oscBodies=new Canvas[4];
        Canvas endpoints,sendEditor,recvEditor,resEditor;
        TextBlock oscState,oscStats,oscLast,oscPreview,resPreview,oscStatusLine,inTip,oscWhen;
        TextBox oscHost,oscPort,oscAllow,oscListen,resHost,resPort,resPath,resValue;
        TextBox tMatch,tPoint,rPath,rGuard,oscHistory,resLayer,resClip;
        ComboBox oscLocal,tDest,tEvent,tScope,tFilterMode,rAction,rSource,tPreset,resKind,resRoute;
        TextBlock tMatchHint;
        ResRuleFields txTarget,rxTarget;
        TextBlock resAddressLabel,resLayerRange,resClipRange;
        Button oscStart,sendAdd,sendRemove,recvAdd,recvRemove,fireManual,oscTest,resTest,sendApply,recvApply,resLearn,rxLearn;
        CheckBox txEnable,rxEnable,resEnable,resName,resMultiple,resThru,resFit,remoteLive,tEnabled,tRepeat,rEnabled;
        readonly StackPanel[] ruleLists=new StackPanel[2];
        readonly ScrollViewer[] scrollRules=new ScrollViewer[2];
        int oscTab=-1,txIndex=-1,rxIndex=-1,wireRev=-1;
        bool oscFill;
        readonly string[] fireNames={"歌名就绪或变化","装载曲目","播放或继续","暂停或停止","进入 On Air","离开 On Air","每一拍","每小节第一拍","曲内时间点","切换选台","信号超时","手动 / OSC 触发","连续位置 · 20 Hz","装歌后首次播放"};
        readonly string[] actionNames={"选择监看碟机","回复当前信息","设置当前歌名","转发到 RES","转发到通用目标","演示 · 播放","演示 · 暂停","演示 · 换歌","紧急停发","执行手动规则"};
        static readonly string[] scopeNames={"选中一路","全部八路","通道 01","通道 02","通道 03","通道 04","通道 05","通道 06","通道 07","通道 08"};
        static readonly string[] filterNames={"兼容前缀","完整歌名","包含歌名","曲目 ID"};
        static readonly string[] rxNames={"地址的 {deck}","第一个参数","当前所选","固定 01","固定 02","固定 03","固定 04","固定 05","固定 06","固定 07","固定 08"};
        void OscPage() {
            var p=pages[7];
            Ui.T(p,"OSC / RES",1,7,167,26,Ui.White,true);
            string[] titles={"发送规则","接收映射","RES 转发","消息监视"};
            for(int i=0;i<4;i++){
                int ix=i;
                oscNav[i]=Ui.B(p,titles[i],177+i*121,5,112,40,delegate{OscNav(ix);},"dark");
                oscBodies[i]=Ui.Pane(p,0,166,1304,496);
            }
            oscLight=Ui.Dot(p,690,22,8,Ui.Dim);oscState=Ui.T(p,"未开启",709,14,178,14,Ui.Grey,true);
            oscTest=Ui.B(p,"本机自检",979,5,135,40,CheckOsc,"dark");
            oscStart=Ui.B(p,"开启 OSC",1127,5,177,40,ToggleOsc,"action");
            endpoints=Ui.Pane(p,0,62,1304,92);
            var b=endpoints;Ui.Box(b,0,0,1304,92,Ui.Panel,Ui.Line,10);
            txEnable=Ui.Switch(b,"通用发送",16,37,115,true);Ui.Chip(b,"目标 IPv4",150,10);
            oscHost=Ui.Entry(b,"127.0.0.1",150,35,166,36,15);Ui.Chip(b,"端口",327,10);oscPort=Ui.Entry(b,"9000",327,35,78,36,5);
            Ui.Sep(b,427,17,58);
            rxEnable=Ui.Switch(b,"接收",446,37,95,true);
            Ui.Chip(b,"监听本机地址",544,10);oscLocal=Ui.Combo(b,new[]{"127.0.0.1"},544,35,213);
            Ui.Chip(b,"端口",769,10);oscListen=Ui.Entry(b,"9001",769,35,75,36,5);
            Ui.Chip(b,"允许来源 IPv4",857,10);oscAllow=Ui.Entry(b,"127.0.0.1",857,35,163,36,15);
            Ui.Sep(b,1042,17,58);remoteLive=Ui.Switch(b,"允许远程切台与停发",1060,37,232);
            remoteLive.ToolTip="默认只允许预览选台。打开后，外部控制器可以切换正在输出的单路时码、选中一路的 OSC 和 RES，或紧急停发。";
            txEnable.Click+=delegate{OscLocks();};rxEnable.Click+=delegate{OscLocks();};
            SendPage();ReceivePage();ResPage();WirePage();
        }
        void RulePanel(int ix){
            var p=oscBodies[ix];
            Ui.Box(p,0,0,438,496,Ui.Panel,Ui.Line,11);
            Ui.T(p,ix==0?"发出事件":"入站地址",17,16,200,16,Ui.White,true);
            var add=Ui.B(p,"＋ 新增",231,10,97,35,delegate{AddRule(ix);},"on");
            var remove=Ui.B(p,"移除",338,10,83,35,delegate{RemoveRule(ix);},"dark");
            if(ix==0){sendAdd=add;sendRemove=remove;}else{recvAdd=add;recvRemove=remove;}
            ruleLists[ix]=new StackPanel();
            scrollRules[ix]=Ui.Place(p,new ScrollViewer{Content=ruleLists[ix],VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},12,56,414,384);
            Ui.Bar(p,15,449,405);
            Ui.T(p,ix==0?"规则独立于时码。开启前请核对每个目标。":"按从上到下的顺序，执行第一个匹配项。",18,462,406,13,Ui.Grey);
            Ui.Box(p,452,0,852,496,Ui.Panel,Ui.Line,11);
        }
        void SendPage(){
            RulePanel(0);var p=oscBodies[0];var e=sendEditor=Ui.Pane(p,452,0,852,433);
            tEnabled=Ui.Switch(e,"启用此规则",22,14,162,true);
            Ui.T(e,"套用预设",412,19,90,13,Ui.Grey);
            tPreset=Ui.Combo(e,new[]{"选择预设填入当前行","通用 · 中文歌名","RES · 触发素材","RES · 触发整列","RES · 文字图层","RES · 跟随位置","通用 · 指定时间点","通用 · 手动触发"},510,10,320,37);
            tPreset.SelectionChanged+=delegate{if(!oscFill&&tPreset.SelectedIndex>0)Guard(delegate{PresetRule(tPreset.SelectedIndex);});};
            Ui.Chip(e,"事件",22,64);Ui.Chip(e,"碟机范围",311,64);Ui.Chip(e,"发送到",546,64);
            tEvent=Ui.Combo(e,fireNames,22,88,273,38);
            tScope=Ui.Combo(e,scopeNames,311,88,218,38);tDest=Ui.Combo(e,new[]{"通用 OSC 目标","Resolume · RES 目标"},546,88,284,38);
            tMatchHint=Ui.T(e,"",22,142,434,13,Ui.Grey,true);
            tFilterMode=Ui.Combo(e,filterNames,22,166,136);
            tMatch=Ui.Entry(e,"",169,166,287,36,384,false);
            tFilterMode.SelectionChanged+=delegate{FilterHint();};
            FilterHint();
            Ui.Chip(e,"曲内 分:秒.毫秒",475,142);tPoint=Ui.Entry(e,"00:30.000",475,166,148,36,13);
            tRepeat=Ui.Switch(e,"回跳后可再触发",644,169,185);
            txTarget=new ResRuleFields(e,216,false);
            tDest.SelectionChanged+=delegate{if(!oscFill)txTarget.Destination(tDest.SelectedIndex==1,true);};
            oscPreview=Ui.T(e,"",23,361,802,14,Ui.Green);
            oscWhen=Ui.T(e,"",23,391,802,13,Ui.Grey);
            tEvent.SelectionChanged+=delegate{PointControls();};
            sendApply=Ui.B(p,"应用规则",1159,436,122,40,delegate{Guard(delegate{CommitTx(true);Notice("发送规则已应用，保存配置可供下次载入。");});},"on");
            fireManual=Ui.B(p,"试发本条",1015,436,127,40,TestSend,"dark");
            Ui.B(p,"参数说明",474,436,121,40,Tokens,"dark");
            Ui.B(p,"用选中歌名",607,436,147,40,delegate{
                if(osc!=null||txIndex<0)return;var r=show.Raw(show.Selected,Clock.Now);
                if(!String.IsNullOrEmpty(r.Title)){tFilterMode.SelectedIndex=(int)SongFilter.Exact;tMatch.Text=r.Title;}
                else Notice("所选曲目暂时没有标题。");
            },"dark");
        }
        void FilterHint(){
            var mode=(SongFilter)tFilterMode.SelectedIndex;
            tMatchHint.Text="匹配歌曲    留空全部    "+(mode==SongFilter.Exact?"区分大小写，# 和 ~ 按原文匹配":
                mode==SongFilter.Contains?"忽略大小写，# 和 ~ 按原文匹配":
                mode==SongFilter.TrackId?"只填正整数，例如 101":"~ 包含，# 编号，歌名忽略大小写");
        }
        void ReceivePage(){
            RulePanel(1);var p=oscBodies[1];var e=recvEditor=Ui.Pane(p,452,0,852,433);
            rEnabled=Ui.Switch(e,"启用此映射",22,14,185,true);
            rxLearn=Ui.B(e,"取最近收到的地址",624,11,205,36,delegate{Learn(rPath);},"dark");
            Ui.Chip(e,"匹配地址    {deck} 匹配一个 1–8 的通道号",22,63);
            rPath=Ui.Entry(e,"",22,87,581,36,512);
            Ui.Chip(e,"首参数条件    + 为按下",620,63);rGuard=Ui.Entry(e,"",620,87,210,36,128,false);
            Ui.Chip(e,"执行动作",22,140);rAction=Ui.Combo(e,actionNames,22,164,378,37);
            Ui.Chip(e,"取哪个通道",421,140);rSource=Ui.Combo(e,rxNames,421,164,409,37);
            rxTarget=new ResRuleFields(e,215,true);
            inTip=Ui.Info(e,"",22,362,802,64,13,Ui.Grey,22);
            rAction.SelectionChanged+=delegate{if(!oscFill)ReceiveControls();};
            Ui.B(p,"参数说明",474,436,121,40,Tokens,"dark");
            recvApply=Ui.B(p,"应用映射",1141,436,141,40,delegate{Guard(delegate{CommitRx(true);Notice("接收映射已应用。");});},"on");
        }
        void ResPage(){
            var p=oscBodies[2];var e=resEditor=Ui.Pane(p,0,0,1304,421);
            Ui.Box(e,0,0,816,421,Ui.Panel,Ui.Line,11);
            Ui.T(e,"Resolume Arena",23,13,299,20,Ui.White,true);
            resEnable=Ui.Switch(e,"启用 RES 目标",605,13,192);
            Ui.Chip(e,"Resolume 所在电脑的 IP",24,54);Ui.Chip(e,"OSC 输入端口",353,54);
            resHost=Ui.Entry(e,"127.0.0.1",24,77,311,36,15);
            resPort=Ui.Entry(e,"7000",353,77,151,36,5);
            Ui.T(e,"同机默认 127.0.0.1 / 7000",523,84,277,14,Ui.Grey);
            resName=Ui.Switch(e,"自动转发歌名",24,122,195,true);
            resMultiple=Ui.Switch(e,"八路分别送字幕",242,122,211);
            resThru=Ui.Switch(e,"透传收到的 /composition/ 消息",465,122,334);
            Ui.Chip(e,"字幕类型",24,160);Ui.Chip(e,"图层号",251,160);Ui.Chip(e,"素材号",353,160);Ui.Chip(e,"八路分配",455,160);
            resKind=Ui.Combo(e,new[]{"Text Block 特效","Text Block 文字源","自定义地址"},24,183,212);
            resLayer=Ui.Entry(e,"1",251,183,87,36,10);
            resClip=Ui.Entry(e,"1",353,183,87,36,10);
            resLayerRange=Ui.T(e,"1 – 8",251,189,87,15,Ui.Green,true,true,TextAlignment.Center);
            resClipRange=Ui.T(e,"1 – 8",353,189,87,15,Ui.Green,true,true,TextAlignment.Center);
            resRoute=Ui.Combo(e,new[]{"按图层号","按素材号"},455,183,174);
            resLearn=Ui.B(e,"用入站地址",643,183,148,36,delegate{Learn(resPath);},"dark");
            resAddressLabel=Ui.T(e,"自动生成的文字地址",24,231,752,13,Ui.Grey,true);
            resPath=Ui.Entry(e,OscOptions.TextPath,24,254,767,36,512);resPath.FontSize=14;
            Ui.Chip(e,"发送字符串",24,301);
            resValue=Ui.Entry(e,"s:{title}",24,324,488,36,1024,false);
            resFit=Ui.Switch(e,"文字特效自动适宽",536,327,254);
            resFit.ToolTip="对 Text Block 特效的单条字幕先发送缩放值，再发送完整文字。文字源和原样透传保持不变。";
            resPreview=Ui.T(e,"",25,377,761,14,Ui.Green);
            Ui.Box(e,832,0,472,421,Ui.Panel,Ui.Line,11);
            Ui.T(e,"设置 Resolume",855,20,408,18,Ui.White,true);
            Ui.Info(e,"1    在 Preferences → OSC 打开 OSC Input，核对接收端口。\n\n"+
                "2    选 Text Block 特效，填图层号和素材号。若使用文字源或其他效果，请对照 Shortcuts → Edit OSC 选择对应类型或自定义地址。\n\n"+
                "3    自动适宽按 1280 像素画宽、128 像素微软雅黑粗体估算。短标题恢复 100%，长标题等比缩小。\n\n"+
                "4    八路可按图层或素材分配。自定义地址用 {deck} 占位。单路只发送选中碟机的歌名。\n\n"+
                "5    在发送规则或接收映射中选择 RES 目标，再从「RES 动作」中选择操作并填写编号。",855,63,421,344,14,Ui.Grey,23);
            Ui.B(p,"在发送规则中新建素材触发",0,442,273,42,delegate{if(osc!=null)return;OscNav(0);if(oscTab==0){int n=oscDraft.Send.Length;AddRule(0);if(oscDraft.Send.Length>n)PresetRule(2);}},"on");
            Ui.T(p,"注意避免把 RES 输出全部送回本程序，形成消息循环。",294,452,785,13,Ui.Yellow);
            resTest=Ui.B(p,"试发当前歌名",1102,441,202,42,TestRes,"on");
            resMultiple.Click+=delegate{if(!oscFill)RefreshResPath();};
            resKind.SelectionChanged+=delegate{if(!oscFill)RefreshResPath();};
            resRoute.SelectionChanged+=delegate{if(!oscFill)RefreshResPath();};
            resLayer.TextChanged+=delegate{if(!oscFill)RefreshResPath();};
            resClip.TextChanged+=delegate{if(!oscFill)RefreshResPath();};
            RefreshResPath();
        }
        void WirePage(){
            var p=oscBodies[3];
            Ui.Box(p,0,0,1304,496,Ui.Panel,Ui.Line,11);
            oscStats=Ui.T(p,"",21,18,977,16,Ui.Green,true);
            Ui.B(p,"清空显示",1166,10,117,37,delegate{wireHistory.Clear();},"dark");
            oscHistory=Ui.Entry(p,"",20,60,1264,333,65536,false);
            oscHistory.IsReadOnly=true;oscHistory.TextWrapping=TextWrapping.NoWrap;
            oscHistory.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;oscHistory.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
            oscHistory.VerticalContentAlignment=VerticalAlignment.Top;oscHistory.Padding=new Thickness(9,8,9,8);
            oscLast=Ui.T(p,"",22,406,1229,14,Ui.Grey);
            oscStatusLine=Ui.T(p,"仅保留最近 120 条内存记录，不写入运行日志。",22,451,913,14,Ui.Grey);
            Ui.B(p,"手动触发所选通道",1051,441,233,40,delegate{
                if(osc==null){Notice("请先开启 OSC 并配置手动触发规则。");return;}
                osc.Manual(show.Selected);
            },"on");
        }
        void Tokens(){
            MessageBox.Show(this,"地址示例    /show/deck/{deck}/title\n参数示例    s:{title} | i:{deck} | f:{bpm}\n数字用 i: 或 f:，字符串用 s:，布尔值 T / F。留空表示没有参数。\n\n"+
                "{deck}  通道 1–8       {unit}  显示机位 A1、B2 等\n{bank}  组别       {player}  播放机号       {id}  曲目编号\n{source}  介质来源机号       {slot}  介质槽\n{title}  中文歌名       {tc}  带起码的时码       {event}  事件名\n{ms}  曲内毫秒       {s}  曲内秒       {length}  曲长毫秒\n{bpm}  实际速度       {speed}  倍率       {pos}  归一化位置\n{beat}  总拍号       {bar}  小节内拍位       {air}  在播标志\n{playing}  播放       {master}  同步主机\n\n地址请用 ASCII，不把歌名放入地址。中文通过 UTF-8 字符串传递。转发时 * 表示原参数，{0} 表示第一个收到的参数。","OSC 参数速查");
        }
    }
}

