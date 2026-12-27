using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Threading.Tasks;
using System.Net;
using System.IO;
using Microsoft.Win32;

namespace DeckTime {
    sealed partial class ConsoleView {
        volatile bool arming;
        volatile int armRevision;
        bool exitPending;
        int controlGeneration;
        bool? modeAfterStop;
        double sendStopAt=Clock.Never,oscStopAt=Clock.Never;
        bool stopTimeoutReported;
        bool sendStopping {get{return output!=null&&(output.StopRequested||sendStopAt!=Clock.Never);}}
        bool AnyStopping {get{return sendStopping||oscStopping;}}
        bool CanArm {get{return !closing&&!exitPending&&!arming&&!AnyStopping&&!busy&&!loadingWave&&output==null;}}
        void Log(string message) {
            if(closing)return;
            lock(messages) {
                if(journal.Count>=160)journal.Dequeue();
                journal.Enqueue(DateTime.Now.ToString("HH:mm:ss")+"    "+message.Replace('\n',' ').Replace('\r',' '));
                LogDirty=true;
            }
        }
        void Notice(string message) {
            Log(message);toast=message;toastUntil=Clock.Now+3800;
        }
        void Guard(Action fn) {
            try{fn();}
            catch(Exception ex){Warn(ex.GetBaseException().Message);}
        }
        void Warn(string text) {
            if(closing)return;
            Log("提示 · "+text);
            if(proof)throw new InvalidOperationException(text);
            MessageBox.Show(this,text,"DeckTime 8",MessageBoxButton.OK,MessageBoxImage.Information);
        }
        bool Ask(string prompt) {
            return MessageBox.Show(this,prompt,"DeckTime 8   ·   确认",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        }
        void Key(object sender,KeyEventArgs e){
            if(e.Key==System.Windows.Input.Key.Escape){
                bool stopping=output!=null||osc!=null||arming;
                if(stopping)StopOutputs();
                if(CancelWaveRead()||stopping||e.IsRepeat){e.Handled=true;return;}
            }
            if(WaveKeys(e))return;
            if(e.Key==System.Windows.Input.Key.F1){if(output==null)Help();e.Handled=true;return;}
            if(e.Key==System.Windows.Input.Key.Escape) {
                if(page!=0)Navigate(0);
                e.Handled=true;return;
            }
            if((page!=0&&page!=6)||Keyboard.Modifiers!=ModifierKeys.None||Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBox || e.IsRepeat)return;
            int n=(int)e.Key-(int)System.Windows.Input.Key.D1;
            if(n>=0&&n<8){Select(n);e.Handled=true;}
        }
        void Navigate(int n) {
            if(!updating && page==3 && n!=3 && output==null){
                try{CommitBase();}catch(Exception ex){Warn(ex.Message);return;}
            }
            if(!updating && page==8 && n!=8)StopPreview();
            page=n;
            for(int i=0;i<tabs.Length;i++){
                bool on=i==n;
                tabs[i].Foreground=Ui.C(on?Ui.Green:Ui.Grey);
                lines[i].Visibility=on?Visibility.Visible:Visibility.Hidden;
                pages[i].Visibility=on?Visibility.Visible:Visibility.Collapsed;
            }
            if(n==5)LogDirty=true;detailTime=0;
            if(n==9)RefreshLibrary();
            RefreshLocks();
            if(!proof)Refresh(Clock.Now);
        }
        void Select(int ix) {
            if(arming||AnyStopping||exitPending||ix<0||ix>7||ix==show.Selected)return;
            int generation=controlGeneration,remote=RemoteStopRevision;
            if(output!=null&&!all && !Ask("切换单路输出到 "+show.Name(ix)+" 并使用它的曲内位置和起码？\n若该路未锁定，将停止发码。"))return;
            if(page==8&&!FlushPoint())return;
            if(generation!=controlGeneration||remote!=RemoteStopRevision||AnyStopping||exitPending)return;
            show.Selected=ix;controlGeneration++;detailTime=0;
            Log((output==null||all?"预览 ":"当前送出源已切换到 ")+show.Name(ix));RefreshLocks();
        }
        void ChangeMode(bool value){
            if(all==value||arming||AnyStopping||exitPending)return;
            if(output!=null) {
                var sender=output;int generation=controlGeneration,remote=RemoteStopRevision;
                if(!Ask("切换模式前将关闭当前输出。输入会继续读取，核对路由后可重新开启输出。\n确认切换？"))return;
                if(output!=sender||generation!=controlGeneration||remote!=RemoteStopRevision||AnyStopping||exitPending)return;
                modeAfterStop=value;EndSend();return;
            }
            all=value;controlGeneration++;RefreshLocks();
        }
        void ChangeRate(){
            int next=framerate.SelectedIndex;
            if(next==rate.Code)return;
            Rate newRate=new Rate(next);
            try{
                Setup edited=Collect(false);
                var newList=show.Cues==null?null:show.Cues.WithRate(newRate);
                foreach(var t in edited.Base)newRate.Parse(t.Start);
                show.Cues=newList;rate=newRate;show.FpsIndex=next;controlGeneration++;
                CommitBase();RefreshLocks();
            }catch(Exception ex){
                updating=true;framerate.SelectedIndex=rate.Code;updating=false;
                Warn("新帧率下存在无效起码，请核对通道和曲目表。\n"+ex.Message);
            }
        }
        void RefreshLocks(){
            if(updating)return;
            bool armed=output!=null||arming||exitPending||AnyStopping;
            monitorSave.IsEnabled=!armed && !busy;
            retryGrid.IsEnabled=!armed&&input!=null&&!busy;
            if(input==null && demo==null && split.SelectedIndex>=0)show.Split=4+split.SelectedIndex;
            split.IsEnabled=input==null&&!busy&&!armed;
            bankA.Title(show.Split);bankB.Title(8-show.Split);
            bankA.Enable(input==null&&!busy&&!armed);bankB.Enable(input==null&&!busy&&!armed);
            sourceNow.Text=input!=null?"已启动监听":demo!=null?"正在使用离线演示":"尚未启动";
            sourceSummary.Text=input==null?"两组分别接入独立有线网络。接入前请确保各组机号不重复，并核对网卡。\n直连仅发送在线声明和已选的网格读取请求。请勿与 Bridge 在同一 DJ 网络上重复接入。\n首次连接可能出现 Windows 防火墙提示，仅在受信任的演出网络放行。":input.Stats;
            runLink.Content=input==null?"连接所选网卡":"断开现场";
            Ui.ColorButton(runLink,input==null?"action":"warn");
            runLink.IsEnabled=!armed&&!busy;reset.IsEnabled=demo==null&&!busy&&!armed;
            outputControls.IsEnabled=calibration.IsEnabled=!armed&&!busy;
            single.Content="选中一路";Ui.ColorButton(single,all?"dark":"on");Ui.ColorButton(allBtn,all?"on":"dark");
            single.IsEnabled=allBtn.IsEnabled=!busy&&!arming&&!AnyStopping&&!exitPending;
            art.IsEnabled=ltc.IsEnabled=mtc.IsEnabled=timeOut.IsEnabled=!armed&&!busy;
            timeB.IsEnabled=all;
            load.IsEnabled=!armed&&!busy&&input==null;
            foreach(var r in routes)r.State(all,art.IsChecked==true,ltc.IsChecked==true,mtc.IsChecked==true,show.Split,armed);
            txCard.IsEnabled=art.IsChecked==true||timeOut.IsChecked==true;gain.IsEnabled=soundTrim.IsEnabled=ltc.IsChecked==true;
            locate.IsEnabled=midiTrim.IsEnabled=mtc.IsChecked==true;netTrim.IsEnabled=art.IsChecked==true;
            inventoryInfo.Text=String.Format("可选音频输出 {0} 路     /     MIDI 输出 {1} 个",inventory.Channels.Count,inventory.Midi.Count);
            outputSummary.Text=ltc.IsChecked==true?"LTC 是尖锐的电气时间信号，请使用独立线路，严禁接入音箱、耳机或主扩。多声道设备需核对实际输出顺序。":
                "同一地址的八路网络输出需要不同的流 ID。若接收端只识别 ID 0，请分别指定不同的目标 IP。";
            openLibrary.IsEnabled=input!=null;clearMap.IsEnabled=show.Cues!=null;
            mapInfo.Text=show.Cues==null?"当前使用通道起码":show.Cues.Name+"   ·   "+show.Cues.Count+" 首";
            metadataInfo.Text="网络发送使用 UDP 6454。LTC 使用声卡原生采样率。MTC 使用独立 MIDI OUT 端口。\n\n"+inventoryInfo.Text+"。\n\n快捷键 1–8 选台，Esc 停止全部输出。\n版本 1.3.0   /   Windows x64";
            Ui.ColorButton(start,sendStopping?"warn":output!=null?"live":"action");
            start.Content=sendStopping?"时码正在停止…":output!=null?"停止时码":arming?"等待确认…":"开启时码";
            SongsLocks();OscLocks();WaveLocks();
            start.IsEnabled=output!=null?!sendStopping:CanArm;
            footerSource.Text=(all?"全部八路  ·  01–08":"单路  ·  "+show.Name(show.Selected))+"      "+Rate.Names[rate.Code];
        }
        void Apply(Setup s) {
            s.Check();controlGeneration++;
            bool previous=updating;updating=true;
            try {
                all=s.All;show.BookMode=s.BookMode;libraryMode.SelectedIndex=s.BookMode;show.Selected=s.Selected;show.Split=s.Split;
                show.FpsIndex=s.RateIndex;rate=new Rate(s.RateIndex);
                split.SelectedIndex=show.Split-4;framerate.SelectedIndex=s.RateIndex;
                bankA.Apply(s.A,inventory);bankB.Apply(s.B,inventory);ApplyOsc(s.Osc);
                timeOut.IsChecked=s.TcOut;Lists.PutAddress(timeA,s.TimeA);Lists.PutAddress(timeB,s.TimeB);art.IsChecked=s.Art;ltc.IsChecked=s.Ltc;mtc.IsChecked=s.Midi;locate.IsChecked=s.Locate;
                gain.Text=s.Gain.ToString();netTrim.Text=s.ArtTrim.ToString();soundTrim.Text=s.SoundTrim.ToString();midiTrim.Text=s.MidiTrim.ToString();
                inventory.FillCard(txCard,s.OutCard,true);
                for(int i=0;i<9;i++)routes[i].Apply(s.Routes[i],inventory);
                for(int i=0;i<8;i++)trims[i].Apply(s.Base[i]);
                CommitBase();
            }finally{updating=previous;}
        }
        string ConfigNotice(Setup s) {
            string note=s.MissingBookMode?"旧配置未指定库触发范围，已关闭库触发。":"已载入配置，请核对端口、起码和设备库。";
            if(inventory.Ambiguous(s.A.Card)||inventory.Ambiguous(s.B.Card)||inventory.Ambiguous(s.OutCard))
                note+="同 IP 有多张网卡，请重新选择。";
            return note+"尚未开启网络或输出。";
        }
        Setup Collect(bool verify) {
            bool tc=timeOut.IsChecked==true,sound=ltc.IsChecked==true,network=art.IsChecked==true,midi=mtc.IsChecked==true;
            Setup s=new Setup{All=all,TcOut=tc,TimeA=Lists.ReadAddress(timeA,tc),TimeB=Lists.ReadAddress(timeB,tc&&all),RateIndex=rate.Code,Split=4+split.SelectedIndex,Selected=show.Selected,A=bankA.Read(inventory),B=bankB.Read(inventory),
                Gain=Ui.Int(gain,-42,-6,"LTC 电平",sound),OutCard=inventory.ReadCard(txCard),
                ArtTrim=Ui.Int(netTrim,-2000,2000,"网络补偿",network),SoundTrim=Ui.Int(soundTrim,-2000,2000,"音频补偿",sound),
                MidiTrim=Ui.Int(midiTrim,-2000,2000,"MIDI 补偿",midi),Art=network,Ltc=sound,Midi=midi,Locate=locate.IsChecked==true};
            for(int i=0;i<9;i++)s.Routes[i]=routes[i].Read(inventory,network&&((i==0)!=all));
            for(int i=0;i<8;i++)s.Base[i]=trims[i].Read(rate);
            s.Osc=ReadOsc(false);s.BookMode=show.BookMode;if(verify)s.Check();return s;
        }
        void CommitBase() {
            var frames=new int[8];var fine=new int[8];var name=new string[8];
            for(int i=0;i<8;i++){
                BaseTime b;
                try{b=trims[i].Read(rate);}
                catch(Exception ex){throw new FormatException(show.Name(i)+" · "+ex.Message);}
                frames[i]=rate.Parse(b.Start);fine[i]=b.Fine;name[i]=b.Label;
            }
            show.StartFrames=frames;show.TrimMs=fine;show.Custom=name;
        }
        void Preset(bool hours) {
            if(!Ask(hours?"将各路起码改为 01 至 08 时，微调归零？":"清零全部通道的起码和微调？"))return;
            for(int i=0;i<8;i++)trims[i].Apply(new BaseTime{Start=(hours?"0"+(i+1):"00")+":00:00:00",Label=show.Custom[i]});
            CommitBase();Notice("已更新八路起码。");
        }
        void Rescan(){
            if(arming||exitPending||busy||osc!=null||output!=null||input!=null){Notice("请先停止时码、OSC，并断开现场再刷新设备。");return;}
            Guard(delegate{
                var s=Collect(true);inventory=new Inventory(false);Apply(s);RefreshLocks();
                Notice(inventory.Warning==""?"已刷新网卡、音频设备与 MIDI 端口。":inventory.Warning);
            });
        }
        void CopyHost(){if(Ask("用第 1 路 IP 填充第 2 至 8 路？流 ID 保持不变。"))for(int i=2;i<=8;i++)routes[i].CopyHost(routes[1].Host);}
        void AutoAssign(){
            if(!Ask("按 Windows 枚举顺序填充分配表中的音频和 MIDI 输出？\n不会开启输出。分配后请逐项核对接线。"))return;
            foreach(var r in routes)r.FirstOutputs(inventory);Notice("已按可用端口填充，请核对并手动补充分配。");
        }
        void EndInputs() {
            controlGeneration++;
            EndOsc();
            if(demo!=null){demo.Dispose();demo=null;}
            if(input!=null){input.Dispose();input=null;}
            DisconnectLocal();show.Reset();
        }
        void ReturnDemo(bool confirm) {
            if(arming||exitPending||busy||output!=null||osc!=null)return;
            if(input!=null&&confirm&&!Ask("断开现场监听，改用八路演示？"))return;
            EndInputs();show.Split=split.SelectedIndex+4;
            demo=new Rehearsal(show,true);
            Log("进入离线演示，全路输出保持关闭。");RefreshLocks();if(confirm)Navigate(0);
        }
        void Connect() {
            if(arming||exitPending||output!=null||busy||osc!=null)return;
            if(input!=null){EndInputs();Notice("已停止现场接收。");RefreshLocks();return;}
            Guard(delegate{
                int cut=4+split.SelectedIndex;
                Bank a=bankA.Build(inventory,cut),b=bankB.Build(inventory,cut);
                Bank.Check(a,b);EndInputs();show.Split=cut;
                try{input=new NetworkInput(a,b,show.Decks,Log);}
                catch{show.Reset();RefreshLocks();throw;}
                Log("已启用现场接收 · "+cut+" + "+(8-cut)+"。等待有效报文。");
                Navigate(0);
            });
        }
        Plan MakePlan() {
            CommitBase();
            var p=new Plan{All=all,Rate=rate,Art=art.IsChecked==true,Ltc=ltc.IsChecked==true,Midi=mtc.IsChecked==true,FullLocate=locate.IsChecked==true};
            p.ToneDb=Ui.Int(gain,-42,-6,"LTC 电平",p.Ltc);p.AudioTrim=Ui.Int(soundTrim,-2000,2000,"音频补偿",p.Ltc);
            p.ArtTrim=Ui.Int(netTrim,-2000,2000,"网络补偿",p.Art);p.MidiTrim=Ui.Int(midiTrim,-2000,2000,"MIDI 补偿",p.Midi);
            p.TcOut=timeOut.IsChecked==true;
            if((p.Art||p.TcOut)&&txCard.SelectedIndex>0)p.Sender=inventory.Card(inventory.ReadCard(txCard));
            if(p.TcOut) {
                if(input!=null&&(bankA.Read(inventory).Mode>=3||bankB.Read(inventory).Mode>=3))
                    throw new Exception("为避免回环，TCNet 输入时请关闭 TCNet 输出。仍可使用 Art-Net、LTC 和 MTC。");
                p.TimeA=new IPEndPoint(Lists.Address(timeA.Text,"TCNet 第 1 组"),60001);
                if(all)p.TimeB=new IPEndPoint(Lists.Address(timeB.Text,"TCNet 第 2 组"),60001);
            }
            if(all){for(int i=1;i<=8;i++)p.Routes.Add(routes[i].Build(p,inventory));}
            else p.Routes.Add(routes[0].Build(p,inventory));
            p.Validate();return p;
        }
        // A modal prompt pumps dispatcher callbacks. Keep its exact source and
        // reject a stale confirmation even if an emergency stop has completed.
        bool ConfirmArm(Plan p,Func<bool> confirm,Action<int> startOutput) {
            if(!CanArm||input==null&&demo==null)return false;
            var source=input;var rehearsal=demo;var session=osc;
            int generation=controlGeneration,remote=RemoteStopRevision,selected=show.Selected,splitAt=show.Split;
            arming=true;armRevision++;
            try{
                RefreshLocks();
                if(!confirm())return false;
                if(closing||exitPending||busy||loadingWave||AnyStopping||output!=null||
                   source!=input||demo!=rehearsal||session!=osc||input!=null&&input.Fault!=null||
                   osc!=null&&(osc.Fault!=null||osc.Finished)||generation!=controlGeneration||
                   remote!=RemoteStopRevision||selected!=show.Selected||splitAt!=show.Split||p.Rate!=rate||p.All!=all){
                    Notice("选台、输入或停止状态已变化，本次未开启时码。请重新核对。");return false;
                }
                startOutput(remote);return true;
            }finally{armRevision++;arming=false;if(!closing)RefreshLocks();}
        }
        void ArmOrStop(){
            if(output!=null){EndSend();return;}
            if(!CanArm)return;
            if(input==null&&demo==null){Navigate(1);Notice("请先接入现场信号或选择演示。");return;}
            if(!FlushPoint())return;
            StopPreview();
            Plan p;
            try{p=MakePlan();}
            catch(Exception ex){if(page!=3)Navigate(2);Warn(ex.Message);return;}
            string target="";
            foreach(var r in p.Routes) {
                var cols=new List<string>();
                if(p.Art)cols.Add(r.Target.Address+"  流 "+r.Stream);
                if(p.Ltc)cols.Add(r.Audio.ToString());
                if(p.Midi)cols.Add(r.Midi.Name);
                if(cols.Count>0)target+="\n"+show.Name(r.Index<0?show.Selected:r.Index)+"     "+String.Join("    /    ",cols);
            }
            if(p.TcOut)target+="\nTCNet 8101 → "+p.TimeA+(p.All?"\nTCNet 8102 → "+p.TimeB:"");
            string msg=(demo!=null?"注意　当前是演示数据，将真正输出模拟时间码。":"现场输入　仅锁定并播放的通道会发码。")+
                "\n"+(all?"八路独立":"单路跟随 "+show.Name(show.Selected))+"   ·   "+Rate.Names[rate.Code]+"   ·   "+p.Summary+"\n"+target+
                (p.Ltc?"\n\nLTC 不能接入人耳监听、音箱或扩声系统。请核对端口和布线。":"")+
                "\n\n确认接收端处于可测试状态后开启。在主窗口按 Esc 停止。";
            Guard(delegate{
                ConfirmArm(p,delegate{return Ask(msg);},delegate(int remote){
                    // Publish before Start so a concurrent OSC stop can always
                    // cancel the worker, including the gap after confirmation.
                    var worker=new Sender(p,show,true);output=worker;
                    if(remote!=RemoteStopRevision||AnyStopping){EndSend();return;}
                    try{worker.Start();}catch{EndSend();throw;}
                    if(remote!=RemoteStopRevision||worker.StopRequested){EndSend();return;}
                    Log("已请求开启 "+(all?"八路":"单路")+" · "+p.Summary);Navigate(0);
                });
            });
        }
        void StopOutputs() {
            controlGeneration++;modeAfterStop=null;
            // Signal both workers before any UI updates, joins or disposal.
            if(output!=null)output.RequestStop();
            if(osc!=null)osc.RequestStop();
            EndSend();EndOsc();
            if(!closing){
                RefreshLocks();
                Notice(AnyStopping?"正在停止输出，等待端口释放。":"OSC 和时码已停止。");
            }
        }
        void EndSend(){
            var worker=output;
            if(worker==null)return;
            bool first=sendStopAt==Clock.Never;
            if(first){sendStopAt=Clock.Now;detailTime=0;controlGeneration++;worker.RequestStop();}
            if(!worker.Finished){
                if(first&&!closing)RefreshLocks();
                return;
            }
            worker.Dispose();output=null;sendStopAt=Clock.Never;
            if(modeAfterStop.HasValue){all=modeAfterStop.Value;modeAfterStop=null;}
            Log("时码停止 · Art-Net "+worker.Packets+" / TCNet "+worker.Times+" / LTC 样本 "+worker.Samples+" / MTC 分片 "+worker.Quarters);
            if(!closing){
                RefreshLocks();
                if(!String.IsNullOrEmpty(worker.Error))Notice("时码已关闭。"+worker.Error);
                else if(!oscStopping)Notice(osc==null?"时码已停发。":"时码已停止，OSC 仍在运行。按 Esc 可全部停发。");
            }
        }
    }
}

