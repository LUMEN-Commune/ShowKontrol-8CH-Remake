using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Documents;

namespace DeckTime {
    static class Ui {
        public const string BG="#0A1019",Panel="#121C29",Darker="#0E1723",Line="#253345",White="#F2F6FA",Text="#DCE6F0",
            Grey="#98AAC0",Dim="#768BA4",Green="#58E8C6",Blue="#83B7FF",Yellow="#FFCB75",Red="#FF818B",Sub="#1B2636",Clear="#00000000";
        public const string Regular="Microsoft YaHei UI",Mono="Consolas";
        static readonly Dictionary<string,Brush> BrushesByHex=new Dictionary<string,Brush>();
        public static Brush C(string color) {
            Brush b;if(BrushesByHex.TryGetValue(color,out b))return b;
            b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));b.Freeze();BrushesByHex[color]=b;return b;
        }
        public static T Place<T>(Canvas canvas,T item,double x,double y,double w,double h) where T:FrameworkElement {
            Canvas.SetLeft(item,x);Canvas.SetTop(item,y);item.Width=w;item.Height=h;canvas.Children.Add(item);return item;
        }
        public static Canvas Pane(Canvas p,double x,double y,double w,double h){return Place(p,new Canvas(),x,y,w,h);}
        public static Border Box(Canvas panel,double x,double y,double w,double h,string fill,string rim=Clear,double corner=9) {
            return Place(panel,new Border{CornerRadius=new CornerRadius(corner),Background=C(fill),BorderThickness=new Thickness(rim==Clear?0:1),BorderBrush=C(rim)},x,y,w,h);
        }
        public static TextBlock T(Canvas p,string text,double x,double y,double w,double size=14,string color=Text,bool bold=false,bool mono=false,TextAlignment align=TextAlignment.Left) {
            var t=new TextBlock{Text=text,Foreground=C(color),FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                TextAlignment=align,FontFamily=new FontFamily(mono?Mono:Regular),TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false};
            return Place(p,t,x,y,w,Math.Ceiling(1.6*size)+2);
        }
        public static TextBlock Info(Canvas p,string text,double x,double y,double w,double h,double size=14,string color=Grey,double space=24) {
            var t=T(p,text,x,y,w,size,color);t.TextWrapping=TextWrapping.Wrap;t.LineHeight=space;t.Height=h;t.TextTrimming=TextTrimming.None;return t;
        }
        public static void Write(TextBlock t,string value,string color=null) {
            if(t.Text!=value)t.Text=value;if(color!=null&&t.Foreground!=C(color))t.Foreground=C(color);
        }
        public static Button B(Canvas p,string title,double x,double y,double w,double h,Action action,string style="") {
            var b=Place(p,new Button{Content=title},x,y,w,h);
            if(action!=null)b.Click+=delegate{action();};ColorButton(b,style);return b;
        }
        public static void ColorButton(Button b,string style) {
            string fg=Text,bg="#1E2A3A",line="#324257";
            switch(style) {
                case "flat": fg=Grey;bg=line=Clear;break;
                case "on": fg=Green;bg="#153832";line="#255A51";break;
                case "action": fg="#072D28";bg=line=Green;break;
                case "live":fg="#270B12";bg=line=Red;break;
                case "dark":fg=Grey;bg=Darker;line=Line;break;
                case "warn":fg=Yellow;bg="#322D24";line="#594930";break;
            }
            b.Foreground=C(fg);b.Background=C(bg);b.BorderBrush=C(line);
        }
        public static ComboBox Combo(Canvas c,string[] values,double x,double y,double w,double h=36) {
            var box=Place(c,new ComboBox(),x,y,w,h);
            foreach(string s in values)box.Items.Add(s);
            if(box.Items.Count>0)box.SelectedIndex=0;
            box.SelectionChanged+=delegate{box.ToolTip=box.SelectedItem;};
            box.PreviewMouseWheel+=delegate(object s,MouseWheelEventArgs e){if(!box.IsDropDownOpen)e.Handled=true;};
            return box;
        }
        public static TextBox Entry(Canvas c,string text,double x,double y,double w,double h=36,int max=48,bool mono=true) {
            var box=Place(c,new TextBox{Text=text,MaxLength=max,FontFamily=new FontFamily(mono?Mono:Regular),FontSize=mono?16:14},x,y,w,h);
            box.GotKeyboardFocus+=delegate{box.SelectAll();};return box;
        }
        public static CheckBox Switch(Canvas c,string text,double x,double y,double w,bool on=false) {
            return Place(c,new CheckBox{Content=text,IsChecked=on},x,y,w,30);
        }
        public static Border Dot(Canvas c,double x,double y,double diameter,string color){return Box(c,x,y,diameter,diameter,color,Clear,diameter/2);}
        public static TextBlock Tag(Canvas c,string text,double x,double y,double w,string fg,string bg) {
            Box(c,x,y,w,25,bg,Clear,5);return T(c,text,x,y+3,w,12,fg,true,false,TextAlignment.Center);
        }
        public static void PageTop(Canvas c,string name,string intro) {
            T(c,name,0,1,675,25,White,true);
            T(c,intro,0,41,1080,14,Grey);
        }
        public static void Bar(Canvas c,double x,double y,double w){Box(c,x,y,w,1,Line,Clear,0);}
        public static void Sep(Canvas c,double x,double y,double h){Box(c,x,y,1,h,Line,Clear,0);}
        public static void Glyph(Canvas c,string geometry,double x,double y,double w,double h,string fill) {
            Place(c,new Path{Data=Geometry.Parse(geometry),Fill=C(fill),Stretch=Stretch.Fill,IsHitTestVisible=false},x,y,w,h);
        }
        public static void Mark(Canvas c,double x,double y,double size) {
            double t=size/40;
            Box(c,x,y,size,size,Green,Clear,10*t);
            Glyph(c,"M0,3 L6,0 6,20 0,23Z M10,5 L16,2 16,17 10,20Z M20,2 L26,0 26,20 20,23Z",x+8*t,y+9*t,24*t,22*t,"#0C2828");
        }
        public static void Chip(Canvas c,string text,double x,double y) {
            T(c,text,x,y,340,13,Grey,true);
        }
        static bool TryInt(TextBox b,int min,int max,out int v) {
            return Int32.TryParse(b.Text.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out v)&&v>=min&&v<=max;
        }
        public static void KeepInt(TextBox b,int min,int max) {
            b.Tag=Int(b,min,max,"初始值");
            b.TextChanged+=delegate{int v;if(TryInt(b,min,max,out v))b.Tag=v;};
        }
        public static int Int(TextBox b,int min,int max,string name,bool active=true) {
            int v;if(TryInt(b,min,max,out v))return v;
            if(!active&&b.Tag is int){
                int previous=(int)b.Tag;b.Text=previous.ToString(CultureInfo.InvariantCulture);return previous;
            }
            throw new FormatException(name+" 应为 "+min+" 到 "+max+" 之间的整数。");
        }
    }
    sealed class DeckTile {
        readonly Canvas p;
        readonly Border rim,led;readonly WaveMini wave;
        readonly TextBlock number,model,state,songName,clock,caption,speed,label,master,air,route;
        readonly Border[] bars=new Border[4];
        readonly Button hit;
        public DeckTile(Canvas host,int i,Action action) {
            p=Ui.Pane(host,(i%4)*329,(i/4)*197+213,317,185);
            rim=Ui.Box(p,0,0,317,185,Ui.Panel,Ui.Line,11);
            number=Ui.T(p,"A1",17,14,42,19,Ui.Green,true,true);
            model=Ui.T(p,"等待连接",59,15,143,13,Ui.Text,true);
            state=Ui.T(p,"",198,15,101,13,Ui.Grey,true,false,TextAlignment.Right);
            led=Ui.Dot(p,47,22,5,Ui.Dim);
            songName=Ui.T(p,"",17,37,283,16,Ui.Text,true);
            clock=Ui.T(p,"--:--:--:--",16,61,270,30,Ui.White,true,true);
            route=Ui.T(p,"",266,70,33,13,Ui.Green,true,false,TextAlignment.Right);
            caption=Ui.T(p,"",18,99,183,12,Ui.Grey);
            speed=Ui.T(p,"",196,99,102,14,Ui.Grey,false,true,TextAlignment.Right);
            wave=Ui.Place(p,new WaveMini(),18,116,280,24);
            for(int j=0;j<4;j++)bars[j]=Ui.Box(p,18+15*j,149,11,8,Ui.Line,Ui.Clear,2);
            label=Ui.T(p,"",91,143,102,14,Ui.Text,true,true);
            master=Ui.T(p,"M",194,143,27,13,Ui.Yellow,true,true,TextAlignment.Right);
            air=Ui.T(p,"ON AIR",224,143,74,13,Ui.Dim,true,true,TextAlignment.Right);
            hit=Ui.B(p,"",0,0,317,185,action,"flat");hit.ToolTip="选择此路预览。单路已开启时可确认切换送出源。";
            System.Windows.Automation.AutomationProperties.SetName(hit,"选择通道 "+(i+1));
        }
        public void Refresh(string name,bool groupA,Reading source,Reading signal,Rate fps,bool selected,bool targeted,bool sending,double now,byte[] peaks,int points,int waveDurationMs=0,double peakRateHz=0) {
            string accent=groupA?Ui.Green:Ui.Blue;
            rim.Background=Ui.C(selected?(groupA?"#102A2B":"#14283E"):Ui.Panel);
            rim.BorderBrush=Ui.C(selected?accent:Ui.Line);
            rim.BorderThickness=selected?new Thickness(1.75):new Thickness(1);
            Ui.Write(number,name,source.Online||selected?accent:Ui.Grey);
            led.Background=Ui.C(source.Online?(signal.Sending?Ui.Green:Ui.Yellow):"#4D6076");
            Ui.Write(model,source.Model.Length>0?source.Model:"等待碟机",source.Online?Ui.Text:Ui.Dim);
            Ui.Write(state,signal.Reason,signal.Sending?Ui.Green:source.Online?Ui.Yellow:source.Reason.Contains("冲突")?Ui.Red:Ui.Dim);
            string title=source.Title.Length>0?source.Title:source.HasSong?"未取得歌名":source.Online?"等待装载":"—";
            if(songName.Text!=title)hit.ToolTip=title+(source.Title.Length>0?"  ·  "+source.TitleOrigin:"")+"\n点击选台，歌曲页可查看全文。";
            Ui.Write(songName,title,source.Title.Length>0?Ui.White:Ui.Dim);
            Ui.Write(clock,source.Online?fps.Frame(fps.At(signal.Ms)).ToString():"--:--:--:--",source.Online?(selected?accent:Ui.White):"#536578");
            Ui.Write(route,sending?"TX":points>0?"◆":targeted?"•":"",sending?Ui.Green:points>0?Ui.Yellow:Ui.Dim);
            string desc=source.Online?(source.Track>0?"#"+source.Track+"   ·   ":"")+source.Method:source.Address.Length>0?"信号已中断":"—";
            Ui.Write(caption,desc,source.Estimated?Ui.Yellow:Ui.Grey);
            Ui.Write(speed,source.Online?String.Format(CultureInfo.InvariantCulture,"{0:+0.00;-0.00;0.00} %",100*(source.Speed-1)):"—");
            double fraction=source.Total>0 && source.Online?Clock.Clamp(source.Ms/source.Total,0,1):0;
            wave.Update(source.HasSong?peaks:null,fraction,groupA,CueBook.Length(source),waveDurationMs,peakRateHz);
            for(int j=0;j<4;j++)bars[j].Background=Ui.C(source.Online&&j+1==source.Bar?(now-source.LastBeat<95?Ui.White:accent):"#334456");
            Ui.Write(label,source.Bpm>0&&source.Online?source.Bpm.ToString("F1",CultureInfo.InvariantCulture)+" BPM":"— BPM",source.Online?Ui.Text:Ui.Dim);
            Ui.Write(master,source.Master?"M":"");
            Ui.Write(air,source.Air?"ON AIR":"",source.Air?Ui.Red:Ui.Dim);
        }
    }
}

