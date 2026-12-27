using System;
using System.Globalization;
using System.Text;
using System.IO;
using System.Net;
using System.Collections.Generic;
namespace DeckTime {
    sealed class OscMsg {
        public readonly string Address;
        public readonly object[] Data;
        public OscMsg(string address,params object[] values){Address=address;Data=values??new object[0];}
        public string Tags{get{var b=new StringBuilder(",");foreach(var x in Data)b.Append(OscWire.TypeOf(x));return b.ToString();}}
        public string Display() {
            var b=new StringBuilder(Address+"  "+Tags);
            foreach(var x in Data)b.Append("  ").Append(x is byte[]?"["+((byte[])x).Length+" B]":x==null?"nil":Convert.ToString(x,CultureInfo.InvariantCulture));
            return TitleText.Short(b.ToString().Replace('\r',' ').Replace('\n',' ').Replace('\t',' '),480);
        }
    }
    // OSC 1.0 framing. Path and tags are ASCII; string values use UTF-8
    // (the common text extension) so a decoder can preserve CJK titles.
    static class OscWire {
        public const int Limit=8192;
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        internal static char TypeOf(object o){
            if(o is int)return 'i'; if(o is float)return 'f';if(o is string)return 's';
            if(o is bool)return (bool)o?'T':'F';if(o is long)return 'h';if(o is double)return 'd';
            if(o==null)return 'N';if(o is byte[])return 'b';
            throw new InvalidDataException("不支持的 OSC 值类型。");
        }
        internal static void Address(string path){
            if(String.IsNullOrEmpty(path)||path.Length>512||path[0]!='/'||path.Contains("//"))throw new FormatException("OSC 地址应以 / 开头，最多 512 个字符。");
            foreach(char c in path)if(c<33||c>126||"#*,?[]{}\\".IndexOf(c)>=0)throw new FormatException("请使用无空格的 ASCII OSC 地址，中文请放在字符串参数中。");
        }
        static void Padding(Stream s){while((s.Position&3)!=0)s.WriteByte(0);}
        static void WriteString(Stream s,string value) {
            // As on input, the wire budget includes the UTF-8 bytes, zero
            // terminator and alignment. There is no separate UTF-16 limit.
            if(value.IndexOf('\0')>=0)throw new FormatException("OSC 字符串不能含有空字符。");
            if(s.Position+Utf8.GetByteCount(value)+1>Limit)throw new FormatException("OSC 消息超过 8192 字节。");
            var b=Utf8.GetBytes(value);s.Write(b,0,b.Length);s.WriteByte(0);Padding(s);
        }
        static void Number(Stream s,byte[] b){if(BitConverter.IsLittleEndian)Array.Reverse(b);s.Write(b,0,b.Length);}
        public static byte[] Pack(OscMsg msg){
            Address(msg.Address);
            if(msg.Data.Length>32)throw new FormatException("每条 OSC 消息最多 32 项参数。");
            using(var s=new MemoryStream()) {
                WriteString(s,msg.Address);WriteString(s,msg.Tags);
                foreach(var v in msg.Data) {
                    switch(TypeOf(v)){
                        case 'i':Number(s,BitConverter.GetBytes((int)v));break;
                        case 'h':Number(s,BitConverter.GetBytes((long)v));break;
                        case 'f':Number(s,BitConverter.GetBytes((float)v));break;
                        case 'd':Number(s,BitConverter.GetBytes((double)v));break;
                        case 's':WriteString(s,(string)v);break;
                        case 'b':var b=(byte[])v;Number(s,BitConverter.GetBytes(b.Length));s.Write(b,0,b.Length);Padding(s);break;
                    }
                    if(s.Length>Limit)throw new FormatException("OSC 消息超过 8192 字节。");
                }
                return s.ToArray();
            }
        }
        static void Require(bool ok){if(!ok)throw new InvalidDataException("OSC 包不完整或数据类型无效。");}
        static string ReadString(byte[] b,ref int pos,int end){
            int at=pos;
            while(pos<end&&b[pos]!=0)pos++;
            Require(pos<end&&pos-at<=Limit);
            string s=Utf8.GetString(b,at,pos-at);pos++;
            while((pos&3)!=0){Require(pos<end&&b[pos]==0);pos++;}
            return s;
        }
        static byte[] ReadNumber(byte[] b,ref int pos,int end,int count) {
            Require(end-pos>=count);var v=new byte[count];Buffer.BlockCopy(b,pos,v,0,count);pos+=count;
            if(BitConverter.IsLittleEndian)Array.Reverse(v);return v;
        }
        public static List<OscMsg> Parse(byte[] d,int count) {
            Require(d!=null&&count>=8&&count<=d.Length&&count<=Limit&&count%4==0);
            var result=new List<OscMsg>();Walk(d,0,count,result,0);Require(result.Count>0);return result;
        }
        static void Walk(byte[] d,int pos,int end,List<OscMsg> result,int depth) {
            Require(depth<=3&&result.Count<64&&end-pos>=8);
            string path=ReadString(d,ref pos,end);
            if(path=="#bundle") {
                Require(end-pos>=8);
                if(Bytes.U32(d,pos)!=0||Bytes.U32(d,pos+4)>1)throw new FormatException("仅支持立即执行的 OSC Bundle。");
                pos+=8;
                while(pos<end){
                    Require(end-pos>=4);int n=(int)Bytes.U32(d,pos);pos+=4;
                    Require(n>=8&&n%4==0&&n<=end-pos);Walk(d,pos,pos+n,result,depth+1);pos+=n;
                }
                return;
            }
            Address(path);string tags=ReadString(d,ref pos,end);
            Require(tags.Length>=1&&tags.Length<=33&&tags[0]==',');
            object[] args=new object[tags.Length-1];
            for(int i=0;i<args.Length;i++){
                switch(tags[i+1]){
                    case 'i':args[i]=BitConverter.ToInt32(ReadNumber(d,ref pos,end,4),0);break;
                    case 'f':float f=BitConverter.ToSingle(ReadNumber(d,ref pos,end,4),0);Require(!Single.IsNaN(f)&&!Single.IsInfinity(f));args[i]=f;break;
                    case 'h':args[i]=BitConverter.ToInt64(ReadNumber(d,ref pos,end,8),0);break;
                    case 'd':double z=BitConverter.ToDouble(ReadNumber(d,ref pos,end,8),0);Require(!Double.IsNaN(z)&&!Double.IsInfinity(z));args[i]=z;break;
                    case 's':args[i]=ReadString(d,ref pos,end);break;
                    case 'T':args[i]=true;break;
                    case 'F':args[i]=false;break;
                    case 'N':args[i]=null;break;
                    case 'b':Require(end-pos>=4);int len=(int)Bytes.U32(d,pos);pos+=4;Require(len>=0&&len<=end-pos);
                        byte[] blob=new byte[len];Buffer.BlockCopy(d,pos,blob,0,len);pos+=len;
                        while((pos&3)!=0){Require(pos<end&&d[pos]==0);pos++;}args[i]=blob;break;
                    default:throw new InvalidDataException("未支持该 OSC 类型。");
                }
            }
            Require(pos==end);result.Add(new OscMsg(path,args));
        }
    }
}

