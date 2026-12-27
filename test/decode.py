"""Independent offline test of the exported bit streams, based on the published wire formats.
No files, devices or network resources other than the requested signal test directory."""
import sys, csv, wave, math
from pathlib import Path
from collections import defaultdict
import numpy as np
base=Path(sys.argv[1])
fps=[24,25,30000/1001,30];nom=[24,25,30,30]
def number(t,k):
 h,m,s,f=t;N=nom[k]
 assert 0<=h<24 and 0<=m<60 and 0<=s<60 and 0<=f<N
 assert not(k==2 and m%10 and not s and f<2)
 mins=h*60+m
 return (mins*60+s)*N+f-(2*(mins-mins//10) if k==2 else 0)
def first(c,k):return number((3*c+1,0,58,0),k)
def readword(bits,code):
 assert len(bits)==80 and ''.join(str(int(x)) for x in bits[64:])=='0011111111111101',bits
 assert np.sum(bits)%2==0
 def get(x,n):
  return sum(int(bits[i])<<(i-x) for i in range(x,x+n))
 for offset in range(4,64,8):assert get(offset,4)==0
 assert get(10,1)==int(code==2)
 assert get(27 if code==1 else 59,1)==0
 return number((get(48,4)+get(56,2)*10,get(32,4)+get(40,3)*10,get(16,4)+get(24,3)*10,get(0,4)+get(8,2)*10),code)
def test_wave():
 counts=[];seen=0
 for k in range(4):
  with wave.open(str(base/('tone%d.wav'%k)),'rb') as w:
   assert w.getnchannels()==8 and w.getsampwidth()==2
   sr=w.getframerate()
   data=np.frombuffer(w.readframes(w.getnframes()),dtype='<i2').reshape(-1,8)
  total=0
  for channel in range(8):
   x=data[:,channel];assert (np.abs(x)==4095).all()
   edges=np.r_[0,np.flatnonzero(x[:-1]!=x[1:])+1]
   half=sr/(160*fps[k])
   periods=np.rint(np.diff(edges)/half).astype(int)
   assert np.all((periods==1)|(periods==2))
   # A transition every full bit encodes a zero, a pair of half periods a one.
   bits=[];i=0
   while i<len(periods)-1:
    if periods[i]==1:
     assert periods[i+1]==1
     bits.append(1);i+=2
    else:bits.append(0);i+=1
   n=len(bits)//80
   assert n>=int(6*fps[k])-1
   for j in range(n):
    assert readword(bits[j*80:j*80+80],k)==first(channel,k)+j,(k,channel,j)
   total+=n
  seen+=total;counts.append(total)
 print("LTC",counts,"=",seen,"complete frames, 8 channels, 44.1/48 kHz, BMC, odd/even, BCD, DF, sync OK")
def streams(file):
 by=defaultdict(list)
 for k,c,t,v in csv.reader((base/file).open()):
  by[(int(k),int(c))].append((float(t),bytes.fromhex(v)))
 assert len(by)==32
 return by
def test_midi():
 qcount=0;locate=0;blockcount=0
 for (k,c),q in streams("midi.csv").items():
  start=first(c,k)
  t0,p=q[0];assert p[:5]==b'\xf0\x7f\x7f\x01\x01' and p[9]==247 and p[5]>>5==k
  assert number((p[5]&31,p[6],p[7],p[8]),k)==start+math.floor(t0*fps[k]/1000+1e-7)
  locate+=1
  for j,(t,p) in enumerate(q[1:]):
   assert len(p)==2 and p[0]==241 and p[1]>>4==j%8
   qcount+=1
   if j%8==0:v=[];origin=t
   v.append(p[1]&15)
   if len(v)==8:
    assert (v[7]>>1)==k
    f=number((v[6]+((v[7]&1)<<4),v[4]+(v[5]<<4),v[2]+(v[3]<<4),v[0]+(v[1]<<4)),k)
    assert f==start+math.floor(origin*fps[k]/1000+1e-7),(f,origin,start)
    assert abs(t-origin-7*250/fps[k])<=1
    blockcount+=1
 print("MTC",locate,"locates,",qcount,"quarter frames,",blockcount,"complete time words, nibble order + timestamps OK")
def test_net():
 cnt=0
 for (k,c),msgs in streams("art.csv").items():
  previous=None
  for ms,p in msgs:
   assert p[:13]==b'Art-Net\0\0\x97\0\x0e\0' and len(p)==19
   assert p[13]==c+1 and p[18]==k
   f=number(tuple(reversed(p[14:18])),k)
   assert f==first(c,k)+math.floor(ms*fps[k]/1000+1e-7),(k,c,ms,f)
   if previous is not None:assert f==previous+1
   previous=f;cnt+=1
 print("Art-Net",cnt,"ArtTimeCode validated, 8 stream IDs, 4 rates, no gaps")
test_wave();test_midi();test_net()

