'use strict';
// Independent OSC client and receiver. Uses two ephemeral IPv4 loopback sockets.
// No external address, port 7000, media service or DJ network is contacted.
const dgram=require('node:dgram'),assert=require('node:assert/strict');
const {spawn}=require('node:child_process'),path=require('node:path');
const addr='127.0.0.1';
const a=dgram.createSocket('udp4'), b=dgram.createSocket('udp4'), logs=[];
function encodeString(s){const v=Buffer.from(s,'utf8'),out=Buffer.alloc((v.length+4)&~3);v.copy(out);return out;}
function integer(n){const t=Buffer.alloc(4);t.writeInt32BE(n);return t;}
function msg(address,v){
 const type=typeof v==='string'?'s':typeof v==='number'?'i':'';
 return Buffer.concat([encodeString(address),encodeString(','+type),type==='i'?integer(v):type==='s'?encodeString(v):Buffer.alloc(0)]);
}
function decode(packet){
 let at=0;function string(){
    let end=packet.indexOf(0,at);assert(end>=at);
    let s=packet.toString('utf8',at,end);at=(end+4)&~3;for(let i=end;i<at;i++)assert.equal(packet[i],0);
    return s;
 }
 const p=string(), tags=string();assert(tags.startsWith(','));
 const args=Array.from(tags.slice(1),type=>{
    if(type==='s')return string();
    if(type==='i'||type==='f'){let n=type==='i'?packet.readInt32BE(at):packet.readFloatBE(at);at+=4;return n;}
    throw Error(type);
 });
 assert.equal(at,packet.length);return{p,tags,args};
}
const pause=ms=>new Promise(r=>setTimeout(r,ms));
function socket(s,to){return new Promise(resolve=>{
 s.on('message',(packet,rinfo)=>{assert.equal(rinfo.address,addr);logs.push({to,...decode(packet)});});
 s.bind(0,addr,()=>resolve(s.address().port));
});}
async function expect(to,p,first){
 for(let i=0;i<150;i++){
    const got=logs.find(m=>m.to===to&&m.p===p&&m.args[0]===first);
    if(got)return got;
    await pause(10);
 }
 throw Error('missing '+p+' on '+to+'; '+JSON.stringify(logs));
}
async function main(){
 let [tx,res]=await Promise.all([socket(a,'TX'),socket(b,'RES')]);
 const proc=spawn(path.resolve(process.argv[2]||'OscPortTest.exe'),[String(tx),String(res)],{windowsHide:true,stdio:['ignore','pipe','pipe']});
 const ended=new Promise((resolve,reject)=>{proc.on('error',reject);proc.on('exit',code=>resolve(code));});
 let output='';proc.stdout.on('data',d=>output+=d.toString());proc.stderr.on('data',d=>output+=d.toString());
 for(let t=0;t<250&&!output.includes('\n');t++)await pause(10);
 let port=parseInt(output,10);assert(port>1024&&port<65536,output);
 const text='/composition/layers/1/clips/1/video/effects/textblock/effect/text/params/lines';
 await expect('RES',text,'霓虹海岸');let titles=logs.filter(r=>r.p.startsWith('/test/'));
 for(let i=0;i<50&&titles.length<8;i++){await pause(10);titles=logs.filter(r=>r.p.startsWith('/test/'));}
 assert.equal(titles.length,8);for(let m of titles){assert.equal(m.tags,',sifs');let n=m.args[1];assert.equal(m.p,'/test/'+n);assert(m.args[2]>99);assert.equal(m.args[3],(n<=4?'A':'B')+((n-1)%4+1));}
 let send=d=>a.send(d,port,addr);
 send(Buffer.from([33,43,2,1,2])); // bad framed packet
 send(msg('/decktime/select',6));await expect('RES',text,'星河以北');
 const newName='繁體中文／简体 · 🌙, {title} | 演出';
 send(msg('/decktime/6/name',newName));let got=await expect('RES',text,newName);assert.equal(got.tags,',s');await expect('TX','/test/6',newName);
 send(msg('/decktime/6/query'));await expect('TX','/decktime/6/title',newName);
 send(msg('/cue/7',1));await expect('RES','/composition/layers/1/clips/7/connect',1);
 send(msg('/composition/columns/4/connect',1));await expect('RES','/composition/columns/4/connect',1);
 send(msg('/demo/6/pause',1));await pause(90);send(msg('/demo/6/play',1));await expect('TX','/play/6',1);
 assert.equal(await ended,0,output);
 console.log('PASS independent Node OSC/UDP: eight numbered CJK titles + mixed args, remote selection, title override/query, RES direct + remapped triggers, pause/resume and malformed packet. '+logs.length+' valid datagrams.');
}
main().catch(e=>{console.error(e.message);process.exitCode=1;}).finally(()=>{a.close();b.close();});

