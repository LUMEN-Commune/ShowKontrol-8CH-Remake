using System;
using System.Text;
using System.Globalization;
using System.Collections.Generic;

namespace DeckTime {
    sealed class OscContext {
        public Reading Raw;
        public string Unit;
        public string Event="";
        public string Timecode;
        public OscMsg Input;
        static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
        public static OscMsg TestInput(){return new OscMsg("/test",1,2,3,4,5,6,7,8);}
        public static OscContext Example(){
            return new OscContext{Unit="A1",Event="play",Timecode="00:00:01:00",Raw=new Reading{
                Index=0,Number=1,Track=101,Bar=1,Beat=3,Ms=1000,Total=100000,Bpm=125.5,Speed=1,Running=true,
                Source=1,Slot=3,Title="测试歌名",Air=true,Online=true}};
        }
        string Field(string key,bool path){
            Reading r=Raw;
            switch(key) {
                case "deck":return (r.Index+1).ToString();
                case "unit":return Unit;
                case "bank":return Unit.Substring(0,1);
                case "player":return r.Number.ToString();
                case "id":return r.Track.ToString();
                case "source":return r.Source.ToString();
                case "slot":return r.Slot.ToString();
                case "event":return Event;
                case "playing":return r.Running?"1":"0";
                case "air":return r.Air?"1":"0";
                case "master":return r.Master?"1":"0";
                case "beat":return Math.Max(0,r.Beat).ToString();
                case "bar":return r.Bar.ToString();
                case "ms":return Math.Max(0,(int)r.Ms).ToString();
            }
            if(path)throw new FormatException("地址内不允许 {"+key+"}。可用 {deck}、{unit} 或 {id}。");
            switch(key){
                case "title":return r.Title??"";
                case "tc":return Timecode;
                case "bpm":return r.Bpm.ToString("0.###",Invariant);
                case "speed":return r.Speed.ToString("0.######",Invariant);
                case "s":return (r.Ms*0.001).ToString("0.###",Invariant);
                case "length":return ((int)r.Total).ToString();
                case "pos":if(r.Total<=0)throw new FormatException("没有曲长，不发归一化位置。");return Clock.Clamp(r.Ms/r.Total,0,1).ToString("0.########",Invariant);
                default:
                    int ix;
                    if(Int32.TryParse(key,NumberStyles.None,Invariant,out ix)&&ix>=0&&ix<8&&Input!=null&&ix<Input.Data.Length)
                        return Convert.ToString(Input.Data[ix],Invariant);
                    throw new FormatException("无效变量或缺少入站参数 {"+key+"}。");
            }
        }
        string Render(string source,bool path){
            var text=new StringBuilder();
            for(int i=0;i<source.Length;i++){
                if(source[i]=='{'){
                    int j=source.IndexOf('}',i+1);if(j<0)throw new FormatException("变量缺少右括号。");
                    string key=source.Substring(i+1,j-i-1);
                    text.Append(Field(key,path));i=j;
                }else if(source[i]=='}')throw new FormatException("变量缺少左括号。");
                else text.Append(source[i]);
            }
            return text.ToString();
        }
        object ParseOne(string p){
            p=p.Trim();
            if(p=="T")return true;if(p=="F")return false;if(p=="N")return null;
            if(p.Length<2||p[1]!=':')throw new FormatException("参数示例 i:1 | f:0.5 | s:{title}，不带参数时留空。");
            string v=Render(p.Substring(2),false);
            int i;long h;float f;double d;
            switch(p[0]){
                case 's':return v;
                case 'i':if(Int32.TryParse(v,NumberStyles.Integer,Invariant,out i))return i;break;
                case 'h':if(Int64.TryParse(v,NumberStyles.Integer,Invariant,out h))return h;break;
                case 'f':if(Single.TryParse(v,NumberStyles.Float,Invariant,out f)&&!Single.IsInfinity(f)&&!Single.IsNaN(f))return f;break;
                case 'd':if(Double.TryParse(v,NumberStyles.Float,Invariant,out d)&&!Double.IsInfinity(d)&&!Double.IsNaN(d))return d;break;
            }
            throw new FormatException("参数类型或数值不正确。支持 i、f、s、h、d、T、F、N。");
        }
        public OscMsg Create(string address,string args) {
            string path=Render(address,true);OscWire.Address(path);
            if(String.IsNullOrWhiteSpace(args))return new OscMsg(path);
            if(args.Trim()=="*"){
                if(Input==null)throw new FormatException("* 仅用于原样转发收到的参数。");
                return new OscMsg(path,Input.Data);
            }
            // Parse the argument boundaries before substituting inbound data.
            // Braces, separators or punctuation in a song title remain literal.
            var parts=args.Split('|');if(parts.Length>32)throw new FormatException("参数超过 32 个。");
            object[] data=new object[parts.Length];for(int j=0;j<data.Length;j++)data[j]=ParseOne(parts[j]);
            return new OscMsg(path,data);
        }
        public static int TimeMs(string value){
            // M:SS.mmm / H:MM:SS.mmm / seconds
            string[] items=value.Trim().Split(':');int total=0;
            if(items.Length<1||items.Length>3)throw new FormatException("曲内触发时间格式如 01:23.500。");
            for(int i=0;i<items.Length-1;i++){
                int n;if(!Int32.TryParse(items[i],NumberStyles.None,Invariant,out n)||n<0||n>1439||i>0&&n>59)throw new FormatException("分秒数值无效。");
                total=total*60+n;
            }
            decimal sec;if(!Decimal.TryParse(items[items.Length-1],NumberStyles.AllowDecimalPoint,Invariant,out sec)||
                sec<0||sec>=86400||items.Length>1&&sec>=60||total*60+sec>=86400)throw new FormatException("曲内触发时间应在 24 小时内。");
            return (int)Decimal.Round((total*60+sec)*1000,0,MidpointRounding.AwayFromZero);
        }
    }
}

