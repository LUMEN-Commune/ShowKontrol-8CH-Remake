using System;
using System.Globalization;

namespace DeckTime {
    // Shared by OSC rules and per-track cues. Indices are stable. The clip
    // parameter is the column number for action 1. Non-applicable fields are ignored.
    internal static class ResQuick {
        public static readonly string[] Names={
            "触发素材","触发整列","清空图层","图层不透明度","文字特效","素材定位","跟随曲目进度","文字源"
        };
        public static bool LayerNeeded(int index){return index>=0&&index<Names.Length&&index!=1;}
        public static bool ClipNeeded(int index){return index==0||index==1||index>=4&&index<Names.Length;}
        public static bool ValueNeeded(int index){return index==3||index==4||index==5||index==7;}
        public static string ValueHint(int index){
            switch(index){
                case 3:return "不透明度 0–100 %，留空 100";
                case 4:case 7:return "文字，留空用歌名";
                case 5:return "位置 0–100 %，留空 0";
                default:return "";
            }
        }
        const string Layers="/composition/layers/",Columns="/composition/columns/";
        const string Clips="/clips/",Connect="/connect",Clear="/clear",Opacity="/video/opacity",Position="/transport/position";
        const string Effect="/video/effects/textblock/effect",Lines="/text/params/lines";
        const string Source="/video/source/blocktextgenerator"+Lines;
        public const string TextPath=Layers+"1"+Clips+"1"+Effect+Lines;
        public const string SourcePath=Layers+"1"+Clips+"1"+Source;
        static readonly CultureInfo En=CultureInfo.InvariantCulture;

        static string Number(int number,string field){
            if(number<1)throw new FormatException(field+"从 1 开始，请输入正整数。");
            return number.ToString(En);
        }
        static string Percent(string value,decimal fallback){
            decimal n=fallback;
            if(!String.IsNullOrWhiteSpace(value)){
                string v=value.Trim();
                if(v.EndsWith("%",StringComparison.Ordinal)||v.EndsWith("％",StringComparison.Ordinal))v=v.Substring(0,v.Length-1).TrimEnd();
                if(!Decimal.TryParse(v,NumberStyles.AllowDecimalPoint,En,out n)||n<0||n>100)
                    throw new FormatException("请输入 0 到 100 之间的百分数，例如 37.5。");
            }
            return "f:"+(n/100m).ToString("0.############################",En);
        }
        public static void Build(int index,int layer,int clip,string value,out string path,out string args){
            string root=LayerNeeded(index)?Layers+Number(layer,"图层号"):"";
            string slot=ClipNeeded(index)?Number(clip,index==1?"列号":"素材号"):"";
            string item=root+Clips+slot;
            args="i:1";
            switch(index){
                case 0:path=item+Connect;return;
                case 1:path=Columns+slot+Connect;return;
                case 2:path=root+Clear;return;
                case 3:path=root+Opacity;args=Percent(value,100m);return;
                case 4:case 7:
                    path=item+(index==4?Effect+Lines:Source);
                    if(String.IsNullOrWhiteSpace(value))value="{title}";
                    if(value.Length>1022||value.IndexOf('|')>=0||value.IndexOf('\0')>=0)
                        throw new FormatException("快捷文字限 1022 字符，不含参数分隔符 |。多参数请用自定义地址。");
                    args="s:"+value;return;
                case 5:path=item+Position;args=Percent(value,0m);return;
                case 6:path=item+Position;args="f:{pos}";return;
                default:throw new FormatException("请选择有效的 RES 动作。");
            }
        }

