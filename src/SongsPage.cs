using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
namespace DeckTime {
    sealed partial class ConsoleView {
        readonly TextBlock[,] titleFields=new TextBlock[8,5];
        readonly Border[] titleCards=new Border[8];
        TextBox fullName,editName;
        TextBlock songOrigin,songNote,titleTable;
        Button songApply,songReset,songLoad,songBind,songClear,songSample,songReload;
        int nameIndex=-1,nameSerial=-1;
        void SongsPage(){
            var p=pages[6];Ui.PageTop(p,"歌曲名称","按曲目来源读取歌名。点击左侧通道查看全文，选中通道也可用于单路 RES 字幕。");
            songLoad=Ui.B(p,"导入歌名表",860,11,138,38,ImportTitles,"on");
            songSample=Ui.B(p,"存模板",1010,11,106,38,SaveTitles);
            songBind=Ui.B(p,"绑定本地设备库",1128,11,176,38,OpenLibrary);
            Ui.Box(p,0,81,802,44,Ui.Sub,Ui.Line,8);
            int[] columns={17,89,409,517,662,795};string[] headers={"通道","曲名","ID","歌名来源","状态"};
            for(int j=0;j<5;j++)Ui.T(p,headers[j],columns[j],93,columns[j+1]-columns[j]-5,14,Ui.Grey,true);
            for(int i=0;i<8;i++){
                int ix=i,y=132+i*55;
                titleCards[i]=Ui.Box(p,0,y,802,51,Ui.Panel,Ui.Line,7);
                for(int j=0;j<5;j++)titleFields[i,j]=Ui.T(p,"",columns[j],y+15,columns[j+1]-columns[j]-10,j==1?15:14,Ui.White,j<2,j==0||j==2);
                var button=Ui.B(p,"",0,y,802,51,delegate{Select(ix);},"flat");
                System.Windows.Automation.AutomationProperties.SetName(button,"选择第 "+(ix+1)+" 路曲目");
            }
            Ui.Box(p,821,81,483,487,Ui.Panel,Ui.Line,11);
            songOrigin=Ui.T(p,"",844,101,434,15,Ui.Green,true);
            fullName=Ui.Entry(p,"",844,137,435,93,512,false);
            fullName.IsReadOnly=true;fullName.FontSize=18;fullName.FontWeight=FontWeights.SemiBold;
            fullName.TextWrapping=TextWrapping.Wrap;fullName.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            fullName.ToolTip="支持中文及中英混排，可以选中复制。";
            songNote=Ui.Info(p,"",845,247,437,78,13,Ui.Grey,22);
            Ui.Bar(p,844,332,433);Ui.T(p,"当前曲目临时名称",845,354,334,16,Ui.White,true);
            editName=Ui.Entry(p,"",844,390,435,39,384,false);
            editName.ToolTip="手动补充或更正中文名，换歌自动清除。";
            songReset=Ui.B(p,"恢复来源名",845,447,128,39,delegate{SetName(true);},"dark");
            songApply=Ui.B(p,"应用临时名称",1107,447,172,39,delegate{SetName(false);},"on");
            Ui.Info(p,"临时名称优先于设备库和歌名表。换歌、重新连接或清除后失效。歌名用于匹配 OSC 规则，不会写回碟机。",844,501,436,62,13,Ui.Grey,21);
            Ui.Box(p,0,588,1304,74,Ui.Darker,Ui.Line,9);
            titleTable=Ui.T(p,"",18,599,793,14,Ui.Text,true);
            Ui.T(p,"无设备库标题时，按组、来源机号、介质槽和曲目 ID 匹配 UTF-8 表。微调备注不会代替歌名。",18,628,835,13,Ui.Grey);
            songClear=Ui.B(p,"移除歌名表",853,606,132,38,delegate{show.Titles=null;RefreshLocks();Notice("已移除歌名表。");},"dark");
            songReload=Ui.B(p,"重新读取",999,606,120,38,Retry);
            Ui.B(p,"OSC / RES   →",1133,606,150,38,delegate{Navigate(7);},"on");
        }
        void SongsLocks(){
            bool can=!busy&&osc==null&&output==null;
            songLoad.IsEnabled=can;songClear.IsEnabled=can&&show.Titles!=null;
            songSample.IsEnabled=!busy&&output==null;songBind.IsEnabled=can&&input!=null;
            songReload.IsEnabled=can&&input!=null;
            titleTable.Text=show.Titles==null?"未载入歌名表  ·  优先使用设备库或 TCNet 标题":"歌名表    "+show.Titles.FileName+"    ·    "+show.Titles.Count+" 条";
        }
        void UpdateSongs(double now){
            for(int i=0;i<8;i++){
                Reading r=show.Raw(i,now);bool chosen=show.Selected==i;
                string color=i<show.Split?Ui.Green:Ui.Blue;
                titleCards[i].Background=Ui.C(chosen?(i<show.Split?"#13332F":"#183048"):Ui.Panel);
                titleCards[i].BorderBrush=Ui.C(chosen?color:Ui.Line);
                Ui.Write(titleFields[i,0],show.Name(i),color);
                Ui.Write(titleFields[i,1],r.Title.Length>0?r.Title:r.HasSong?"未取得歌名":"—",r.Title.Length>0?Ui.White:Ui.Dim);
                Ui.Write(titleFields[i,2],r.Track==0?"—":r.Track.ToString(),Ui.Grey);
                Ui.Write(titleFields[i,3],r.TitleOrigin.Length>0?r.TitleOrigin:"—",Ui.Grey);
                Ui.Write(titleFields[i,4],r.Reason,r.Sending?Ui.Green:r.Online?Ui.Yellow:Ui.Dim);
                if(!chosen)continue;
                Ui.Write(songOrigin,show.Name(i)+"    /    "+(r.Model.Length==0?"等待设备":r.Model)+"    ·    "+(r.TitleOrigin.Length==0?"待歌名":r.TitleOrigin),color);
                string view=r.Title.Length>0?r.Title:r.HasSong?"未取得歌名":"尚无曲目";
                if(fullName.Text!=view)fullName.Text=view;
                songNote.Text="来源机 "+r.Source+"     槽 "+r.Slot+"     曲目 ID "+(r.Track>0?r.Track.ToString():"—")+"\n"+
                    (r.Detail.Length>0?r.Detail:r.Title.Length>0?"选中上方歌名可复制。此名称可直接用于 OSC 的 {title} 参数和歌曲筛选。":
                    "仅有时间包不能还原曲名。可绑定对应设备库、导入歌名表，或接收 OSC 字符串。");
                if(nameIndex!=i||nameSerial!=r.SongSerial){nameIndex=i;nameSerial=r.SongSerial;editName.Text="";}
                bool can=r.HasSong&&r.StatusFresh&&!r.UnconfirmedTime&&!busy&&osc==null&&output==null;
                editName.IsEnabled=songApply.IsEnabled=can;
                songReset.IsEnabled=can&&(r.TitleOrigin=="手动"||r.TitleOrigin=="OSC");
            }
        }
        void SetName(bool clear){
            if(nameIndex<0||nameIndex!=show.Selected||osc!=null||output!=null)return;
            string text=TitleText.Clean(editName.Text);
            if(!clear&&text.Length==0){Notice("请输入歌名。");return;}
            if(!show.Decks[nameIndex].OverrideName(nameSerial,clear?"":text,"手动")){Notice("曲目已改变，请重新核对。");return;}
            editName.Text="";detailTime=0;Notice(clear?"已恢复当前曲目的来源名称。":"已应用本次装载的临时歌名。");
        }
        void ImportTitles(){
            Guard(delegate{
                var file=Pick("选择歌名表","UTF-8 歌名表|*.csv");
                if(file==null)return;
                var table=TitleIndex.Load(file);
                show.Titles=table;RefreshLocks();detailTime=0;Notice("已载入 "+table.Count+" 条歌名，用于补充缺少的标题。");
            });
        }
        internal static bool CanExportTitle(Reading r){
            if(!r.HasSong||!r.StatusFresh||r.UnconfirmedTime||r.Track==0||r.Slot<0||r.Slot>9)return false;
            if(r.Slot==2||r.Slot==3||r.Slot==4)return r.Source>=1&&r.Source<=(r.Slot==4?255:6);
            // TCNet can legitimately provide an ID without a physical media slot.
            return r.Source>=0&&r.Source<=6;
        }
        void SaveTitles(){
            Guard(delegate{
                var file=NewFile("保存八路当前歌名模板","csv","UTF-8 歌名表");if(file==null)return;
                var set=new HashSet<string>();
                using(var w=new StreamWriter(new FileStream(file,FileMode.CreateNew),new UTF8Encoding(true))){
                    w.WriteLine("Bank,Source,Slot,TrackID,Title");
                    for(int i=0;i<8;i++){
                        var r=show.Raw(i,Clock.Now);if(!CanExportTitle(r))continue;
                        var key=TitleIndex.Key(show.Split,r);if(!set.Add(key))continue;
                        string s=r.Title.Length==0?"填写歌名":r.Title;
                        if("=+-@".IndexOf(s[0])>=0)s="'"+s;
                        w.WriteLine(key+",\""+s.Replace("\"","\"\"")+"\"");
                    }
                    if(set.Count==0)w.WriteLine("#A,1,3,101,填写歌名");
                }
                Notice("已保存 UTF-8 标题模板。请核对真实介质 ID 后再使用。");
            });
        }
    }
}

