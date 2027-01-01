using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Windows;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Paean;

internal static class Deployment
{
    // Only the verified release build embeds these files. Never scan writable
    // directories for packages or accept caller-provided installation paths.
    static readonly string[] Core = ["PaeanApo.dll","PaeanApo.inf","paeanapo.cat"];
    static readonly string[] Profiles = ["G435","Realtek"];
    static readonly Assembly App = typeof(Deployment).Assembly;
    static bool Embedded(string file)=>App.GetManifestResourceInfo("Driver."+file)!=null;
    static bool Included(string profile)=>Core.All(Embedded) && Embedded(profile+".inf") && Embedded(profile.ToLowerInvariant()+".cat");
    internal static string? Profile(MMDevice device)
    {
        try {
            var keyName=device.ID[device.ID.LastIndexOf('{')..];
            using var key=Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{keyName}\Properties");
            var parent=key?.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},2") as string;
            var wave=key?.GetValue("{233164c8-1b2c-4c7d-bc68-b671687a2567},1") as string;
            if(parent?.StartsWith(@"{1}.USB\VID_046D&PID_0ACB&MI_00\",StringComparison.OrdinalIgnoreCase)==true)return "G435";
            if(parent?.StartsWith(@"{1}.HDAUDIO\FUNC_01&VEN_10EC&DEV_0256&SUBSYS_15585515&REV_",StringComparison.OrdinalIgnoreCase)==true
                && wave?.EndsWith(@"\rtmicinwave",StringComparison.OrdinalIgnoreCase)==true)return "Realtek";
        } catch(UnauthorizedAccessException){}
        return null;
    }
    internal static bool Supports(MMDevice device)=>Profile(device) is string p && Included(p);

    internal static int Install()
    {
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
        using var devices=new MMDeviceEnumerator();
        var present=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active).Select(Profile).ToArray();
        var extensions=Profiles.Where(p=>present.Contains(p)&&Included(p)).ToArray();
        if(extensions.Length==0)return 2;
        var payload=Core.Concat(extensions.SelectMany(p=>new[]{p+".inf",p.ToLowerInvariant()+".cat"})).ToArray();
        var stage = Directory.CreateTempSubdirectory("PAEAN-");
        try
        {
            foreach(var file in payload)
            {
                using var input=App.GetManifestResourceStream("Driver."+file)!;
                using var target=new FileStream(Path.Combine(stage.FullName,file), FileMode.CreateNew,FileAccess.Write,FileShare.None);
                input.CopyTo(target);
            }
            bool restart=false;
            foreach(var inf in extensions.Select(p=>p+".inf").Prepend("PaeanApo.inf"))
            {
                var args=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe")){
                    UseShellExecute=false, CreateNoWindow=true};
                args.ArgumentList.Add("/add-driver");
                args.ArgumentList.Add(Path.Combine(stage.FullName,inf));
                args.ArgumentList.Add("/install");
                using var p=Process.Start(args)!;
                p.WaitForExit();
                if(p.ExitCode==3010)restart=true;
                else if(p.ExitCode!=0)return p.ExitCode;
            }
            return restart?3010:0;
        }
        finally
        {
            foreach(var file in payload)File.Delete(Path.Combine(stage.FullName,file));
            stage.Delete();
        }
    }
}

