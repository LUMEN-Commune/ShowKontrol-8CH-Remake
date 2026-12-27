using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Threading;
namespace DeckTime {
    sealed partial class ConsoleView {
        WavePlot chart;
        TextBlock waveTitle,waveState,liveTime,zoomText,pointCount,pointType,quickDescription,bookTotals,bookState,bookPathText,bookMatch,pointIndicator;
        TextBox stampField,markerName,layerField,clipField,valueField,pathField,argField,findSong,editSong,editLength;
        ComboBox waveDeck,operation,libraryMode;
        CheckBox enabledPoint,repeatPoint,scrollHead;
        ListBox cueList,songsList;
        Button newPoint,markNow,commitCue,copyCue,eraseCue,tryCue,rebind,fitSong,listenAudio,waveToggle,storeButton,
               importWave,openShelf,saveShelf,exportShelf,demoShelf,newShelf,attachLive,renameTrack,removeTrack,openTrack,importTrack,createTrack,
               alignMedia,undoButton;
        Canvas pointPane;
        TextBlock clipTitle;
        WaveMini libraryStrip;
        int activePoint,editCursor,waveUnit=-1,waveSerial=-1;
        bool pinned,edited,bookChanged,waveFill,loadingWave,localPlaying;
        SongRecord editing,untracked;
        BorrowedWave borrowed;
        WaveData lastWave {get{return borrowed!=null&&borrowed.Current?borrowed.Data:null;}}
        CueBook prevBook;
        string bookPath="",savedHash="";
        MediaPlayer preview;
        readonly Dictionary<string,string> attachedAudio=new Dictionary<string,string>();
        volatile bool stopDecoding;
        string LiveKey(SongRecord row){return row.Name+"|"+row.DurationMs;}
        bool MayEdit { get{return !loadingWave&&!busy&&!closing&&!exitPending&&!arming&&!AnyStopping&&osc==null;} }
        ListBox Rows(Canvas panel,int x,int y,int width,int height,bool isBook){
            var list=Ui.Place(panel,new ListBox{Background=Ui.C(Ui.Darker),BorderThickness=new Thickness(0),Foreground=Ui.C(Ui.White),FontSize=13,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(0)},x,y,width,height);
            ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            ScrollViewer.SetCanContentScroll(list,true);
            VirtualizingPanel.SetIsVirtualizing(list,true);VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
            var template=@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
              <Grid Height='35' Margin='5,0'><Grid.ColumnDefinitions><ColumnDefinition Width='110'/><ColumnDefinition Width='*'/><ColumnDefinition Width='135'/></Grid.ColumnDefinitions>
              <TextBlock VerticalAlignment='Center' FontFamily='Consolas' FontSize='14' Foreground='#72E6C8' Text='{Binding When}'/>
              <TextBlock Grid.Column='1' Text='{Binding Name}' TextTrimming='CharacterEllipsis' VerticalAlignment='Center' ToolTip='{Binding Name}'/>
              <TextBlock Grid.Column='2' Text='{Binding Tag}' TextTrimming='CharacterEllipsis' TextAlignment='Right' VerticalAlignment='Center' Foreground='#B3C9EB'/>
              </Grid></DataTemplate>";
            if(isBook)template=template.Replace("Height='35'","Height='40'").Replace("Width='135'","Width='159'");
            list.ItemTemplate=(DataTemplate)XamlReader.Parse(template);
            list.ItemContainerStyle=(Style)XamlReader.Parse(@"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListBoxItem'>
             <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
              <Border Name='bg' Background='#0D1724' BorderBrush='#213045' BorderThickness='0,0,0,1' Padding='6,0'>
              <ContentPresenter/></Border><ControlTemplate.Triggers>
               <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bg' Property='Background' Value='#1C3047'/></Trigger>
               <Trigger Property='IsSelected' Value='True'><Setter TargetName='bg' Property='Background' Value='#18433F'/><Setter TargetName='bg' Property='BorderBrush' Value='#49AE99'/></Trigger>
              </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>");
            return list;
        }
        public sealed class Row {
            public SongPoint Point;public SongRecord Song;
            public string When{get{return Point==null?Song.LengthText:Clock.Duration(Point.Ms);}}
            public string Name{get{return Point==null?Song.Name:(!Point.Enabled?"[停] ":"")+(Point.Label!=""?Point.Label:Point.Operation);}}
            public string Tag{get{return Point==null?(Song.Peaks!=null?"有波形    ":"时间轴    ")+Song.Points.Length+" 点":
                (Point.Res?"RES":"OSC")+"   "+(Point.Repeat?"↻ ":"")+"#"+Point.Id;}}
        }
        void WavePage(){
            var p=pages[8];
            waveDeck=Ui.Combo(p,new[]{"通道 01","通道 02","通道 03","通道 04","通道 05","通道 06","通道 07","通道 08"},0,6,119,40);
            waveDeck.SelectionChanged+=delegate{
                if(waveFill||updating||waveDeck.SelectedIndex<0)return;
                int n=waveDeck.SelectedIndex;
                if(FlushPoint()){
                    Select(n);if(show.Selected==n)FollowInput();
                }
                if(show.Selected!=n){waveFill=true;waveDeck.SelectedIndex=show.Selected;waveFill=false;}
            };
            waveTitle=Ui.T(p,"",135,0,548,20,Ui.White,true);waveTitle.IsHitTestVisible=true;
            waveState=Ui.T(p,"",136,29,568,13,Ui.Grey);
            rebind=Ui.B(p,"跟随碟机",704,5,111,40,FollowInput,"dark");
            importWave=Ui.B(p,"导入波形",826,5,110,40,delegate{PickWave(true);});
            storeButton=Ui.B(p,"保存库",946,5,105,40,delegate{SaveBook(false);},"on");
            Ui.B(p,"触发库",1061,5,96,40,delegate{Navigate(9);},"dark");
            waveToggle=Ui.B(p,"开启 OSC",1167,5,137,40,ToggleOsc,"action");
            chart=Ui.Place(p,new WavePlot(),0,62,1304,210);
            chart.Seeked=delegate(int ms){MoveCursor(ms,true);};
            chart.AddAt=delegate(int ms){MoveCursor(ms,true);InsertPoint(ms);};
            chart.Picked=PickMark;chart.Moved=DragMark;
            Ui.Box(p,0,282,1304,53,Ui.Panel,Ui.Line,9);
            liveTime=Ui.T(p,"00:00.000",14,297,153,20,Ui.White,true,true);
            scrollHead=Ui.Switch(p,"跟随播放",168,293,116,true);
            Ui.B(p,"−",293,292,43,34,delegate{chart.Zoom(0.5);},"dark");
            zoomText=Ui.T(p,"1×",338,299,72,15,Ui.Text,true,true,TextAlignment.Center);
            Ui.B(p,"+",411,292,43,34,delegate{chart.Zoom(2);},"dark");
            fitSong=Ui.B(p,"全曲",461,292,70,34,delegate{chart.Fit();},"dark");
            listenAudio=Ui.B(p,"试听",543,292,89,34,PlayLocal,"dark");listenAudio.ToolTip="空格试听本次关联的本地音频，Esc 停止。试听不会发送 OSC。";
            alignMedia=Ui.B(p,"模拟跳转",641,292,102,34,JumpDemo,"dark");alignMedia.ToolTip="模拟碟机跳到编辑光标，永不控制真实 CDJ。";
            markNow=Ui.B(p,"播放头打点  M",751,292,148,34,InsertNow);
            markNow.ToolTip="在可信的碟机位置或本地试听位置加点。等待网格或位置过期时可改用编辑光标。";
            newPoint=Ui.B(p,"＋ 光标处加点",910,292,153,34,delegate{InsertPoint(editCursor);},"on");
            undoButton=Ui.B(p,"撤销",1074,292,75,34,UndoEdit,"dark");
            Ui.B(p,"操作说明",1161,292,129,34,WaveHelp,"dark");
            Ui.Box(p,0,348,509,314,Ui.Panel,Ui.Line,10);
            pointCount=Ui.T(p,"标记",16,362,270,16,Ui.White,true);
            copyCue=Ui.B(p,"同刻复制",293,356,111,34,CopyPoint,"dark");
            eraseCue=Ui.B(p,"移除",413,356,81,34,DeletePoint,"dark");
            cueList=Rows(p,12,399,484,250,false);
            cueList.SelectionChanged+=delegate{
                if(waveFill)return;
                Row row=cueList.SelectedItem as Row;
                if(row!=null)PickMark(row.Point.Id);
            };
            Ui.Box(p,521,348,783,314,Ui.Panel,Ui.Line,10);
            pointPane=Ui.Pane(p,521,348,783,253);
            Canvas e=pointPane;
            pointType=Ui.T(e,"新标记",17,14,168,16,Ui.White,true);
            enabledPoint=Ui.Switch(e,"启用",193,8,96,true);repeatPoint=Ui.Switch(e,"回跳重触发",303,8,150);
            Ui.T(e,"备注",460,14,46,13,Ui.Grey);markerName=Ui.Entry(e,"",506,8,260,33,128,false);markerName.ToolTip="标记备注，可留空。";
            Ui.Chip(e,"曲内时间",17,54);Ui.Chip(e,"动作",199,54);Ui.Chip(e,"图层",430,54);
            clipTitle=Ui.T(e,"素材列",518,54,83,13,Ui.Grey,true);
            Ui.Chip(e,"值 / 文字",609,54);
            stampField=Ui.Entry(e,"00:00.000",17,78,166,36,13);
            var commands=ResQuick.Names.Select(t=>"RES  ·  "+t).ToList();commands[6]="RES  ·  定位到当前进度";commands.Add("自定义  ·  OSC");commands.Add("自定义  ·  RES");
            operation=Ui.Combo(e,commands.ToArray(),199,78,215,36);
            layerField=Ui.Entry(e,"2",430,78,75,36,6);
            clipField=Ui.Entry(e,"1",518,78,76,36,6);
            valueField=Ui.Entry(e,"",609,78,157,36,512,false);
            quickDescription=Ui.T(e,"",18,124,747,13,Ui.Grey);
            pathField=Ui.Entry(e,"",17,149,749,36,512);pathField.FontSize=14;
            argField=Ui.Entry(e,"",17,196,749,36,1024,false);
            foreach(var tb in new[]{stampField,markerName,layerField,clipField,valueField,pathField,argField})tb.TextChanged+=delegate{ChangedCue();};
            operation.SelectionChanged+=delegate{ChangedCue();};enabledPoint.Click+=delegate{ChangedCue();};repeatPoint.Click+=delegate{ChangedCue();};
            pointIndicator=Ui.T(p,"",539,615,405,13,Ui.Grey);
            tryCue=Ui.B(p,"试发本点",963,608,129,39,TestPoint,"dark");
            commitCue=Ui.B(p,"应用修改",1104,608,182,39,ApplyPoint,"action");
            LoadPoint(null);
        }
        void BookPage(){
            var p=pages[9];Ui.PageTop(p,"歌曲触发库","按完整歌名和曲长自动匹配。换机位也能沿用，时长不同则分开。");
            newShelf=Ui.B(p,"新建库",784,9,102,39,delegate{SwitchBook(false);},"dark");
            openShelf=Ui.B(p,"打开库",897,9,111,39,delegate{SwitchBook(true);});
            saveShelf=Ui.B(p,"保存库",1019,9,112,39,delegate{SaveBook(false);},"action");
            exportShelf=Ui.B(p,"另存为",1142,9,162,39,delegate{SaveBook(true);});
            Ui.Box(p,0,80,774,502,Ui.Panel,Ui.Line,10);
            bookTotals=Ui.T(p,"",18,99,358,16,Ui.White,true);
            findSong=Ui.Entry(p,"",410,92,343,37,160,false);findSong.ToolTip="输入歌名搜索";
            Ui.T(p,"搜索",358,101,50,13,Ui.Grey);
            Ui.Bar(p,18,143,731);
            Ui.T(p,"曲长",25,154,95,13,Ui.Grey);Ui.T(p,"歌名",134,154,220,13,Ui.Grey);Ui.T(p,"波形   /   标记数",564,154,162,13,Ui.Grey,true,false,TextAlignment.Right);
            songsList=Rows(p,14,182,745,385,true);
            songsList.SelectionChanged+=delegate{if(!waveFill)BookSelection();};
            songsList.MouseDoubleClick+=delegate{OpenRow();};
            findSong.TextChanged+=delegate{if(!waveFill)RefreshLibrary();};
            Ui.Box(p,790,80,514,502,Ui.Panel,Ui.Line,10);
            Ui.T(p,"歌曲匹配条件",810,98,285,17,Ui.White,true);
            libraryStrip=Ui.Place(p,new WaveMini(),998,98,282,24);
            Ui.Chip(p,"歌名",811,146);Ui.Chip(p,"曲长  分:秒.毫秒",1122,146);
            editSong=Ui.Entry(p,"",810,171,298,39,384,false);editLength=Ui.Entry(p,"",1121,171,162,39,13);
            renameTrack=Ui.B(p,"更新条件",810,227,112,37,RenameSong);
            removeTrack=Ui.B(p,"移除",936,227,95,37,RemoveSong,"dark");
            openTrack=Ui.B(p,"编辑波形与触发点",1050,227,232,37,OpenRow,"on");
            Ui.Bar(p,810,285,470);
            Ui.T(p,"新增歌曲",811,305,288,16,Ui.White,true);
            attachLive=Ui.B(p,"加入当前碟机",810,346,157,39,RegisterCurrent,"on");
            importTrack=Ui.B(p,"导入音频",978,346,141,39,delegate{PickWave(false);});
            createTrack=Ui.B(p,"手填歌名时长",1130,346,152,39,ManualTrack,"dark");
            bookState=Ui.Info(p,"",812,399,464,64,13,Ui.Grey,22);
            Ui.Bar(p,810,466,470);
            Ui.T(p,"库触发范围",811,489,123,14,Ui.Text,true);
            libraryMode=Ui.Combo(p,new[]{"关闭库触发","选中一路","全部八路"},940,480,166,37);
            libraryMode.SelectedIndex=1;
            libraryMode.SelectionChanged+=delegate{if(!updating&&libraryMode.SelectedIndex>=0&&osc==null)show.BookMode=libraryMode.SelectedIndex;};
            demoShelf=Ui.B(p,"载入演示库",1120,480,161,37,ImportExample,"dark");
            Ui.T(p,"仅在 OSC 开启后按已匹配的标记发出，试听不会触发。",812,537,465,13,Ui.Yellow);
            Ui.Box(p,0,598,1304,64,Ui.Darker,Ui.Line,8);
            bookPathText=Ui.T(p,"",16,607,710,14,Ui.Text,true);
            bookMatch=Ui.T(p,"",16,633,1024,13,Ui.Green);
            Ui.B(p,"查看当前波形",1082,610,204,39,delegate{FollowInput();Navigate(8);},"on");
        }
    }
}

