using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace DeckTime {
    static class Clock {
        static readonly double Factor = 1000.0 / Stopwatch.Frequency;
        public static double Now { get { return Stopwatch.GetTimestamp() * Factor; } }
        public const double Never = -1e12;
        public static double Clamp(double value, double min, double max) { return Math.Max(min, Math.Min(max,value)); }
        public static string Duration(double ms) {
            if (ms < 0) return "--:--.---";
            long t=(long)ms;
            return String.Format(CultureInfo.InvariantCulture,"{0:00}:{1:00}.{2:000}",t/60000,(t/1000)%60,t%1000);
        }
    }
    struct Stamp {
        public int H, M, S, F, Type;
        public override string ToString() {
            return String.Format(CultureInfo.InvariantCulture,"{0:00}:{1:00}:{2:00}{3}{4:00}",H,M,S,Type==2?";":":",F);
        }
    }
    sealed class Rate {
        public readonly int Code, Nominal;
        public readonly double Fps, FramesPerMs;
        public readonly int Day;
        public static readonly string[] Names={"24 fps", "25 fps", "29.97 DF", "30 fps"};
        public Rate(int code) {
            if (code<0 || code>3) throw new ArgumentOutOfRangeException("code");
            Code=code; Nominal=code==0?24:code==1?25:30;
            Fps=code==2?30000.0/1001:Nominal;
            FramesPerMs=Fps/1000;
            Day=code==2?2589408:86400*Nominal;
        }
        public long At(double ms) { return (long)Math.Floor(ms*FramesPerMs+1e-8); }
        public double Ms(long f) { return f/FramesPerMs; }
        public Stamp Frame(long count) {
            int f=(int)((count%Day+Day)%Day);
            if(Code==2) {
                int tens=f/17982, remainder=f%17982;
                f += 18*tens + 2*Math.Max(0,(remainder-2)/1798);
            }
            int seconds=f/Nominal;
            return new Stamp{H=seconds/3600,M=(seconds/60)%60,S=seconds%60,F=f%Nominal,Type=Code};
        }
        public int Parse(string text) {
            string[] items=(text??"").Trim().Replace(';',':').Split(':');
            int h,m,s,f;
            if(items.Length!=4 || !Digits(items[0],24,out h) || !Digits(items[1],60,out m) ||
               !Digits(items[2],60,out s) || !Digits(items[3],Nominal,out f))
                throw new FormatException("请输入有效起码 HH:MM:SS:FF，帧号须小于 "+Nominal+"。");
            int minutes=h*60+m, total=(minutes*60+s)*Nominal+f;
            if(Code==2) {
                if(m%10!=0 && s==0 && f<2) throw new FormatException("29.97 DF 每逢非整十分钟会跳过第 00、01 帧。");
                total-=2*(minutes-minutes/10);
            }
            return total;
        }
        static bool Digits(string x,int limit,out int n) {
            n=0;
            return x.Length==2 && Int32.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out n) && n>=0 && n<limit;
        }
    }
    static class Art {
        public const int Port=6454;
        public static byte[] Template(byte stream) {
            return new byte[] {65,114,116,45,78,101,116,0, 0,0x97,0,14,0,stream,0,0,0,0,0};
        }
        public static void Fill(byte[] p, Stamp s) {
            p[14]=(byte)s.F; p[15]=(byte)s.S; p[16]=(byte)s.M; p[17]=(byte)s.H; p[18]=(byte)s.Type;
        }
    }
    static class MidiCode {
        public static int Quarter(Stamp t,int part) {
            int q;
            switch(part) {
                case 0:q=t.F&15;break; case 1:q=t.F>>4;break;
                case 2:q=t.S&15;break; case 3:q=t.S>>4;break;
                case 4:q=t.M&15;break; case 5:q=t.M>>4;break;
                case 6:q=t.H&15;break; case 7:q=(t.H>>4)|(t.Type<<1);break;
                default:throw new ArgumentOutOfRangeException("part");
            }
            return 0xf1|((part*16+q)<<8);
        }
        public static byte[] Locate(Stamp t) {
            return new byte[]{0xf0,0x7f,0x7f,1,1,(byte)((t.Type<<5)|t.H),(byte)t.M,(byte)t.S,(byte)t.F,0xf7};
        }
    }
    // Each 80-bit word is sent least-significant bit first within each byte.
    static class Ltc {
        public static void Encode(byte[] word,Stamp s) {
            word[0]=(byte)(s.F%10); word[1]=(byte)(s.F/10 | (s.Type==2?4:0));
            word[2]=(byte)(s.S%10); word[3]=(byte)(s.S/10);
            word[4]=(byte)(s.M%10); word[5]=(byte)(s.M/10);
            word[6]=(byte)(s.H%10); word[7]=(byte)(s.H/10);
            word[8]=0xfc; word[9]=0xbf;
            int parity=0;
            for(int i=0;i<10;i++)parity^=word[i];
            parity^=parity>>4; parity^=parity>>2; parity^=parity>>1;
            if((parity&1)!=0) word[s.Type==1?7:3]|=8;
        }
    }
    // A complete BMC encoder for each physical output. Clock recovery happens
    // at block boundaries. A discontinuity always starts a new full LTC word.
    sealed class Tone {
        const double PhaseTolerance=1e-9;
        readonly byte[] word=new byte[10];
        int slot=-1, sign=-1;
        double phase;
        long number;
        bool started;
        public void Stop() { started=false; }
        public int Render(float[] dest,int lane,int stride,int length,int sampleRate,Rate rate,double ms,double speed,float level,bool jump) {
            if(length<=0)return 0;
            int first=0;
            if(ms<0||speed<=0||speed>2.2) {
                Stop();
                // ms is the signed time at the first sample after the queued
                // audio. Mute only this lane and start a whole word at zero.
                first=speed<=0||speed>2.2?length:
                    (int)Math.Min(length,Math.Ceiling(-ms*sampleRate/(1000.0*speed)-1e-8));
                for(int j=0;j<first;j++)dest[lane+j*stride]=0;
                if(first==length)return 0;
                ms=Math.Max(0,ms+first*1000.0*speed/sampleRate);
            }
            double target=ms*rate.FramesPerMs;
            double diff=target-(number+phase/160.0);
            if(!started || jump || Math.Abs(diff)>1.35) {
                number=(long)Math.Round(target,MidpointRounding.AwayFromZero);
                phase=0; slot=-1; sign=-1; started=true;
                Ltc.Encode(word,rate.Frame(number));
                diff=0;
            }
            // Small PLL correction avoids duplicate labels under clock drift.
            double inc=160*rate.Fps/sampleRate*(speed+Clock.Clamp(diff*0.12,-0.025*speed,0.025*speed));
            int end=length*stride;
            for(int k=lane+first*stride;k<end;k+=stride) {
                // Exact half-bit boundaries (e.g. 24 * 1/12) can land one
                // floating-point step below an integer. Use the same tolerance
                // for each edge as for the word rollover.
                int half=(int)(phase+PhaseTolerance);
                if(half!=slot) {
                    if((half&1)==0 || ((word[half>>4]>>((half>>1)&7))&1)!=0)sign=-sign;
                    slot=half;
                }
                dest[k]=sign*level;
                phase+=inc;
                if(phase+PhaseTolerance>=160) {
                    phase=Math.Max(0,phase-160); number++;
                    Ltc.Encode(word,rate.Frame(number));
                }
            }
            return length-first;
        }
    }
    static class WaveSample {
        // Diagnostic signal only, no music. Multichannel PCM uses WAVEFORMATEXTENSIBLE.
        public static void Write(string path,Rate rate,int seconds,int channels,int sampleRate,int[] starts) {
            if((channels!=1&&channels!=8)||seconds<1||seconds>120||starts.Length!=channels)throw new ArgumentException();
            using(var w=new BinaryWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))) {
                int size=seconds*sampleRate*channels*2;
                bool multi=channels>2;
                w.Write(Encoding.ASCII.GetBytes("RIFF"));w.Write(size+(multi?60:36));
                w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(multi?40:16);
                w.Write((ushort)(multi?0xfffe:1));w.Write((ushort)channels);w.Write(sampleRate);w.Write(sampleRate*2*channels);
                w.Write((ushort)(2*channels));w.Write((ushort)16);
                if(multi) {w.Write((ushort)22);w.Write((ushort)16);w.Write(0x63f);w.Write(new Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray());}
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(size);
                var tones=new Tone[channels];for(int i=0;i<channels;i++)tones[i]=new Tone();
                var samples=new float[channels*480];var bytes=new byte[samples.Length*2];
                for(int done=0;done<seconds*sampleRate;done+=480) {
                    int count=Math.Min(480,seconds*sampleRate-done);
                    for(int lane=0;lane<channels;lane++) tones[lane].Render(samples,lane,channels,count,sampleRate,rate,
                        rate.Ms(starts[lane])+done*1000.0/sampleRate,1,0.125f,false);
                    for(int j=0;j<count*channels;j++) {int x=(int)(samples[j]*32767);bytes[2*j]=(byte)x; bytes[2*j+1]=(byte)(x>>8);}
                    w.Write(bytes,0,count*channels*2);
                }
            }
        }
    }
}

