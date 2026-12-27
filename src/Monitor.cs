using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Globalization;
using System.IO;
using System.Text;
namespace DeckTime {
    sealed partial class ConsoleView {
        readonly TextBlock[,] metrics=new TextBlock[8,11];
        Button retryGrid,monitorSave;
        TextBlock packetHelp,packetInfo;
        static readonly int[] SourceX={18,90,277,352,461,540,640,776,872,976,1123,1299};
        static readonly string[] Fields={"通道","发送设备 / 节点","状态码","曲目 ID","源 / 槽","总拍号","位置 ms","间隔 ms","包龄 ms","位置来源","输出条件"};
        void MonitorPage(){
            var c=pages[4];Ui.PageTop(c,"协议监视","间隔是最近两次状态或位置更新的时间差。包龄是距最后一次更新的时间。以下位置不含起码和补偿。");
            monitorSave=Ui.B(c,"导出字段快照",1140,9,164,39,SaveMonitor);
            Ui.Box(c,0,81,1304,40,Ui.Sub,Ui.Line,7);
            for(int j=0;j<11;j++)Ui.T(c,Fields[j],SourceX[j],91,SourceX[j+1]-SourceX[j]-3,13,Ui.Grey,true);
            for(int i=0;i<8;i++) {
                int y=129+49*i;
                Ui.Box(c,0,y,1304,46,i%2==0?Ui.Panel:Ui.Darker,Ui.Clear,5);
                for(int j=0;j<11;j++)metrics[i,j]=Ui.T(c,"—",SourceX[j],y+12,SourceX[j+1]-SourceX[j]-5,j>=9?13:15,Ui.Text,j==0,j<9);
                int ix=i;var hit=Ui.B(c,"",0,y,1304,46,delegate{if(output==null||all)Select(ix);else Notice("单路送出时，请回到监看页确认切台。");},"flat");
                hit.ToolTip="选择 "+(i+1)+" 号监看通道";System.Windows.Automation.AutomationProperties.SetName(hit,"查看通道 "+(i+1));
            }
            Ui.Box(c,0,538,1304,124,Ui.Panel,Ui.Line,10);
            packetInfo=Ui.T(c,"",20,555,1034,16,Ui.White,true);
            packetHelp=Ui.Info(c,"",20,589,1040,64,14,Ui.Grey,23);
            retryGrid=Ui.B(c,"重读歌名与网格",1113,579,166,41,Retry,"dark");
        }
        string[] Columns(int i,double now,out Reading r) {
            r=show.Decks[i].Read(now);
            bool has=r.Online&&r.Age<99999;
            return new[]{
                show.Name(i),r.Address==""?"—":r.Address,
                has?"0x"+r.Mode.ToString("X2"):"—",
                r.Track==0?"—":r.Track.ToString(),
                r.Source==0?"—":r.Source+" / "+r.Slot,
                r.Beat<=0?"—":r.Beat.ToString(),
                !has||r.Method=="待网格"?"—":r.Ms.ToString("0",CultureInfo.InvariantCulture),
                has&&r.Interval>0?r.Interval.ToString("0.0",CultureInfo.InvariantCulture):"—",
                has?Math.Max(0,r.Age).ToString("0"):"—",
                !r.Online?"—":r.Method,r.Reason};
        }
        void UpdateMonitor(double now) {
            for(int i=0;i<8;i++) {
                Reading row;string[] values=Columns(i,now,out row);
                for(int j=0;j<11;j++)
                    Ui.Write(metrics[i,j],values[j],j==0?(i<show.Split?Ui.Green:Ui.Blue):!row.Online?Ui.Dim:
                        j>8?(row.Sending&&!row.Estimated?Ui.Green:Ui.Yellow):i==show.Selected?Ui.White:Ui.Text);
                if(i!=show.Selected)continue;
                packetInfo.Text=show.Name(i)+"    "+(row.Model.Length==0?"等待接入":row.Model)+"    ·    有效报文 "+row.Messages+
                    "    ·    拍位 "+(row.Bar>0?row.Bar.ToString():"—")+"    ·    "+(row.Master?"MASTER":"—")+"    ·    "+(row.Air?"ON AIR":"—");
                string detail=row.Detail;
                if(detail.Length==0) {
                    if(demo!=null)detail="当前为合成报文演示。接入现场后，会显示接收网卡上各设备的来源与报文时间。";
                    else if(!row.Online)detail="请检查网卡、交换机或 VLAN 和设备编号。两组设备不要连接到同一个 DJ 广播域。";
                    else if(row.Reason=="等待状态")detail="只收到设备声明。检查直连模式、UDP 50002 和观察节点号码是否冲突。";
                    else if(row.Reason=="等待网格")detail="确认使用经过 rekordbox 分析的介质。可重试自动读取，或在「起码与网格」页加载本地文件。";
                    else if(row.Estimated)detail="BPM 估算已开启。假定首拍在零点且全曲恒速，时间可能相差整拍或更多。";
                    else detail="时码跟随曲内播放位置。暂停、倒放、状态超时或位置未锁定时，该路停止发码。";
                }
                packetHelp.Text=detail+"\n常用播放状态    03 播放    04 循环    05 暂停    06 停止或 CUE    07 按住 CUE。槽 2 为 SD，槽 3 为 USB。";
            }
        }
        void Retry(){
            if(input==null||output!=null||osc!=null||arming||exitPending)return;
            var r=show.Decks[show.Selected].Read(Clock.Now);
            if(!r.Online||(!r.Model.Contains("2000")&&!r.Model.Contains("3000"))||r.TrackType!=1||r.Track==0){
                Notice("请选择已加载 rekordbox 分析曲目的 2000 或 3000 系列。");return;
            }
            if(RetryLocal(show.Selected))return;
            if(r.Method=="本地网格"||r.Method=="DB 网格"){Notice("该通道正使用本地指定网格，请在「起码与网格」重新选择。");return;}
            if(input.Retry(show.Selected))Notice("已请求下次状态更新时重读该曲目。");
            else Notice("请在「信号接入」启用直连和读取碟机网格。");
        }
        void SaveMonitor(){
            if(output!=null||busy)return;
            Guard(delegate{
                var f=NewFile("导出时码字段（不含网络地址和曲名）","csv","时码字段快照");if(f==null)return;
                using(var sw=new StreamWriter(new FileStream(f,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(true))) {
                    sw.WriteLine("模式,通道,状态码,曲目ID,源机号,槽,拍号,位置ms,最近间隔ms,报文年龄ms,位置来源,输出条件,报文数,主机,OnAir");
                    double now=Clock.Now;
                    for(int i=0;i<8;i++){
                        Reading r;var a=Columns(i,now,out r);
                        sw.WriteLine(String.Join(",",new[]{demo!=null?"演示":"现场",a[0],a[2],a[3],r.Source.ToString(),r.Slot.ToString(),
                            a[5],a[6],a[7],a[8],a[9],a[10],r.Messages.ToString(),r.Master?"1":"0",r.Air?"1":"0"}));
                    }
                }
                Notice("已保存八路字段快照，不含网络地址、曲名和原始报文。");
            });
        }
        void Help(){
            if(output!=null){Notice("当前正在送出。主窗口按 Esc 可停发。");return;}
            MessageBox.Show(this,
                "1    无设备调试\n默认八路演示，不联网、不发码。按 1–8 选台，在「诊断」做本机自检。\n\n"+
                "2    连接现场\nA、B 组分别接独立交换机或 VLAN。每组 4 台编号 1–4，各配一张有线网卡。在「信号接入」选择网卡和直连，点击连接。若只接一组，请关闭另一组。\n\n"+
                "3    核对位置\n2000NXS / NXS2 使用 rekordbox 网格推算，3000 使用绝对位置。检查「协议监视」中的包龄和播放状态。也可用独立的 TCNet 3.x 公开时间源。\n\n"+
                "4    设置输出\n在「输出路由」核对帧率、目标 IP、流 ID、声卡和 MIDI 端口。先在控台关闭自动触发，验证单路后再选择八路。LTC 禁止接入音箱或耳机。\n\n"+
                "5    中文歌名和 OSC\n「歌曲」查看来源与完整标题。「OSC / RES」独立开启收发，RES 默认端口为 7000。用 Edit OSC 核对实际文字地址。\n\n"+
                "6    波形打点\n在「波形打点」双击加点，填 RES 的层号和素材列。M 跟播放头打点，Ctrl+S 保存库。歌名和时长一致才匹配。\n\n"+
                "7    停止\n主窗口按 Esc 停止时码和 OSC。外部曲目表与设备库单独载入，自动加载程序旁的 DeckTime8.dt8lib 不会自动发码。",
                "DeckTime 8    /    快速接线",MessageBoxButton.OK,MessageBoxImage.Information);
        }
    }
}

