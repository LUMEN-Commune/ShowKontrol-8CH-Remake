using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Linq;

namespace DeckTime {
    sealed partial class ConsoleView {
        double nextLocal,detailTime;
        string ShutdownState() {
            if(output!=null&&(sendStopping||output.Finished))EndSend();
            if(osc!=null&&(oscStopping||osc.Fault!=null||osc.Finished)){
                string fault=osc.Fault;
                bool first=oscStopAt==Clock.Never;
                if(first||osc.Finished)EndOsc();
                if(osc==null){
                    if(!String.IsNullOrEmpty(fault))Notice("OSC 已停止 · "+fault);
                    else if(output==null)Notice("OSC 和时码已停止。");
                    else if(!sendStopping)Notice("OSC 已停止，时码输出状态不变。");
                }else if(first&&!String.IsNullOrEmpty(fault))Notice("正在停止 OSC · "+fault);
            }
            if(!AnyStopping){stopTimeoutReported=false;return "";}
            string which=sendStopping?(oscStopping?"时码和 OSC":"时码"):"OSC";
            bool late=sendStopping&&output.StopTimedOut||oscStopping&&oscStopAt!=Clock.Never&&Clock.Now-oscStopAt>=1750;
            if(late&&!stopTimeoutReported){
                stopTimeoutReported=true;
                Notice(which+"停止超时，尚未确认端口释放。请核对接收端和设备状态。");
            }
            return which+(late?"停止超时，未确认释放":"正在停止…");
        }
        void Refresh(double now) {
            if(updating||closing)return;
            if(input!=null&&input.Fault!=null) {
                string msg=input.Fault;StopOutputs();EndInputs();RefreshLocks();Notice(msg);
            }
            string stopping=ShutdownState();
            if(exitPending&&output==null&&osc==null&&!arming&&!loadingWave&&!busy) {
                exitPending=false;RefreshLocks();Close();return;
            }
            bool doing=output!=null&&output.Running&&!sendStopping;
            bool trying=output!=null&&!doing&&!sendStopping;
            int on=0,ready=0,active=0;
            bool libraryDue=input!=null&&local.Count>0&&now>nextLocal;
            if(libraryDue)nextLocal=now+350;
            bool details=now>=detailTime||proof;
            if(details)detailTime=now+180;
            Reading selected=new Reading(),source=new Reading();
            for(int i=0;i<8;i++){
                var raw=show.Raw(i,now);
                var r=show.WithOffset(raw,rate);
                bool current=i==show.Selected;
                if(raw.Online)on++;if(r.Sending)ready++;
                if(current){source=raw;selected=r;}
                if(libraryDue) {
                    if(raw.Mode==2||raw.Track==0||!raw.Online)matched[i]=null;
                    else UseLibrary(i,raw);
                }
                bool route=all||current;
                bool sending=doing&&route&&output.Plan.HasSignal(show.SignedOffset(raw,rate));
                if(sending)active++;
                if(page==0){
                    var song=show.Book.Match(raw);var sourceWave=show.Decks[i].Wave(raw.SongSerial);
                    bool libraryWave=song!=null&&song.Peaks!=null;
                    var data=libraryWave?song.Peaks:sourceWave==null?null:sourceWave.Peaks;
                    int waveMs=libraryWave?song.WaveDurationMs:sourceWave==null?0:sourceWave.DurationMs;
                    double peakRate=libraryWave?song.PeakRateHz:sourceWave==null?0:sourceWave.PeakRateHz;
                    tiles[i].Refresh(show.Name(i),i<show.Split,raw,r,rate,current,route,sending,now,data,song==null?0:song.Points.Length,waveMs,peakRate);
                }
                if(page==3&&details)trims[i].Show(show.Name(i),raw,i<show.Split,input!=null);
            }
            string mode=demo!=null?"离线演示":input==null?"未接入":"现场输入";
            string modeColor=demo!=null?Ui.Yellow:input==null?Ui.Grey:Ui.Green;
            statusLight.Background=Ui.C(modeColor);Ui.Write(statusText,mode,modeColor);
            sendLight.Background=Ui.C(stopping!=""?Ui.Yellow:doing?(active>0?Ui.Green:Ui.Yellow):Ui.Dim);
            Ui.Write(sendStatus,stopping!=""?stopping:trying?"打开设备中…":!doing?(osc==null?"时码关闭":"时码关闭   ·   OSC 已开启"):active==0?"等待有效时码":active+" 路送出   ·   "+output.Plan.Summary,
                stopping!=""?Ui.Yellow:!doing?Ui.White:active>0?Ui.Green:Ui.Yellow);
            if(page==0){
                string accent=show.Selected<show.Split?Ui.Green:Ui.Blue;
                Ui.Write(heroSelected,show.Name(show.Selected),accent);heroRail.Background=Ui.C(accent);
                string stamp=source.Online?rate.Frame(rate.At(selected.Ms)).ToString():"--:--:--:--";
                Ui.Write(heroTC,stamp.Substring(0,9),source.Online?Ui.White:Ui.Dim);
                Ui.Write(heroFr,stamp.Substring(9),source.Online?accent:Ui.Dim);
                string note=source.Title.Length>0?source.Title:show.Custom[show.Selected]??"";
                string title=(source.Model.Length>0?source.Model:"未检测到设备")+
                    (source.Track>0?"    /    #"+source.Track:"")+(note.Length>0?"    "+note:"");
                Ui.Write(heroName,note.Length>0?note+"   ·   "+source.Model:title);
                if(details)heroName.ToolTip=title+"   "+source.TitleOrigin;
                Ui.Write(heroTime,source.Online?Clock.Duration(source.Ms)+"    /    "+(source.Total>0?Clock.Duration(source.Total):"--:--.---"):"--:--.---    /    --:--.---");
                Ui.Write(heroBpm,source.Bpm>0&&source.Online?source.Bpm.ToString("0.0",CultureInfo.InvariantCulture):"—");
                Ui.Write(heroSpeed,source.Online?String.Format(CultureInfo.InvariantCulture,"{0:+0.00;-0.00;0.00} %",100*(source.Speed-1)):"—",accent);
                Ui.Write(heroType,source.Online?source.Method:"未锁定",source.Estimated?Ui.Yellow:Ui.White);
                Ui.Write(heroPlaying,selected.Reason+(selected.Sending?(selected.Estimated?"   /   估算":"   /   已锁定"):""),selected.Sending&&!selected.Estimated?Ui.Green:Ui.Yellow);
                Ui.Write(rateLabel,Rate.Names[rate.Code]);Ui.Write(heroInfo,(all?"八路独立":"选中一路")+"   ·   "+(sendStopping?"正在停止":doing?"已开启":"预览中"));
                Ui.Write(onlineCount,on.ToString("00")+" / 08     READY  "+ready.ToString("00"));
                Ui.Write(heroLabel,(demo!=null?"离线演示     ·     ":"")+"◆  库内有打点     M  同步主机     ON AIR  推子在播     TX  时码送出     /     1–8 选台");
                simulator.Visibility=demo==null?Visibility.Hidden:Visibility.Visible;
                liveStrip.Visibility=demo==null?Visibility.Visible:Visibility.Hidden;
                if(demo!=null) {
                    if(details){
                        int pitch=Array.IndexOf(demoSpeeds,demo.SpeedValue(show.Selected));
                        if(pitch!=simPitch.SelectedIndex){updating=true;simPitch.SelectedIndex=pitch;updating=false;}
                    }
                    playAll.Content=demo.Pause?"全部播放":"全部暂停";
                    playOne.Content=demo.Muted(show.Selected)?"单路播放":"单路暂停";
                    drop.Content=demo.Dropped(show.Selected)?"恢复连接":"模拟断线";
                    backTen.IsEnabled=advanceTen.IsEnabled=playOne.IsEnabled=!demo.Pause&&!demo.Dropped(show.Selected);
                } else if(details) {
                    string age=source.Age<60000?String.Format(CultureInfo.InvariantCulture,"    ·    最近报文 {0:0} ms",Math.Max(0,source.Age)):"";
                    Ui.Write(liveNote,source.Detail.Length>0?source.Detail:input==null?"现场接收已关闭，前往信号接入选择网卡。":
                        source.Online?source.Address+age+"    ·    "+(source.Track!=0?"来源 "+source.Source+" / 槽 "+source.Slot+" / 曲目 "+source.Track:source.Method):
                        "等待有效报文。请核对输入网卡、联网状态和 Player No.。",source.Detail==""?Ui.Grey:Ui.Yellow);
                }
            }
            if(input!=null&&page==1&&details)sourceSummary.Text=input.Stats;
            if(page==4&&details)UpdateMonitor(now);
            if(page==6&&details)UpdateSongs(now);
            if(page==7&&details)OscStatus(now);
            if(page==8)RefreshWave(now,details);
            if(page==9&&details)LibraryState(now);
            if(page==5 && (details||LogDirty)) {
                Ui.Write(counters,input!=null?input.Stats+"\n"+show.Name(show.Selected)+"    "+source.Reason+"    "+source.Detail:
                    (demo==null?"尚未接入现场。":"离线演示    ·    "+on+" 路在线    ·    "+ready+" 路锁定")+
                    "\n监听端口关闭，未发送 PRO DJ LINK 心跳。\n"+show.Name(show.Selected)+"    "+source.Method+"    "+source.Reason);
                Ui.Write(diagnosis,stopping!=""?stopping+"\n等待工作线程退出，暂不可重新开启。":
                    output==null?(osc==null?"时码与 OSC 均已关闭。":"时码已关闭，OSC 仍在运行。"):
                    "Art-Net   "+output.Packets+"     TCNet   "+output.Times+"\nLTC   "+output.Samples+" 样本    欠载 "+output.Underflows+"\nMTC   "+output.Quarters+" 分片");
                lock(messages)if(LogDirty) {
                    journalText.Text=String.Join("\n",journal.Reverse().Take(12).Select(x=>x.Length>72?x.Substring(0,71)+"…":x));
                    LogDirty=false;
                }
            }
            bool popup=toast.Length>0&&now<toastUntil&&!proof;
            tagBox.Visibility=tip.Visibility=popup?Visibility.Visible:Visibility.Collapsed;if(popup)tip.Text=toast;
        }
        void RenderPreviewPage(string target,string id) {
            // Collapsed tabs have no measured size in a headless WPF tree.
            Refresh(5210);
            root.Measure(new Size(DesignWidth,DesignHeight));
            root.Arrange(new Rect(0,0,DesignWidth,DesignHeight));root.UpdateLayout();
            var bmp=new RenderTargetBitmap((int)DesignWidth,(int)DesignHeight,96,96,PixelFormats.Pbgra32);bmp.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using(var file=new FileStream(Path.Combine(target,"ui-"+id+".png"),FileMode.CreateNew))png.Save(file);
        }
        internal void Preview(string target){
            if(!proof)throw new InvalidOperationException();
            demo=new Rehearsal(show,false);
            for(int t=0;t<=5210;t+=5)demo.Advance(t);
            ChangeMode(true);
            show.Book=ExampleBook();
            Log("已开启八路离线演示。网络监听和所有输出均为关闭。");
            try{
                for(int i=0;i<pages.Length;i++){Navigate(i);RenderPreviewPage(target,i.ToString(CultureInfo.InvariantCulture));}
                Navigate(7);
                for(int branch=1;branch<4;branch++){SetOscTab(branch);RenderPreviewPage(target,"osc"+branch);}
                Navigate(2);ShowTime(true);RenderPreviewPage(target,"tc");
            }finally{EndInputs();}
        }
    }
}

