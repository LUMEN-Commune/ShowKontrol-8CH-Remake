using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DeckTime {
    public sealed class WaveMark {
        public int Ms,Id;
        public string Label;
        public bool Enabled,Res;
    }

    public sealed class WavePlot : FrameworkElement {
        public Action<int> Seeked,AddAt,Picked;
        public Action<int,int> Moved;
        public double ZoomLevel {get{return duration>0?duration/span:1;}}

        const double MarginX=14, Ruler=24, Flags=51, Overview=33, MinSpan=250;
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static readonly Typeface Mono=new Typeface("Consolas"), Sans=new Typeface("Microsoft YaHei UI");
        internal static SolidColorBrush Ink(string hex) {
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));b.Freeze();return b;
        }
        static LinearGradientBrush Tint(string edge,string mid) {
            var b=new LinearGradientBrush(Ink(edge).Color,Ink(mid).Color,90);
            b.EndPoint=new Point(.5,.5);b.StartPoint=new Point(.5,0);b.SpreadMethod=GradientSpreadMethod.Reflect;b.Freeze();return b;
        }
        static Pen Stroke(Brush ink,double width) {var p=new Pen(ink,width);p.Freeze();return p;}
        static readonly Brush Ground=Ink("#0B1420"),Rail=Ink("#142131"),Rule=Ink("#293B50"),
            GridLine=Ink("#1C2B3E"),Grey=Ink("#A3B5CB"),Dim=Ink("#8194AB"),Faint=Ink("#465A71"),
            Future=Tint("#A3D2FF","#4D8CCB"),Played=Tint("#9AFFDF","#26B99F"),
            Mint=Ink("#58E8C6"),White=Ink("#F2F6FA"),Amber=Ink("#FFCB75"),Shade=Ink("#A3060D16"),
            Purple=Ink("#CAAFFF"),Orange=Ink("#FFAA66"),VioletBg=Ink("#302842"),OrangeBg=Ink("#3C2B22"),
            MutedBg=Ink("#1A2637"),Ghost=Ink("#39223E50");
        static readonly Pen Frame=Stroke(Rule,1),WindowPen=Stroke(Mint,1);
        static readonly long[] Ticks={1,2,5,10,20,50,100,200,250,500,1000,2000,5000,10000,15000,
            20000,30000,60000,120000,300000,600000,900000,1800000,3600000,7200000,18000000,
            36000000,72000000,180000000,360000000,720000000,1800000000,3600000000};
        byte[] peaks;
        WaveMark[] marks=new WaveMark[0];
        readonly Dictionary<int,int> byId=new Dictionary<int,int>();
        int duration,waveDuration,play=-1,edit=-1,selected=-1;
        bool following;
        double start,span=1,peakRate;
        // The playhead and cursor are the only layers that change on normal transport ticks.
        DrawingGroup face,flags,strip;
        Geometry wave,mini;
        Size cachedSize;
        struct Group {public int First,End,Index;public double X;public Rect Label;}
        readonly List<Group> groups=new List<Group>();
        enum Gesture {None,Seek,Pan,Mark,OverviewSeek}
        Gesture gesture;
        int dragId,tapId,original,preview,lastSeek;
        double offset,downX;
        bool dragging;
        double Wide {get{return RenderSize.Width-2*MarginX;}}
        double Right {get{return RenderSize.Width-MarginX;}}
        double Lower {get{return RenderSize.Height-Overview;}}
        bool Ready {get{return Wide>=50&&Lower>Flags+15;}}

        public WavePlot() {
            Width=1304;Height=210;ClipToBounds=true;Focusable=true;
            System.Windows.Automation.AutomationProperties.SetName(this,"曲目波形与触发点");
            Unloaded+=delegate{Cancel();};
            IsEnabledChanged+=delegate{if(!IsEnabled)Cancel();};
            IsVisibleChanged+=delegate{if(!IsVisible)Cancel();};
        }
        public void Bind(byte[] peaks,int durationMs,WaveMark[] sortedMarkers,int waveDurationMs=0,double peakRateHz=0) {
            Cancel();
            int length=Math.Max(0,durationMs);
            // A late envelope for the same timeline must not reset the zoom or
            // transport. The editor calls Fit when switching tracks.
            bool changed=duration!=length;
            this.peaks=peaks;duration=length;waveDuration=waveDurationMs>0?waveDurationMs:length;
            peakRate=peakRateHz;
            if(changed){start=0;span=Math.Max(1,length);play=edit=selected=-1;following=false;}
            var list=new List<WaveMark>(sortedMarkers==null?0:sortedMarkers.Length);
            bool ordered=true;
            if(duration>0&&sortedMarkers!=null)foreach(var m in sortedMarkers) {
                if(m==null||m.Ms<0||m.Ms>duration||m.Id<=0)continue;
                if(list.Count>0&&list[list.Count-1].Ms>m.Ms)ordered=false;
                list.Add(new WaveMark{Ms=m.Ms,Id=m.Id,Enabled=m.Enabled,Res=m.Res,Label=m.Label});
            }
            if(!ordered)list.Sort(delegate(WaveMark a,WaveMark b){return a.Ms!=b.Ms?a.Ms.CompareTo(b.Ms):a.Id.CompareTo(b.Id);});
            marks=list.ToArray();byId.Clear();
            for(int i=0;i<marks.Length;i++)byId[marks[i].Id]=i;
            // Bind also supports replacing the contents of a buffer in place.
            strip=face=flags=null;groups.Clear();InvalidateVisual();
        }
        public void Update(int playMs,int cursorMs,int selectedId,bool follow) {
            int p=duration<=0||playMs<0?-1:Math.Min(duration,playMs);
            int c=duration<=0||cursorMs<0?-1:Math.Min(duration,cursorMs);
            bool pick=selected!=selectedId;
            if(play==p&&edit==c&&!pick&&following==follow)return;
            if(pick)flags=null;
            if(gesture==Gesture.None&&span<duration) {
                if(follow&&p>=0) {
                    // Page forward in sizeable steps to keep ruler labels still between pages.
                    if(p<start||p>start+.86*span)SetStart(p-.23*span);
                } else {
                    int index;
                    int target=pick&&byId.TryGetValue(selectedId,out index)?marks[index].Ms:(edit!=c?c:-1);
                    if(target>=0&&!Inside(target))SetStart(target-.5*span);
                }
            }
            play=p;edit=c;selected=selectedId;following=follow;InvalidateVisual();
        }
        public void Fit(){
            Cancel();start=0;span=Math.Max(1,duration);face=flags=null;InvalidateVisual();
        }
        public void Zoom(double factor) {
            int anchor=Inside(edit)?edit:Inside(play)?play:-1;
            ZoomAt(factor,anchor>=0?anchor:start+span/2,.5);
        }
        void ZoomAt(double factor,double at,double ratio) {
            if(duration<=0||factor<=0||Double.IsNaN(factor)||Double.IsInfinity(factor))return;
            double next=Clamp(span/factor,Math.Min(duration,MinSpan),duration);
            if(next==span)return;
            Cancel();span=next;start=Clamp(at-ratio*span,0,duration-span);
            face=flags=null;InvalidateVisual();
        }
        void SetStart(double ms) {
            ms=Clamp(ms,0,duration-span);
            if(start==ms)return;
            start=ms;face=flags=null;InvalidateVisual();
        }
        static double Clamp(double v,double min,double max){return Math.Min(max,Math.Max(min,v));}
        bool Inside(int ms){return ms>=0&&ms>=start&&ms<=start+span;}
        double X(int ms){return MarginX+(ms-start)/span*Wide;}
        double GlobalX(double ms){return MarginX+ms/duration*Wide;}
        double Ratio(double x){return Clamp((x-MarginX)/Wide,0,1);}
        int TimeAt(double x,bool total) {
            double ms=total?Ratio(x)*duration:start+Ratio(x)*span;
            return (int)Math.Round(Clamp(ms,0,duration),MidpointRounding.AwayFromZero);
        }

        // The ruler, marker positions, zoom and hit tests all remain in device
        // milliseconds. Intersect the visible interval with source time before
        // making columns. A short source ends in silence, never a repeated bin.
        internal static Geometry Envelope(byte[] data,Rect area,double from,double to,double step,double sourceMs=1,double peakRateHz=0) {
            if(data==null||data.Length==0||area.Width<=0||area.Height<=0||to<=from||sourceMs<=0)return null;
            int n=data.Length;
            bool timed=peakRateHz>0&&!Double.IsInfinity(peakRateHz);
            // A source rounded up to the next millisecond can end just beyond
            // its last complete bin. Clip that sliver instead of rescaling.
            if(timed)sourceMs=Math.Min(sourceMs,n*1000.0/peakRateHz);
            double begin=Math.Max(0,from),end=Math.Min(sourceMs,to);
            if(end<=begin)return Geometry.Empty;
            if(begin!=from||end!=to) {
                double pixelsPerMs=area.Width/(to-from);
                area=new Rect(area.X+(begin-from)*pixelsPerMs,area.Y,(end-begin)*pixelsPerMs,area.Height);
            }
            int columns=Math.Min(8192,Math.Max(1,(int)Math.Floor(area.Width/step)));
            // Multiply before division to preserve exact integer bin boundaries
            // at the crop point. Neither adjacent out-of-window bin may leak in.
            double first=timed?Math.Min(n,begin*peakRateHz/1000):begin*n/sourceMs;
            double last=timed?Math.Min(n,end*peakRateHz/1000):end*n/sourceMs;
            double width=area.Width/columns,unit=(last-first)/columns;
            double y=area.Y+area.Height*.5;
            var shape=new StreamGeometry();
            using(var g=shape.Open())for(int i=0;i<columns;i++) {
                int a=(int)Math.Floor(first+i*unit);
                int b=(int)Math.Ceiling(i+1==columns?last:Math.Min(last,first+(i+1)*unit));
                int max=0;
                for(int j=a;j<b;j++)if(data[j]>max)max=data[j];
                if(max==0)continue;
                double h=Math.Max(.5,max*area.Height/510),left=area.X+i*width,right=left+width*(step>2?.78:.90);
                g.BeginFigure(new Point(left,y-h),true,true);
                g.LineTo(new Point(right,y-h),false,false);g.LineTo(new Point(right,y+h),false,false);g.LineTo(new Point(left,y+h),false,false);
            }
            shape.Freeze();return shape;
        }
        static FormattedText Text(string s,Brush b,double size,bool mono) {
            return new FormattedText(s,Inv,FlowDirection.LeftToRight,mono?Mono:Sans,size,b,1.0);
        }
        static string Stamp(long ms,bool fractional) {
            long seconds=ms/1000;
            string h=seconds<3600?"":(seconds/3600).ToString("00",Inv)+":";
            return h+((seconds/60)%60).ToString("00",Inv)+":"+(seconds%60).ToString("00",Inv)
                +(fractional?"."+(ms%1000).ToString("000",Inv):"");
        }
        static void Bar(DrawingContext d,Brush b,double x,double y,double w,double h) {
            if(w>0&&h>0)d.DrawRectangle(b,null,new Rect(x,y,w,h));
        }
        void BuildFace() {
            var layer=new DrawingGroup();
            double w=RenderSize.Width,h=RenderSize.Height;
            double top=Flags+6,bottom=Lower-7,middle=(top+bottom)/2;
            wave=null;
            using(var d=layer.Open()) {
                d.DrawRoundedRectangle(Ground,Frame,new Rect(.5,.5,w-1,h-1),8,8);
                Bar(d,Rule,1,Ruler,w-2,1);
                Bar(d,Rule,1,Lower-3,w-2,1);
                if(duration>0) {
                    double ideal=span*(duration>=3600000?105:83)/Wide;
                    long tick=Ticks[Ticks.Length-1];
                    for(int t=0;t<Ticks.Length;t++)if(Ticks[t]>=ideal){tick=Ticks[t];break;}
                    long division=tick%5==0?tick/5:tick%2==0?tick/2:tick;
                    long first=(long)Math.Ceiling(start/division)*division;
                    double end=0;
                    for(long ms=first;ms<=start+span&&ms<=duration;ms+=division) {
                        double x=Math.Round(X((int)ms));
                        if(ms%tick!=0){Bar(d,Faint,x,Ruler-4,1,4);continue;}
                        Bar(d,GridLine,x,Ruler+1,1,Lower-Ruler-4);
                        Bar(d,Dim,x,Ruler-6,1,6);
                        var f=Text(Stamp(ms,tick<1000),Grey,12,true);
                        double left=Clamp(x+3,MarginX,Right-f.Width);
                        if(left>=end){d.DrawText(f,new Point(left,3));end=left+f.Width+6;}
                    }
                    wave=Envelope(peaks,new Rect(MarginX,top,Wide,bottom-top),start,start+span,2.55,waveDuration,peakRate);
                }
                Bar(d,Rule,MarginX,Math.Round(middle),Wide,1);
                if(wave!=null)d.DrawGeometry(Future,null,wave);
                else {
                    var empty=Text(duration>0?"暂无波形":"等待载入曲目",Dim,13,false);
                    double x=(w-empty.Width)/2;
                    Bar(d,Ground,x-10,middle-empty.Height/2,empty.Width+20,empty.Height);
                    d.DrawText(empty,new Point(x,middle-empty.Height/2));
                }
            }
            layer.Freeze();face=layer;
        }
        int LowerBound(double ms,int low) {
            int high=marks.Length;
            while(low<high){int mid=low+(high-low)/2;if(marks[mid].Ms<ms)low=mid+1;else high=mid;}
            return low;
        }
        static Brush ColorOf(WaveMark m){return !m.Enabled?Dim:m.Res?Orange:Purple;}
        void BuildStrip() {
            var layer=new DrawingGroup();
            mini=duration>0?Envelope(peaks,new Rect(MarginX,Lower+4,Wide,18),0,duration,1.65,waveDuration,peakRate):null;
            using(var d=layer.Open()) {
                d.DrawRoundedRectangle(Rail,null,new Rect(MarginX-1,Lower+1,Wide+2,25),4,4);
                if(mini!=null)d.DrawGeometry(Faint,null,mini);
                else Bar(d,Rule,MarginX,Lower+13,Wide,1);
                for(int i=0;i<marks.Length;i=LowerBound(marks[i].Ms+3.0*duration/Wide,i+1))
                    Bar(d,ColorOf(marks[i]),Math.Round(GlobalX(marks[i].Ms)),Lower+2,1.5,5);
            }
            layer.Freeze();strip=layer;
        }
        void DrawStem(DrawingContext d,Group g,bool active) {
            var m=marks[g.Index];var ink=ColorOf(m);
            double x=Math.Round(g.X);
            d.PushOpacity(active?.95:m.Enabled?.52:.32);
            Bar(d,ink,x,Flags,active?2:1,Lower-Flags-4);
            d.Pop();
            double r=active?4:3;
            if(m.Res)d.DrawRoundedRectangle(ink,null,new Rect(x-r,Flags-r,2*r,2*r),1,1);
            else d.DrawEllipse(ink,null,new Point(x,Flags),r,r);
        }
        void DrawLabel(DrawingContext d,int at,bool active,Rect reserved,ref double lastEdge) {
            var g=groups[at];var m=marks[g.Index];
            if(!active&&g.X<lastEdge-4)return;
            string label=String.IsNullOrWhiteSpace(m.Label)?"#"+m.Id.ToString(Inv):m.Label;
            if(label.Length>64)label=label.Substring(0,64);
            label=label.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
            int n=g.End-g.First;
            if(n>1)label="×"+n.ToString(Inv)+"  "+label;
            Brush ink=ColorOf(m);
            var f=Text(label,active?Ground:ink,12,false);
            double w=Math.Min(Math.Min(f.Width+13,active?185:132),Wide);
            double left=Clamp(g.X-5,MarginX,Right-w);
            var box=new Rect(left,27,w,19);
            if(!active&&(left<lastEdge||reserved.IntersectsWith(box)))return;
            f.MaxTextWidth=w-11;f.MaxLineCount=1;f.Trimming=TextTrimming.CharacterEllipsis;
            d.DrawRoundedRectangle(active?ink:!m.Enabled?MutedBg:m.Res?OrangeBg:VioletBg,null,box,4,4);
            d.DrawText(f,new Point(left+6,box.Y+(box.Height-f.Height)*.5));
            g.Label=box;groups[at]=g;lastEdge=box.Right+5;
        }
        void BuildFlags() {
            groups.Clear();
            int selectedIndex,active=-1;
            if(!byId.TryGetValue(selected,out selectedIndex))selectedIndex=-1;
            // Binary jumps also bound work for thousands of coincident markers.
            int limit=LowerBound(Math.Floor(start+span)+1,0);
            for(int i=LowerBound(start,0);i<limit;) {
                int j=Math.Min(limit,LowerBound(marks[i].Ms+8*span/Wide,i+1));
                bool selectedHere=selectedIndex>=i&&selectedIndex<j;
                if(selectedHere)active=groups.Count;
                int index=selectedHere?selectedIndex:i;
                groups.Add(new Group{First=i,End=j,Index=index,X=X(marks[index].Ms),Label=Rect.Empty});
                i=j;
            }
            var layer=new DrawingGroup();
            using(var d=layer.Open()) {
                for(int i=0;i<groups.Count;i++)if(i!=active)DrawStem(d,groups[i],false);
                double edge=0;Rect reserved=Rect.Empty;
                if(active>=0){
                    DrawStem(d,groups[active],true);DrawLabel(d,active,true,Rect.Empty,ref edge);
                    reserved=groups[active].Label;reserved.Inflate(5,0);
                }
                edge=0;
                for(int i=0;i<groups.Count;i++)if(i!=active)DrawLabel(d,i,false,reserved,ref edge);
            }
            layer.Freeze();flags=layer;
        }
        void EnsureLayers() {
            if(cachedSize!=RenderSize){cachedSize=RenderSize;face=flags=strip=null;}
            if(face==null)BuildFace();
            if(strip==null)BuildStrip();
            if(flags==null)BuildFlags();
        }
        static void Progress(DrawingContext d,Geometry geometry,Brush ink,double x,double h) {
            if(geometry==null||x<=0)return;
            d.PushClip(new RectangleGeometry(new Rect(0,0,x,h)));
            d.DrawGeometry(ink,null,geometry);d.Pop();
        }
        static void Needle(DrawingContext d,double x,double y,double end,Brush ink,bool up) {
            x=Math.Round(x);Bar(d,Shade,x-2,y,4,end-y);Bar(d,ink,x-1,y,2,end-y);
            double top=up?end:y,sign=up?-1:1;
            var g=new StreamGeometry();
            using(var c=g.Open()){
                c.BeginFigure(new Point(x-5,top),true,true);c.LineTo(new Point(x+5,top),false,false);
                c.LineTo(new Point(x,top+sign*7),false,false);
            }
            g.Freeze();d.DrawGeometry(ink,null,g);
        }
        protected override void OnRender(DrawingContext d) {
            if(!Ready)return;
            EnsureLayers();d.DrawDrawing(face);
            if(play>=0)Progress(d,wave,Played,Clamp(X(play),MarginX,Right),RenderSize.Height);
            d.DrawDrawing(flags);d.DrawDrawing(strip);
            if(duration<=0)return;
            if(play>=0)Progress(d,mini,Mint,GlobalX(play),RenderSize.Height);
            if(span<duration) {
                double left=GlobalX(start),right=GlobalX(start+span);
                Bar(d,Shade,MarginX,Lower+1,left-MarginX,25);
                Bar(d,Shade,right,Lower+1,Right-right,25);
                d.DrawRoundedRectangle(Ghost,WindowPen,new Rect(left,Lower+1.5,right-left,24),2,2);
                Bar(d,Mint,left-1,Lower+7,2,13);Bar(d,Mint,right-1,Lower+7,2,13);
            }
            if(edit>=0) {
                if(Inside(edit))Needle(d,X(edit),Flags+6,Lower-4,Amber,true);
                Bar(d,Amber,Math.Round(GlobalX(edit)),Lower+1,1.5,25);
            }
            if(play>=0) {
                if(Inside(play))Needle(d,X(play),Flags+6,Lower-12,White,false);
                Bar(d,White,Math.Round(GlobalX(play))-1,Lower+1,2,25);
            }
            if(gesture==Gesture.Mark&&dragging) {
                double x=X(preview);Needle(d,x,Flags,Lower-4,Mint,true);
                var f=Text(Stamp(preview,true),Mint,13,true);
                double left=Clamp(x+7,MarginX,Right-f.Width-14);
                d.DrawRoundedRectangle(Ground,WindowPen,new Rect(left,Flags+4,f.Width+14,23),4,4);
                d.DrawText(f,new Point(left+7,Flags+7));
            }
        }

        int Hit(Point p) {
            if(p.Y<25||p.Y>=Lower-3)return -1;
            EnsureLayers();int hit=-1;double best=6;
            for(int i=0;i<groups.Count;i++){
                var g=groups[i];
                if(g.Label.Contains(p))return i;
                double distance=Math.Abs(g.X-p.X);
                if(p.Y>=Flags-4&&distance<best){hit=i;best=distance;}
            }
            return hit;
        }
        void Begin(Point p,int clicks) {
            bool overview=p.Y>=Lower-3;
            int hit=Hit(p);
            downX=p.X;dragging=false;lastSeek=-1;
            if(hit>=0) {
                var g=groups[hit];var m=marks[g.Index];
                int next=g.Index+1<g.End?g.Index+1:g.First;
                tapId=m.Id==selected?marks[next].Id:m.Id;
                dragId=m.Id;original=preview=m.Ms;gesture=Gesture.Mark;
            } else if(clicks==2) {
                if(AddAt!=null)AddAt(TimeAt(p.X,overview));
            } else if(overview&&span<duration) {
                gesture=Gesture.Pan;
                double ms=Ratio(p.X)*duration;
                offset=ms>=start&&ms<=start+span?ms-start:span/2;
                SetStart(ms-offset);
            } else gesture=overview?Gesture.OverviewSeek:Gesture.Seek;
        }
        int DragTime(double x) {
            return (int)Math.Round(Clamp(original+(x-downX)/Wide*span,start,Math.Min(duration,start+span)),MidpointRounding.AwayFromZero);
        }
        void Track(Point p) {
            if(gesture==Gesture.None)return;
            if(!dragging&&Math.Abs(p.X-downX)<3)return;
            dragging=true;
            if(gesture==Gesture.Pan)SetStart(Ratio(p.X)*duration-offset);
            else if(gesture==Gesture.Mark) {
                int t=DragTime(p.X);if(t!=preview){preview=t;InvalidateVisual();}
            } else {
                int t=TimeAt(p.X,gesture==Gesture.OverviewSeek);
                if(lastSeek!=t){lastSeek=t;if(Seeked!=null)Seeked(t);}
            }
        }
        void Finish(Point p) {
            var action=gesture;
            bool moved=dragging||Math.Abs(p.X-downX)>=3;
            Cancel(); // Release before any callback can open a dialog, rebind data or throw.
            if(action==Gesture.Mark) {
                int t=DragTime(p.X);
                if(moved&&t!=original){if(Moved!=null)Moved(dragId,t);}
                else if(Picked!=null)Picked(moved?dragId:tapId);
            } else if(action==Gesture.Pan)SetStart(Ratio(p.X)*duration-offset);
            else if(action!=Gesture.None) {
                int t=TimeAt(p.X,action==Gesture.OverviewSeek);
                if(t!=lastSeek&&Seeked!=null)Seeked(t);
            }
        }
        void Cancel() {
            bool redraw=gesture==Gesture.Mark&&dragging;
            gesture=Gesture.None;dragging=false;
            if(IsMouseCaptured)ReleaseMouseCapture();
            if(redraw)InvalidateVisual();
        }
        protected override void OnQueryCursor(QueryCursorEventArgs e) {
            base.OnQueryCursor(e);
            if(e.Handled||duration<=0||!Ready||!IsEnabled)return;
            Point p=e.GetPosition(this);
            if(gesture==Gesture.Pan||gesture==Gesture.Mark||(p.Y>=Lower-3&&span<duration))
                e.Cursor=Cursors.SizeWE;
            else e.Cursor=gesture==Gesture.None&&flags!=null&&Hit(p)>=0?Cursors.Hand:Cursors.Cross;
            e.Handled=true;
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) {
            base.OnMouseLeftButtonDown(e);
            if(e.Handled||duration<=0||!Ready)return;
            e.Handled=true;Cancel();
            try{
                Focus();
                if(!IsVisible||!IsEnabled||e.LeftButton!=MouseButtonState.Pressed)return;
                Begin(e.GetPosition(this),e.ClickCount);
                if(gesture!=Gesture.None&&!CaptureMouse())Cancel();
            }catch{Cancel();throw;}
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if(gesture==Gesture.None||!IsMouseCaptured)return;
            try{
                if(e.LeftButton!=MouseButtonState.Pressed||!Ready){Cancel();return;}
                e.Handled=true;Track(e.GetPosition(this));
            }catch{Cancel();throw;}
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) {
            base.OnMouseLeftButtonUp(e);
            if(gesture==Gesture.None)return;
            try{e.Handled=true;Finish(e.GetPosition(this));}finally{Cancel();}
        }
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) {
            base.OnMouseRightButtonDown(e);
            if(e.Handled||duration<=0||!Ready)return;
            e.Handled=true;Cancel();var p=e.GetPosition(this);
            if(AddAt!=null)AddAt(TimeAt(p.X,p.Y>=Lower-3));
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e) {
            base.OnMouseWheel(e);
            if(e.Handled||duration<=0||!Ready)return;
            e.Handled=true;
            if(gesture!=Gesture.None)return;
            Point p=e.GetPosition(this);double ratio=Ratio(p.X);bool overview=p.Y>=Lower-3;
            ZoomAt(Math.Pow(1.6,Clamp(e.Delta/120.0,-6,6)),overview?ratio*duration:start+ratio*span,overview?.5:ratio);
        }
        protected override void OnLostMouseCapture(MouseEventArgs e) {
            Cancel();base.OnLostMouseCapture(e);
        }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) {
            Cancel();base.OnLostKeyboardFocus(e);
        }
        protected override void OnPreviewKeyDown(KeyEventArgs e) {
            if(e.Key==Key.Escape&&gesture!=Gesture.None){Cancel();e.Handled=true;}
            base.OnPreviewKeyDown(e);
        }
    }

    public sealed class WaveMini : FrameworkElement {
        static readonly Brush Muted=WavePlot.Ink("#465C75"),Mint=WavePlot.Ink("#58E8C6"),
            Blue=WavePlot.Ink("#83B7FF"),Head=WavePlot.Ink("#F2F6FA"),Rail=WavePlot.Ink("#2A394B");
        byte[] peaks;
        int duration=1,waveDuration=1;
        double progress,peakRate;
        bool groupA;
        Size cachedSize;
        Geometry shape;
        public WaveMini(){Width=280;Height=24;IsHitTestVisible=false;}
        public void Update(byte[] peaks,double progress,bool groupA,int durationMs=0,int waveDurationMs=0,double peakRateHz=0) {
            if(Double.IsNaN(progress)||Double.IsInfinity(progress))progress=0;
            progress=Math.Max(0,Math.Min(1,progress));
            int end=durationMs>0?durationMs:1;
            int source=durationMs>0&&waveDurationMs>0?waveDurationMs:end;
            if(!Object.ReferenceEquals(this.peaks,peaks)||duration!=end||waveDuration!=source||peakRate!=peakRateHz){
                this.peaks=peaks;duration=end;waveDuration=source;peakRate=peakRateHz;shape=null;
            }
            else if(this.groupA==groupA&&this.progress==progress)return;
            this.progress=progress;this.groupA=groupA;InvalidateVisual();
        }
        protected override void OnRender(DrawingContext d) {
            double w=RenderSize.Width,h=RenderSize.Height;
            if(w<2||h<3)return;
            if(cachedSize!=RenderSize){cachedSize=RenderSize;shape=null;}
            if(shape==null&&peaks!=null&&peaks.Length>0)
                shape=WavePlot.Envelope(peaks,new Rect(0,1,w,h-2),0,duration,2,waveDuration,peakRate);
            var color=groupA?Mint:Blue;
            double x=progress*w;
            if(shape==null) {
                d.DrawRoundedRectangle(Rail,null,new Rect(0,h/2-1.5,w,3),1.5,1.5);
                if(x>0)d.DrawRoundedRectangle(color,null,new Rect(0,h/2-1.5,x,3),1.5,1.5);
            } else {
                d.DrawGeometry(Muted,null,shape);
                if(x>0){d.PushClip(new RectangleGeometry(new Rect(0,0,x,h)));d.DrawGeometry(color,null,shape);d.Pop();}
            }
            if(shape!=null||x>0)d.DrawRectangle(Head,null,new Rect(Math.Min(w-2,Math.Max(0,Math.Round(x)-1)),0,2,h));
        }
    }
}
