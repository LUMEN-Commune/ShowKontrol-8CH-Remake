using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
namespace DeckTime {
    sealed partial class ConsoleView {
        // On a live deck only the name and reported duration select a library
        // entry. A pinned offline editor never overrides the actual live match.
        static readonly WaveMark[] noMarks=new WaveMark[0];
        int cursorBefore=Int32.MinValue;
        byte[] boundPeaks;
        int boundWaveMs;
        double boundPeakRate;
        WaveMark[] boundMarkers=noMarks;
        // A live envelope can arrive after a cue has already been applied. Keep
        // it with that exact row until the next edit/save. Never change an
        // armed cue book from a display tick, or carry it across a reload.
        sealed class BorrowedWave {
            public WaveData Data;
            public LocalCatalog Owner;
            public bool Current {get{return Owner==null||Owner.IsCurrent;}}
        }
        readonly Dictionary<SongRecord,BorrowedWave> pendingWaves=new Dictionary<SongRecord,BorrowedWave>();
        BorrowedWave PendingWave(SongRecord song){
            BorrowedWave value;
            if(song==null||!pendingWaves.TryGetValue(song,out value))return null;
            if(value.Current)return value;
            pendingWaves.Remove(song);return null;
        }
        bool HasTrack {get{return editing!=null&&editing.DurationMs>0;}}
        bool Registered(SongRecord song){return song!=null&&show.Book.Find(song.Name,song.DurationMs)==song;}
        bool SameInput(Reading live){
            return HasTrack&&live.Online&&live.HasSong&&live.Title==editing.Name&&CueBook.Length(live)==editing.DurationMs&&
                (waveUnit<0||waveUnit==live.Index&&waveSerial==live.SongSerial);
        }
        void CaptureWave(Reading live){
            if(!SameInput(live)||editing.Peaks!=null)return;
            LocalCatalog owner;
            var data=show.Decks[live.Index].Wave(live.SongSerial,out owner);
            if(data==null){borrowed=null;return;}
            if(borrowed!=null&&data==borrowed.Data&&owner==borrowed.Owner)return;
            borrowed=new BorrowedWave{Data=data,Owner=owner};
            if(Registered(editing)&&(!pinned||edited||editing.Points.Length>0))pendingWaves[editing]=borrowed;
        }
        void BindPeaks(bool force){
            var data=lastWave;
            var peaks=HasTrack?editing.Peaks??(data==null?null:data.Peaks):null;
            int sourceMs=!HasTrack?0:editing.Peaks!=null?editing.WaveDurationMs:data!=null?data.DurationMs:0;
            double rateHz=!HasTrack?0:editing.Peaks!=null?editing.PeakRateHz:data!=null?data.PeakRateHz:0;
            if(!force&&boundPeaks==peaks&&boundWaveMs==sourceMs&&boundPeakRate==rateHz)return;
            boundPeaks=peaks;boundWaveMs=sourceMs;boundPeakRate=rateHz;
            chart.Bind(peaks,HasTrack?editing.DurationMs:0,boundMarkers,sourceMs,rateHz);
        }
        void FollowInput(){
            if(!FlushPoint())return;
            StopPreview();pinned=false;waveUnit=-1;waveSerial=-1;borrowed=null;untracked=null;detailTime=0;
            if(!proof)RefreshWave(Clock.Now,true);
        }
        void SetEditing(SongRecord song,bool fix,int pointId,bool reset){
            bool sameSong=song!=null&&editing!=null&&editing.Name==song.Name&&editing.DurationMs==song.DurationMs&&!reset;
            if(!sameSong){
                StopPreview();borrowed=PendingWave(song);
                if(fix)waveUnit=waveSerial=-1;
            }
            editing=song;pinned=fix;
            if(reset){editCursor=0;cursorBefore=-2;scrollHead.IsChecked=!fix;chart.Fit();}
            WaveMark[] markers=noMarks;
            var rows=new List<Row>();
            SongPoint current=null;
            if(song!=null){
                markers=new WaveMark[song.Points.Length];int k=0;
                foreach(var item in song.Points){
                    markers[k++]=new WaveMark{Ms=item.Ms,Id=item.Id,Enabled=item.Enabled,Res=item.Res,
                        Label=TitleText.Short(item.Label!=""?item.Label:item.Operation,23)};
                    rows.Add(new Row{Point=item});
                    if(pointId==item.Id)current=item;
                }
            }
            boundMarkers=markers;
            BindPeaks(true);
            waveFill=true;cueList.ItemsSource=rows;waveFill=false;
            LoadPoint(current);WaveLocks();detailTime=0;
        }
        void RefreshWave(double now,bool details){
            var live=show.Raw(show.Selected,now);
            var matched=show.Book.Match(live);
            int length=CueBook.Length(live);
            if(!pinned) {
                bool identified=live.Online&&live.HasSong&&length>0&&!String.IsNullOrEmpty(live.Title);
                bool different=waveUnit!=live.Index||waveSerial!=live.SongSerial||editing!=null&&!SameInput(live);
                bool changed=matched!=null?matched!=editing:editing!=untracked||editing==null&&identified;
                if((different||changed)&&edited&&HasTrack){
                    pinned=true;Notice("装歌已改变，正在编辑的曲目已锁定。完成后点「跟随碟机」。");
                }else if(different||changed){
                    waveUnit=live.Index;waveSerial=live.SongSerial;
                    SongRecord chosen=matched;
                    if(chosen==null&&identified){
                        chosen=untracked=new SongRecord{Name=live.Title,DurationMs=length};
                    }else untracked=null;
                    SetEditing(chosen,false,different?0:activePoint,different);
                }
            }
            // Update the transport and waveform independently of the form.
            bool same=SameInput(live);
            if(!same&&!edited)borrowed=null;
            CaptureWave(live);BindPeaks(false);
            // Show the fresh absolute observation while a seek regains lock.
            // MarkTime still requires an explicitly trusted reading.
            bool locating=same&&!live.Markable&&live.Absolute&&live.StatusFresh&&!live.UnconfirmedTime&&live.Age>=0&&live.Age<=live.Timeout;
            int pos=same&&(live.Markable||locating)?(int)Clock.Clamp(live.Ms,0,editing.DurationMs):-1;
            if(preview!=null&&!PreviewAllowed())StopPreview();
            if(preview!=null){
                pos=PreviewPosition();
                if(pos>=0)editCursor=pos;
                else if(previewReady&&preview.Position.TotalMilliseconds>=PreviewLimit()){StopPreview();Notice("已到试听范围末尾。");}
            }
            markNow.IsEnabled=MarkTime(live)>=0;
            UpdateListen();
            if(details){
                waveFill=true;
                waveDeck.SelectedIndex=show.Selected;
                waveFill=false;
                string track=HasTrack?editing.Name:live.Title!=""?live.Title:"等待有歌名和时长的曲目";
                Ui.Write(waveTitle,track);waveTitle.ToolTip=track;
                var data=lastWave;
                string source=HasTrack&&editing.Peaks!=null?editing.Origin:data!=null?data.Origin:"无波形 · 仅时间轴";
                if(HasTrack&&(editing.Peaks!=null?editing.WaveEstimated:data!=null&&data.Estimated))source+=" · 波形时长待核";
                string status=HasTrack?(pinned?"库内编辑":matched!=null?"自动匹配":"首次打点即入库"):"可从触发库导入歌曲或填写条件";
                if(same&&!live.Markable&&preview==null)status+=" · 位置待锁定";
                Ui.Write(waveState,show.Name(show.Selected)+"   ·   "+(HasTrack?editing.LengthText+"   ·   "+source+"   ·   ":"")+status,matched!=null||pinned?Ui.Green:Ui.Grey);
                Ui.Write(pointCount,"标记   "+(HasTrack?editing.Points.Length.ToString("N0"):"0")+(bookChanged?"     • 未存盘":""),bookChanged?Ui.Yellow:Ui.White);
                Ui.Write(zoomText,chart.ZoomLevel.ToString("0.#",CultureInfo.InvariantCulture)+"×");
                waveToggle.Content=oscStopping?"正在停止…":osc!=null?"停止 OSC":"开启 OSC";
                Ui.ColorButton(waveToggle,osc!=null?"live":"action");
                Ui.ColorButton(rebind,pinned?"warn":"dark");
                Ui.Write(pointIndicator,oscStopping?"OSC 正在停止，请等待完成。":osc!=null?"收发已开  ·  "+(show.BookMode==0?"库触发关闭":show.BookMode==1?"库触发跟随选台":"八路分别匹配"):
                    edited?"草稿未应用，点「"+commitCue.Content+"」写入，Esc 放弃。":CrossSongUndo?UndoDescription(true):
                    activePoint>0?"拖动挪点  ·  同刻可叠加多条指令":"双击波形加点，或先定位、再设置动作。",edited||CrossSongUndo?Ui.Yellow:Ui.Grey);
                alignMedia.IsEnabled=same&&demo!=null;
            }
            Ui.Write(liveTime,pos<0&&same?"--:--.---":Clock.Duration(pos<0?editCursor:pos),pos<0||locating&&preview==null?Ui.Yellow:Ui.White);
            if(HasTrack)editCursor=Math.Max(0,Math.Min(editCursor,editing.DurationMs-1));
            if(activePoint==0&&cursorBefore!=editCursor&&!stampField.IsKeyboardFocused&&!edited){
                waveFill=true;stampField.Text=Clock.Duration(editCursor);waveFill=false;
            }
            cursorBefore=editCursor;
            chart.Update(pos,editCursor,activePoint,scrollHead.IsChecked==true);
        }
        void WaveLocks(){
            if(chart==null||libraryMode==null)return;
            bool ok=MayEdit;
            libraryMode.IsEnabled=ok;pointPane.IsEnabled=ok&&HasTrack;
            waveToggle.IsEnabled=osc!=null?!oscStopping:ok;
            newPoint.IsEnabled=commitCue.IsEnabled=ok&&HasTrack;
            markNow.IsEnabled=MarkTime(show.Raw(show.Selected,Clock.Now))>=0;
            UpdateListen();
            importWave.IsEnabled=ok&&HasTrack;
            copyCue.IsEnabled=eraseCue.IsEnabled=ok&&activePoint>0;
            UpdateUndo();
            tryCue.IsEnabled=osc!=null&&!oscStopping&&activePoint>0;
            rebind.IsEnabled=fitSong.IsEnabled=!loadingWave;
            saveShelf.IsEnabled=exportShelf.IsEnabled=storeButton.IsEnabled=ok;
            newShelf.IsEnabled=openShelf.IsEnabled=attachLive.IsEnabled=importTrack.IsEnabled=createTrack.IsEnabled=demoShelf.IsEnabled=ok;
            removeTrack.IsEnabled=renameTrack.IsEnabled=ok&&RowSong()!=null;
            editSong.IsEnabled=editLength.IsEnabled=ok;
            openTrack.IsEnabled=RowSong()!=null&&!loadingWave;
            waveDeck.IsEnabled=!loadingWave;
            storeButton.Content=bookChanged?"保存库 •":"保存库";
        }
        void LoadPoint(SongPoint p){
            waveFill=true;
            try{
                activePoint=p==null?0:p.Id;edited=false;
                if(p==null)p=new SongPoint{Ms=editCursor,Layer=2,Clip=1};
                pointType.Text=activePoint==0?"新标记参数":"编辑   #"+p.Id;
                markerName.Text=p.Label;stampField.Text=Clock.Duration(p.Ms);
                enabledPoint.IsChecked=p.Enabled;repeatPoint.IsChecked=p.Repeat;
                operation.SelectedIndex=p.Kind<0?ResQuick.Names.Length+(-p.Kind-1):p.Kind;
                layerField.Text=p.Layer.ToString();clipField.Text=p.Clip.ToString();valueField.Text=p.Value;
                pathField.Text=p.Path;argField.Text=p.Args;
                if(activePoint==0)cueList.SelectedIndex=-1;
                else {
                    var rows=cueList.ItemsSource as List<Row>;int idx=rows==null?-1:rows.FindIndex(v=>v.Point.Id==activePoint);
                    cueList.SelectedIndex=idx;if(idx>=0)cueList.ScrollIntoView(rows[idx]);
                }
                commitCue.Content=activePoint==0?"添加到库":"应用修改";
            }finally{waveFill=false;}
            PointLook();WaveLocks();
        }
        int KindIndex(){int x=operation.SelectedIndex;return x<ResQuick.Names.Length?x:-(x-ResQuick.Names.Length)-1;}
        void PointLook(){
            if(waveFill||operation.SelectedIndex<0)return;
            int kind=KindIndex();
            bool quick=kind>=0;
            layerField.IsEnabled=quick&&ResQuick.LayerNeeded(kind);
            clipField.IsEnabled=quick&&ResQuick.ClipNeeded(kind);
            valueField.IsEnabled=quick&&ResQuick.ValueNeeded(kind);
            valueField.ToolTip=valueField.IsEnabled?ResQuick.ValueHint(kind):"这个动作无需填写数值。";
            clipTitle.Text=kind==1?"列号":"素材列";
            pathField.IsReadOnly=argField.IsReadOnly=quick;
            pathField.Foreground=argField.Foreground=Ui.C(quick?Ui.Green:Ui.White);
            if(!quick){Ui.Write(quickDescription,"自定义地址和参数    例   /show/{deck}/go    i:1 | s:{title}",Ui.Grey);return;}
            waveFill=true;
            try{
                string path,args;
                int layer=ResQuick.LayerNeeded(kind)?Ui.Int(layerField,1,999999,"层号"):1;
                int clip=ResQuick.ClipNeeded(kind)?Ui.Int(clipField,1,999999,"列号"):1;
                ResQuick.Build(kind,layer,clip,valueField.Text,out path,out args);
                pathField.Text=path;argField.Text=args;
                string tip=ResQuick.ValueNeeded(kind)?ResQuick.ValueHint(kind)+"   ·   ":"";
                Ui.Write(quickDescription,tip+"已生成 RES 地址和参数，点击「"+commitCue.Content+"」保存此点。",Ui.Grey);
            }catch(Exception ex){Ui.Write(quickDescription,ex.Message,Ui.Yellow);}
            finally{waveFill=false;}
        }
        void ChangedCue(){
            if(waveFill)return;
            edited=true;PointLook();UpdateUndo();detailTime=0;
            if(activePoint>0)markNow.IsEnabled=false;
        }
        SongPoint PointFromForm(int id,int? overrideMs) {
            int k=KindIndex();var cue=new SongPoint{
                Id=id,Kind=k,Ms=overrideMs.HasValue?overrideMs.Value:OscContext.TimeMs(stampField.Text),
                Label=markerName.Text,Layer=k>=0&&ResQuick.LayerNeeded(k)?Ui.Int(layerField,1,999999,"层号"):1,
                Clip=k>=0&&ResQuick.ClipNeeded(k)?Ui.Int(clipField,1,999999,"素材列"):1,
                Value=valueField.Text,Path=pathField.Text.Trim(),Args=argField.Text,
                Enabled=enabledPoint.IsChecked==true,Repeat=repeatPoint.IsChecked==true};
            cue.Resolve(editing.DurationMs);return cue;
        }
        void MoveCursor(int ms,bool seek){
            if(!HasTrack)return;editCursor=Math.Max(0,Math.Min(ms,editing.DurationMs-1));scrollHead.IsChecked=false;
            if(seek&&preview!=null){
                if(!PreviewAllowed()||editCursor>=PreviewLimit())StopPreview();
                else if(previewReady)preview.Position=TimeSpan.FromMilliseconds(editCursor);
            }
            if(activePoint==0){waveFill=true;stampField.Text=Clock.Duration(editCursor);waveFill=false;}
            UpdateListen();detailTime=0;
        }
        void PickMark(int id){
            if(!HasTrack||waveFill)return;
            if(activePoint==id&&edited){
                var samePoint=Array.Find(editing.Points,v=>v.Id==id);
                if(samePoint!=null){editCursor=samePoint.Ms;scrollHead.IsChecked=false;}
                return;
            }
            if(activePoint!=id&&!FlushPoint()){
                var rows=cueList.ItemsSource as List<Row>;
                waveFill=true;cueList.SelectedIndex=rows==null?-1:rows.FindIndex(t=>t.Point.Id==activePoint);waveFill=false;
                return;
            }
            var p=Array.Find(editing.Points,t=>t.Id==id);
            if(p==null)return;
            LoadPoint(p);MoveCursor(p.Ms,false);
        }
        void StoreCue(SongPoint p,int remove,string action) {
            CaptureWave(show.Raw(show.Selected,Clock.Now));
            var old=Registered(editing)?editing:null;
            SongRecord updated=editing.WithPoint(p,remove);
            var wave=borrowed!=null&&borrowed.Current?borrowed:PendingWave(editing);
            if(updated.Peaks==null&&wave!=null)updated=updated.WithWave(wave.Data);
            ChangeBook(show.Book.Replace(old,updated),updated,action+" #"+(p==null?remove:p.Id));
            edited=false;
            if(p!=null)editCursor=p.Ms;
            SetEditing(updated,pinned,p==null?0:p.Id,false);
            detailTime=0;
        }
        bool FlushPoint(){
            // Navigation retains the form. An operation that would replace it
            // must not turn a partially filled draft into an enabled action.
            if(!edited)return true;
            Notice("请先回到波形页，点击「"+commitCue.Content+"」确认草稿，或按 Esc 放弃草稿。");
            return false;
        }
        void DiscardDraft(){
            if(!edited)return;
            LoadPoint(editing==null?null:Array.Find(editing.Points,p=>p.Id==activePoint));
            detailTime=0;Notice("已放弃当前草稿，库中标记未变。");
        }
        void ApplyPoint(){
            if(!MayEdit||!HasTrack)return;
            Guard(delegate{StoreCue(PointFromForm(activePoint>0?activePoint:editing.NextId,null),0,activePoint>0?"修改标记":"添加标记");Notice("标记已应用。Ctrl+S 保存歌曲库。");});
        }
        void InsertPoint(int ms){
            if(!MayEdit){Notice("编辑前请暂停 OSC 收发，碟机继续读取。");return;}
            if(!HasTrack){Notice("请选择一首有歌名和时长的曲目。");return;}
            if(activePoint>0&&!FlushPoint())return;
            Guard(delegate{var p=PointFromForm(editing.NextId,Math.Max(0,Math.Min(ms,editing.DurationMs-1)));
                if(activePoint>0)p.Label="";
                StoreCue(p,0,"添加标记");});
        }
        int MarkTime(Reading live){
            // Zero is a first-play event. Reject invalid and out-of-range
            // readings before converting to int, even while paused.
            if(!MayEdit||!HasTrack||activePoint>0&&edited)return -1;
            if(preview!=null)return PreviewPosition();
            return SameInput(live)&&live.Markable&&live.Ms>=0&&live.Ms<editing.DurationMs?(int)live.Ms:-1;
        }
        void InsertNow(){
            if(!HasTrack||!MayEdit)return;
            if(activePoint>0&&!FlushPoint())return;
            int at=MarkTime(show.Raw(show.Selected,Clock.Now));
            if(at<0){markNow.IsEnabled=false;Notice("当前曲目没有可用的播放头位置。请等位置锁定，或用编辑光标加点。");return;}
            InsertPoint(at);
        }
        void CopyPoint(){
            if(!MayEdit||activePoint==0||!FlushPoint())return;
            Guard(delegate{var p=PointFromForm(editing.NextId,null);StoreCue(p,0,"同刻复制");Notice("已在同一时刻添加独立标记。可更改动作和层号。");});
        }
        void DragMark(int id,int time){
            if(!MayEdit||!HasTrack){Notice("OSC 正在运行，已保留原标记位置。");return;}
            if(!FlushPoint())return;
            var source=Array.Find(editing.Points,v=>v.Id==id);
            if(source==null)return;
            Guard(delegate{var p=source.Copy();p.Ms=Math.Max(0,Math.Min(time,editing.DurationMs-1));StoreCue(p,0,"移动标记");});
        }
        void DeletePoint(){
            if(!MayEdit||!HasTrack||activePoint==0||!FlushPoint())return;
            StoreCue(null,activePoint,"移除标记");Notice("已从当前工作库移除一个点。可点「撤销」恢复。");
        }
        void TestPoint(){
            if(osc==null||oscStopping||activePoint==0||!HasTrack)return;
            Guard(delegate{
                var p=PointFromForm(activePoint,null);var config=osc.Config;
                if(!(p.Res?config.Res:config.Tx))throw new Exception("对应发送目标没有开启。");
                var ctx=ExampleContext(show.Selected,Clock.Now);var r=ctx.Raw;r.Title=editing.Name;r.Ms=p.Ms;r.Total=editing.DurationMs;ctx.Raw=r;ctx.Event="point";
                var msg=ctx.Create(p.Path,p.Args);
                ConfirmOscTest(p.Res,msg,"这会立即触发设备，即使标记已停用或未到时间。");
            });
        }
        void JumpDemo(){
            if(demo==null||!HasTrack)return;
            var r=show.Raw(show.Selected,Clock.Now);
            if(r.Title!=editing.Name||CueBook.Length(r)!=editing.DurationMs)return;
            demo.GoTo(show.Selected,editCursor);scrollHead.IsChecked=true;
        }
        void WaveHelp(){
            MessageBox.Show(this,"单击定位编辑光标，双击或右键加点。拖动标记改时间，滚轮缩放，下方缩略条平移。M 在可信播放头处加点，未锁定时可手动定位。\n\n"+
                "切页会保留草稿。点击「添加到库」或「应用修改」确认，Ctrl+S 保存库。撤销先放弃草稿，再次点击才撤销上一次库修改。Esc 优先停发，再取消读取或试听。\n\n"+
                "选择 RES 动作后只填层号、列号和需要的数值。「同刻复制」可叠加指令。零点标记用于装歌后首次播放，请核实每个零点。\n\n"+
                "库按完整歌名和曲长精确匹配。波形按原始毫秒显示，超长裁尾，不足留白。标为「波形时长待核」时请对照原音频。\n\n"+
                "触发前核对目标并在「触发库」选择范围。开启 OSC 后编辑锁定。模拟跳转只作用于演示。","波形打点");
        }
    }
}