partial class MainWindow
{
    sealed class DeviceEvents(Action refresh) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string id,DeviceState state)=>refresh();
        public void OnDeviceAdded(string id)=>refresh();
        public void OnDeviceRemoved(string id)=>refresh();
        public void OnDefaultDeviceChanged(DataFlow flow,Role role,string id){}
        public void OnPropertyValueChanged(string id,PropertyKey key){}
    }

    readonly DispatcherTimer refreshTimer=new(){Interval=TimeSpan.FromMilliseconds(650)};
    DeviceEvents? events;
    bool refreshAfterStop;
    void WatchDevices()
    {
        events=new DeviceEvents(()=>Dispatcher.InvokeAsync(()=>{
            if(events==null)return;
            refreshTimer.Stop();
            refreshTimer.Start();
        }));
        refreshTimer.Tick+=(_,_)=>{
            refreshTimer.Stop();
            if(!IsEnabled){refreshTimer.Start();return;}
            if(bus!=null || stream!=null)
            {
                if(Mic.SelectedItem is MMDevice active)
                {
                    try
                    {
                        using var current=devices.GetDevice(active.ID);
                        if(current.State==DeviceState.Active){
                            refreshAfterStop=true;
                            if(stream!=null)ScanDevices(this,new RoutedEventArgs());
                            return;
                        }
                    }
                    catch(System.Runtime.InteropServices.COMException){}
                }
                Stop();
                ScanDevices(this,new RoutedEventArgs());
                Status.Text="原麥克風已離線，已停止混音。請確認新裝置後再開始。";
                return;
            }
            ScanDevices(this,new RoutedEventArgs());
        };
        devices.RegisterEndpointNotificationCallback(events);
    }
    void StopWatching()
    {
        refreshTimer.Stop();
        if(events!=null)devices.UnregisterEndpointNotificationCallback(events);
        events=null;
    }
    void ScanDevices(object sender,RoutedEventArgs e)
    {
        if(bus!=null)return;
        refreshAfterStop=false;
        try
        {
            var last=Mic.SelectedItem as MMDevice;
            var available=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active)
                .Where(d=>!Stereo(d)).ToList();
            if(stream!=null && last!=null && Mic.ItemsSource is System.Collections.ObjectModel.ObservableCollection<MMDevice> list)
            {
                if(available.Any(d=>d.ID==last.ID)){
                    foreach(var d in list.ToArray())
                        if(!available.Any(a=>a.ID==d.ID))list.Remove(d);
                    foreach(var d in available)
                        if(!list.Any(a=>a.ID==d.ID))list.Add(d);
                    return;
                }
                Stop();
            }
            var outputs=devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active).ToList();
            clockDevice=outputs.FirstOrDefault(G435)??outputs.FirstOrDefault();
            Mic.ItemsSource=new System.Collections.ObjectModel.ObservableCollection<MMDevice>(available);
            Mic.SelectedItem=available.FirstOrDefault(d=>d.ID==last?.ID)??available.FirstOrDefault(G435)??available.FirstOrDefault();
            Status.Text=available.Count==0?"沒有可用的錄音裝置。":$"找到 {available.Count} 個錄音裝置。";
        }
        catch(Exception ex){Status.Text=ex.Message;}
    }

    async void SetupEffect(object sender,RoutedEventArgs e)
    {
        if(bus!=null || stream!=null||Mic.SelectedItem is not MMDevice mic)return;
        if (!Deployment.Supports(mic))return;
        string? profile=Deployment.Profile(mic);
        string oldId=mic.ID;
        IsEnabled=false;
        try
        {
            var action=new ProcessStartInfo(Environment.ProcessPath!){
                UseShellExecute=true,Verb="runas",Arguments="--install-bundled-apo"};
            using var child=Process.Start(action)!;
            await child.WaitForExitAsync();
            if(child.ExitCode==0)
            {
                // PnP may replace the endpoint ID. Do not silently choose
                // between two devices of the same model.
                for(int attempt=0;attempt<12;attempt++){
                    await Task.Delay(750);
                    ScanDevices(this,e);
                    var matches=Mic.Items.Cast<MMDevice>().Where(m=>Deployment.Profile(m)==profile).ToArray();
                    var match=matches.FirstOrDefault(m=>m.ID==oldId)??(matches.Length==1?matches[0]:null);
                    if(match==null||!HasEffect(match))continue;
                    Mic.SelectedItem=match;
                    Wav.IsChecked=false;
                    Status.Text="正在驗證所選麥克風，約 4 秒，不保留錄音。";
                    var id=match.ID;
                    int code=await Task.Run(()=>EndpointTest(id));
                    Status.Text=code==0?"安裝及收音測試通過，可直接播放音效。":"已安裝，錄音端尚未收到完整的測試音。";
                    return;
                }
            }
            ScanDevices(this,e);
            Status.Text=child.ExitCode switch {
                0=>"套件已提交至 Windows。請執行「測試收音」確認效果。",
                3010=>"Windows 要求重新啟動。請先儲存工作。",
                _=>$"安裝未完成，Windows 代碼 {child.ExitCode}。"
            };
        }
        catch(Exception ex){Status.Text=ex.Message;}
        finally{IsEnabled=true;}
    }

    async void CheckEndpoint(object sender,RoutedEventArgs e)
    {
        if(bus!=null||stream!=null||Mic.SelectedItem is not MMDevice mic)return;
        IsEnabled=false;
        try
        {
            Status.Text="正在檢查麥克風是否收到三聲測試音，約 4 秒，不保留錄音。";
            var id=mic.ID;
            int code=await Task.Run(()=>EndpointTest(id));
            Status.Text=code==0?"已從 Windows 錄音端測到三聲音效。可直接播放音效。":
                "Windows 錄音端未測到完整的三聲音效。仍可使用本機錄音。";
        }
        catch(Exception ex){Status.Text=ex.Message;}
        finally{IsEnabled=true;}
    }
}

