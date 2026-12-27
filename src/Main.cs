using System;
using System.IO;
using System.Windows;
using System.Text;
using System.Reflection;
using System.Threading;
[assembly:AssemblyTitle("DeckTime 8")]
[assembly:AssemblyDescription("Eight-deck DJ timecode monitor and signal router")]
[assembly:AssemblyVersion("1.3.0.0")]
[assembly:AssemblyFileVersion("1.3.0.0")]
[assembly:AssemblyProduct("DeckTime 8")]
namespace DeckTime {
    static class Entry {
        [STAThread] public static int Main(string[] args) {
            bool batch=args.Length==2&&(args[0]=="--proof"||args[0]=="--check");
            try{
                if(batch&&args[0]=="--check"){
                    string message=SelfTest.Run();
                    using(var f=new StreamWriter(new FileStream(args[1],FileMode.CreateNew),new UTF8Encoding(false)))f.WriteLine(message);
                    return 0;
                }
                var app=new Application();
                var view=new ConsoleView(batch);
                if(batch){view.Preview(args[1]);return 0;}
                app.Run(view);return 0;
            }catch(Exception ex){
                if(batch){
                    try{using(var w=new StreamWriter(new FileStream(args[1]+".error.txt",FileMode.CreateNew),new UTF8Encoding(false)))w.Write(ex);}catch{}
                }else MessageBox.Show("程序已停止。请检查运行环境及本机设备。\n"+ex.GetBaseException().Message,"DeckTime 8",MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }
        }
    }
}

