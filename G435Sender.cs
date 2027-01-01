using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Paean;

// One writer. The capture effect only reads mono sound effects, never mic audio.
sealed class G435Sender : IDisposable
{
    const string Folder = @"C:\ProgramData\PAEAN-G435";
    const string FileName = Folder + @"\sound.v1";
    const int Frames = 48000, Size = 32 + Frames * sizeof(float) + 16;
    readonly float[] ring = new float[Frames];
    readonly FileStream file;
    readonly MemoryMappedFile map;
    readonly MemoryMappedViewAccessor view;
    float[] clip = [];
    int written, sequence=Random.Shared.Next(1,1<<29)*2;
    long start;
    readonly object gate=new();
    System.Threading.Timer? worker;
    float level,voiceLevel;
    Exception? playbackError;
    internal int Starvations {get;private set;}
    internal long LongestGap {get;private set;}
    long lastPump;
    // One producer, independent of dispatcher redraws, dragging and menus.
    public void StartContinuous(float[] samples,float gain,float voice)
    {
        lock(gate){
            if(worker!=null)throw new InvalidOperationException("音效傳送中。");
            level=gain;voiceLevel=voice;
            Play(samples,gain,voice);
            worker=new System.Threading.Timer(_=>{
                lock(gate){
                    if(worker==null || !Playing || playbackError!=null)return;
                    try{Pump(level,voiceLevel);}
                    catch(Exception e){playbackError=e;}
                }
            },null,20,20);
        }
    }
    public bool UpdateLevels(float gain,float voice)
    {
        lock(gate){
            if(playbackError!=null)throw new IOException("音效傳送中斷。",playbackError);
            level=gain;voiceLevel=voice;
            return Playing;
        }
    }

    // Windows maps the file when the recording starts. Preserve that same
    // file across app launches, with sequence zero whenever it is idle.
    internal static void Prepare()
    {
        if(File.Exists(FileName))return;
        using var initial=new G435Sender();
    }

