using System;
using System.Net;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Globalization;

namespace DeckTime {
    // Standalone TCNet 3.x Time datagram sender for explicitly configured
    // readers. It does not implement the licensed Bridge's extended services.
    sealed class TimingNet:IDisposable {
        internal const int Primary=8101, Secondary=8102;
        readonly Show show;
        readonly Plan plan;
        readonly Socket socket;
        readonly Func<bool> stopping;
        readonly byte[][] buffer={new byte[162],new byte[162]};
        readonly int[] generation={-1,-1,-1,-1,-1,-1,-1,-1};
        readonly bool[] lastActive=new bool[8];
        struct PublishedLoad {
            public bool Present;
            public int Index,Transport,Bar;
            public double Position,Total,Timecode;
        }
        readonly PublishedLoad[] published=new PublishedLoad[8];
        bool soloBoundary;
        bool disposed;
        double next=Clock.Never;
        int sequence,priorSelected=-1;
        public long Count;
        public TimingNet(Plan options,Show source):this(options,source,false) {}
        public TimingNet(Plan options,Show source,Func<bool> isStopping):this(options,source,false) {
            stopping=isStopping;
        }
        // Build can also be used as an in-memory encoder with no socket.
        internal TimingNet(Plan options,Show source,bool encodeOnly) {
            plan=options;show=source;
            if(encodeOnly)return;
            socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            try {
                socket.EnableBroadcast=true;socket.SendTimeout=50;
                if(plan.Sender!=null){socket.Bind(new IPEndPoint(plan.Sender.Ip,0));plan.Sender.SelectInterface(socket);}
            }catch{socket.Dispose();throw;}
        }
        public static int FpsCode(Rate rate){return rate.Code==2?29:rate.Nominal;}
        internal void Build(byte[] b,int bank,double now,bool stop) {
            Array.Clear(b,0,b.Length);int first=bank*4;
            soloBoundary=false;
            int id=bank==0?Primary:Secondary;
            b[0]=(byte)id;b[1]=(byte)(id>>8);b[2]=3;b[3]=5;
            Bytes.Text(b,4,3,"TCN");b[7]=254;Bytes.Text(b,8,8,bank==0?"DT8-01":"DT8-02");
            b[16]=(byte)sequence;b[17]=2;b[18]=8;
            Bytes.SetLE(b,20,(int)((now*1000.0)%1000000));b[105]=(byte)FpsCode(plan.Rate);
            for(int j=0;j<(plan.All?4:1);j++) {
                int i=plan.All?first+j:show.Selected;
                // Both the track position and the timecode use the same load.
                Reading raw=show.Raw(i,now),r=show.WithOffset(raw,plan.Rate);
                bool on=!stop&&r.Sending;
                bool moved=generation[i]!=r.Generation||!lastActive[i]||(!plan.All&&i!=priorSelected);
                bool current=raw.Online&&raw.Age<=raw.Timeout&&!raw.UnconfirmedTime&&(raw.HasSong||raw.Sending);
                // TIME carries no track ID. A complete change of transport
                // on the same output layer needs a visible load boundary,
                // even when the two durations are identical.
                int layer=plan.All?first+j:0;
                var before=published[layer];
                bool same=before.Present&&before.Index==i&&before.Transport==raw.TransportSerial;
                // A seek to the head can briefly require another numbered
                // status. Do not unload or expose an unverified new position.
                if(same&&raw.UnconfirmedTime){
                    on=false;current=true;
                    raw.Ms=before.Position;raw.Total=before.Total;raw.Bar=before.Bar;r.Ms=before.Timecode;
                }
                bool boundary=!stop&&current&&before.Present&&!same;
                published[layer]=new PublishedLoad{Present=current,Index=i,Transport=raw.TransportSerial,
                    Position=raw.Ms,Total=raw.Total,Bar=raw.Bar,Timecode=r.Ms};
                if(boundary){on=current=false;soloBoundary=!plan.All;}
                if(current) {
                    Bytes.SetLE(b,24+j*4,(int)Math.Round(Clock.Clamp(raw.Ms,0,86400000)));
                    Bytes.SetLE(b,56+j*4,(int)Math.Round(Clock.Clamp(raw.Total,0,86400000)));
                    b[88+j]=(byte)raw.Bar;b[154+j]=(byte)(raw.Air?255:0);
                }
                // Loading and idle explicitly end the downstream load, even
                // if both tracks have identical lengths and no metadata.
                bool loading=boundary||raw.Online&&raw.StatusFresh&&raw.Mode==2;
                b[96+j]=(byte)(on?(r.Mode==4?4:r.Mode==7?7:3):loading?2:current?5:0);
                int h=106+6*j;b[h]=(byte)FpsCode(plan.Rate);
                b[h+1]=(byte)(on?(moved?2:1):0);
                if(current) {
                    var tc=plan.Rate.Frame(plan.Rate.At(r.Ms));
                    b[h+2]=(byte)tc.H;b[h+3]=(byte)tc.M;b[h+4]=(byte)tc.S;b[h+5]=(byte)tc.F;
                }
                generation[i]=r.Generation;lastActive[i]=on;
                if(!plan.All)priorSelected=i;
            }
        }
        public void Send(double now,bool stop) {
            if(disposed||socket==null||(!stop&&now<next))return;
            if(next<0||now-next>40)next=now;
            next+=20;
            for(int k=0;k<(plan.All?2:1);k++){
                var b=buffer[k];Build(b,k,now,stop);
                if(!stop&&stopping!=null&&stopping())break;
                socket.SendTo(b,k==0?plan.TimeA:plan.TimeB);Count++;
                // A solo change has no other channels to disturb, so publish
                // the current time in the same cycle with its own sequence.
                if(soloBoundary){
                    sequence++;Build(b,k,now,stop);
                    if(stopping!=null&&stopping())break;
                    socket.SendTo(b,plan.TimeA);Count++;
                }
            }
            sequence++;
        }
        public void Dispose() {
            if(disposed)return;
            try{if(Count>0)Send(Clock.Now,true);}catch(SocketException){}
            disposed=true;if(socket!=null)socket.Dispose();
        }
    }
}

