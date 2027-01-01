using System.Diagnostics;
using System.IO;
using System.Windows;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Paean;

public partial class MainWindow
{
    static bool RunDiagnostics(string[] args)
    {
        if(args.Length==1 && args[0]=="--test-stability"){
            Environment.ExitCode=MeasurePlayback(null,false);return true;
        }
        if(args.Length==2 && args[0]=="--test-source"){
            Environment.ExitCode=MeasurePlayback(args[1],true,true);return true;
        }
        if(args.Length==2 && (args[0]=="--monitor-compat" || args[0]=="--monitor-original")){
            Environment.ExitCode=MeasurePlayback(args[1],args[0]=="--monitor-compat");return true;
        }
        if(args.Length==2 && args[0]=="--levels"){
            var raw=AudioBus.Decode(args[1]);
            VoiceMix.Report("original",raw);
            VoiceMix.Report("compat",VoiceMix.Prepare(raw));
            return true;
        }
        if(args.Length==2 && args[0]=="--check-recording"){
            using var input=new AudioFileReader(args[1]);
            Environment.ExitCode=AnalyzeTones(AudioBus.ConvertFormat(input));return true;
        }
        if (args.Contains("--endpoint-test")) { Environment.ExitCode=EndpointTest();return true; }
        if (args.Contains("--test-installed")) { Environment.ExitCode=TestInstalled();return true; }
        if (args.Contains("--test-routing")) { Environment.ExitCode=TestRouting();return true; }
        if (args.Contains("--test-late-start")) { Environment.ExitCode=TestLateStart();return true; }
        if (args.Contains("--test-monitor")) { Environment.ExitCode=TestMonitor();return true; }
        if (args.Contains("--check-bindings")) { Environment.ExitCode=G435Sender.CheckBindings();return true; }
        if (args.Contains("--apo-reader")) { G435Sender.CheckReader(); return true; }
        if (args.Contains("--apo-ipc-test"))
        {
            using var writer = new G435Sender();
            var samples=Enumerable.Repeat(.5f,96000*5).ToArray();
            writer.Play(samples,.5f,.5f);
            string exe=Environment.ProcessPath!;
            if(Path.GetFileName(exe).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase))
                exe=Path.Combine(AppContext.BaseDirectory,"PAEAN.exe");
            using var reader = Process.Start(new ProcessStartInfo(exe,"--apo-reader"){UseShellExecute=false})!;
            while (!reader.WaitForExit(20)) writer.Pump(.5f,.5f);
            Environment.ExitCode=reader.ExitCode;
            return true;
        }
        if (args.Contains("--self-test")) { Tests.Run(); return true; }
        return false;
    }

    static void ConfigureWindowTest(MainWindow window, string[] args)
    {
        if(args.Length==2 && args[0]=="--probe-play" && Guid.TryParse(args[1],out var requested)){
            window.ShowInTaskbar=false;
            window.Opacity=0;
            window.ContentRendered+=async (_,_)=>{
                var mic=window.Mic.Items.Cast<MMDevice>().FirstOrDefault(d=>EndpointId(d)==requested);
                Environment.ExitCode=10;
                if(mic!=null && HasEffect(mic)){
                    window.Mic.SelectedItem=mic;
                    window.Wav.IsChecked=false;
                    if(window.Toggle.IsEnabled && window.Toggle.Content?.ToString()=="播放音效"){
                        window.Toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        if(window.stream?.Playing==true){
                            await Task.Delay(2350);
                            Environment.ExitCode=window.stream==null?0:11;
                        }
                    }
                }
                window.Close();
            };
        }
        if (args.Contains("--smoke-test") || args.Contains("--switch-test"))
        {
            window.ShowInTaskbar = false;
            window.Opacity = 0;
            window.ContentRendered += (_, _) =>
            {
                bool expectDirect=window.Mic.SelectedItem is MMDevice mic && HasEffect(mic);
                Environment.ExitCode = window.Mic.SelectedItem != null && window.clockDevice != null
                    && window.bus == null && window.stream==null && window.Hint.Text.Length > 0
                    && window.Direct==expectDirect && (!expectDirect || window.Toggle.IsEnabled) ? 0 : 2;
                if(args.Contains("--switch-test") && Environment.ExitCode==0)
                    Environment.ExitCode=window.CheckSwitching();
                window.Close();
            };
        }
    }

    // Exercise the live selector without capturing audio or sending a clip.
    int CheckSwitching()
    {
        var all=Mic.Items.Cast<MMDevice>().ToArray();
        var bound=all.Where(HasEffect).ToArray();
        if(bound.Length==0)return 10;
        Mic.SelectedItem=bound[0];
        Wav.IsChecked=false;
        data=new float[96000];
        Compat.IsChecked=true;
        Voice.Value=100;
        foreach(var mic in bound.Append(bound[0])){
            Mic.SelectedItem=mic;
            if(stream!=null)Stop();
            if(!Toggle.IsEnabled || Toggle.Content?.ToString()!="播放音效")return 21;
            Switch(this,new RoutedEventArgs());
            if(stream?.Playing!=true || !Mic.IsEnabled || CheckInput.IsEnabled || Compat.IsEnabled || prepared==null)return 20;
            ScanDevices(this,new RoutedEventArgs());
            if(stream?.Playing!=true)return 24;
        }
        var other=all.FirstOrDefault(d=>!HasEffect(d));
        if(other!=null){
            Mic.SelectedItem=other;
            if(stream!=null || Toggle.IsEnabled || !CheckInput.IsEnabled || !Compat.IsEnabled)return 22;
            Mic.SelectedItem=bound[0];
            if(stream!=null || !Toggle.IsEnabled)return 23;
        }
        Console.WriteLine($"Switch test: {bound.Length} enabled, {all.Length-bound.Length} unavailable");
        return 0;
    }

}
