using System;
using System.Collections.Generic;
using System.Globalization;

namespace DeckTime {
    // A deterministic event engine. It samples the same per-deck clocks as
    // timecode. No UI timer is used for trigger decisions.
    sealed partial class OscLogic {
        // The Show owns exactly one load history per deck. OSC sessions get
        // fresh edge detectors and pending timers, never a new song by arming.
        internal sealed class PlaybackMemory {
            internal sealed class Load {
                readonly string address;
                readonly int serial;
                readonly bool tc;
                internal bool Played;
                internal readonly HashSet<string> Rules=new HashSet<string>(StringComparer.Ordinal);
                internal readonly Dictionary<Tuple<string,int>,SongMemory> Songs=new Dictionary<Tuple<string,int>,SongMemory>();
                internal Load(Reading r){address=r.Address;serial=r.TransportSerial;tc=r.Tc;}
                internal bool Matches(Reading r){return serial==r.TransportSerial&&address==r.Address&&tc==r.Tc;}
            }
            readonly Load[] current=new Load[8];
            internal Load Bind(Reading r){
                Load item=current[r.Index];
                if(item==null||!item.Matches(r))current[r.Index]=item=new Load(r);
                return item;
            }
            internal void Unload(int index){current[index]=null;}
        }
        sealed class Lane {
            public Reading Last;
            public PlaybackMemory.Load Load;
            public bool Known,Lost,Waiting;
            public double At;
            public string LastRes="",AnnouncedTitle="";
            public bool ResWasActive;
        }
        sealed class Condition {
            public double Pending=Clock.Never,Next=Clock.Never;
            public bool Fired,IsPending,StartEdge;
            public void Defer(double now){Pending=now;IsPending=true;}
        }
        readonly Lane[] lanes=new Lane[8];
        readonly Condition[,] checks;
        readonly string[] pointKeys;
        readonly Show show;
        readonly OscOptions config;
        readonly Action<bool,OscMsg> emit;
        readonly Action<string> warning;
        readonly Rate[] rates={new Rate(0),new Rate(1),new Rate(2),new Rate(3)};
        int previous=-1;
        double lastError=Clock.Never;
        // Generic maps have no persistent ID. Key the resolved rule by its
        // content and ordinal among identical copies, not its table position.
        static string Part(string value){return value.Length.ToString(CultureInfo.InvariantCulture)+":"+value;}
        static string[] PointKeys(SendMap[] maps){
            var keys=new string[maps.Length];var copies=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int j=0;j<maps.Length;j++){
                var m=maps[j];if(m.Event!=Fire.Point)continue;
                string key=String.Format(CultureInfo.InvariantCulture,"{0}/{1}/{2}/{3}/{4}/",m.Scope,m.Res,m.Repeat,m.PointMs,(int)m.FilterMode)
                    +Part(m.Filter)+Part(m.Path)+Part(m.Args);
                int copy;copies.TryGetValue(key,out copy);copies[key]=copy+1;
                keys[j]=copy.ToString(CultureInfo.InvariantCulture)+"/"+key;
            }
            return keys;
        }
        public OscLogic(Show src,OscOptions c,Action<bool,OscMsg> output,Action<string> warn) {
            show=src;config=c;emit=output;warning=warn;
            pointKeys=PointKeys(config.Send);
            checks=new Condition[8,config.Send.Length];
            for(int i=0;i<8;i++){lanes[i]=new Lane();for(int j=0;j<config.Send.Length;j++)checks[i,j]=new Condition();}
        }
        void Warn(string what,double now){if(now-lastError>1200){warning(what);lastError=now;}}
        OscContext Context(Reading r,string kind,double now,OscMsg input) {
            Rate rate=rates[show.FpsIndex];
            return new OscContext{Raw=r,Unit=show.Name(r.Index),Event=kind,Input=input,
                Timecode=rate.Frame(rate.At(show.Get(r.Index,now,rate).Ms)).ToString()};
        }
        // Apply only to explicit Text Block destinations. A raw thru message
        // must remain a one-to-one copy regardless of the subtitle preference.
        void SendWithFit(bool res,OscMsg message){
            if(res&&config.ResFit){
                var scale=ResQuick.ScaleMessage(message);
                if(scale!=null)emit(true,scale);
            }
            emit(res,message);
        }
        void FireMap(SendMap m,Reading r,double now,OscMsg input) {
            try{
                string kind=m.Event.ToString().ToLowerInvariant();
                SendWithFit(m.Res,Context(r,kind,now,input).Create(m.Path,m.Args));
            }catch(Exception e){Warn("发送规则 · "+e.Message,now);}
        }
        public void Manual(int index,OscMsg input,double now) {
            var r=show.Raw(index,now);
            foreach(var m in config.Send)if(m.Enabled&&m.Event==Fire.Manual&&(m.Res?config.Res:config.Tx)&&
                m.Accepts(index,show.Selected)){
                if(m.Filter.Length>0&&(!r.Online||!r.StatusFresh||!r.HasSong||r.UnconfirmedTime)){
                    Warn(show.Name(index)+" 未确认当前曲目，已拦截带曲目条件的手动触发。",now);
                    continue;
                }
                if(m.Matches(r))FireMap(m,r,now,input);
            }
        }
        public void Sample(double now) {
            int selected=show.Selected;bool selectedNow=previous>=0&&previous!=selected;
            for(int i=0;i<8;i++){
                var r=show.Raw(i,now);var a=lanes[i];var prev=a.Last;
                bool waiting=r.Online&&r.UnconfirmedTime;
                bool valid=r.Online&&r.StatusFresh&&!waiting;
                bool focused=selected==i;
                bool focusEvent=focused&&selectedNow;
                bool first=!a.Known;
                bool outage=!valid&&!waiting&&a.Known&&!a.Lost;
                bool back=valid&&(a.Lost||a.Waiting);
                // An unconfirmed TIME or position packet is neither a new
                // load nor an observation of the old song's transport state.
                bool newCycle=valid&&r.HasSong&&(a.Load==null||!a.Load.Matches(r)||!prev.HasSong);
                if(newCycle){a.Load=show.Playback.Bind(r);a.AnnouncedTitle="";}
                else if(valid&&r.HasTransport&&!r.HasSong&&(r.Mode==0||r.Mode==2)){
                    show.Playback.Unload(i);a.Load=null;
                }
                // A media invalidation discards pending metadata and any
                // crossing that spans it. It alone is not a playback edge.
                bool reset=newCycle||valid&&prev.SongSerial!=r.SongSerial;
                bool load=newCycle&&!first&&r.HasTransport;
                bool realChange=valid&&!first&&!back;
                bool play=r.HasTransport&&r.HasSong&&r.Running&&(load||realChange&&!prev.Running);
                bool pause=realChange&&!newCycle&&r.HasTransport&&prev.HasSong&&prev.Running&&!r.Running&&(r.Mode==5||r.Mode==6||r.Mode==17||r.Mode==0);
                bool airChange=valid&&!first&&!a.Lost;
                bool airOn=airChange&&r.Air&&!prev.Air;
                bool airOff=airChange&&!r.Air&&prev.Air;
                bool mark=realChange&&r.Running&&r.LastBeat>=0&&r.LastBeat!=prev.LastBeat&&now-r.LastBeat<125;
                bool firstPlay=play&&!a.Load.Played;
                bool named=valid&&r.HasSong&&!String.IsNullOrEmpty(r.Title);
                bool titleEvent=named&&r.Title!=a.AnnouncedTitle;
                if(named)a.AnnouncedTitle=r.Title;
                double elapsed=now-a.At;
                double evidenceGap=r.EvidenceAt-prev.EvidenceAt;
                double delta=r.EvidenceMs-prev.EvidenceMs;
                bool continuous=realChange&&prev.HasSong&&r.HasSong&&prev.Sending&&r.Sending&&!reset&&prev.Generation==r.Generation&&
                    !prev.Estimated&&!r.Estimated&&elapsed>=0&&elapsed<250&&evidenceGap>0&&evidenceGap<=(r.Absolute?150:375)&&
                    delta>0&&delta<=evidenceGap*Math.Max(prev.Speed,r.Speed)+65;
                if(config.Res&&config.ResText&&(config.ResAll||focused)){
                    string value=named?r.Title:"";
                    bool followFocus=focusEvent&&!config.ResAll;
                    if(value!=a.LastRes||followFocus||newCycle&&value.Length>0||outage&&a.ResWasActive){
                        if(value.Length>0||a.ResWasActive||followFocus){
                            try{
                                var msg=value==""?Context(r,"title",now,null).Create(config.ResPath,"s:"):
                                    Context(r,"title",now,null).Create(config.ResPath,config.ResValue);
                                SendWithFit(true,msg);a.LastRes=value;a.ResWasActive=value.Length>0;
                            }catch(Exception e){Warn("RES 歌名 · "+e.Message,now);a.LastRes=value;}
                        }
                    }
                }
                PlayMarkers(i,prev,r,now,firstPlay,reset,continuous,focused,focusEvent);
                for(int j=0;j<config.Send.Length;j++){
                    var m=config.Send[j];if(!m.Enabled||!(m.Res?config.Res:config.Tx))continue;
                    var c=checks[i,j];
                    if(newCycle&&m.Event==Fire.Point)c.Fired=a.Load.Rules.Contains(pointKeys[j]);
                    if(!m.Accepts(i,selected)||!valid||!r.HasSong||reset){c.IsPending=false;c.StartEdge=false;}
                    if(!m.Accepts(i,selected))continue;
                    bool yes=false;Reading value=r;bool canDelay=false;
                    switch(m.Event){
                        case Fire.Title:yes=titleEvent||focusEvent&&m.Scope==0&&named;break;
                        case Fire.Load:yes=load;canDelay=true;break;
                        case Fire.Play:yes=play;canDelay=true;break;
                        case Fire.FirstPlay:yes=firstPlay;canDelay=true;break;
                        case Fire.Pause:yes=pause;if(!r.HasSong)value=prev;break;
                        case Fire.AirOn:yes=airOn;canDelay=true;break;
                        case Fire.AirOff:yes=airOff;if(!r.HasSong)value=prev;break;
                        case Fire.Beat:yes=mark;break;
                        case Fire.Downbeat:yes=mark&&r.Bar==1;break;
                        case Fire.Point:
                            if(!valid||!r.HasSong)break;
                            if(c.Fired&&m.Repeat&&r.Sending&&!r.Estimated&&r.EvidenceMs<m.PointMs-120){
                                a.Load.Rules.Remove(pointKeys[j]);c.Fired=false;
                            }
                            bool cross=continuous&&prev.EvidenceMs<m.PointMs&&r.EvidenceMs>=m.PointMs;
                            if(m.PointMs==0&&(firstPlay||play&&m.Repeat))c.StartEdge=true;
                            if(!r.Running||r.EvidenceMs>120)c.StartEdge=false;
                            bool nearStart=r.Sending&&!r.Estimated&&!first&&(!back||load)&&m.PointMs==0&&c.StartEdge;
                            if(nearStart)c.StartEdge=false;
                            yes=(cross||nearStart)&&!c.Fired;
                            break;
                        case Fire.Select:yes=focusEvent;break;
                        case Fire.Lost:yes=outage;value=prev;break;
                        case Fire.Position:
                            yes=valid&&r.HasSong&&now>=c.Next&&r.Sending&&!r.Estimated&&(r.Total>0||!m.Args.Contains("{pos}"));
                            if(yes)c.Next=now+50;break;
                    }
                    if(c.IsPending){
                        bool due=now-c.Pending<=10000&&valid&&r.HasSong&&
                            (m.Event==Fire.Load||m.Event==Fire.AirOn||!StaleStart(prev,r,c.Pending,now))&&
                            (m.Event==Fire.Load||(m.Event==Fire.AirOn?r.Air:r.Running));
                        if(!due)c.IsPending=false;
                        else if(named){c.IsPending=false;yes=true;}
                    }
                    if(!yes)continue;
                    if(m.NeedsName&&String.IsNullOrEmpty(value.Title)){
                        if(canDelay)c.Defer(now);continue;
                    }
                    if(!m.Matches(value))continue;
                    if(m.Event==Fire.Point){c.Fired=true;a.Load.Rules.Add(pointKeys[j]);}
                    FireMap(m,value,now,null);
                }
                if(valid){a.Known=true;a.Lost=a.Waiting=false;a.Last=r;a.At=now;if(r.Running&&r.HasSong)a.Load.Played=true;}
                else if(waiting)a.Waiting=true;
                else if(a.Known)a.Lost=true;
            }
            previous=selected;
        }
        // Both the normal path and the emergency path must honor the same
        // first enabled match. An ordinary command is resolved again only
        // after the UI has committed any earlier selection.
        internal RecvMap IncomingRule(OscMsg msg,out int index){
            int selected=show.Selected;
            foreach(RecvMap m in config.Receive){
                index=m.Match(msg,selected);
                if(index>=0)return m;
            }
            index=-1;return null;
        }
        public void Incoming(OscMsg msg,double now,Action<Remote,int> control) {
            int i;
            var m=IncomingRule(msg,out i);
            if(m!=null){
                // Stopping does not depend on the deck, its lock or title.
                if(m.Action==Remote.Stop){
                    if(config.LiveRemote)control(m.Action,i);
                    else Warn("已拦截未启用的远程停发。",now);
                    return;
                }
                try {
                    switch(m.Action) {
                        case Remote.SetTitle:
                            var loaded=show.Raw(i,now);
                            if(!loaded.HasSong||msg.Data.Length!=1||!(msg.Data[0] is string))throw new FormatException("设置歌名需要已装载曲目和一个字符串。");
                            if(!show.Decks[i].OverrideName(loaded.SongSerial,(string)msg.Data[0],"OSC"))throw new FormatException("曲目已切换，未写入。");
                            break;
                        case Remote.Query:
                        case Remote.RelayOut:
                        case Remote.RelayRes:
                            bool res=m.Action==Remote.RelayRes;
                            if(!(res?config.Res:config.Tx)){Warn(res?"RES 输出未启用。":"通用 OSC 发送未启用。",now);break;}
                            string address=m.Target.Length==0?msg.Address:m.Target;
                            var response=Context(show.Raw(i,now),"receive",now,msg).Create(address,m.Args);
                            if(res&&m.Target.Length>0&&m.Args.Trim()!="*")SendWithFit(true,response);
                            else emit(res,response);
                            break;
                        case Remote.Manual:Manual(i,msg,now);break;
                        default:control(m.Action,i);break;
                    }
                }catch(Exception ex){Warn("接收映射 · "+ex.Message,now);}
                return;
            }
            if(config.Res&&config.ResThru&&msg.Address.StartsWith("/composition/",StringComparison.Ordinal))emit(true,msg);
        }
    }
}

