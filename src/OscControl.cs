using System;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Linq;
namespace DeckTime {
    sealed partial class ConsoleView {
        int callbacks,remoteStopRevision;
        volatile int oscGeneration;
        int RemoteStopRevision {get{return Volatile.Read(ref remoteStopRevision);}}
        bool oscStopping {get{return osc!=null&&osc.Closed;}}
        OscBookSummary oscBook;
        bool BookFollowsSelection(){
            if(show.BookMode!=1||osc==null)return false;
            var book=show.Book;
            if(oscBook==null||oscBook.Book!=book)oscBook=new OscBookSummary(book);
            return oscBook.FollowsSelection(show.BookMode,osc.Config);
        }
        void OscLocks(){
            if(oscStart==null)return;
            bool live=osc!=null,stopping=oscStopping,edit=!live&&!busy,send=txIndex>=0,recv=rxIndex>=0;
            endpoints.IsEnabled=edit;
            oscHost.IsEnabled=oscPort.IsEnabled=txEnable.IsChecked==true;
            oscLocal.IsEnabled=oscListen.IsEnabled=oscAllow.IsEnabled=remoteLive.IsEnabled=rxEnable.IsChecked==true;
            sendEditor.IsEnabled=edit&&send;recvEditor.IsEnabled=edit&&recv;resEditor.IsEnabled=edit;
            sendAdd.IsEnabled=recvAdd.IsEnabled=edit;sendRemove.IsEnabled=sendApply.IsEnabled=edit&&send;
            recvRemove.IsEnabled=recvApply.IsEnabled=edit&&recv;
            rxLearn.IsEnabled=resLearn.IsEnabled=edit;
            oscTest.IsEnabled=!busy&&!live&&output==null&&!arming&&!exitPending;
            oscStart.IsEnabled=live?!stopping:!busy&&!loadingWave&&!AnyStopping&&!arming&&!exitPending;
            oscStart.Content=stopping?"正在停止 OSC":live?"停止 OSC":"开启 OSC";
            Ui.ColorButton(oscStart,live?"live":"action");
            fireManual.IsEnabled=live&&!stopping&&send;
            resTest.IsEnabled=live&&!stopping&&osc.Config.Res;
            oscLight.Background=oscLed.Background=Ui.C(stopping?Ui.Yellow:live?Ui.Green:Ui.Dim);
            Ui.Write(oscState,stopping?"正在停止 OSC":live?"OSC 已开启":"OSC 已关闭",stopping?Ui.Yellow:live?Ui.Green:Ui.Grey);
            if(live){
                runLink.IsEnabled=reset.IsEnabled=load.IsEnabled=split.IsEnabled=false;
                bankA.Enable(false);bankB.Enable(false);
                calibration.IsEnabled=false;retryGrid.IsEnabled=false;
            }
        }
        void ToggleOsc(){
            if(osc!=null){EndOsc();Notice(osc==null?"OSC 已停止。":"已请求停止 OSC，正在等待端口释放。");return;}
            if(busy||loadingWave||AnyStopping||arming||exitPending||!FlushPoint())return;
            StopPreview();
            Guard(delegate{
                var c=ReadOsc(false);var note=new StringBuilder();
                if(page==8&&show.BookMode!=0){
                    var summaryWave=new OscBookSummary(show.Book);
                    var required=new System.Collections.Generic.List<string>();
                    if(summaryWave.Res>0&&!c.Res)required.Add("RES  "+c.ResHost+":"+c.ResPort);
                    if(summaryWave.Generic>0&&!c.Tx)required.Add("通用 OSC  "+c.Host+":"+c.Port);
                    if(required.Count>0){
                        if(!Ask("歌曲库使用了尚未开启的目标。\n"+String.Join("\n",required)+"\n\n是否一同准备这些目标？对应的普通发送规则和字幕也会启用。\n最终确认前不发送，取消将保留开关原状。"))return;
                        if(summaryWave.Res>0)c.Res=true;
                        if(summaryWave.Generic>0)c.Tx=true;
                    }
                }
                c.Validate(true);
                if(demo!=null)note.AppendLine("当前为演示数据。开启后会真实发送消息。");
                if(c.Tx)note.AppendLine("通用发送    "+c.Host+":"+c.Port+"    "+c.Send.Count(m=>m.Enabled&&!m.Res)+" 条事件规则");
                if(c.Rx)note.AppendLine("接收    "+c.Local+":"+c.Listen+"    限 "+c.Allow+"    "+c.Receive.Count(m=>m.Enabled)+" 条映射");
                if(c.Res)note.AppendLine("Resolume    "+c.ResHost+":"+c.ResPort+(c.ResText?(c.ResAll?"   八路字幕":"   选中台字幕"):"")+"    "+c.Send.Count(m=>m.Enabled&&m.Res)+" 条事件规则");
                if(c.Res&&c.ResFit)note.AppendLine("已开启文字特效自动适宽，发送文字前会调整对应 Text Block 的缩放。");
                var summary=new OscBookSummary(show.Book);
                summary.Describe(note,show.BookMode,c);
                if(c.Res&&c.ResThru&&c.Rx)note.AppendLine("匹配范围外的 /composition/ 消息将透传到 RES。");
                if(c.Rx&&c.LiveRemote)note.AppendLine("允许指定来源切换正在输出的碟机和紧急停发。");
                if(!c.Res&&c.Send.Any(m=>m.Enabled&&m.Res))note.AppendLine("RES 目标未启用，相关规则不送出。");
                if(!c.Tx&&c.Send.Any(m=>m.Enabled&&!m.Res))note.AppendLine("通用发送关闭，仅已启用的其他目标有效。");
                note.Append("\n歌名规则会先发送当前标题。确认对端可安全接收后开启。\nEsc 将停止 OSC 和时码。");
                if(!Ask(note.ToString())||AnyStopping||closing||arming||exitPending)return;
                StartOsc(c);resEnable.IsChecked=c.Res;txEnable.IsChecked=c.Tx;oscBook=summary;RefreshLocks();
            });
        }
        void StartOsc(OscOptions c){
            if(osc!=null||AnyStopping||arming||closing||exitPending)throw new InvalidOperationException("请等待当前操作结束后再开启 OSC。");
            int id=++oscGeneration;
            Interlocked.Exchange(ref callbacks,0);
            osc=new OscSession(show,c,wireHistory,delegate(Remote a,int k,int revision){
                if(id!=oscGeneration)return;
                if(a==Remote.Stop){
                    // The receiver has already closed OSC's transmit gate.
                    // Cancel the current timecode worker before returning to WPF.
                    Interlocked.Increment(ref remoteStopRevision);
                    var active=output;
                    if(active!=null)active.RequestStop();
                    Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(delegate{
                        if(!closing&&id==oscGeneration&&osc!=null)HandleOsc(a,k);
                    }));
                    return;
                }
                if(a==Remote.Select&&(arming||revision!=armRevision))return;
                Interlocked.Increment(ref callbacks);
                Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(delegate{
                    try{
                        if(a==Remote.Select&&revision!=armRevision)return;
                        if(!closing&&id==oscGeneration&&osc!=null&&!oscStopping)HandleOsc(a,k);
                    }
                    finally{if(id==oscGeneration)Interlocked.Decrement(ref callbacks);}
                }));
            },delegate{return Volatile.Read(ref callbacks)!=0;},delegate{return arming?-1:armRevision;});
            wireHistory.Add("●   OSC 已开启");Log("OSC 已开启，消息监视只保留在内存。");wireRev=-1;detailTime=0;
        }
        void EndOsc(){
            if(osc==null)return;
            var old=osc;
            if(oscStopAt==Clock.Never)oscStopAt=Clock.Now;
            old.RequestStop();
            if(!old.Finished){if(!closing)RefreshLocks();return;}
            old.Dispose();
            osc=null;oscBook=null;oscGeneration++;oscStopAt=Clock.Never;
            Interlocked.Exchange(ref callbacks,0);
            wireHistory.Add("■   OSC 已停止");Log("OSC 停止  IN "+old.InCount+" / OUT "+old.TxCount+" / RES "+old.ResCount);
            if(!closing){RefreshLocks();detailTime=0;}
        }
        void HandleOsc(Remote operation,int i){
            if(osc==null||i<0||i>=8||closing)return;
            if(operation!=Remote.Stop&&(AnyStopping||exitPending||arming))return;
            switch(operation){
                case Remote.Select:
                    if(!osc.Config.LiveRemote&&((output!=null&&!all)||
                        (osc.Config.Res&&osc.Config.ResText&&!osc.Config.ResAll)||
                        BookFollowsSelection()||
                        osc.Config.Send.Any(m=>m.Enabled&&(m.Res?osc.Config.Res:osc.Config.Tx)&&
                            (m.Scope==0||m.Event==Fire.Select&&m.Accepts(i,i))))) {
                        wireHistory.Add("!   远程切换会影响输出，请先启用远程切台。");return;
                    }
                    if(show.Selected!=i){show.Selected=i;detailTime=0;RefreshLocks();wireHistory.Add("→  已选 "+show.Name(i));}
                    break;
                case Remote.Stop:
                    if(osc.Config.LiveRemote){Log("已收到远程停发指令。");StopOutputs();}
                    break;
                case Remote.DemoPlay:if(demo!=null)demo.SetPlay(i,true);break;
                case Remote.DemoPause:if(demo!=null)demo.SetPlay(i,false);break;
                case Remote.DemoNext:if(demo!=null)demo.SwitchSong(i);break;
            }
        }
        OscContext ExampleContext(int ix,double now) {
            var r=show.Raw(ix,now);
            return new OscContext{Unit=show.Name(ix),Raw=r,Timecode=rate.Frame(rate.At(show.Get(ix,now,rate).Ms)).ToString(),Event="test"};
        }
        static string FitPreview(bool enabled,OscMsg msg){
            var scale=enabled?ResQuick.ScaleMessage(msg):null;
            if(scale==null)return "";
            return "缩放 "+((float)scale.Data[0]*1000).ToString("0.#",CultureInfo.InvariantCulture)+"%    ";
        }
        void ConfirmOscTest(bool res,OscMsg msg,string prompt){
            var session=osc;var c=session.Config;
            var scale=res&&c.ResFit?ResQuick.ScaleMessage(msg):null;
            string address=res?c.ResHost+":"+c.ResPort:c.Host+":"+c.Port;
            string details=(scale==null?"":scale.Display()+"\n")+msg.Display();
            if(session.Closed||!Ask(prompt+"\n"+address+"\n"+details+"\n\n确认试发？")||osc!=session||session.Closed)return;
            if(scale!=null)session.TryMessage(true,scale);
            session.TryMessage(res,msg);
        }
        void TestRes(){
            if(osc==null||!osc.Config.Res)return;
            Guard(delegate{
                var context=ExampleContext(show.Selected,Clock.Now);
                if(context.Raw.Title=="")throw new FormatException("当前没有可发送的歌名，请先选一台有标题的碟机。");
                var msg=context.Create(osc.Config.ResPath,osc.Config.ResValue);
                ConfirmOscTest(true,msg,"向 RES 试发当前歌名。");
            });
        }
        void TestSend(){
            if(osc==null||txIndex<0)return;
            Guard(delegate{
                var c=osc.Config;SendMap m=c.Send[txIndex];
                if(!(m.Res?c.Res:c.Tx))throw new FormatException("请先启用该规则的发送目标。");
                var ctx=ExampleContext(m.Scope>=2?m.Scope-2:show.Selected,Clock.Now);
                if(m.NeedsName&&ctx.Raw.Title.Length==0)throw new FormatException("当前没有可测试的歌名。");
                ctx.Event=m.Event.ToString().ToLowerInvariant();
                var msg=ctx.Create(m.Path,m.Args);
                ConfirmOscTest(m.Res,msg,"单次试发会忽略开关、歌曲或时刻条件，可能切换对端素材。");
            });
        }
        async void CheckOsc(){
            if(osc!=null||busy||output!=null)return;
            try{
                busy=true;RefreshLocks();SetOscTab(3);wireHistory.Add("正在验证本机回环…");
                string result=await Task.Run(delegate{return OscProof.Run();});
                wireHistory.Add(result);Notice("OSC 中文、双向回环及 RES 消息格式检查通过。");
            }catch(Exception ex){wireHistory.Add("未通过 · "+ex.GetBaseException().Message);Warn(ex.GetBaseException().Message);}
            finally{busy=false;RefreshLocks();wireRev=-1;}
        }
        void OscStatus(double now){
            if(oscTab==0&&txIndex>=0){
                try{
                    var m=TxFields();var ctx=ExampleContext(m.Scope<2?show.Selected:m.Scope-2,now);
                    ctx.Event=m.Event.ToString().ToLowerInvariant();
                    var msg=ctx.Create(m.Path,m.Args);
                    string description=txTarget.Quick?msg.Tags+"   "+String.Join("    ",msg.Data):msg.Display();
                    Ui.Write(oscPreview,"预览   "+FitPreview(m.Res&&resFit.IsChecked==true,msg)+description,Ui.Green);
                }catch(Exception ex){Ui.Write(oscPreview,ex.Message,Ui.Yellow);}
            }
            if(oscTab==2) {
                try{var ctx=ExampleContext(show.Selected,now);
                    var v=ctx.Create(ReadResPath(),resValue.Text);
                    Ui.Write(resPreview,"当前预览   "+FitPreview(resFit.IsChecked==true,v)+v.Tags+"   "+String.Join("    ",v.Data),Ui.Green);}
                catch(Exception ex){Ui.Write(resPreview,ex.Message,Ui.Yellow);}
            }
            if(oscTab==3) {
                if(wireRev!=wireHistory.Revision) {
                    wireRev=wireHistory.Revision;
                    if(oscHistory.SelectionLength==0){oscHistory.Text=String.Join(Environment.NewLine,wireHistory.Snapshot());oscHistory.ScrollToEnd();}
                }
                Ui.Write(oscStats,osc==null?"OSC 已停止    /    仅在本机显示最近记录":
                    "IN   "+osc.InCount+"       OUT   "+osc.TxCount+"       RES   "+osc.ResCount+"       忽略   "+osc.Ignored+"       发送错误   "+osc.SendErrors);
                Ui.Write(oscLast,wireHistory.LastAddress.Length>0?"最近收到    "+wireHistory.LastAddress:"未收到消息。可在开启接收后从外部控制器发送 OSC。");
                Ui.Write(oscStatusLine,"仅在内存保留最近 120 条。UDP 计数只反映本机收发，请在 RES 核对画面和 OSC 输入。");
            }
        }
    }
}

