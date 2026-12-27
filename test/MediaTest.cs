using System;
using System.Text;
using System.IO;
using System.Globalization;
using System.Collections.Generic;
namespace DeckTime {
class MediaTest{
    static void Check(bool b,string msg){if(!b)throw new Exception(msg);}
    const string analysis="/PIONEER/USBANLZ/P07F/1000ABCD/ANLZ0000.DAT";
    const string file="/PIONEER/rekordbox/export.pdb";
    static void W16(byte[] d,int off,int n){d[off]=(byte)n;d[off+1]=(byte)(n>>8);}
    static void W32(byte[] d,int off,int n) {for(int i=0;i<4;i++)d[off+i]=(byte)(n>>(8*i));}
    static void Big32(byte[] d,int off,int n){for(int i=0;i<4;i++)d[off+i]=(byte)(n>>(24-8*i));}
    static void Big16(byte[] d,int off,int n){d[off]=(byte)(n>>8);d[off+1]=(byte)n;}
    static int Big(byte[] d,int off){return(d[off]<<24)+(d[off+1]<<16)+(d[off+2]<<8)+d[off+3];}
    static byte[] Pdb(){
        const int size=4096;
        var d=new byte[3*size];W32(d,4,size);W32(d,8,1);W32(d,36,1);W32(d,40,2);
        W32(d,size+4,1);W32(d,size+12,2);d[size+27]=100;
        W32(d,size*2+4,2);W32(d,size*2+12,2345);d[size*2+27]=36;
        W32(d,size*2+24,18|(2<<13));d[size*2+27]=36;
        for(int j=0;j<2;j++){
            int row=2*size+40+240*j;
            int start=d.Length-4-36*j;
            W16(d,start,1<<1);W16(d,start-4,240*j);
            W16(d,row,0x24);W32(d,row+72,j==0?614:648);
            W16(d,row+84,426);W16(d,row+94,136);W16(d,row+122,145);W16(d,row+128,196);
            var path=Encoding.ASCII.GetBytes(analysis);d[row+145]=(byte)(1+2*(path.Length+1));path.CopyTo(d,row+146);
            var title=Encoding.Unicode.GetBytes("模拟标题"+(j+1));d[row+196]=0x90;W16(d,row+197,title.Length+4);title.CopyTo(d,row+200);
        }
        return d;
    }
    static byte[] Dat(){
        const int cnt=1028;int size=28+16+24+cnt*8;
        byte[] b=new byte[size];
        Encoding.ASCII.GetBytes("PMAI").CopyTo(b,0);Big32(b,4,28);Big32(b,8,size);
        Encoding.ASCII.GetBytes("PANY").CopyTo(b,28);Big32(b,32,12);Big32(b,36,16);
        Encoding.ASCII.GetBytes("PQTZ").CopyTo(b,44);Big32(b,48,24);Big32(b,52,size-44);Big32(b,64,cnt);
        for(int i=0;i<cnt;i++){
            int off=68+8*i;Big16(b,off,1+i%4);Big16(b,off+2,i<512?14500:13500);
            Big32(b,off+4,47+(int)(Math.Min(512,i)*60000.0/145+Math.Max(0,i-512)*60000.0/135));
        }
        return b;
    }
    class Server:IRpc {
        public int Reads;public string Folder;
        readonly Dictionary<int,string> paths=new Dictionary<int,string>();
        public void Dispose(){}
        public byte[] Call(uint prog,uint ver,uint proc,byte[] arg){
            if(prog==100005){
                Check(ver==1&&proc==1,"mount call");
                Folder=Encoding.Unicode.GetString(arg,4,Big(arg,0));Check(Folder=="/C/"||Folder=="/B/","mount path");
                var d=new byte[36];d[4]=1;paths[1]="";return d;
            }
            Check(prog==100003 && ver==2,"program/version");
            string name=paths[arg[0]];
            if(proc==4){
                name+="/"+Encoding.Unicode.GetString(arg,36,Big(arg,32));
                Check(analysis.StartsWith(name)||file.StartsWith(name),"narrow file path");
                int id=paths.Count+1;paths[id]=name;
                var d=new byte[104];d[4]=(byte)id;
                Big32(d,36,(name==analysis||name==file)?1:2);
                Big32(d,56,name==analysis?Dat().Length:name==file?Pdb().Length:0);return d;
            }
            Check(proc==6,"read only");Reads++;
            int count=Big(arg,36);int offset=Big(arg,32);Check(count<=2048,"rpc chunk");
            var reply=new byte[76+count];Big32(reply,72,count);
            Buffer.BlockCopy(name==file?Pdb():Dat(),offset,reply,76,count);return reply;
        }
    }
    public static void Main(string[] args){
        string dir=Path.GetFullPath(args[0]);Directory.CreateDirectory(dir);
        foreach(int slot in new[]{2,3}){
            var server=new Server();var remote=new DeviceFiles(server,slot);
            Check(server.Folder==(slot==2?"/B/":"/C/"),"slot");
            var data=Library.ReadPdb(remote.Open(file),delegate{return false;},null);
            Check(data.Count==2&&data[614].Title=="模拟标题1"&&data[648].Duration==426&&data[648].Path==analysis,"track rows");
            var grid=Library.Anlz(remote.Open(analysis),data[614].Title,426,"LINK");
            Check(grid.Times[0]==47&&grid.Times[1]==460&&grid.FirstBpm==145 && grid.Count==1028 && grid.Times[1027]-grid.Times[1026]>=444,"PQTZ timing");
            Console.WriteLine("Mock USB/SD slot "+slot+": "+server.Reads+" read calls, sparse two row groups, UTF-16, PQTZ + variable tempo OK");
            bool no=false;try{remote.Open("/PIONEER/USBANLZ/../foo.dat");}catch(IOException){no=true;}Check(no,"reject unknown path");
        }
        string f=dir+file,a=dir+analysis;Directory.CreateDirectory(Path.GetDirectoryName(f));Directory.CreateDirectory(Path.GetDirectoryName(a));
        File.WriteAllBytes(f,Pdb());File.WriteAllBytes(a,Dat());
        Check(Library.FromLocal(f,648).Title=="模拟标题2","load library");
        Check(Library.FromLocal(a,0).Count==1028,"load DAT");
        bool failed=false;try{Library.FromLocal(f,123);}catch(InvalidDataException){failed=true;}Check(failed,"unknown id");
        var bad=Dat();bad[67]=0;bad[65]=0x7f;File.WriteAllBytes(dir+"/truncated.DAT",bad);
        failed=false;try{Library.FromLocal(dir+"/truncated.DAT",0);}catch(InvalidDataException){failed=true;}Check(failed,"bad data");
        Console.WriteLine("Local DeviceSQL + DAT: present rows only, insert title, invalid count and unmatched ID OK");
    }
}}