        // Only recognise canonical numeric paths. Custom expressions, alternate
        // spelling, type tags and multi-argument mappings round-trip unchanged.
        static bool ReadNumber(string text,bool deck,out int result){
            if(deck&&text=="{deck}"){result=0;return true;}
            return Int32.TryParse(text,NumberStyles.None,En,out result)&&result>0&&text==result.ToString(En);
        }
        static bool SplitClip(string path,bool deck,out int layer,out int clip,out string suffix){
            layer=clip=0;suffix="";
            if(path==null||!path.StartsWith(Layers,StringComparison.Ordinal))return false;
            int sep=path.IndexOf(Clips,Layers.Length,StringComparison.Ordinal);
            if(sep<0||!ReadNumber(path.Substring(Layers.Length,sep-Layers.Length),deck,out layer))return false;
            int at=sep+Clips.Length,end=path.IndexOf('/',at);
            if(end<0||!ReadNumber(path.Substring(at,end-at),deck,out clip))return false;
            suffix=path.Substring(end);return true;
        }
        // Zero represents {deck} only in this separate subtitle editor API.
        public static string TextTarget(bool source,int layer,int clip){
            return Layers+(layer==0?"{deck}":Number(layer,"图层号"))+Clips+
                (clip==0?"{deck}":Number(clip,"素材号"))+(source?Source:Effect+Lines);
        }
        public static bool TryTextTarget(string path,out bool source,out int layer,out int clip){
            string suffix;source=false;
            if(!SplitClip(path,true,out layer,out clip,out suffix)||layer==0&&clip==0)return false;
            source=suffix==Source;return source||suffix==Effect+Lines;
        }
        public static bool TryParse(string path,string args,out int index,out int layer,out int clip,out string value){
            index=-1;layer=clip=1;value="";
            if(String.IsNullOrEmpty(path)||String.IsNullOrEmpty(args))return false;
            int kind,l=1,c=1;string tail,v="";
            if(SplitClip(path,false,out l,out c,out tail)){
                if(tail==Connect)kind=0;
                else if(tail==Effect+Lines)kind=4;
                else if(tail==Source)kind=7;
                else if(tail==Position)kind=args=="f:{pos}"?6:5;
                else return false;
            }else{
                l=c=1;
                bool column=path.StartsWith(Columns,StringComparison.Ordinal);
                string start=column?Columns:Layers;
                if(!path.StartsWith(start,StringComparison.Ordinal))return false;
                int at=path.IndexOf('/',start.Length),n;
                if(at<0||!ReadNumber(path.Substring(start.Length,at-start.Length),false,out n))return false;
                tail=path.Substring(at);
                if(column&&tail==Connect){kind=1;c=n;}
                else if(!column&&tail==Clear){kind=2;l=n;}
                else if(!column&&tail==Opacity){kind=3;l=n;}
                else return false;
            }
            if(kind==4||kind==7){
                if(!args.StartsWith("s:",StringComparison.Ordinal)||args.IndexOf('|')>=0)return false;
                if(args!="s:{title}")v=args.Substring(2);
            }else if(kind==3||kind==5){
                decimal normalized;
                if(!args.StartsWith("f:",StringComparison.Ordinal)||
                    !Decimal.TryParse(args.Substring(2),NumberStyles.AllowDecimalPoint,En,out normalized)||normalized<0||normalized>1)return false;
                v=(normalized*100m).ToString("0.############################",En);
            }
            string checkPath,checkArgs;
            try{Build(kind,l,c,v,out checkPath,out checkArgs);}catch(FormatException){return false;}
            if(checkPath!=path||checkArgs!=args)return false;
            index=kind;layer=l;clip=c;value=v;return true;
        }

        // Microsoft YaHei Bold advance widths, ASCII 32..126, rounded up to
        // 1/1000 em. The OSC worker needs no font loading or UI-thread calls.
        static readonly int[] Widths={
            298,349,521,641,617,932,912,309,390,390,488,762,286,437,286,473,
            617,617,617,617,617,617,617,617,617,617,286,286,762,762,762,475,
            1030,752,684,674,792,572,559,766,822,336,471,693,547,1029,849,819,
            658,819,699,602,626,777,715,1077,701,649,651,390,465,390,762,449,
            334,578,667,517,665,583,406,665,646,296,302,597,296,982,648,658,
            667,665,424,494,415,648,578,852,585,575,514,390,342,390,762
        };
        public static float FitScale(string text){
            // 1280px canvas, 128px type, 5% horizontal margin per side.
            // Resolume's normalised 0.1 is a 100% Text Block scale.
            if(String.IsNullOrEmpty(text))return 0.1f;
            double widest=0,line=0;
            for(int i=0;i<text.Length;i++){
                char ch=text[i];
                if(ch=='\n'||ch=='\r'){widest=Math.Max(widest,line);line=0;continue;}
                if(ch>=' '&&ch<='~'){line+=Widths[ch-' '];continue;}
                if(ch=='·'){line+=440;continue;}
                if(ch=='—'){line+=1081;continue;}
                if(ch=='\t'){line+=1200;continue;}
                UnicodeCategory cat=CharUnicodeInfo.GetUnicodeCategory(text,i);
                if(Char.IsSurrogatePair(text,i))i++;
                if(cat==UnicodeCategory.NonSpacingMark||cat==UnicodeCategory.EnclosingMark||cat==UnicodeCategory.Format)continue;
                line+=1000;
            }
            return (float)(0.1*9000/Math.Max(9000,Math.Max(widest,line)));
        }
        public static OscMsg ScaleMessage(OscMsg msg){
            if(msg==null||msg.Address==null||msg.Data.Length!=1)return null;
            string text=msg.Data[0] as string;
            if(String.IsNullOrEmpty(text)||!msg.Address.EndsWith(Effect+Lines,StringComparison.Ordinal))return null;
            string suffix;int layer,clip;
            if(!SplitClip(msg.Address,false,out layer,out clip,out suffix)||suffix!=Effect+Lines)return null;
            return new OscMsg(msg.Address.Substring(0,msg.Address.Length-Lines.Length)+"/scale",FitScale(text));
        }
    }
}
