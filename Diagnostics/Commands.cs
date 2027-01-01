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
            window.ContentRendered += async (_, _) =>
            {
                bool expectDirect=window.Mic.SelectedItem is MMDevice mic && HasEffect(mic);
                Environment.ExitCode = window.Mic.SelectedItem != null && window.clockDevice != null
                    && window.bus == null && window.stream==null && window.Hint.Text.Length > 0
                    && window.Direct==expectDirect && (!expectDirect || window.Toggle.IsEnabled) ? 0 : 2;
                if (Environment.ExitCode == 0)
                {
                    var dialog = new CooldownDialog(window.cooldown) { Owner = window, Opacity = 0, ShowInTaskbar = false };
                    dialog.ContentRendered += (_, _) =>
                    {
                        if (!dialog.CurrentDuration.Text.EndsWith("08:00") || dialog.KeyInput.Text.Length != 0) Environment.ExitCode = 35;
                        dialog.KeyInput.Text = "PAEAN.time=120";
                        if (dialog.ApplyButton.IsEnabled) Environment.ExitCode = 36;
                        dialog.KeyInput.Text = "8|)(-|~~//&)%&&*(+7%6|9)/";
                        if (!dialog.ApplyButton.IsEnabled || !dialog.Notice.Text.Contains("02:00")) Environment.ExitCode = 37;
                        dialog.Close();
                    };
                    dialog.ShowDialog();
                }
                if(args.Contains("--switch-test") && Environment.ExitCode==0)
                    Environment.ExitCode=await window.CheckSwitching();
                window.Close();
            };
        }
    }

    DateTimeOffset testTime = DateTimeOffset.UnixEpoch;

    // Exercise the live selector without capturing audio or sending a clip.
    async Task<int> CheckSwitching()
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
            if (cooldown.Remaining > 0)
            {
                if (Toggle.IsEnabled || cooldown.Remaining != 480) return 25;
                Switch(this,new RoutedEventArgs());
                if (stream != null) return 26;
                testTime += TimeSpan.FromMinutes(8);
                RefreshPlayback();
            }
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
            if (Toggle.IsEnabled) return 27;
            testTime += TimeSpan.FromMinutes(8);
            RefreshPlayback();
            if(stream!=null || !Toggle.IsEnabled)return 23;
        }
        if (stream == null) Switch(this, new RoutedEventArgs());
        if (stream == null) return 28;
        Switch(this, new RoutedEventArgs());
        if (Toggle.IsEnabled || Toggle.Content?.ToString() != "換彈中 08:00") return 29;
        Wav.IsChecked = true;
        if (!Toggle.IsEnabled || PlayButton.Content?.ToString() != "換彈中 08:00") return 30;
        Wav.IsChecked = false;
        if (Toggle.IsEnabled) return 31;
        testTime += TimeSpan.FromMinutes(8);
        await Task.Delay(600);
        if (!Toggle.IsEnabled) return 32;
        Switch(this, new RoutedEventArgs());
        if (stream == null) return 33;
        await Task.Delay(1800);
        if (stream != null || Toggle.IsEnabled || cooldown.Remaining != 480) return 34;
        Console.WriteLine($"Switch test: {bound.Length} enabled, {all.Length-bound.Length} unavailable");
        return 0;
    }

}
