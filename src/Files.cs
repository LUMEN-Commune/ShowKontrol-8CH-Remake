using System;
using System.Net;
using System.IO;
using System.Windows;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Text;
using Microsoft.Win32;

namespace DeckTime {
    sealed partial class ConsoleView {
        string Pick(string title,string filter){
            var d=new OpenFileDialog{CheckFileExists=true,Multiselect=false,Title=title,Filter=filter,RestoreDirectory=true};
            return d.ShowDialog(this)==true?d.FileName:null;
        }
        string NewFile(string title,string ext,string display){
            var d=new SaveFileDialog{Title=title,AddExtension=true,DefaultExt=ext,Filter=display+"|*."+ext,
                FileName="DeckTime8-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"."+ext,OverwritePrompt=false,RestoreDirectory=true};
            if(d.ShowDialog(this)!=true)return null;
            if(File.Exists(d.FileName)){Warn("此文件已存在。为保留原件，请换一个文件名。");return null;}
            return d.FileName;
        }
        void SaveConfig(){
            Guard(delegate{
                var s=Collect(true);string f=NewFile("保存配置，不含曲目表或设备库","dt8","DeckTime 8 配置");
                if(f!=null){s.Save(f);Notice("已保存配置，重新载入时不会自动发送。曲目表和设备库需另行载入。");}
            });
        }
        void OpenConfig(){
            if(input!=null||output!=null||busy||osc!=null||arming||exitPending)return;
            Guard(delegate{
                string path=Pick("载入配置","DeckTime 8 配置|*.dt8");if(path==null)return;
                var s=Setup.Load(path);bool again=demo!=null;EndInputs();show.Cues=null;show.Titles=null;
                Apply(s);if(again)demo=new Rehearsal(show,true);RefreshLocks();
                Notice(ConfigNotice(s));
            });
        }
        void SaveTemplate(){
            Guard(delegate{
                string f=NewFile("保存当前曲目表模板","csv","UTF-8 曲目表");if(f==null)return;
                var lines=new List<string>{"Bank,Source,Slot,TrackID,Start,TrimMs,Label"};var used=new HashSet<string>();
                for(int i=0;i<8;i++){
                    Reading r=show.Decks[i].Read(Clock.Now);
                    if(r.Track==0||r.TrackType!=1||!r.HasSong||r.Slot<2||r.Slot>4||r.Source<1||r.Source>(r.Slot==4?255:6))continue;
                    string key=(i<show.Split?"A":"B")+","+r.Source+","+r.Slot+","+r.Track;
                    if(!used.Add(key))continue;
                    var t=trims[i].Read(rate);
                    lines.Add(key+","+t.Start+","+t.Fine+","+t.Label.Replace(',',' '));
                }
                if(lines.Count==1)lines.Add("#A,1,3,101,01:00:00:00,0,示例");
                using(var w=new StreamWriter(new FileStream(f,FileMode.CreateNew),new UTF8Encoding(true)))foreach(string row in lines)w.WriteLine(row);
                Notice("模板已保存。请用同一导出介质上的实际曲目 ID 和起码填写。");
            });
        }
        void OpenMap(){
            Guard(delegate{
                string f=Pick("载入曲目起码表","UTF-8 曲目表|*.csv");if(f==null)return;
                var cues=SetList.Load(f,rate);show.Cues=cues;RefreshLocks();Notice("已载入 "+cues.Count+" 条曲目起码，匹配后优先使用。");
            });
        }
        void ExportLog(){
            Guard(delegate{
                string f=NewFile("导出本次运行记录","txt","运行记录");if(f==null)return;
                using(var w=new StreamWriter(new FileStream(f,FileMode.CreateNew),new UTF8Encoding(true))){
                    w.WriteLine("DeckTime 8 · 1.3.0");w.WriteLine(counters.Text);w.WriteLine(diagnosis.Text);
                    lock(messages)foreach(var row in journal)w.WriteLine(row);
                }
                Notice("运行记录已保存。未写入原始包或音频。");
            });
        }
        async void ExportTone(){
            if(busy||output!=null){Notice("请先停止输出。");return;}
            string f=NewFile("导出 10 秒八声道 LTC，仅接专用解码器","wav","八声道 LTC 测试信号");if(f==null)return;
            busy=true;RefreshLocks();var r=rate;
            try{
                int[] starts=new int[8];for(int i=0;i<8;i++)starts[i]=r.Parse("0"+(i+1)+":00:00:00");
                await Task.Run(delegate{WaveSample.Write(f,r,10,8,48000,starts);});
                Notice("已导出 8 声道，起点为 01–08 小时。请勿接入音箱或耳机。");
            }catch(Exception ex){Warn(ex.Message);}
            finally{busy=false;RefreshLocks();}
        }
        async void DoCheck(){
            if(busy||output!=null){Notice("请先停发后自检。");return;}
            busy=true;RefreshLocks();metadataInfo.Text="正在验证八路计时和本机回环…";
            string result;
            try{result=await Task.Run(delegate{return SelfTest.Run();});Log(result);}
            catch(Exception ex){result="自检未通过 · "+ex.GetBaseException().Message;Log(result);}
            finally{busy=false;RefreshLocks();}
            metadataInfo.Text=result;
        }
        sealed class Binding:LocalCatalog {
            public string Parent;
            public WaveData Wave(TrackEntry entry,Action<string> report=null){
                return Library.Envelope(entry,delegate(string path){
                    string file=Path.Combine(Parent,path.Substring(9).Replace('/','\\'));
                    using(var f=new LocalPart(file))return WaveAudio.FromAnalysis(f,entry.Duration*1000,entry.Title);
                },report);
            }
            public GridData Grid(uint id) {
                TrackEntry entry;
                if(!Entries.TryGetValue(id,out entry))throw new IOException("绑定的设备库中找不到对应曲目。");
                if(!Library.SafePath(entry.Path))throw new IOException("该曲目有标题但没有分析网格。");
                string file=Path.Combine(Parent,entry.Path.Substring(9).Replace('/','\\'));
                using(var f=new LocalPart(file))return Library.Anlz(f,entry.Title,entry.Duration,"本地网格");
            }
        }
        readonly Dictionary<string,Binding> local=new Dictionary<string,Binding>();
        readonly string[] matched=new string[8];
        readonly bool[] loading=new bool[8];
        int localEpoch;
        void DisconnectLocal(){
            foreach(var b in local.Values)foreach(var d in show.Decks)d.ClearLocal(b);
            local.Clear();Array.Clear(matched,0,8);localEpoch++;
        }
        string MediaKey(Reading r){return (r.Index<show.Split?"A":"B")+"."+r.Source+"."+r.Slot;}
        bool RetryLocal(int i){
            Reading r=show.Decks[i].Read(Clock.Now);
            Binding b;
            if(!local.TryGetValue(MediaKey(r),out b)||input==null||input.MediaEpoch(r)!=b.Disc)return false;
            if(loading[i]){Notice("正在读取本地设备库，请稍候。");return true;}
            matched[i]=null;UseLibrary(i,r);
            Notice(show.Decks[i].HasManualGrid(r.SongSerial)?"保留手动网格，已请求重读本地分析波形。":"已请求重读本地网格和分析波形。");return true;
        }
        async void OpenLibrary(){
            if(busy||output!=null||input==null)return;
            Reading at=show.Decks[show.Selected].Read(Clock.Now);
            if(!at.Online||at.TrackType!=1||at.Source<1||at.Source>6||(at.Slot!=2&&at.Slot!=3)||!at.HasSong) {
                Warn("先选中一台已载入 rekordbox USB 或 SD 曲目的 2000 或 3000 系列碟机。");return;
            }
            string f=Pick("绑定 "+show.Name(at.Index)+" 所用介质的本地副本",@"设备库 export.pdb|export.pdb");if(f==null)return;
            string key=MediaKey(at);
            if(input==null)return;
            int disc=input.MediaEpoch(at);
            var src=new FileInfo(f);
            var dir=src.Directory;
            if(!src.Name.Equals("export.pdb",StringComparison.OrdinalIgnoreCase)||dir==null||
               !dir.Name.Equals("rekordbox",StringComparison.OrdinalIgnoreCase)||dir.Parent==null||
               !dir.Parent.Name.Equals("PIONEER",StringComparison.OrdinalIgnoreCase)){Warn(@"请保持 PIONEER\rekordbox\export.pdb 和 PIONEER\USBANLZ 的目录结构。");return;}
            int epoch=localEpoch;busy=true;RefreshLocks();
            try{
                var lib=await Task.Run(delegate{
                    using(var fpart=new LocalPart(f)){
                        return new Binding{Parent=dir.Parent.FullName,Disc=disc,Entries=Library.ReadPdb(fpart,delegate{return closing;},null)};
                    }
                });
                if(epoch!=localEpoch||closing)return;
                if(input==null||input.MediaEpoch(at)!=disc||show.Decks[at.Index].SongIdentity!=at.SongSerial)throw new IOException("曲目已切换，请重新核对。");
                if(!lib.Entries.ContainsKey(at.Track))throw new IOException("当前曲目不在该库内。为避免误配，未绑定。");
                if(!Ask("绑定 "+key+" 到该库？\n请确认它是相同介质的副本。\n\n当前曲目 #"+at.Track+"   "+lib.Entries[at.Track].Title+
                        "\n共 "+lib.Entries.Count+" 首。不同介质可能出现相同 ID。"))return;
                if(input==null||!input.BindCatalog(at,lib))throw new IOException("曲目或介质已更换，请在来源机重新确认后绑定。");
                local[key]=lib;
                for(int i=0;i<matched.Length;i++)if(matched[i]!=null&&matched[i].StartsWith(key+".",StringComparison.Ordinal))matched[i]=null;
                nextLocal=0;
                Notice("已绑定 "+key+"，该来源加载曲目后自动匹配网格。");
            }catch(Exception ex){Warn(ex.GetBaseException().Message);}
            finally{busy=false;RefreshLocks();}
        }
        void UnbindLibrary(){
            if(local.Count==0){Notice("当前没有设备库绑定。");return;}
            string cleared=String.Join("、",local.Keys);
            DisconnectLocal();
            Notice("已解除 "+cleared+" 的本地库绑定并清除对应数据。手动网格保留。");
        }
        bool CurrentBinding(int epoch,string key,Binding b,Reading at){
            Binding current;
            return !closing&&epoch==localEpoch&&input!=null&&input.MediaEpoch(at)==b.Disc&&
                local.TryGetValue(key,out current)&&current==b&&show.Decks[at.Index].SongIdentity==at.SongSerial;
        }
        async void UseLibrary(int i,Reading at) {
            if(loading[i]||!at.Online||at.Track==0||at.TrackType!=1||at.Mode==0||at.Mode==2||!at.HasSong)return;
            string key=MediaKey(at);
            Binding b;if(!local.TryGetValue(key,out b))return;
            if(input==null||b.Disc!=input.MediaEpoch(at)){
                local.Remove(key);foreach(var d in show.Decks)d.ClearLocal(b);
                Log(key+" 介质已更换，已解除旧设备库绑定。");return;
            }
            string id=key+"."+at.Track+"."+at.SongSerial;
            if(matched[i]==id)return;
            if(!input.BindCatalog(at,b))return;
            int epoch=localEpoch;loading[i]=true;matched[i]=id;
            try{
                TrackEntry entry;
                if(!b.Entries.TryGetValue(at.Track,out entry))throw new IOException("未找到匹配当前曲目的设备库条目。");
                var deck=show.Decks[i];
                if(!Library.SafePath(entry.Path)){Log(show.Name(i)+" 本地设备库未提供分析文件，保留标题和已知曲长。");return;}
                if(!at.Model.Contains("3000")&&!deck.HasManualGrid(at.SongSerial)){
                    try{
                        var data=await Task.Run(delegate{return b.Grid(at.Track);});
                        if(!CurrentBinding(epoch,key,b,at))return;
                        if(deck.LoadBoundGrid(at,b,data))Log(show.Name(i)+" 本地网格已匹配 #"+at.Track);
                        else if(!deck.HasManualGrid(at.SongSerial))Log(show.Name(i)+" 本地网格不符，请检查碟机、介质或曲目。");
                    }catch(Exception ex){
                        if(!CurrentBinding(epoch,key,b,at))return;
                        Log(show.Name(i)+" 本地网格 · "+ex.GetBaseException().Message);
                    }
                }
                var notes=new List<string>();
                var w=await Task.Run(delegate{return b.Wave(entry,notes.Add);});
                if(!CurrentBinding(epoch,key,b,at))return;
                foreach(var note in notes)Log(show.Name(i)+" · "+note);
                if(w!=null&&!deck.SetWave(at.SongSerial,w,b))Log(show.Name(i)+" 本地分析波形与当前曲长不符。");
            }catch(Exception ex){if(CurrentBinding(epoch,key,b,at))Log(show.Name(i)+" 本地设备库 · "+ex.GetBaseException().Message);}
            finally{loading[i]=false;}
        }
        async void ImportGrid(int i) {
            if(output!=null||demo!=null||busy)return;
            Reading r=show.Decks[i].Read(Clock.Now);
            string f=Pick("为 "+show.Name(i)+" 选择曲目 #"+r.Track+" 的节拍数据","网格或经典设备库|*.dat;export.pdb;*.bin");if(f==null)return;
            busy=true;RefreshLocks();int epoch=localEpoch;
            try{
                var g=await Task.Run(delegate{
                    if(!f.EndsWith(".bin",StringComparison.OrdinalIgnoreCase))return Library.FromLocal(f,r.Track);
                    using(var part=new LocalPart(f))return DbReply.Read(part.Get(0,checked((int)part.Size)));
                });
                if(epoch!=localEpoch||closing)return;
                if(!Ask("将此网格用于 "+show.Name(i)+"  当前曲目 #"+r.Track+"？\n"+g.Title+"\n"+g.Count+" 拍，首拍在 "+g.Times[0]+" ms。请确认与这首歌相符。"))return;
                if(!show.Decks[i].LoadGrid(r.Track,r.Source,r.Slot,r.SongSerial,g))throw new IOException("当前曲目、拍号或 BPM 与所选网格不符，未应用网格。");
                Notice(show.Name(i)+" 已载入 "+g.Count+" 拍，等待下一拍锁定。");
            }catch(Exception ex){Warn(ex.GetBaseException().Message);}
            finally{busy=false;RefreshLocks();}
        }
    }
}

