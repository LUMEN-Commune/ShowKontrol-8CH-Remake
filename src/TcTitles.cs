using System;
using System.Net;
using System.Net.Sockets;
namespace DeckTime {
    sealed partial class BankReader {
        sealed class LayerName {
            public uint Id;
            public bool HaveStatus,Active,Waiting;
            public uint StagedId,PreviousId;
            public double StagedAt=Clock.Never;
            public string Name="",StagedName="";
            public int Tries;
            public double Next,RequestedAt=Clock.Never;
            public void Switch(uint id,bool status){
                if(id!=Id){Id=id;Name="";Tries=0;Next=0;RequestedAt=Clock.Never;}
                if(status&&id!=0)HaveStatus=true;
                if(!status||id!=0)Waiting=false;
            }
        }
        readonly LayerName[] layers={new LayerName(),new LayerName(),new LayerName(),new LayerName()};
        string advert="",stagedNode;
        double advertAt=Clock.Never;
        double statusAt=Clock.Never;
        int statusSequence;
        IPEndPoint destination;
        public long Meta;
        internal static bool DecodeName(byte[] d,int n,out int layer,out uint track,out string name){
            layer=-1;track=0;name="";
            if(d==null||n<547||n>d.Length||d[2]!=3||d[4]!=84||d[5]!=67||d[6]!=78||d[7]!=200||d[24]!=4||d[25]<1||d[25]>4)return false;
            layer=d[25]-1;track=Bytes.L32(d,543);
            if(track==UInt32.MaxValue)track=0;
            name=TitleText.Decode(d,285,256,d[3]>=5);
            return name.Length>0;
        }
        void ReadTc(byte[] data,int n,int port,IPAddress sender,double now){
            if(data==null||n<24||n>data.Length||data[2]!=3||data[4]!=84||data[5]!=67||data[6]!=78)return;
            // Sockets are shared between banks. A time-only bank must also
            // reject metadata mistakenly sent to the TIME port itself.
            if(data[7]==254?port!=TcNet.TimingPort:Config.Mode!=InMode.TcJoin)return;
            int identity=Bytes.L16(data,0);
            if(Config.TcId>=0&&identity!=Config.TcId)return;
            string who=sender+"#"+identity;
            if(tcIdentity!=null&&tcIdentity!=who&&now-tcSeen<2200){Rejected++;Info="多个 TCNet 源，已锁定首个节点";return;}
            // Only unicast a standard request to the advertised listener of
            // the timed master/repeater on the configured LAN. No auth data.
            if(data[7]==2&&n>=68&&Config.Mode==InMode.TcJoin&&(data[17]==2||data[17]==8)){
                int listener=Bytes.L16(data,26);
                if(listener>=65023&&!sender.Equals(Config.Nic.Broadcast)&&!sender.Equals(IPAddress.Any)){
                    advert=who;advertAt=now;
                    destination=(data[18]&1)!=0?null:new IPEndPoint(sender,listener);
                }
                return;
            }
            bool canAsk=destination!=null&&advert==who&&now-advertAt<=3000;
            if(data[7]==254&&TcNet.Header(data,n)){
                // Node lock expiry allows another sender to take over. A gap
                // from the same sender does not prove a track was reloaded.
                if(tcIdentity!=who){
                    if(stagedNode!=who) {
                        statusAt=Clock.Never;
                        for(int i=0;i<4;i++){layers[i]=new LayerName();if(i<Config.Count&&tcIdentity!=null)decks[Config.First+i].Reset();}
                    }
                    stagedNode=null;
                }
                tcIdentity=who;tcSeen=now;Ticks++;
                for(int i=0;i<Config.Count;i++){
                    Update u;if(!TcNet.Read(data,n,i,out u))continue;
                    Deck deck=decks[Config.First+i];
                    var item=layers[i];
                    int anonymous=item.Active&&item.Id==0&&Config.Mode==InMode.TcJoin?deck.SongIdentity:-1;
                    if(!deck.Feed(u,now,who))continue;
                    if(u.Mode==0||u.Mode==2){
                        if(item.Active)layers[i]=new LayerName {HaveStatus=item.HaveStatus,PreviousId=item.Id};
                        continue;
                    }
                    // A newly reported ID and its matching title may arrive
                    // while the layer is still loading. Only a near, active
                    // TIME from the same node can publish that pair.
                    if(!item.Active&&item.StagedId!=0&&now-item.StagedAt<=350&&
                       deck.TcName(who,item.StagedId,item.StagedName,true,item.StagedAt,canAsk)) {
                        item.Switch(item.StagedId,true);
                        if(item.StagedName.Length!=0){item.Name=item.StagedName;Meta++;}
                    }
                    item.Active=true;
                    // Never replay a cached ID as if a new status had arrived.
                    if(!item.Waiting&&(deck.NeedsIdentity||anonymous>=0&&anonymous!=deck.SongIdentity)){
                        item.Waiting=true;item.Tries=0;item.Next=0;item.Name="";item.RequestedAt=Clock.Never;
                    }
                }
                return;
            }
            // Buffer one configured source without claiming the node lock.
            if(tcIdentity==null&&data[7]==5&&n>=82&&(Config.TcSource!=null||Config.TcId>=0)&&
               (stagedNode==null||now-statusAt>350))stagedNode=who;
            if(tcIdentity!=who&&stagedNode!=who)return;
            if(data[7]==5 && n>=82){
                if(now-statusAt<350&&((data[16]-statusSequence)&255)>195){Rejected++;return;}
                statusAt=now;statusSequence=data[16];
                for(int k=0;k<Config.Count;k++) {
                    uint id=Bytes.L32(data,50+4*k);if(id==UInt32.MaxValue)id=0;
                    var item=layers[k];
                    if(!item.Active){
                        if(id==item.PreviousId)id=0;
                        if(item.StagedId!=id||now-item.StagedAt>350)item.StagedName="";
                        item.StagedId=id;item.StagedAt=now;continue;
                    }
                    if(decks[Config.First+k].TcName(who,id,"",true,now,canAsk))item.Switch(id,true);
                }
                return;
            }
            int layer;uint track;string name;
            if(!DecodeName(data,n,out layer,out track,out name)||layer>=Config.Count)return;
            var current=layers[layer];
            if(!current.Active) {
                if(track!=0&&track==current.StagedId&&now-current.StagedAt<=350)current.StagedName=name;
                else Rejected++;
                return;
            }
            if(now-tcSeen>350&&(now-statusAt>350||!current.HaveStatus||current.Id!=track||track==0))return;
            // After a duration change, a cached reply (including ID zero)
            // must not label the new timeline. Only a successful *new*
            // query on the advertised return port or a new status can do so.
            bool freshQuery=current.Waiting&&port==tcListen&&current.RequestedAt>=0&&
                            now>=current.RequestedAt&&now-current.RequestedAt<=2500&&
                            (!current.HaveStatus||track!=0&&track!=current.Id);
            if(!freshQuery&&(current.Waiting||current.HaveStatus&&track!=current.Id)){Rejected++;return;}
            if(decks[Config.First+layer].TcName(who,track,name,false,now,false,freshQuery)) {
                current.Switch(track,false);current.Name=name;Meta++;
            }else Rejected++;
        }
        internal static byte[] AskTitle(byte[] hello,int layer) {
            if(hello.Length<24||layer<1||layer>4)throw new ArgumentException();
            byte[] b=new byte[26];Buffer.BlockCopy(hello,0,b,0,24);b[7]=20;b[24]=4;b[25]=(byte)layer;return b;
        }
        void GetNames(double now){
            if(Config.Mode!=InMode.TcJoin||destination==null||advert!=tcIdentity||now-advertAt>3000||now-tcSeen>400)return;
            for(int i=0;i<Config.Count;i++) {
                var item=layers[i];
                if(!item.Active||item.Name.Length!=0||item.Tries>=2||now<item.Next)continue;
                try{send.SendTo(AskTitle(NodePacket(false,now),i+1),destination);item.Tries++;item.RequestedAt=now;item.Next=now+2500;}
                catch(SocketException){item.Tries=2;Info="TCNet 歌名请求未送达";}
            }
        }
    }
}
