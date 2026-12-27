using System;
using System.Text;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
namespace DeckTime {
    static class TitleText {
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        static readonly Encoding Little=new UnicodeEncoding(false,false,true);
        static readonly Encoding Big=new UnicodeEncoding(true,false,true);
        public static string Clean(string s){
            if(String.IsNullOrWhiteSpace(s))return "";
            var b=new StringBuilder();
            foreach(char c in s){
                if(c=='\0')break;
                if(c=='\ufeff'||c=='\u200b')continue;
                if(c<' '||c=='\u007f')b.Append(' ');else b.Append(c);
                if(b.Length>=384)break;
            }
            if(b.Length>0&&Char.IsHighSurrogate(b[b.Length-1]))b.Length--;
            string v=b.ToString().Trim();
            try{return v.Normalize(NormalizationForm.FormC);}catch(ArgumentException){return "";}
        }
        public static string Decode(byte[] data,int pos,int size,bool wide){
            if(data==null||pos<0||size<0||pos>data.Length-size)return "";
            int end=pos+size, n=0;
            Encoding codec=Utf8;
            if(wide){
                bool be=size>=2&&data[pos]==254&&data[pos+1]==255;
                codec=be?Big:Little;
                while(pos+n+1<end&&(data[pos+n]!=0||data[pos+n+1]!=0))n+=2;
            }else while(pos+n<end&&data[pos+n]!=0)n++;
            try{return Clean(codec.GetString(data,pos,n));}catch(DecoderFallbackException){return "";}
        }
        public static string Short(string s,int max){
            if(String.IsNullOrEmpty(s)||s.Length<=max)return s??"";
            int take=Math.Max(1,max-1);
            if(Char.IsHighSurrogate(s[take-1]))take--;
            return s.Substring(0,take)+"…";
        }
    }
    sealed partial class Deck {
        string baseTitle="",baseOrigin="",manualTitle="",manualOrigin="";
        int songSerial,transportSerial;
        uint tcId;
        bool tcPending;
        double tcLastKnownLength;
        internal MediaEpochs Discs=new MediaEpochs();
        readonly LocalCatalog[,] catalogs=new LocalCatalog[7,4];
        LocalCatalog bound,gridOwner,assigning;
        TrackEntry localEntry;
        string sourceTitle="",sourceOrigin="",importTitle="";
        double sourceLength,importLength;
        WaveData sourceWave,localWave;
        bool lookingUp,lookupDone;
        int lookupLimit;
        double waitingSince=Clock.Never;
        static bool LocalSlot(int src,int slot){return src>=1&&src<=6&&(slot==2||slot==3);}
        int DiscEpoch(int src,int slot){return LocalSlot(src,slot)?Discs.Get(src,slot):0;}
        internal void AutoLibrary(bool enabled,int count=6){lock(gate)lookupLimit=enabled?count:0;}
        void TrackLookup(string message){
            lookingUp=message!=null&&(message.StartsWith("读取设备库",StringComparison.Ordinal)||message.StartsWith("读取索引",StringComparison.Ordinal));
            lookupDone=!lookingUp;
        }
        internal void LibraryNote(int serial,string message,bool pending){
            lock(gate){
                if(serial!=songSerial||waitingIdentity)return;
                lookingUp=pending;lookupDone=!pending;
                if(grid==null||grid.Origin=="LINK 网格")detail=message??"";
            }
        }
        internal void ExpectTcTitle(double now){
            lock(gate)if(waitingSince<0)waitingSince=now;
        }
        internal void CancelLookup(int serial){
            lock(gate){
                if(serial!=songSerial||!lookingUp)return;
                lookingUp=false;
                if(detail.StartsWith("读取",StringComparison.Ordinal))detail="";
            }
        }
        bool AwaitingTitle(double now){
            if(manualTitle.Length!=0||baseTitle.Length!=0||lookupDone)return false;
            if(lookingUp)return true;
            return waitingSince>=0&&now-waitingSince<5200;
        }
        // Keep device metadata, a local binding, and a one-off grid separate.
        // Metadata is published with one deck lock, never as a new title plus
        // the previous library's duration. Absolute packets own their length.
        bool FitsBinding(string title,double duration){
            if(localEntry==null)return true;
            return (localEntry.Duration<=0||duration<=0||localEntry.Duration*1000.0==duration)&&
                (String.IsNullOrEmpty(localEntry.Title)||String.IsNullOrEmpty(title)||localEntry.Title==title);
        }
        void ResolveMetadata(){
            if(isTc)return;
            string name=localEntry==null?"":localEntry.Title??"";
            double length=localEntry==null?0:localEntry.Duration*1000.0;
            bool same=FitsBinding(sourceTitle,sourceLength);
            baseTitle=importTitle.Length>0?importTitle:name.Length>0?name:same?sourceTitle:"";
            baseOrigin=baseTitle.Length==0?"":importTitle.Length>0||name.Length>0?"本地库":sourceOrigin;
            if(hasAbsolute&&total>0&&!waitingIdentity) {
                if(WrongLength(sourceWave,total))sourceWave=null;
                if(WrongLength(localWave,total))localWave=null;
            }
            wave=localWave??(same?sourceWave:null);
            if(!hasAbsolute)total=importLength>0?importLength:length>0?length:same?sourceLength:0;
            if(wave!=null&&(WrongLength(wave,total)||
                (importTitle.Length>0&&wave.Title.Length>0&&importTitle!=wave.Title)))wave=null;
            if(!hasAbsolute&&total<=0&&wave!=null&&wave.DurationMs>0)total=wave.DurationMs;
        }
        static bool WrongLength(WaveData value,double ms){
            return value!=null&&value.DurationMs>0&&ms>0&&Math.Abs(value.DurationMs-ms)>1600;
        }
        void DropGrid(){
            grid=null;gridOwner=null;locked=false;lockedBeat=0;generation++;
            reference=beatAt=pendingBeatAt=Clock.Never;position=0;
        }
        void RefreshBinding(){
            if(isTc||waitingIdentity||state.TrackType!=1||state.Track==0||state.Mode==0||state.Mode==2||!LocalSlot(state.Source,state.Slot))return;
            if(state.Source<=lookupLimit&&waitingSince<0&&(model.Contains("2000")||model.Contains("3000")))waitingSince=lastStatus;
            LocalCatalog next=catalogs[state.Source,state.Slot];
            if(next==bound)return;
            if(gridOwner!=null)DropGrid();
            bound=next;localWave=null;localEntry=null;
            if(bound!=null)bound.Entries.TryGetValue(state.Track,out localEntry);
            if(grid!=null&&grid.Origin=="LINK 网格"&&!FitsBinding(grid.Title,grid.Total))DropGrid();
            ResolveMetadata();
        }
        internal void BindCatalog(int src,int slot,LocalCatalog catalog){
            lock(gate){
                if(!LocalSlot(src,slot)||!catalog.IsCurrent)return;
                var previous=catalogs[src,slot];
                if(previous!=null&&previous!=catalog)previous.IsCurrent=false;
                catalogs[src,slot]=catalog;
                RefreshBinding();
            }
        }
        internal bool HasManualGrid(int serial){
            lock(gate)return serial==songSerial&&grid!=null&&gridOwner==null&&grid.Origin!="LINK 网格";
        }
        internal bool LoadBoundGrid(Reading at,LocalCatalog catalog,GridData data){
            lock(gate){
                if(waitingIdentity||!catalog.IsCurrent||catalog!=bound||at.SongSerial!=songSerial||HasManualGrid(at.SongSerial))return false;
                assigning=catalog;
                try{return Assign(at.Track,at.Source,at.Slot,data);}
                finally{assigning=null;}
            }
        }
        void ApplyGrid(GridData data){
            grid=data;gridOwner=assigning;
            if(data==null){importTitle="";importLength=0;}
            else if(assigning==null){
                if(data.Origin=="LINK 网格"){
                    if(data.Total>0)sourceLength=data.Total;
                    if(data.Title.Length>0){sourceTitle=TitleText.Clean(data.Title);sourceOrigin="设备库";}
                }else{
                    if(data.Total>0)importLength=data.Total;
                    if(data.Title.Length>0)importTitle=TitleText.Clean(data.Title);
                }
            }
            ResolveMetadata();
        }
        public int SongIdentity{get{lock(gate)return songSerial;}}
        void ForgetTitle(bool mediaOnly=false){
            if(!mediaOnly)transportSerial++;
            lookingUp=lookupDone=false;waitingSince=Clock.Never;
            bound=gridOwner=null;localEntry=null;wave=sourceWave=localWave=null;
            sourceTitle=sourceOrigin=importTitle=baseTitle=baseOrigin=manualTitle=manualOrigin="";
            sourceLength=importLength=0;songSerial++;tcId=0;tcPending=false;tcLastKnownLength=0;
        }
        void SetBaseName(string s,string origin){
            if(baseOrigin=="本地库"&&origin=="设备库")return;
            s=TitleText.Clean(s);if(s.Length==0)return;
            baseTitle=s;baseOrigin=origin;
        }
        // Match a whole load, not just the record ID. An A -> B -> A swap
        // must not let an old I/O completion label the new song.
        public bool NameFromLibrary(uint id,int src,int media,int serial,string title,string origin){
            lock(gate){
                if(isTc||waitingIdentity||id==0||serial!=songSerial||id!=state.Track||src!=state.Source||media!=state.Slot||state.Mode==0||state.Mode==2)return false;
                lookingUp=false;lookupDone=true;
                string name=TitleText.Clean(title);if(name.Length==0)return false;
                if(sourceOrigin!="本地库"||origin!="设备库"){sourceTitle=name;sourceOrigin=origin;}
                ResolveMetadata();
                if(detail.StartsWith("读取",StringComparison.Ordinal))detail="";
                return baseTitle.Length>0;
            }
        }
        internal bool DeviceEntry(uint id,int src,int media,int serial,TrackEntry entry){
            lock(gate){
                if(isTc||waitingIdentity||id==0||serial!=songSerial||id!=state.Track||src!=state.Source||media!=state.Slot||state.Mode==0||state.Mode==2)return false;
                lookingUp=false;lookupDone=true;
                string title=TitleText.Clean(entry.Title);
                if(sourceTitle!=title||sourceLength!=entry.Duration*1000.0){
                    sourceWave=null;
                    if(grid!=null&&grid.Origin=="LINK 网格")DropGrid();
                }
                sourceTitle=title;sourceOrigin="设备库";sourceLength=entry.Duration*1000.0;
                ResolveMetadata();
                if(detail.StartsWith("读取",StringComparison.Ordinal))detail="";
                return title.Length>0;
            }
        }
        public bool LoadGrid(uint id,int src,int media,int serial,GridData data) {
            lock(gate){
                if(waitingIdentity||serial!=songSerial)return false;
                if(data!=null&&data.Origin=="LINK 网格"&&!FitsBinding(data.Title,data.Total))return false;
                return Assign(id,src,media,data);
            }
        }
        public bool OverrideName(int serial,string title,string origin){
            lock(gate){
                if(serial!=songSerial||waitingIdentity||blocked||conflict||seen<0)return false;
                manualTitle=TitleText.Clean(title);manualOrigin=origin;return true;
            }
        }
        public void ClearLocal(LocalCatalog target=null){
            lock(gate){
                for(int u=1;u<=6;u++)for(int s=2;s<=3;s++)
                    if(catalogs[u,s]!=null&&(target==null||catalogs[u,s]==target)){
                        catalogs[u,s].IsCurrent=false;catalogs[u,s]=null;
                    }
                if(target!=null&&bound!=target)return;
                if(gridOwner!=null)DropGrid();
                bound=null;localEntry=null;localWave=null;
                if(target==null&&sourceOrigin=="本地库"){sourceTitle=sourceOrigin="";sourceLength=0;sourceWave=null;}
                ResolveMetadata();
            }
        }
        public void ClearMedia(int src,int slot,bool advance=true){
            lock(gate){
                if(LocalSlot(src,slot)){
                    if(advance)Discs.Advance(src,slot);
                    if(catalogs[src,slot]!=null)catalogs[src,slot].IsCurrent=false;
                    catalogs[src,slot]=null;
                }
                if(state.Source==src&&state.Slot==slot){
                    // Eject revokes metadata only. A loaded deck may keep
                    // playing; only transport status can establish a reload.
                    ForgetTitle(true);
                    if(hasAbsolute&&!isTc)ForgetRemovedPosition();
                    else if(!isTc){DropGrid();total=0;}
                }
            }
        }
        public bool TcName(string node,uint id,string name,bool isStatus,double now=Clock.Never,bool canAsk=false,bool freshQuery=false){
            lock(gate){
                if(!isTc||owner!=node||blocked||conflict||mode==0||mode==2)return false;
                if(id==0&&tcId!=0){
                    if(isStatus)WaitForIdentity();
                    return false;
                }
                if(waitingIdentity){
                    // A reply to a query issued before the interruption cannot
                    // bind a candidate TIME stream to the previous track.
                    if(id==0||!isStatus&&!freshQuery||lengthConflict&&id==tcId)return false;
                    waitingIdentity=lengthConflict=false;
                }
                if(tcId!=id&&(id!=0||isStatus)){
                    bool first=tcId==0&&baseTitle.Length==0;
                    if(!first){
                        RetirePosition(now);
                        ForgetTitle();
                        // Status can precede timing. Hold the new ID pending
                        // until a subsequent time packet provides its duration.
                        tcPending=true;total=position=rawAbs=0;
                        rawAt=lastMotion=reference=tcBaseAt=beatAt=Clock.Never;
                        previousBar=0;rate=1;
                        locked=playing=false;generation++;
                    }
                    tcId=id;
                }
                if(isStatus) {
                    tcStatusAt=now;
                    if(canAsk&&id!=0)ExpectTcTitle(now);
                }
                if(!String.IsNullOrEmpty(name))SetBaseName(name,"TCNet");
                return true;
            }
        }
    }
    // Group-wide, not per lane: a lane can move between groups after a
    // disconnect, while the two networks reuse the same unit and track IDs.
    sealed class MediaEpochs {
        readonly int[,] epochs=new int[7,4];
        internal int Get(int unit,int slot){lock(epochs)return epochs[unit,slot];}
        internal int[,] Snapshot(){lock(epochs)return (int[,])epochs.Clone();}
        internal void Advance(int unit,int slot){lock(epochs)epochs[unit,slot]++;}
    }
    sealed class MediaScope {
        readonly int[,] a,b;
        public MediaScope(Deck[] decks){
            a=decks[0].Discs.Snapshot();b=decks[decks.Length-1].Discs.Snapshot();
        }
        public static bool Allows(MediaScope scope,int split,Reading r){
            if((r.Slot!=2&&r.Slot!=3)||r.Source<1||r.Source>6)return true;
            return scope==null?r.MediaEpoch==0:(r.Index<split?scope.a:scope.b)[r.Source,r.Slot]==r.MediaEpoch;
        }
    }
    sealed class TitleIndex {
        readonly Dictionary<string,string> index=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        MediaScope scope;
        public TitleIndex Bind(Deck[] decks){
            if(scope!=null)return this;
            var copy=(TitleIndex)MemberwiseClone();copy.scope=new MediaScope(decks);return copy;
        }
        public string FileName;
        public int Count{get{return index.Count;}}
        public static string Key(int split,Reading r) {
            return (r.Index<split?"A":"B")+","+r.Source+","+r.Slot+","+r.Track;
        }
        public string Find(int split,Reading r){
            string t;return r.Track>0&&!r.TitlePending&&MediaScope.Allows(scope,split,r)&&index.TryGetValue(Key(split,r),out t)?t:"";
        }
        public static TitleIndex Load(string path) {
            LocalPart.VerifyLocal(path);
            if(new FileInfo(path).Length>8*1024*1024)throw new IOException("歌名表不能超过 8 MiB。");
            return Parse(File.ReadAllLines(path,new UTF8Encoding(false,true)),Path.GetFileName(path));
        }
        public static TitleIndex Parse(IEnumerable<string> lines,string name) {
            var data=new TitleIndex{FileName=name};int n=0;
            foreach(string line in lines) {
                n++;if(n>50001)throw new IOException("歌名表最多 50,000 行。");
                string text=line.Trim().TrimStart('\ufeff');
                if(text==""||text.StartsWith("#")||text.StartsWith("Bank,",StringComparison.OrdinalIgnoreCase))continue;
                string[] parts=text.Split(new[]{','},5);int src,slot;uint id;
                if(parts.Length!=5||!(parts[0].ToUpperInvariant()=="A"||parts[0].ToUpperInvariant()=="B")||
                   !Int32.TryParse(parts[1],out src)||!Int32.TryParse(parts[2],out slot)||slot<0||slot>9||
                   src<(slot>=2&&slot<=4?1:0)||src>(slot==4?255:6)||
                   !UInt32.TryParse(parts[3],out id)||id==0)throw new FormatException("歌名表第 "+n+" 行无效。需要组、来源机号、介质槽、曲目 ID、歌名。");
                string title=parts[4].Trim();
                if(title.Length>=2&&title[0]=='"'&&title[title.Length-1]=='"')title=title.Substring(1,title.Length-2).Replace("\"\"","\"");
                title=TitleText.Clean(title);
                string key=parts[0].ToUpperInvariant()+","+src+","+slot+","+id;
                if(title==""||data.index.ContainsKey(key))throw new FormatException("歌名表第 "+n+" 行的标题为空或曲目键重复。");
                data.index[key]=title;
            }
            if(data.Count==0)throw new FormatException("歌名表中没有可用曲目。");
            return data;
        }
    }
}

