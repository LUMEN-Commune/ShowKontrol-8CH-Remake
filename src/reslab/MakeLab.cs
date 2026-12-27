using System;
using System.IO;
using System.Security.Cryptography;
using System.Reflection;
using System.Windows.Forms;
using System.Xml;
using System.Text;
[assembly:AssemblyTitle("DeckTime 8 · RES 联调工程")]
[assembly:AssemblyVersion("1.3.0.0")]
class MakeLab {
    static string Verify(string name,string hash) {
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("请使用完整包中的本地无声视频。");
        using(var input=File.OpenRead(path))using(var sha=SHA256.Create()){
            if(BitConverter.ToString(sha.ComputeHash(input)).Replace("-","")!=hash)throw new IOException(name+" 与联调素材不符。请重新解压完整包。");
        }
        return path;
    }
    [STAThread]static int Main(string[] args){
        bool quiet=args.Length==1&&args[0]=="--prepare";
        try{
            string a=Verify("A-Sky.mp4","0D3AB47ADD65D8334D8CD00BD3C841572337F6C86B5409824A34D333FC5A5C85");
            string b=Verify("B-Coast.mp4","45ECF9685AC468F1CBDB0C28F2CE27B16040B44DF3903D2758D03582A4DEEA7F");
            var doc=new XmlDocument{XmlResolver=null};
            using(var r=Assembly.GetExecutingAssembly().GetManifestResourceStream("Composition.xml"))doc.Load(r);
            foreach(XmlElement item in doc.SelectNodes("//VideoFile|//VideoFormatReaderSource")){
                string attr=item.Name=="VideoFile"?"value":"fileName";string n=item.GetAttribute(attr);
                if(n!="A-Sky.mp4"&&n!="B-Coast.mp4")throw new InvalidDataException("不正确的合成模板。");
                item.SetAttribute(attr,n=="A-Sky.mp4"?a:b);
            }
            string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"DT8-OSC-Test.avc");
            if(File.Exists(file)){
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("不能写入链接。");
                var old=new XmlDocument{XmlResolver=null};
                using(var reader=XmlReader.Create(file,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=4194304,XmlResolver=null}))old.Load(reader);
                if(old.DocumentElement.OuterXml!=doc.DocumentElement.OuterXml)throw new IOException("目录已有其他版本的 DT8-OSC-Test.avc。文件原样保留。请在新的解压目录生成工程。");
            }else using(var s=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))doc.Save(s);
            if(!quiet)MessageBox.Show("已准备好同目录的 DT8-OSC-Test.avc。\n\n1. 在 Arena 中打开它，确认 L2 两个视频在线。\n2. 在独立彩排环境开启 OSC Input 7000，点亮底层 OSC TITLE。\n3. DeckTime 载入 05 配置和同号触发库，开启 OSC，A1 点击「模拟换歌」。\n\n本工具没有启动 Arena，也没有启用监听或输出。","DeckTime 8 · 准备完成");
            return 0;
        }catch(Exception e){
            if(!quiet)MessageBox.Show(e.GetBaseException().Message,"DeckTime 8 · 未生成工程",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return 2;
        }
    }
}

