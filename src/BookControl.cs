using System;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
namespace DeckTime {
    sealed partial class ConsoleView {
        static string MainLibrary {get{return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"DeckTime8.dt8lib");}}
        void BootBook(){
            if(!File.Exists(MainLibrary))return;
            try{
                string hash;var read=CueBook.Read(MainLibrary,out hash);SetBook(read,MainLibrary,hash,false);
                Log("已载入程序目录内的触发库，共 "+read.Count+" 首。OSC 未启动。");
            }catch(Exception e){Notice("触发库未载入，原文件未修改。"+e.GetBaseException().Message);}
        }
        Dictionary<string,string> prevAudio;
        SongRecord undoTarget,undoOriginal;
        int undoPoint;
        bool prevChanged;
        string undoAction="";
        bool CrossSongUndo {get{return undoTarget!=null&&(!HasTrack||editing.Name!=undoTarget.Name||editing.DurationMs!=undoTarget.DurationMs);}}
        string UndoDescription(bool brief){
            if(undoTarget==null)return "没有可撤销的库修改。";
            return "撤销「"+(brief?TitleText.Short(undoTarget.Name,11):undoTarget.Name)+"」"+undoTarget.LengthText+" · "+undoAction;
        }
        void UpdateUndo(){
            undoButton.IsEnabled=MayEdit&&(edited||prevBook!=null);
            undoButton.Content=edited?"撤草稿":"撤销";
            undoButton.ToolTip=edited?"仅放弃当前草稿，保留已应用的库修改。":UndoDescription(false);
        }
        void ChangeBook(CueBook next,SongRecord target,string action,SongRecord original=null) {
            prevAudio=new Dictionary<string,string>(attachedAudio);
            undoTarget=target;undoAction=action;undoOriginal=original;
            undoPoint=!CrossSongUndo||original!=null&&original==editing?activePoint:0;
            prevChanged=bookChanged;
            prevBook=show.Book;show.Book=next;bookChanged=true;detailTime=0;
            foreach(var song in pendingWaves.Keys.ToArray())
                if(!pendingWaves[song].Current||!Registered(song)&&prevBook.Find(song.Name,song.DurationMs)!=song)pendingWaves.Remove(song);
            UpdateUndo();
        }
        void SetBook(CueBook book,string file,string hash,bool changed){
            StopPreview();show.Book=book;prevBook=null;prevAudio=null;attachedAudio.Clear();bookPath=file;savedHash=hash;
            undoTarget=undoOriginal=null;pendingWaves.Clear();
            pinned=false;waveUnit=-1;bookChanged=changed;edited=false;untracked=null;
            waveFill=true;findSong.Text="";waveFill=false;
            SetEditing(null,false,0,true);RefreshLibrary();RefreshLocks();
        }
        void UndoEdit(){
            if(!MayEdit)return;
            if(edited){DiscardDraft();return;}
            if(prevBook==null)return;
            string description=UndoDescription(false);
            bool changeEditor=!CrossSongUndo;
            var previous=prevBook;prevBook=null;bookChanged=prevChanged;show.Book=previous;
            if(prevAudio!=null){attachedAudio.Clear();foreach(var pair in prevAudio)attachedAudio[pair.Key]=pair.Value;prevAudio=null;}
            if(changeEditor){
                StopPreview();
                var prior=undoOriginal??previous.Find(editing.Name,editing.DurationMs);
                if(prior!=null){
                    SetEditing(prior,pinned,undoPoint,undoOriginal!=null);
                    var restored=Array.Find(prior.Points,p=>p.Id==undoPoint);
                    if(restored!=null)editCursor=restored.Ms;
                }
                else{SetEditing(null,false,0,true);untracked=null;waveUnit=-1;}
            }
            undoTarget=undoOriginal=null;
            RefreshLibrary();detailTime=0;Notice("已"+description);
        }
        CueBook IncludePendingWaves(out CueBook undoAfterSave){
            undoAfterSave=prevBook;
            CaptureWave(show.Raw(show.Selected,Clock.Now));
            if(pendingWaves.Count==0)return show.Book;
            var rows=(SongRecord[])show.Book.Songs.Clone();bool changed=false;
            var undoWaves=new Dictionary<SongRecord,SongRecord>();
            for(int i=0;i<rows.Length;i++){
                var row=rows[i];var wave=PendingWave(row);
                if(row.Peaks!=null||wave==null)continue;
                rows[i]=row.WithWave(wave.Data);changed=true;
                // Only the envelope merged by this save is independent of
                // the undoable action. Keep the original row's cue list.
                var before=prevBook==null?null:prevBook.Find(row.Name,row.DurationMs);
                if(before!=null&&before.Peaks==null)
                    undoWaves[before]=before==row?rows[i]:before.WithWave(wave.Data);
            }
            if(undoWaves.Count>0)
                undoAfterSave=new CueBook(prevBook.Songs.Select(s=>undoWaves.ContainsKey(s)?undoWaves[s]:s).ToArray());
            return changed?new CueBook(rows):show.Book;
        }
        bool SaveBook(bool copy) {return MayEdit&&FlushPoint()&&SaveAppliedBook(copy);}
        bool SaveAppliedBook(bool copy) {
            if(!MayEdit)return false;
            try{
                string path=bookPath;
                string expected=savedHash;
                if(copy||String.IsNullOrEmpty(path)){
                    if(!copy&&!File.Exists(MainLibrary))path=MainLibrary;
                    else {
                        var dialog=new SaveFileDialog{Filter="DeckTime 歌曲触发库|*.dt8lib",FileName="DeckTime8-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".dt8lib",
                            Title="保存独立歌曲触发库",DefaultExt=".dt8lib",OverwritePrompt=false,RestoreDirectory=true};
                        if(dialog.ShowDialog(this)!=true)return false;
                        path=dialog.FileName;
                        if(File.Exists(path))throw new IOException("请选择新文件名。原库会保留。");
                    }
                    expected="";
                }
                CueBook undoAfterSave;
                var toSave=IncludePendingWaves(out undoAfterSave);
                if(!bookChanged&&!copy&&expected!=""&&toSave==show.Book){Notice("当前库已经保存。");return true;}
                savedHash=toSave.Save(path,expected);bookPath=path;bookChanged=false;prevChanged=true;
                if(toSave!=show.Book){
                    prevBook=undoAfterSave;
                    if(Registered(editing))editing=toSave.Find(editing.Name,editing.DurationMs);
                    string name=editSong.Text,length=editLength.Text;
                    show.Book=toSave;pendingWaves.Clear();RefreshLibrary();
                    if(page==9){editSong.Text=name;editLength.Text=length;}
                }
                WaveLocks();detailTime=0;
                Notice("已保存 "+show.Book.Count+" 首、"+show.Book.Markers+" 个标记 · "+Path.GetFileName(path));return true;
            }catch(Exception e){Warn("库未保存，请尝试「另存为」。\n"+e.GetBaseException().Message);return false;}
        }
        bool ConfirmBook(){
            if(edited&&!Ask("波形页有未应用的草稿。放弃这份草稿并继续？\n选「否」保留草稿，可回到波形页确认。"))return false;
            if(!bookChanged)return true;
            var reply=MessageBox.Show(this,"歌曲触发库有未保存的修改。需要先保存吗？\n选择「否」会放弃本次尚未保存的标记。","DeckTime 8 · 歌曲库",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Yes);
            if(reply==MessageBoxResult.Cancel)return false;
            return reply==MessageBoxResult.No||SaveAppliedBook(false);
        }
        bool AllowBookExit(){
            if(bookChanged||edited||loadingWave){
                if(osc!=null)EndOsc();if(output!=null)EndSend();
                if(CancelWaveRead())return false;
                if(busy){Notice("请等待当前本地操作完成。");return false;}
                return ConfirmBook();
            }
            return true;
        }
        void SwitchBook(bool loadFile){
            if(!MayEdit||!ConfirmBook())return;
            if(!loadFile){SetBook(CueBook.Empty,"","",false);Notice("已切换到空白库。原文件保留。");return;}
            Guard(delegate{
                var f=Pick("打开歌曲触发库","DeckTime 歌曲触发库|*.dt8lib");if(f==null)return;
                string hash;var read=CueBook.Read(f,out hash);SetBook(read,f,hash,false);
                Notice("已载入 "+read.Count+" 首，共 "+read.Markers+" 条 OSC。");
            });
        }
        void RefreshLibrary(SongRecord selected=null){
            if(songsList==null)return;
            if(selected==null)selected=RowSong();
            var term=findSong.Text.Trim();var book=show.Book;
            var rows=book.Songs.Where(s=>term==""||s.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)
                .OrderBy(s=>s.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(s=>s.DurationMs).Select(s=>new Row{Song=s}).ToList();
            waveFill=true;
            try{
                songsList.ItemsSource=rows;
                int n=rows.FindIndex(x=>x.Song==selected||selected!=null&&x.Song.Name==selected.Name&&x.Song.DurationMs==selected.DurationMs);
                songsList.SelectedIndex=n<0?(rows.Count>0?0:-1):n;
                if(songsList.SelectedIndex>=0)songsList.ScrollIntoView(songsList.SelectedItem);
            }finally{waveFill=false;}
            bookTotals.Text=book.Count+" 首   ·   "+book.Markers+" 个标记   ·   "+book.Active+" 启用";
            BookSelection();LibraryState(proof?5210:Clock.Now);
        }
        void BookSelection(){
            var selected=RowSong();editSong.Text=selected==null?"":selected.Name;editLength.Text=selected==null?"":selected.LengthText;
            libraryStrip.Update(selected==null?null:selected.Peaks,0.45,true,selected==null?0:selected.DurationMs,
                selected==null?0:selected.WaveDurationMs,selected==null?0:selected.PeakRateHz);WaveLocks();
        }
        SongRecord RowSong(){var row=songsList==null?null:songsList.SelectedItem as Row;return row==null?null:row.Song;}
        void LibraryState(double now){
            var r=show.Raw(show.Selected,now);
            var live=show.Book.Match(r);
            var sources=new List<string>();
            for(int j=0;j<8;j++){
                var k=show.Book.Match(show.Raw(j,now));
                if(k!=null)sources.Add(show.Name(j)+" ("+k.EnabledCount+")");
            }
            string source=r.HasSong&&CueBook.Length(r)>0&&r.Title!=""?r.Title+"    "+Clock.Duration(r.Total):"等待完整歌名和时长";
            bookState.Text=TitleText.Short("当前 "+show.Name(show.Selected)+"    "+source,44)+"\n"+(live==null?"未匹配。可加入当前碟机或导入本地音频。":"已匹配 "+live.Points.Length+" 个标记，按「编辑波形与触发点」修改。");
            bookPathText.Text=(edited?"波形草稿未应用    ":"")+(bookChanged?"● 未保存    ":"")+(bookPath==""?"未命名库   /   首次保存默认放在程序旁的 DeckTime8.dt8lib":Path.GetFileName(bookPath));
            bookPathText.IsHitTestVisible=true;bookPathText.ToolTip=bookPath;
            bookMatch.Text=sources.Count==0?"没有命中项，歌名或曲长不符时不会触发":"已匹配的机位和启用点数    "+String.Join("     ",sources);
        }
        void OpenRow(){
            var song=RowSong();if(song==null||loadingWave)return;
            if(edited&&song==editing){Navigate(8);return;}
            if(!FlushPoint())return;
            StopPreview();SetEditing(song,true,0,true);Navigate(8);
        }
        void RegisterCurrent(){
            if(!MayEdit||!FlushPoint())return;
            var r=show.Raw(show.Selected,Clock.Now);int len=CueBook.Length(r);
            if(!r.Online||!r.HasSong||r.Title==""||len<=0){Notice("请先取得歌名与曲长。也可手填条件或导入音频。");return;}
            var w=show.Decks[show.Selected].Wave(r.SongSerial);
            var row=show.Book.Match(r);
            if(row==null){
                row=new SongRecord{Name=r.Title,DurationMs=len};if(w!=null)row=row.WithWave(w);row.Prepare();
                ChangeBook(show.Book.Replace(null,row),row,"加入当前碟机");
            }else if(row.Peaks==null&&w!=null){
                var updated=row.WithWave(w);ChangeBook(show.Book.Replace(row,updated),updated,"加入波形");row=updated;
            }
            findSong.Text="";RefreshLibrary(row);FollowInput();Navigate(8);
        }
        void RenameSong(){
            if(!MayEdit||RowSong()==null||!FlushPoint())return;
            Guard(delegate{
                var old=RowSong();var data=PendingWave(old);
                var basis=old.Peaks==null&&data!=null?old.WithWave(data.Data):old;
                var row=basis.Retitle(editSong.Text,OscContext.TimeMs(editLength.Text));
                if(row.Name==old.Name&&row.DurationMs==old.DurationMs)return;
                if(old.DurationMs!=row.DurationMs&&!Ask("调整曲长会改变匹配条件。标记和波形保留原毫秒位置，超长部分裁尾，不足处留白。继续？"))return;
                ChangeBook(show.Book.Replace(old,row),row,"更新条件",old);
                string file;if(attachedAudio.TryGetValue(LiveKey(old),out file)){attachedAudio.Remove(LiveKey(old));attachedAudio[LiveKey(row)]=file;}
                if(editing==old)SetEditing(row,pinned,0,true);
                findSong.Text="";RefreshLibrary(row);
            });
        }
        void RemoveSong(){
            var old=RowSong();
            if(!MayEdit||old==null||!FlushPoint()||!Ask("从本次工作库移除「"+old.Name+"」及其 "+old.Points.Length+" 条标记？\n不删除任何音频文件。"))return;
            ChangeBook(show.Book.Replace(old,null),old,"移除歌曲");attachedAudio.Remove(LiveKey(old));if(editing==old)FollowInput();RefreshLibrary();
        }
        void ManualTrack(){
            if(!MayEdit||!FlushPoint())return;
            Guard(delegate{
                var row=new SongRecord{Name=editSong.Text.Trim(),DurationMs=OscContext.TimeMs(editLength.Text)};
                row.Prepare();ChangeBook(show.Book.Replace(null,row),row,"新建歌曲");findSong.Text="";RefreshLibrary(row);SetEditing(row,true,0,true);Navigate(8);
            });
        }
        void ImportExample(){
            if(!MayEdit||!ConfirmBook())return;
            SetBook(ExampleBook(),"","",true);Notice("演示库已载入。开启 OSC 前请核对目标与标记。");
        }
        internal static CueBook ExampleBook(){
            var list=new List<SongRecord>();
            foreach(int k in new[]{0,1,2,4}){
                int i=k==1?0:k;bool next=k==1;int seconds=Rehearsal.Duration(i);
                string name=next?Rehearsal.Alternate[i]:Rehearsal.Titles[i];
                var wave=RehearsalWave.For(i,next,name,seconds,Rehearsal.Tempos[i]);
                var items=new List<SongPoint>();
                int col=next?1:2;
                items.Add(new SongPoint{Id=1,Ms=0,Kind=0,Clip=col,Layer=2,Label=next?"天空 · 主画面":"海岸 · 主画面"});
                int[] timings=next?new[]{2600,5350,18400,22000,48800,49000}:new[]{15600,37150,66000,88500,88500,135230,162700,211520,252350};
                int id=2;
                foreach(int t in timings){
                    if(t>=seconds*1000)continue;
                    bool net=id==3||id==6;
                    items.Add(new SongPoint{Id=id,Ms=t,Kind=net?-1:0,Layer=2,Clip=id%2==0?1:2,Enabled=false,
                        Path=net?"/show/{deck}/cue":"",Args=net?"i:"+id:"",Label=net?"OSC · 段落 "+id:"切换画面 "+id});id++;
                }
                var row=new SongRecord{Name=name,DurationMs=seconds*1000,Points=items.ToArray()}.WithWave(wave);row.Prepare();list.Add(row);
            }
            return new CueBook(list.ToArray());
        }
        async void PickWave(bool attach){
            if(!MayEdit||!FlushPoint())return;
            var current=attach?editing:null;
            if(attach&&current==null)return;
            string f=Pick(attach?"选择同一首歌的音频或分析文件":"新增歌曲并生成波形","音频或分析文件|*.wav;*.mp3;*.flac;*.m4a;*.dat;*.ext;*.2ex");
            if(f==null)return;
            int serial=waveSerial,unit=show.Selected;bool strict=attach&&!pinned;
            StopPreview();loadingWave=true;stopDecoding=false;RefreshLocks();Notice("正在本机读取波形，不会上传或播放音频。");
            try{
                int percent=-1;
                var wave=await Task.Run(delegate{return WaveAudio.Read(f,delegate{return stopDecoding||closing;},delegate(int n){
                    if(n>=percent+10){percent=n;Dispatcher.BeginInvoke(new Action(delegate{if(loadingWave&&!stopDecoding){toast="波形读取 "+n+"%     Esc 取消";toastUntil=Clock.Now+1500;}}));}
                });});
                if(stopDecoding)throw new OperationCanceledException();
                if(closing||osc!=null)return;
                if(strict&&(unit!=show.Selected||serial!=show.Decks[unit].SongIdentity||editing!=current))throw new Exception("装载曲目已变化，未应用波形。");
                if(wave==null||wave.Peaks==null||wave.Peaks.Length<2)throw new Exception("没有找到可用的波形数据。");
                if(current==null&&wave.DurationMs<=0)throw new Exception("该分析文件未给出时长。请先加入碟机曲目或手填曲名和时长，再在波形页导入。");
                if(current!=null&&wave.DurationMs>0&&Math.Abs(wave.DurationMs-current.DurationMs)>1000)
                    throw new Exception("所选音频时长 "+Clock.Duration(wave.DurationMs)+" 与当前曲目 "+current.LengthText+" 相差超过 1 秒。请作为新曲导入并核对版本。");
                var basis=current??show.Book.Find(wave.Title,wave.DurationMs);
                if(basis!=null&&!Ask("把「"+Path.GetFileName(f)+"」波形关联到「"+basis.Name+"」 "+basis.LengthText+"？\n保留已有标记和匹配时长。"+
                    (wave.Estimated?"波形时长待核，请与原音频比对。":"原始波形 "+Clock.Duration(wave.DurationMs)+"，超长裁尾，不足留白。")))return;
                if(osc!=null||closing||stopDecoding)return;
                if(strict&&(unit!=show.Selected||serial!=show.Decks[unit].SongIdentity||editing!=current))throw new Exception("装载已变化，关联已取消。");
                var row=(basis??new SongRecord{Name=wave.Title,DurationMs=wave.DurationMs}).WithWave(wave);
                if(basis==null)row.Prepare();
                var existing=Registered(basis)?basis:null;
                ChangeBook(show.Book.Replace(existing,row),row,basis==null?"导入歌曲":"关联波形");
                if(!wave.Origin.StartsWith("rekordbox",StringComparison.OrdinalIgnoreCase))attachedAudio[LiveKey(row)]=f;
                else attachedAudio.Remove(LiveKey(row));
                findSong.Text="";RefreshLibrary(row);SetEditing(row,true,0,true);Navigate(8);
                Notice("已生成 "+wave.Peaks.Length.ToString("N0")+" 个峰值。请核对触发库中的歌名和碟机曲长。");
            }catch(OperationCanceledException){Notice("已取消波形读取。");}
            catch(Exception ex){Warn(ex.GetBaseException().Message);}
            finally{loadingWave=false;RefreshLocks();detailTime=0;}
        }
        bool CancelWaveRead(){
            if(!loadingWave)return false;
            stopDecoding=true;Notice("正在取消波形读取。");return true;
        }
        bool previewReady;
        int PreviewLimit(){
            if(!HasTrack)return 0;
            int source=editing.WaveDurationMs;
            return source>0?Math.Min(source,editing.DurationMs):editing.DurationMs;
        }
        bool PreviewAllowed(){
            return page==8&&MayEdit&&output==null&&HasTrack&&attachedAudio.ContainsKey(LiveKey(editing));
        }
        int PreviewSample(double at){
            // An opening/seek can transiently report zero before reaching a
            // nonzero cursor. Do not turn that into a first-play action.
            return at>=0&&at<PreviewLimit()&&(at>=1||editCursor==0)?(int)at:-1;
        }
        int PreviewPosition(){
            if(!previewReady||preview==null||!PreviewAllowed())return -1;
            return PreviewSample(preview.Position.TotalMilliseconds);
        }
        bool CanListen(){
            return PreviewAllowed()&&(preview==null||previewReady)&&(localPlaying||editCursor>=0&&editCursor<PreviewLimit());
        }
        void UpdateListen(){
            listenAudio.Content=localPlaying?"暂停试听":preview!=null&&!previewReady?"打开中…":"试听";
            listenAudio.IsEnabled=CanListen();
        }
        void StopPreview(){
            localPlaying=previewReady=false;
            if(preview!=null){
                var player=preview;preview=null;
                try{try{player.Stop();}finally{player.Close();}}catch(Exception ex){Log("无法关闭本地试听。"+ex.Message);}
            }
            UpdateListen();
        }
        bool PreviewStillAttached(string key,string path){
            string current;
            return PreviewAllowed()&&LiveKey(editing)==key&&attachedAudio.TryGetValue(key,out current)&&current==path;
        }
        void StartPreview(MediaPlayer player,string key,string path){
            if(preview!=player)return;
            if(!PreviewStillAttached(key,path)||!CanListen()){StopPreview();return;}
            try{
                player.Position=TimeSpan.FromMilliseconds(editCursor);player.Play();localPlaying=true;
                scrollHead.IsChecked=true;UpdateListen();
            }catch(Exception ex){StopPreview();Notice("无法开始试听。"+ex.Message);}
        }
        void PlayLocal(){
            if(!CanListen())return;
            string key=LiveKey(editing),path=attachedAudio[key];
            try{
                if(localPlaying){
                    preview.Pause();localPlaying=false;
                    int at=PreviewPosition();
                    if(at<0)StopPreview();else editCursor=at;
                    UpdateListen();return;
                }
                if(preview!=null){StartPreview(preview,key,path);return;}
                LocalPart.VerifyLocal(path);var player=new MediaPlayer();preview=player;player.Volume=.18;
                player.MediaOpened+=delegate{
                    if(preview!=player)return;
                    previewReady=true;StartPreview(player,key,path);
                };
                player.MediaEnded+=delegate{if(preview==player){StopPreview();editCursor=0;}};
                player.MediaFailed+=delegate{if(preview==player){StopPreview();Notice("Windows 无法试听此文件，波形和标记仍可使用。");}};
                UpdateListen();markNow.IsEnabled=false;
                player.Open(new Uri(path,UriKind.Absolute));
            }catch(Exception ex){StopPreview();Warn(ex.GetBaseException().Message);}
        }
        bool WaveKeys(KeyEventArgs e){
            if(page!=8&&page!=9)return false;
            bool hit=true;var key=e.Key;
            if(key==System.Windows.Input.Key.Escape&&page==8&&osc==null&&output==null&&(edited||preview!=null)){
                if(!e.IsRepeat){
                    if(preview!=null)StopPreview();
                    else DiscardDraft();
                }
            }else if(key==System.Windows.Input.Key.S&&Keyboard.Modifiers==ModifierKeys.Control)SaveBook(false);
            else if(page!=8||Keyboard.FocusedElement is TextBox||Keyboard.FocusedElement is ComboBox)return false;
            else if(key==System.Windows.Input.Key.M&&!e.IsRepeat)InsertNow();
            else if(key==System.Windows.Input.Key.Space&&!e.IsRepeat)PlayLocal();
            else if(key==System.Windows.Input.Key.Delete&&cueList.IsKeyboardFocusWithin&&!e.IsRepeat)DeletePoint();
            else if(key==System.Windows.Input.Key.Left||key==System.Windows.Input.Key.Right)MoveCursor(editCursor+
                (key==System.Windows.Input.Key.Left?-1:1)*(Keyboard.Modifiers==ModifierKeys.Shift?100:10),true);
            else hit=false;
            if(hit)e.Handled=true;return hit;
        }
    }
}

