using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace EnsembleLights {
    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivationOperation {
        [PreserveSig] int GetActivateResult(out int result,out IntPtr audio);
    }
    [ComVisible(true),Guid("41D949AB-9862-444A-80F6-C261334DA5EB"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivationHandler {
        [PreserveSig] int ActivateCompleted(IActivationOperation operation);
    }

    // WASAPI timestamps use the QPC timebase, in 100-nanosecond units.
    internal sealed class ProcessAudio : IDisposable {
        internal static double Now { get {return Stopwatch.GetTimestamp()*(1000.0/Stopwatch.Frequency);} }
        private readonly Thread thread;
        private volatile bool stopping;
        public volatile bool Ready;
        public volatile string Error;
        private readonly Action<double,int> attack;
        internal ProcessAudio(Action<double,int> attack) {
            this.attack=attack;
            thread=new Thread(Run){IsBackground=true,Name="Ensemble Lights calibration"};
            thread.SetApartmentState(ApartmentState.MTA);thread.Start();
        }
        [DllImport("Mmdevapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int ActivateAudioInterfaceAsync(string path,ref Guid iid,IntPtr variant,IActivationHandler callback,out IActivationOperation operation);
        [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
        public sealed class Completion : IActivationHandler {
            internal bool Done, Abandoned;
            internal int Result;
            internal IntPtr Client;
            public int ActivateCompleted(IActivationOperation op) {
                lock(this){
                    int hr=op.GetActivateResult(out Result,out Client); if(hr<0)Result=hr;
                    if(Abandoned && Client!=IntPtr.Zero){Marshal.Release(Client);Client=IntPtr.Zero;}
                    Done=true; Monitor.PulseAll(this);
                }
                return 0;
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Init(IntPtr self,int share,uint flags,long duration,long period,IntPtr format,IntPtr session);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Basic(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Service(IntPtr self,ref Guid iid,out IntPtr capture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Packet(IntPtr self,out IntPtr data,out int frames,out uint flags,out ulong devicePosition,out ulong qpc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReleasePacket(IntPtr self,int frames);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Size(IntPtr self,out int frames);
        private static T Slot<T>(IntPtr instance,int index) where T:class {
            var ptr=Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance),index*IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(ptr,typeof(T));
        }
        private static void Check(int hr){if(hr<0)Marshal.ThrowExceptionForHR(hr);}
        private void Run(){
            IntPtr blob=Marshal.AllocHGlobal(12), variant=Marshal.AllocHGlobal(24), format=Marshal.AllocHGlobal(18);
            IntPtr client=IntPtr.Zero,capture=IntPtr.Zero;
            IActivationOperation operation=null;
            var completion=new Completion();
            bool started=false;
            try {
                if(IntPtr.Size!=8)throw new PlatformNotSupportedException("64-bit FFXIV required.");
                Marshal.Copy(new byte[24],0,variant,24);
                Marshal.WriteInt32(blob,0,1); // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
                Marshal.WriteInt32(blob,4,Environment.ProcessId);
                Marshal.WriteInt32(blob,8,0); // include target process tree
                Marshal.WriteInt16(variant,0,65); // VT_BLOB
                Marshal.WriteInt32(variant,8,12);Marshal.WriteIntPtr(variant,16,blob);
                var audioId=new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
                Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback",ref audioId,variant,completion,out operation));
                lock(completion){
                    var deadline=Now+5000;
                    while(!completion.Done && !stopping && Now<deadline)Monitor.Wait(completion,50);
                    if(!completion.Done){completion.Abandoned=true;throw new TimeoutException("Windows audio activation timed out.");}
                    client=completion.Client;Check(completion.Result);
                }
                if(stopping)return;
                // WAVEFORMATEX: 48 kHz stereo signed PCM16.
                Marshal.WriteInt16(format,0,1);Marshal.WriteInt16(format,2,2);Marshal.WriteInt32(format,4,48000);
                Marshal.WriteInt32(format,8,192000);Marshal.WriteInt16(format,12,4);Marshal.WriteInt16(format,14,16);Marshal.WriteInt16(format,16,0);
                Check(Slot<Init>(client,3)(client,0,0x20000|0x80000000,200000,0,format,IntPtr.Zero));
                var captureId=new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
                Check(Slot<Service>(client,14)(client,ref captureId,out capture));
                var next=Slot<Size>(capture,5);var read=Slot<Packet>(capture,3);var release=Slot<ReleasePacket>(capture,4);
                var detector=new OpeningDetector(attack);
                short[] samples=new short[8192];
                Check(Slot<Basic>(client,10)(client));started=true;Ready=true;
                while(!stopping){
                    int size;Check(next(capture,out size));
                    if(size==0){Thread.Sleep(4);continue;}
                    IntPtr data;int frames;uint flags;ulong pos,time;
                    Check(read(capture,out data,out frames,out flags,out pos,out time));
                    try {
                        if((flags&1)!=0)detector.Reset();
                        if((flags&4)!=0 || frames==0){detector.Reset();continue;}
                        int count=checked(frames*2);
                        if(samples.Length<count)samples=new short[count];
                        if((flags&2)!=0)Array.Clear(samples,0,count);else Marshal.Copy(data,samples,0,count);
                        detector.Feed(samples,frames,time/10000.0);
                    } finally {Check(release(capture,frames));}
                }
            }catch(Exception e){Error=e.Message;}
            finally {
                if(started)Slot<Basic>(client,11)(client);
                if(capture!=IntPtr.Zero)Marshal.Release(capture);
                if(client!=IntPtr.Zero)Marshal.Release(client);
                if(operation!=null)Marshal.ReleaseComObject(operation);
                Marshal.FreeHGlobal(format);Marshal.FreeHGlobal(variant);Marshal.FreeHGlobal(blob);
                GC.KeepAlive(completion);
            }
        }
        public void Dispose(){stopping=true; if(thread.IsAlive)thread.Join(400);}
    }

    // Detect the rising edge in 5 ms windows, then classify the pitch over the following 45 ms.
    internal sealed class OpeningDetector {
        private readonly Action<double,int> emit;
        private readonly double[] window=new double[2160];
        private int count,block; private double square,previous,peak,last=-1e9,start;
        private bool analyzing;
        internal OpeningDetector(Action<double,int> emit){this.emit=emit;}
        internal void Reset(){count=block=0;previous=peak=square=0;analyzing=false;last=-1e9;}
        internal void Feed(short[] samples,int frames,double time){
            for(int i=0;i<frames;i++){
                double x=(samples[2*i]+samples[2*i+1])/65536.0;
                if(analyzing){
                    window[count++]=x;
                    if(count==window.Length){analyzing=false;emit(start,Pitch());}
                }
                square+=x*x;
                if(++block<240)continue;
                double rms=Math.Sqrt(square/block);square=0;block=0;
                double now=time+i/48.0;
                if(now-last>85 && rms>.00032 && rms>Math.Max(previous*1.45,peak*.85)){
                    start=now-5;last=now;analyzing=true;count=0;
                }
                previous=previous*.6+rms*.4;peak=Math.Max(rms,peak*.89);
            }
        }
        private int Pitch(){
            double best=0;int pitch=-1;
            // Decimate by four: the FFXIV performance range and its first few harmonics fit below 6 kHz.
            for(int n=42;n<=93;n++){
                double k=2*Math.Cos(2*Math.PI*440*Math.Pow(2,(n-69)/12.0)/12000),a=0,b=0;
                for(int i=0;i<window.Length;i+=4){double y=(window[i]+window[i+1]+window[i+2]+window[i+3])*.25+k*a-b;b=a;a=y;}
                double energy=a*a+b*b-k*a*b;if(energy>best){best=energy;pitch=n%12;}
            }
            return pitch;
        }
    }
}

