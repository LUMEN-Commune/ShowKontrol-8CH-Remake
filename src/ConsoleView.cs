using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using System.IO;
using System.Reflection;
using System.Windows.Markup;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace DeckTime {
    // Fixed design grid rendered by WPF in device-independent units.
    sealed partial class ConsoleView:Window {
        const double DesignWidth=1360,DesignHeight=848;
        readonly Canvas root=new Canvas{Width=DesignWidth,Height=DesignHeight,Background=Ui.C(Ui.BG)};
        readonly Show show=new Show();
        readonly Canvas[] pages=new Canvas[10];
        readonly Button[] tabs=new Button[10];
        readonly Border[] lines=new Border[10];
        readonly DeckTile[] tiles=new DeckTile[8];
        readonly RouteForm[] routes=new RouteForm[9];
        readonly TrimForm[] trims=new TrimForm[8];
        readonly Queue<string> journal=new Queue<string>();
        readonly object messages=new object();
        readonly DispatcherTimer display=new DispatcherTimer(DispatcherPriority.Background);
        int page;
        Rate rate=new Rate(1);
        Inventory inventory;
        NetworkInput input;volatile Sender output;Rehearsal demo;
        bool all,updating,closing,proof,busy;
        bool LogDirty=true;
        TextBlock statusText,heroName,heroTC,heroFr,heroLabel,heroPlaying,heroSpeed,heroBpm,heroTime,heroType,heroInfo,heroSelected;
        TextBlock onlineCount,sendStatus,footerSource,liveNote,tip,sourceSummary;
        TextBlock counters,diagnosis,journalText,rateLabel,sourceNow,metadataInfo,inventoryInfo,outputSummary,mapInfo;
        Border statusLight,heroRail,sendLight,tagBox;
        Canvas simulator,liveStrip,outputControls,calibration;
        Button single,allBtn,start,load,reset,runLink,playAll,playOne,drop,backTen,advanceTen;
        Button openLibrary,clearMap,applyMap,openMap;
        CheckBox art,ltc,mtc,locate,timeOut;
        Canvas timePanel;
        Button timePage;
        TextBox timeA,timeB;
        ComboBox split,framerate,txCard,simPitch;
        readonly double[] demoSpeeds={0.90,0.96,1.0,1.04,1.10};
        TextBox gain,netTrim,soundTrim,midiTrim;
        BankForm bankA,bankB;
        string toast="";
        double toastUntil=Clock.Never;
        readonly string[] pagesText={"监看","接入","时码","起码网格","协议","诊断","歌曲","OSC / RES","波形打点","触发库"};
        [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
        public ConsoleView(bool screenshot) {
            proof=screenshot;
            Title="DeckTime 8   ·   DJ 时间码工作台";
            FontFamily=new FontFamily(Ui.Regular);Background=Ui.C(Ui.BG);Foreground=Ui.C(Ui.Text);
            using(Stream r=Assembly.GetExecutingAssembly().GetManifestResourceStream("Theme.xaml"))
                Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(r));
            WindowStartupLocation=WindowStartupLocation.CenterScreen;
            double factor=Math.Min(1,Math.Min((SystemParameters.WorkArea.Width-32)/(DesignWidth+16),(SystemParameters.WorkArea.Height-24)/(DesignHeight+40)));
            Width=(DesignWidth+16)*factor;Height=(DesignHeight+40)*factor;
            MinWidth=Math.Min(960,Width);MinHeight=Math.Min(610,Height);
            TextOptions.SetTextRenderingMode(root,TextRenderingMode.ClearType);
            TextOptions.SetTextFormattingMode(root,TextFormattingMode.Ideal);
            Content=new Viewbox{Child=root,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.Both};
            SourceInitialized+=delegate{try{int dark=1;DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,20,ref dark,4);}catch(DllNotFoundException){}};
            Icon=Logo(64);
            updating=true;inventory=new Inventory(proof);
            Header();Dashboard();Inputs();Outputs();Calibration();MonitorPage();Diagnostics();SongsPage();OscPage();WavePage();BookPage();Footer();Apply(new Setup());updating=false;
            if(!proof)BootBook();
            Navigate(0);RefreshLocks();
            PreviewKeyDown+=Key;
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
                StopPreview();
                if(output!=null||osc!=null||arming){
                    exitPending=true;StopOutputs();CancelWaveRead();
                    if(output!=null||osc!=null||arming||loadingWave||busy){
                        e.Cancel=true;return;
                    }
                    exitPending=false;RefreshLocks();
                }
                if(!proof&&!AllowBookExit()){e.Cancel=true;return;}
                closing=true;display.Stop();EndInputs();
            };
            if(!proof){
                demo=new Rehearsal(show,true);
                Log("已开启八路离线演示。网络监听和所有输出均为关闭。");
                if(inventory.Warning!="")Log(inventory.Warning);
                Log("可选声卡通道 "+inventory.Channels.Count+"   ·   MIDI 端口 "+inventory.Midi.Count+"   ·   IPv4 网卡 "+inventory.Cards.Count);
                display.Interval=TimeSpan.FromMilliseconds(30);display.Tick+=delegate{Refresh(Clock.Now);};display.Start();
                Refresh(Clock.Now);
            }
        }
        public static BitmapSource Logo(int size) {
            var c=new Canvas{Width=size,Height=size};Ui.Mark(c,0,0,size);
            c.Measure(new Size(size,size));c.Arrange(new Rect(0,0,size,size));c.UpdateLayout();
            var b=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);b.Render(c);b.Freeze();return b;
        }
        void Header(){
            Ui.Box(root,0,0,1360,71,"#0E1621",Ui.Clear,0);
            Ui.Mark(root,28,16,38);
            var title=Ui.T(root,"DECKTIME",80,17,137,25,Ui.White,true);
            title.FontFamily=new FontFamily("Bahnschrift");title.FontWeight=FontWeights.Bold;
            Ui.T(root,"8",209,16,34,26,Ui.Green,true,true);
            Ui.Sep(root,237,21,28);
            for(int i=0;i<pages.Length;i++) {
                int k=i;int col=Array.IndexOf(new[]{0,6,8,9,7,1,2,3,4,5},i);double[] widths={56,56,86,71,103,57,57,85,56,55};double x=239;for(int j=0;j<col;j++)x+=widths[j];
                tabs[i]=Ui.B(root,pagesText[i],x,11,widths[col]-2,48,delegate{Navigate(k);},"flat");tabs[i].FontSize=14.5;
                lines[i]=Ui.Box(root,x+widths[col]/2-23,67,44,3,Ui.Green,Ui.Clear,1.5);
                pages[i]=Ui.Pane(root,28,91,1304,662);
            }
            oscLed=Ui.Dot(root,601,32,6,Ui.Dim);oscLed.IsHitTestVisible=false;
            Ui.B(root,"?",918,19,31,32,Help,"dark").ToolTip="快速接线说明   F1";
            statusLight=Ui.Dot(root,971,31,8,Ui.Yellow);
            statusText=Ui.T(root,"离线演示",988,24,118,14,Ui.Yellow,true);
            load=Ui.B(root,"载入配置",1112,16,102,38,OpenConfig,"dark");
            Ui.B(root,"保存配置",1224,16,108,38,SaveConfig);
            Ui.Bar(root,0,70,1360);
        }
        void Dashboard() {
            var c=pages[0];
            Ui.Box(c,0,0,1304,156,"#111D2A","#263849",12);
            heroRail=Ui.Box(c,1,23,4,110,Ui.Green,Ui.Clear,2);
            heroSelected=Ui.T(c,"A1",25,38,90,45,Ui.Green,true,true);
            Ui.T(c,"选中通道",27,98,100,13,Ui.Grey);
            Ui.Sep(c,129,30,96);
            heroName=Ui.T(c,"CDJ-3000",164,15,432,18,Ui.White,true);
            heroName.IsHitTestVisible=true;
            heroTC=Ui.T(c,"00:01:12:",158,46,363,68,Ui.White,true,true);
            heroFr=Ui.T(c,"10",496,46,104,68,Ui.Green,true,true);
            heroTime=Ui.T(c,"",164,124,415,14,Ui.Grey,false,true);
            Ui.Sep(c,619,27,102);
            heroBpm=Ui.T(c,"128.0",654,44,155,40,Ui.White,true,true);
            Ui.T(c,"当前速度  /  BPM",656,21,214,13,Ui.Grey);
            heroSpeed=Ui.T(c,"+0.00 %",656,107,154,15,Ui.Green,true,true);
            Ui.Sep(c,842,27,102);
            Ui.T(c,"位置来源",873,21,150,13,Ui.Grey);
            heroType=Ui.T(c,"绝对位置",872,53,193,22,Ui.White,true);
            heroPlaying=Ui.T(c,"播放",874,104,178,14,Ui.Green,true);
            Ui.Sep(c,1058,27,102);
            Ui.T(c,"输出格式",1086,21,174,13,Ui.Grey);
            rateLabel=Ui.T(c,"25 fps",1084,50,200,27,Ui.White,true,true);
            heroInfo=Ui.T(c,"",1086,104,201,14,Ui.Grey);
            Ui.T(c,"碟机监看",0,173,131,19,Ui.White,true);
            onlineCount=Ui.T(c,"",115,178,206,14,Ui.Grey,false,true);
            heroLabel=Ui.T(c,"",331,176,960,14,Ui.Grey,false,false,TextAlignment.Right);
            for(int i=0;i<8;i++){int n=i;tiles[i]=new DeckTile(c,i,delegate{Select(n);});}
            simulator=Ui.Pane(c,0,596+13,1304,53);
            var sim=simulator;
            Ui.Box(sim,0,0,1304,53,Ui.Darker,Ui.Line,9);
            Ui.T(sim,"演示控制",16,15,75,14,Ui.Yellow,true);
            playAll=Ui.B(sim,"全部暂停",105,9,105,35,delegate{if(demo!=null)demo.ToggleAll();});
            playOne=Ui.B(sim,"单路暂停",220,9,103,35,delegate{if(demo!=null)demo.Toggle(show.Selected);});
            backTen=Ui.B(sim,"− 10 s",333,9,80,35,delegate{if(demo!=null)demo.Jump(show.Selected,-10);},"dark");
            advanceTen=Ui.B(sim,"+ 10 s",423,9,80,35,delegate{if(demo!=null)demo.Jump(show.Selected,10);},"dark");
            drop=Ui.B(sim,"模拟断线",513,9,106,35,delegate{if(demo!=null)demo.Drop(show.Selected);},"dark");
            Ui.T(sim,"当前变速",645,16,72,14,Ui.Grey);
            simPitch=Ui.Combo(sim,new[]{"−10 %","−4 %","0 %","+4 %","+10 %"},726,9,110,35);
            simPitch.SelectedIndex=2;
            simPitch.SelectionChanged+=delegate{
                if(!updating&&demo!=null&&simPitch.SelectedIndex>=0)demo.Speed(show.Selected,demoSpeeds[simPitch.SelectedIndex]);
            };
            Ui.B(sim,"模拟换歌",852,9,115,35,delegate{if(demo!=null)demo.SwitchSong(show.Selected);},"dark");
            Ui.B(sim,"OSC / RES",978,9,131,35,delegate{Navigate(7);},"on");
            Ui.B(sim,"接入现场   →",1133,9,154,35,delegate{Navigate(1);},"on");
            liveStrip=Ui.Pane(c,0,609,1304,53);
            Ui.Box(liveStrip,0,0,1304,53,Ui.Darker,Ui.Line,9);
            liveNote=Ui.T(liveStrip,"",20,16,1080,14,Ui.Grey);
            Ui.B(liveStrip,"查看接入状态",1128,9,156,35,delegate{Navigate(1);},"on");
        }
        void Footer(){
            Ui.Box(root,0,771,1360,77,"#101A26",Ui.Clear,0);Ui.Bar(root,0,771,1360);
            Ui.T(root,"送出",28,798,55,14,Ui.Grey,true);
            single=Ui.B(root,"选中一路",83,788,120,42,delegate{ChangeMode(false);});
            allBtn=Ui.B(root,"全部八路",210,788,120,42,delegate{ChangeMode(true);});
            Ui.Sep(root,358,793,31);
            art=Ui.Switch(root,"Art-Net",379,794,106,true);ltc=Ui.Switch(root,"LTC",488,794,82);mtc=Ui.Switch(root,"MTC",578,794,85);
            timeOut=Ui.Switch(root,"TCNet",674,794,104);
            timeOut.ToolTip="发送 TCNet 3.x 的公开时间包。请在输出路由页配置目标。";
            timeOut.Click+=delegate{RefreshLocks();if(timeOut.IsChecked==true){Navigate(2);ShowTime(true);}};
            foreach(var sw in new[]{art,ltc,mtc})sw.Click+=delegate{RefreshLocks();};
            Ui.Sep(root,790,793,31);
            sendLight=Ui.Dot(root,810,803,9,Ui.Dim);
            sendStatus=Ui.T(root,"未送出",830,785,288,15,Ui.White,true);
            footerSource=Ui.T(root,"",830,809,288,13,Ui.Grey);
            start=Ui.B(root,"开启输出",1123,785,209,48,ArmOrStop,"action");start.FontSize=17;
            tagBox=Ui.Box(root,254,711,852,48,"#243448","#476980",10);tagBox.IsHitTestVisible=false;
            tip=Ui.T(root,"",264,723,832,15,Ui.White,true,false,TextAlignment.Center);
            tagBox.Visibility=tip.Visibility=Visibility.Collapsed;
        }
        void Inputs() {
            var p=pages[1];Ui.PageTop(p,"信号接入","两组输入同时运行。组内机号从 1 开始，两组之间允许相同机号。");
            Ui.T(p,"分组方式",887,24,90,14,Ui.Grey);
            split=Ui.Combo(p,new[]{"4 + 4   ·   混合机型","5 + 3   ·   A 组仅 3000","6 + 2   ·   A 组仅 3000"},978,15,326,39);
            split.SelectionChanged+=delegate{if(!updating&&input==null){if(demo!=null)ReturnDemo(false);else RefreshLocks();}};
            bankA=new BankForm(p,true);bankB=new BankForm(p,false);
            Ui.Box(p,0,505,1304,157,Ui.Panel,Ui.Line,10);
            Ui.T(p,"现场连接",23,521,151,17,Ui.White,true);
            sourceNow=Ui.T(p,"",159,524,663,14,Ui.Green);
            sourceSummary=Ui.Info(p,"",23,557,893,95,14,Ui.Grey,23);
            reset=Ui.B(p,"离线演示",940,601,146,42,delegate{ReturnDemo(true);});
            runLink=Ui.B(p,"连接所选网卡",1103,601,179,42,Connect,"action");
            Ui.B(p,"刷新设备",1104,529,178,37,Rescan,"dark");
        }
        void Outputs(){
            var p=pages[2];
            Ui.PageTop(p,"输出路由","底栏选择送出模式和协议。单路跟随选中碟机，八路按下表各自发码。仅播放并锁定位置的通道发码。");
            outputControls=Ui.Pane(p,0,0,1304,662);
            var c=outputControls;
            timePage=Ui.B(c,"TCNet 目标",893,9,132,38,delegate{ShowTime(timePanel.Visibility!=Visibility.Visible);},"dark");
            Ui.B(c,"刷新设备",1037,9,114,38,Rescan);
            Ui.B(c,"按顺序分配",1163,9,141,38,AutoAssign,"on");
            Ui.Box(c,0,79,1304,60,Ui.Panel,Ui.Line,8);
            Ui.T(c,"帧率",16,98,52,14,Ui.Grey);
            framerate=Ui.Combo(c,Rate.Names,67,91,133);
            framerate.SelectionChanged+=delegate{if(!updating && framerate.SelectedIndex>=0)ChangeRate();};
            Ui.T(c,"网络出口",226,98,87,14,Ui.Grey);
            txCard=Ui.Combo(c,new string[0],310,91,357);
            Ui.T(c,"LTC 电平  dBFS",694,98,134,14,Ui.Grey);
            gain=Ui.Entry(c,"-18",823,91,75,36,3);
            locate=Ui.Switch(c,"MTC 启播和跳转时发 Full Frame",927,94,365,true);
            Ui.Chip(c,"输出",17,152);Ui.Chip(c,"输入",82,152);Ui.Chip(c,"Art-Net 目标 IP",191,152);
            Ui.Chip(c,"流 ID",395,152);Ui.Chip(c,"LTC   /   WASAPI 音频设备与声道",489,152);Ui.Chip(c,"MTC   /   MIDI 输出端口",915,152);
            for(int i=0;i<9;i++)routes[i]=new RouteForm(c,i);
            Ui.B(c,"沿用第 1 路 IP",0,591,157,36,CopyHost,"dark");
            Ui.T(c,"协议微调  ms",183,599,130,14,Ui.Grey);
            Ui.T(c,"Art-Net",311,600,66,14,Ui.Text);netTrim=Ui.Entry(c,"0",378,591,88,36,5);
            Ui.T(c,"LTC",493,600,47,14,Ui.Text);soundTrim=Ui.Entry(c,"0",534,591,88,36,5);
            Ui.T(c,"MTC",650,600,50,14,Ui.Text);midiTrim=Ui.Entry(c,"0",697,591,88,36,5);
            Ui.KeepInt(gain,-42,-6);
            foreach(var trim in new[]{netTrim,soundTrim,midiTrim})Ui.KeepInt(trim,-2000,2000);
            inventoryInfo=Ui.T(c,"",803,599,496,14,Ui.Grey,false,false,TextAlignment.Right);
            outputSummary=Ui.T(c,"",0,639,1298,13,Ui.Yellow);
            timePanel=Ui.Pane(c,0,145,1304,517);
            var t=timePanel;
            Ui.Box(t,0,0,1304,517,Ui.BG,Ui.Clear,0);
            Ui.Box(t,0,12,1304,505,Ui.Panel,Ui.Line,10);
            Ui.T(t,"TCNet 3.x    /    Time Packet",26,39,606,23,Ui.White,true);
            Ui.Tag(t,"单向发送",415,43,92,Ui.Green,"#123936");
            Ui.Info(t,"只发送公开的 254 时间包，每 20 毫秒一组。接收端须支持直接监听 UDP 60001。不会请求受限数据，也不提供设备发现、时钟同步或厂商认证。",26,89,1216,58,14,Ui.Grey);
            Ui.T(t,"第 1 组     ·     DT8-01     /     节点 8101",26,162,558,16,Ui.Text,true);
            Ui.T(t,"第 2 组     ·     DT8-02     /     节点 8102",678,162,558,16,Ui.Text,true);
            timeA=Ui.Entry(t,"127.0.0.1",26,208,550,42,15);
            timeB=Ui.Entry(t,"127.0.0.1",678,208,550,42,15);
            Lists.KeepAddress(timeA);Lists.KeepAddress(timeB);
            Ui.Info(t,"单路时，选中碟机送至 L1。\n八路时，通道 01–04 分别送至 L1–L4。",26,268,554,65);
            Ui.Info(t,"仅八路模式启用。\n通道 05–08 分别送至 L1–L4。",678,268,546,65);
            Ui.Bar(t,26,348,1250);
            Ui.Info(t,"同一目标 IP 需要接收端按节点 ID 区分两组。不能区分时，分别给两台接收机发送。时间包中的毫秒值代表曲内位置，SMPTE 字段包含通道起码与微调。\n为避免环路，使用 TCNet 作为输入时不启用此项。",26,370,1228,79,14,Ui.Yellow);
            Ui.B(t,"返回输出矩阵",1081,452,196,42,delegate{ShowTime(false);},"on");
            ShowTime(false);
        }
        void ShowTime(bool value){
            timePanel.Visibility=value?Visibility.Visible:Visibility.Collapsed;
            timePage.Content=value?"输出矩阵":"TCNet 目标";Ui.ColorButton(timePage,value?"on":"dark");
            timeB.IsEnabled=all;
        }
        void Calibration(){
            var p=pages[3];Ui.PageTop(p,"起码与网格","每路输出时间 = 曲内位置 + 起码 + 微调。正值提前，负值延后。起码按当前输出帧率解释。");
            calibration=Ui.Pane(p,0,0,1304,662);
            Ui.Box(calibration,0,82,778,49,Ui.Sub,Ui.Line,7);
            Ui.Chip(calibration,"通道",16,96);Ui.Chip(calibration,"来源 / 槽 / 曲目 ID",80,96);
            Ui.Chip(calibration,"起码  HH:MM:SS:FF",239,96);Ui.Chip(calibration,"微调 ms",400,96);
            Ui.Chip(calibration,"通道备注",514,96);Ui.Chip(calibration,"2000",690,96);
            for(int i=0;i<8;i++){int n=i;trims[i]=new TrimForm(calibration,n,delegate{ImportGrid(n);});}
            Ui.B(calibration,"起码全部归零",0,596,168,43,delegate{Preset(false);},"dark");
            Ui.B(calibration,"按通道分小时",180,596,168,43,delegate{Preset(true);});
            applyMap=Ui.B(calibration,"应用起码",600,596,178,43,delegate{Guard(delegate{CommitBase();Notice("八路起码已应用。");});},"action");
            Ui.Box(calibration,808,82,496,580,Ui.Panel,Ui.Line,10);
            Ui.T(calibration,"按曲目匹配起码",832,105,384,18,Ui.White,true);
            Ui.Info(calibration,"导入 UTF-8 CSV 后，按组别、曲目来源机号、设备槽和曲目 ID 匹配。命中的曲目使用表中起码和微调。",832,147,442,84,14,Ui.Grey);
            openMap=Ui.B(calibration,"导入曲目表",832,238,143,37,OpenMap);
            clearMap=Ui.B(calibration,"移除",987,238,88,37,delegate{show.Cues=null;RefreshLocks();Notice("已恢复各通道的起码。");},"dark");
            Ui.B(calibration,"存模板",1087,238,106,37,SaveTemplate,"dark");
            mapInfo=Ui.T(calibration,"未导入曲目表",833,294,438,14,Ui.Green);
            Ui.Bar(calibration,832,332,448);
            Ui.T(calibration,"本地设备库与网格",832,356,401,18,Ui.White,true);
            Ui.Info(calibration,"接入现场后，点击左侧「选网格」读取当前曲目的 DAT 文件、设备库 export.pdb 或节拍网格回复。\\n\\n若使用设备库，可绑定到当前来源机号和介质槽，2000 和 3000 均可匹配标题。请核对曲目和介质，换盘后重新绑定。".Replace("\\n","\n"),832,397,444,166,14,Ui.Grey);
            openLibrary=Ui.B(calibration,"绑定本地设备库",832,590,196,40,OpenLibrary,"on");
            Ui.B(calibration,"清除本地绑定",1044,590,183,40,UnbindLibrary,"dark");
        }
        void Diagnostics(){
            var p=pages[5];Ui.PageTop(p,"链路诊断","自检仅使用程序内数据和本机回环，不占用 DJ 端口，不向现场发送，也不打开音频或 MIDI 设备。");
            Ui.Box(p,0,83,1304,178,Ui.Panel,Ui.Line,10);
            Ui.T(p,"输入计数",22,104,158,17,Ui.White,true);
            counters=Ui.Info(p,"",22,145,816,98,14,Ui.Grey,25);
            Ui.Sep(p,850,105,128);Ui.T(p,"输出计数",883,104,274,17,Ui.White,true);
            diagnosis=Ui.Info(p,"",884,145,395,101,14,Ui.Grey,25);
            Ui.Box(p,0,282,795,380,Ui.Panel,Ui.Line,10);Ui.T(p,"运行记录",22,302,285,17,Ui.White,true);
            Ui.B(p,"导出记录",639,295,132,37,ExportLog,"dark");
            journalText=Ui.Info(p,"",22,350,750,296,13,Ui.Grey,23);
            Ui.Box(p,813,282,491,380,Ui.Panel,Ui.Line,10);
            Ui.T(p,"测试工具",837,302,357,17,Ui.White,true);
            Ui.B(p,"离线自检",837,353,188,42,DoCheck,"on");
            Ui.B(p,"导出八声道 LTC",1040,353,240,42,ExportTone);
            metadataInfo=Ui.Info(p,"",837,421,441,208,14,Ui.Grey,23);
        }
    }
}