    public G435Sender(Guid endpoint=default)
    {
        var info = Directory.CreateDirectory(Folder);
        var user = WindowsIdentity.GetCurrent().User!;
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            !user.Equals(info.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            throw new IOException("音效資料夾的擁有者不符，已停止傳送。");
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        foreach(var sid in new[]{WellKnownSidType.LocalServiceSid, WellKnownSidType.LocalSystemSid})
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid,null), FileSystemRights.Read, AccessControlType.Allow));
        var path=new FileInfo(FileName);
        bool existing=path.Exists;
        if(existing && path.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("音效緩衝檔不能是連結。");
        try {
            file = existing
                ? new FileStream(FileName,FileMode.Open,FileAccess.ReadWrite,FileShare.Read)
                : path.Create(FileMode.CreateNew,FileSystemRights.FullControl,FileShare.Read,4096,FileOptions.None,acl);
        }
        catch(IOException e) when((e.HResult & 0xffff)==32){
            throw new IOException("另一個 PAEAN 正在傳送音效，請先停止播放。",e);
        }
        try
        {
            if(!existing)file.SetLength(Size);
            if(file.Length!=Size || !user.Equals(file.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
                throw new IOException("音效緩衝檔大小或擁有者不符，已停止傳送。");
            map = MemoryMappedFile.CreateFromFile(file,null,Size,MemoryMappedFileAccess.ReadWrite,HandleInheritability.None,true);
            view = map.CreateViewAccessor();
            if(existing && view.ReadInt32(0)!=2)throw new IOException("音效緩衝檔版本不符。");
            SelectEndpoint(endpoint);
            view.Write(0,2);
        }
        catch { view?.Dispose();map?.Dispose();file.Dispose();throw; }
    }
    public bool Playing => clip.Length!=0;
    public void SelectEndpoint(Guid endpoint)
    {
        // Invalidate the old sequence before changing the shared target.
        // Keep the same mapping so open capture streams can stay connected.
        Stop();
        Thread.MemoryBarrier();
        view.WriteArray(Size-16,endpoint.ToByteArray(),0,16);
        Thread.MemoryBarrier();
    }
    public void Stop()
    {
        view.Write(4,0);
        Thread.MemoryBarrier();
        view.Write(8,0);
        view.Write(12,0);
        view.Write(16,0L);
        view.Write(24,0f);
        view.Write(28,1f);
        Array.Clear(ring);
        view.WriteArray(32,ring,0,Frames);
        clip=[];
    }
    public void Play(float[] samples,float gain,float voice)
    {
        Stop();
        clip=samples;
        written=0;
        sequence+=2;
        view.Write(4,sequence-1);
        start=Environment.TickCount64;
        lastPump=start;
        Starvations=0;LongestGap=0;
        view.Write(16,start);
        Pump(gain,voice);
        Thread.MemoryBarrier();
        view.Write(4,sequence);
    }
    public void Pump(float gain,float voice)
    {
        if (!Playing) return;
        long now=Environment.TickCount64;
        LongestGap=Math.Max(LongestGap,now-lastPump);
        lastPump=now;
        int elapsed=(int)Math.Min(5760001L,(now-start)*48);
        if (elapsed>clip.Length/2+4800){Stop();return;}
        if(written>0 && elapsed>written && written<clip.Length/2)Starvations++;
        int end=Math.Min(clip.Length/2,elapsed+19200);
        written=Math.Max(written,elapsed-2400);
        view.Write(24,gain);
        view.Write(28,voice);
        while(written<end)
        {
            int offset=written%Frames;
            int n=Math.Min(Frames-offset,end-written);
            for(int i=0;i<n;i++)
            {
                int j=(written+i)*2;
                ring[offset+i]=Math.Clamp((clip[j]+clip[j+1])*.5f,-1f,1f);
            }
            view.WriteArray(32+offset*4,ring,offset,n);
            written+=n;
        }
        Thread.MemoryBarrier();
        view.Write(8,written);
        // Don't keep attenuating the microphone if the sender exits abruptly.
        view.Write(12,written);
    }
    public void Dispose()
    {
        lock(gate){
            worker?.Dispose();
            worker=null;
            try { SelectEndpoint(Guid.Empty); }
            finally { view.Dispose();map.Dispose();file.Dispose(); }
        }
    }

    [DllImport("PaeanApo.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern int PaeanReadStream([In,Out] float[] mic,uint frames);
    [DllImport("PaeanApo.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern int PaeanProbeEndpoint(string endpoint,[In,Out] float[] mic,uint frames);
    internal static int CheckBindings()
    {
        using var devices=new MMDeviceEnumerator();
        var inputs=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active).ToArray();
        if(inputs.Length==0)return 10;
        int errors=0;
        using var writer=new G435Sender();
        foreach(var target in inputs.Append(inputs[0]))
        {
            writer.SelectEndpoint(Guid.Parse(target.ID[target.ID.LastIndexOf('{')..]));
            if(writer.Playing)errors++;
            writer.Play(Enumerable.Repeat(.5f,96000).ToArray(),.5f,.5f);
            foreach(var input in inputs)
            {
                writer.Pump(.5f,.5f);
                var samples=Enumerable.Repeat(.25f,480).ToArray();
                int result=PaeanProbeEndpoint(input.ID,samples,480);
                float expected=input.ID==target.ID?.375f:.25f;
                Console.WriteLine($"{target.FriendlyName} -> {input.FriendlyName}: result {result}, sample {samples[0]}, expected {expected}");
                if(result!=1 || samples.Any(x=>Math.Abs(x-expected)>.0001))errors++;
            }
        }
        return errors;
    }
    internal static void CheckReader()
    {
        float[] mic=Enumerable.Repeat(.25f,480).ToArray();
        if(PaeanReadStream(mic,480)==0 || mic.Any(x=>Math.Abs(x-.375f)>.001f))
            throw new IOException($"APO reader mismatch: {mic[0]}");
    }
}


