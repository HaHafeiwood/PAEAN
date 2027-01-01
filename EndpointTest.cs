using NAudio.Wave;
using NAudio.CoreAudioApi;
using System.Diagnostics;
using System.IO;

namespace Paean;

partial class MainWindow
{
    static Guid EndpointId(MMDevice mic) => Guid.Parse(mic.ID[(mic.ID.LastIndexOf('{'))..]);
    static int MeasurePlayback(string? path,bool compat,bool localClip=false)
    {
        using var devices=new MMDeviceEnumerator();
        using var input=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active).FirstOrDefault(G435);
        using var output=devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active).FirstOrDefault(G435);
        if(input==null || !HasEffect(input) || (path!=null && !localClip && output==null))return 10;
        float[] clip;
        if(path==null){
            clip=new float[96000*60];
            for(int i=0;i<clip.Length/2;i++)
                clip[2*i]=clip[2*i+1]=.2f*MathF.Sin(2*MathF.PI*(i%48000)*440/48000);
            clip=VoiceMix.Prepare(clip);
        }else{
            clip=AudioBus.Decode(path);
            if(compat)clip=VoiceMix.Prepare(clip);
            int begin=clip.Length>=30*96000?18*96000:0;
            if(!localClip)clip=clip.Skip(begin).Take(12*96000).ToArray();
        }
        using var sender=new G435Sender(EndpointId(input));
        using WasapiCapture capture=path==null||localClip?new WasapiCapture(input):new WasapiLoopbackCapture(output!);
        var queue=new BufferedWaveProvider(capture.WaveFormat){
            ReadFully=false,BufferDuration=TimeSpan.FromSeconds(clip.Length/96000d+8)};
        using var done=new ManualResetEventSlim();
        capture.RecordingStopped+=(_,_)=>done.Set();
        capture.DataAvailable+=(_,e)=>queue.AddSamples(e.Buffer,0,e.BytesRecorded);
        capture.StartRecording();
        Thread.Sleep(600);
        float gain=.5f;
        sender.StartContinuous(clip,gain,1f);
        // Simulate a busy foreground thread. Playback must continue without UI ticks.
        Thread.Sleep(850);
        while(sender.UpdateLevels(gain,1f))Thread.Sleep(75);
        Thread.Sleep(700);
        capture.StopRecording();
        if(!done.Wait(3000))return 11;
        var source=AudioBus.ConvertFormat(queue.ToSampleProvider());
        var samples=new float[clip.Length+6*96000];
        int n=0,r;
        while(n<samples.Length && (r=source.Read(samples,n,Math.Min(9600,samples.Length-n)))>0)n+=r;
        Array.Resize(ref samples,n);
        Console.WriteLine($"Starvations={sender.Starvations} maxPumpGap={sender.LongestGap}ms");
        VoiceMix.Report("source",clip);
        if(samples.Length<clip.Length-96000)return 11;
        if(localClip){
            VoiceMix.Report("recorded",samples);
            return sender.Starvations==0 && VoiceMix.Compare(clip,samples,gain)?0:12;
        }
        // Omit start/end latency and measure 100ms windows including dropouts.
        var middle=samples.Skip(2*96000).Take(clip.Length-3*96000).ToArray();
        if(middle.Length<96000)return 11;
        VoiceMix.Report("received",middle);
        var db=VoiceMix.Levels(middle,4800).Order().ToArray();
        double median=db[db.Length/2];
        int low=db.Count(x=>x<median-12 || x< -60);
        Console.WriteLine($"min={db[0]:F2} median={median:F2} max={db[^1]:F2} dBFS, low={low}/{db.Length}");
        if(path==null){
            // Compare the known tone separately from unrelated mic input.
            var tone=new List<double>();
            for(int start=0;start+9600<=middle.Length;start+=9600){
                double x=0,y=0;
                for(int j=0;j<4800;j++){
                    double angle=Math.Tau*440*j/48000;
                    x+=middle[start+2*j]*Math.Cos(angle);
                    y+=middle[start+2*j]*Math.Sin(angle);
                }
                tone.Add(20*Math.Log10(Math.Max(1e-9,Math.Sqrt(x*x+y*y)/2400)));
            }
            Console.WriteLine($"440Hz min={tone.Min():F2} max={tone.Max():F2} dBFS");
            if(tone.Min()< -26 || tone.Max()-tone.Min()>1)return 12;
        }
        return sender.Starvations==0 && low==0 ? 0:12;
    }
    // Manual diagnostic only. Start local mic monitoring first. The output
    // stream is analyzed in memory and is never routed into the microphone.
    static int TestMonitor()
    {
        using var devices=new MMDeviceEnumerator();
        using var input=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active).FirstOrDefault(G435);
        using var output=devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active).FirstOrDefault(G435);
        if(input==null || output==null || !HasEffect(input))return 10;
        using var sender=new G435Sender(EndpointId(input));
        using var monitor=new WasapiLoopbackCapture(output);
        var queue=new BufferedWaveProvider(monitor.WaveFormat){ReadFully=false,BufferDuration=TimeSpan.FromSeconds(7)};
        using var stopped=new ManualResetEventSlim();
        monitor.RecordingStopped+=(_,_)=>stopped.Set();
        monitor.DataAvailable+=(_,e)=>queue.AddSamples(e.Buffer,0,e.BytesRecorded);
        monitor.StartRecording();
        Thread.Sleep(550);
        sender.Play(TestTone(),.35f,1);
        for(int i=0;i<120;i++){Thread.Sleep(20);sender.Pump(.35f,1);}
        Thread.Sleep(950);
        monitor.StopRecording();
        if(!stopped.Wait(3000))return 11;
        return AnalyzeTones(AudioBus.ConvertFormat(queue.ToSampleProvider()),threshold:.001);
    }
    static int TestLateStart()
    {
        using var devices=new MMDeviceEnumerator();
        var mics=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active)
            .Where(m=>HasEffect(m) && Deployment.Profile(m)!=null).ToArray();
        if(mics.Length==0)return 10;
        string exe=Environment.ProcessPath!;
        if(Path.GetFileName(exe).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase))
            exe=Path.Combine(AppContext.BaseDirectory,"PAEAN.exe");
        foreach(var mic in mics){
            using var capture=new WasapiCapture(mic);
            var queue=new BufferedWaveProvider(capture.WaveFormat){
                ReadFully=false,BufferDuration=TimeSpan.FromSeconds(12),DiscardOnBufferOverflow=true};
            capture.DataAvailable+=(_,e)=>queue.AddSamples(e.Buffer,0,e.BytesRecorded);
            capture.StartRecording();
            Thread.Sleep(600);
            for(int pass=1;pass<=2;pass++){
                queue.ClearBuffer();
                using var child=Process.Start(new ProcessStartInfo(exe,$"--probe-play {EndpointId(mic):D}"){
                    UseShellExecute=false,CreateNoWindow=true})!;
                if(!child.WaitForExit(10000) || child.ExitCode!=0)return 11;
                Thread.Sleep(150);
                Console.WriteLine($"{mic.FriendlyName}, launch {pass}");
                if(AnalyzeTones(AudioBus.ConvertFormat(queue.ToSampleProvider()))!=0)return 12;
            }
            capture.StopRecording();
        }
        return 0;
    }
    static int TestInstalled()
    {
        using var devices=new MMDeviceEnumerator();
        var inputs=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active)
            .Where(m=>!Stereo(m)).ToArray();
        var active=inputs.Where(HasEffect).ToList();
        foreach(var mic in inputs)
            Console.WriteLine($"{mic.FriendlyName}: profile={Deployment.Profile(mic)??"unknown"} installed={active.Contains(mic)}");
        if(active.Count==0)return 10;
        if(active.Count>1)active.Add(active[0]);
        int failure=0;
        foreach(var mic in active)
        {
            Console.WriteLine($"Testing {mic.FriendlyName}");
            int code=EndpointTest(mic.ID);
            if(code!=0)failure=code;
        }
        return failure;
    }
    // Hold both Windows streams open across switches. Only the selected one
    // should contain the tones. No local mixer and no recording on disk.
    static int TestRouting()
    {
        using var devices=new MMDeviceEnumerator();
        var mics=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active)
            .Where(HasEffect).ToArray();
        using var headset=mics.FirstOrDefault(m=>Deployment.Profile(m)=="G435");
        using var onboard=mics.FirstOrDefault(m=>Deployment.Profile(m)=="Realtek");
        if(headset==null || onboard==null){
            Console.WriteLine("Both G435 and Realtek require an active PAEAN effect.");
            return 10;
        }
        using var sender=new G435Sender(EndpointId(headset));
        using var a=new WasapiCapture(headset);
        using var b=new WasapiCapture(onboard);
        var qa=new BufferedWaveProvider(a.WaveFormat){ReadFully=false};
        var qb=new BufferedWaveProvider(b.WaveFormat){ReadFully=false};
        a.DataAvailable+=(_,e)=>qa.AddSamples(e.Buffer,0,e.BytesRecorded);
        b.DataAvailable+=(_,e)=>qb.AddSamples(e.Buffer,0,e.BytesRecorded);
        a.StartRecording();
        b.StartRecording();
        Thread.Sleep(800);
        bool ok=true;
        foreach(var target in new[]{headset,onboard,headset}){
            sender.SelectEndpoint(EndpointId(target));
            qa.ClearBuffer();qb.ClearBuffer();
            Thread.Sleep(250);
            sender.Play(TestTone(),.8f,1);
            for(int i=0;i<95;i++){Thread.Sleep(20);sender.Pump(.8f,1);}
            sender.Stop();
            foreach(var (mic,queue) in new[]{(headset,qa),(onboard,qb)}){
                bool selected=mic==target;
                Console.WriteLine($"{Deployment.Profile(target)} -> {Deployment.Profile(mic)}");
                if(queue.BufferedDuration.TotalSeconds<1.6)return 11;
                int result=AnalyzeTones(AudioBus.ConvertFormat(queue.ToSampleProvider()),!selected);
                if(result!=0)ok=false;
            }
        }
        return ok?0:12;
    }
    // Capture only what the default shared-mode endpoint provides. No local mixer.
    static int EndpointTest(string? endpoint=null)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var mic = endpoint==null?enumerator.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active).FirstOrDefault(G435):enumerator.GetDevice(endpoint);
        if(mic==null){Console.WriteLine("G435 disconnected");return 10;}
        using var sender = new G435Sender(EndpointId(mic));
        using var capture = new WasapiCapture(mic);
        var queue = new BufferedWaveProvider(capture.WaveFormat){ReadFully=false};
        using var stopped = new ManualResetEventSlim();
        capture.RecordingStopped += (_,_)=>stopped.Set();
        capture.DataAvailable += (_,e)=>queue.AddSamples(e.Buffer,0,e.BytesRecorded);
        capture.StartRecording();
        Thread.Sleep(700);
        sender.Play(TestTone(),.8f,1);
        for(int i=0;i<110;i++){Thread.Sleep(20);sender.Pump(.8f,1);}
        capture.StopRecording();
        if(!stopped.Wait(3000))return 11;
        return AnalyzeTones(AudioBus.ConvertFormat(queue.ToSampleProvider()));
    }
    internal static int AnalyzeTones(ISampleProvider source,bool expectQuiet=false,double threshold=.025)
    {
        var block=new float[9600];
        double[] peaks=new double[3];
        // Look for a single complete sequence even if the recording starts
        // halfway through a loop. Global maxima can belong to different loops.
        var history=new double[15,3];
        int first=-1,second=-1,third=-1;
        int blocks=0;
        while(source.Read(block,0,block.Length)==block.Length){
            for(int k=0;k<3;k++){
                double x=0,y=0;
                for(int j=0;j<4800;j++){
                    var angle=Math.Tau*(440+110*k)*j/48000;
                    x+=block[2*j]*Math.Cos(angle);
                    y+=block[2*j]*Math.Sin(angle);
                }
                var mag=Math.Sqrt(x*x+y*y)/2400;
                history[blocks%15,k]=mag;
                peaks[k]=Math.Max(peaks[k],mag);
            }
            bool tone(int index,int k)=>index>=0 && history[index%15,k]>threshold
                && history[index%15,k]>4*Math.Max(history[index%15,(k+1)%3],history[index%15,(k+2)%3]);
            if(first<0 && tone(blocks,2))
                for(int b=blocks-6;b<=blocks-4 && first<0;b++)
                    if(tone(b,1))
                        for(int a=b-6;a<=b-4;a++)
                            if(tone(a,0)){first=a;second=b;third=blocks;break;}
            blocks++;
        }
        Console.WriteLine($"blocks={blocks} peaks={string.Join(",",peaks.Select(x=>x.ToString("F5")))} sequence={first},{second},{third}");
        if(expectQuiet)return blocks>=15 && peaks.Max()<.025 ? 0 : 12;
        return first>=0 ? 0 : 12;
    }
}

