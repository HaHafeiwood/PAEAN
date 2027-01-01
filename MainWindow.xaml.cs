using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace Paean;

public partial class MainWindow : Window
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Contains("--install-bundled-apo"))
        {
            try { Environment.ExitCode=Deployment.Install(); }
            catch { Environment.ExitCode=1; }
            return;
        }
        if (RunDiagnostics(args)) return;
        var app = new Application();
        bool diagnostic = args.Contains("--smoke-test") || args.Contains("--switch-test")
            || (args.Length == 2 && args[0] == "--probe-play" && Guid.TryParse(args[1], out _));
        var window = new MainWindow(diagnostic);
        if (args.Length > 0) ConfigureWindowTest(window, args);
        app.Run(window);
    }

    readonly MMDeviceEnumerator devices = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly DispatcherTimer countdown = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly PlaybackCooldown cooldown;
    bool bound;
    int displayedSeconds = -1;

    void RefreshPlayback()
    {
        int seconds = displayedSeconds = cooldown.Remaining;
        CooldownButton.IsEnabled = !cooldown.Playing;
        countdown.IsEnabled = seconds > 0 && !closing;
        string label = $"換彈中 {seconds / 60:00}:{seconds % 60:00}";
        if (Direct)
        {
            Toggle.IsEnabled = stream != null || (bound && !loading && seconds == 0);
            Toggle.Content = stream != null ? "停止音效" : seconds > 0 ? label : "播放音效";
            State.Text = stream != null ? "●  音效播放中"
                : bound ? "●  麥克風就緒" : "●  未啟用";
        }
        PlayButton.IsEnabled = bus != null && !loading && seconds == 0;
        PlayButton.Content = cooldown.Playing ? "停止音效" : seconds > 0 ? label : "播放";
    }

    bool closing;
    readonly SoundCache cache = new();
    AudioBus? bus;
    G435Sender? stream;
    bool Direct => Wav.IsChecked == false;
    float[] data = TestTone();
    float[]? prepared;
    string levelSummary="";
    void ModeHint()
    {
        LevelNote.Text=Compat.IsChecked==true
            ?levelSummary+"Krisp 仍可能濾掉音樂。":"";
        LevelNote.Visibility=Compat.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
    }
    float[] CurrentClip => Compat.IsChecked==true ? prepared??=VoiceMix.Prepare(data) : data;
    bool loading;
    int generation;
    string? recording, last;
    readonly MediaPlayer player = new();

    internal static float[] TestTone()
    {
        var samples = new float[96000 * 2];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 12000; j++)
            {
                int k = 2 * (i * 24000 + j);
                float fade = Math.Min(1, Math.Min(j, 12000 - j) / 480f);
                samples[k] = samples[k + 1] = .25f * fade * MathF.Sin(2 * MathF.PI * (440 + i * 110) * j / 48000);
            }
        return samples;
    }

    static bool Stereo(MMDevice x) => x.FriendlyName.Contains("立體聲混音") || x.FriendlyName.Contains("Stereo Mix", StringComparison.OrdinalIgnoreCase);
    static bool G435(MMDevice x) => x.FriendlyName.Contains("G435", StringComparison.OrdinalIgnoreCase);
    static bool HasEffect(MMDevice m)
    {
        try {
            using var key=Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{EndpointId(m):B}\FxProperties");
            return key?.GetValue("{dbb0ae52-6c1f-45b9-83bd-f1ef9102ecab},100") is string && key.GetValueNames().Any(n=>key.GetValue(n) is string[] ids && ids.Any(x=>x.Contains("DBB0AE52-6C1F-45B9-83BD-F1EF9102ECAB",StringComparison.OrdinalIgnoreCase)));
        } catch (UnauthorizedAccessException) {return false;}
    }
    MMDevice? clockDevice;
    internal MainWindow(bool diagnostic)
    {
        cooldown = diagnostic ? new PlaybackCooldown(null, () => testTime)
            : new PlaybackCooldown(Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "PAEAN", "cooldown.txt"));
        InitializeComponent();
        countdown.Tick += (_, _) => {
            if (cooldown.Remaining != displayedSeconds) RefreshPlayback();
        };
        Compat.Checked+=(_,_)=>ModeHint();
        Compat.Unchecked+=(_,_)=>ModeHint();
        ModeHint();
        try
        {
            ScanDevices(this, new RoutedEventArgs());
            void UpdateHint()
            {
                var selected=Mic.SelectedItem as MMDevice;
                bound=selected!=null && HasEffect(selected);
                RefreshPlayback();
                PlayButton.Visibility=Direct?Visibility.Collapsed:Visibility.Visible;
                Setup.Visibility=selected!=null && !bound && Deployment.Supports(selected) ? Visibility.Visible : Visibility.Collapsed;
                if(Direct)
                {
                    Hint.Text=bound ? "請在錄音或通話軟體選擇相同麥克風。"
                        : Setup.Visibility==Visibility.Visible ? "按「安裝效果」由 Windows 套用內附的套件。"
                        : "這支麥克風目前沒有可用的 PAEAN 效果。勾選本機錄音即可單獨測試。";
                    return;
                }
                State.Text="●  已停止";
                Toggle.IsEnabled = Mic.SelectedItem != null && clockDevice != null;
                Toggle.Content = "開始錄製混音";
                Hint.Text = "混音只會儲存為本機 WAV 檔。";
            }
            Mic.SelectionChanged += (_, _) => {
                if(stream==null){UpdateHint();return;}
                if(Mic.SelectedItem is MMDevice next && HasEffect(next)){
                    Stop();
                    UpdateHint();
                    Status.Text=$"已切換至「{next.FriendlyName}」，請在錄音軟體選取相同裝置。";
                    return;
                }
                Stop();
                UpdateHint();
                Status.Text="所選麥克風沒有可用的 PAEAN 效果，已停止傳送。可改用本機錄音。";
            };
            Wav.Checked += (_, _) => UpdateHint();
            Wav.Unchecked += (_, _) => UpdateHint();
            Wav.IsChecked = Mic.SelectedItem is not MMDevice initial || !HasEffect(initial);
            UpdateHint();
            WatchDevices();
            if(Mic.Items.Cast<MMDevice>().Any(HasEffect))G435Sender.Prepare();
            if (Mic.SelectedItem == null) Status.Text = "未偵測到實體麥克風。";
            else Status.Text = Direct
                ? "按「播放音效」即可混入選取的麥克風。"
                : "本機錄音可獨立測試混音。若已安裝效果，請取消勾選本機錄音以啟用傳送。";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        Gain.ValueChanged += (_, _) => { if (bus != null) bus.Level = (float)Gain.Value / 100; };
        Voice.ValueChanged += (_, _) => { if (bus?.Voice != null) bus.Voice.Volume = (float)Voice.Value / 100; };
        timer.Tick += (_, _) =>
        {
            if(stream!=null){
                try{
                    if(!stream.UpdateLevels((float)Gain.Value/100,(float)Voice.Value/100))Stop();
                }catch(Exception ex){Stop();Status.Text=ex.Message;}
                return;
            }
            if (bus == null) return;
            Meter.Value = Math.Max(bus.Peak, Meter.Value * .78);
            if (cooldown.Playing && !bus.Playing)
            {
                cooldown.Finish();
                RefreshPlayback();
            }
        };
        Closed += (_, _) => { closing = true; StopWatching(); Stop(); player.Close(); devices.Dispose(); };
    }

    void Switch(object sender, RoutedEventArgs e)
    {
        if (bus != null || stream!=null) { Stop(); return; }
        if(Direct)
        {
            if(loading || !cooldown.CanStart || Mic.SelectedItem is not MMDevice selected || !HasEffect(selected))return;
            try
            {
                player.Close();
                stream=new G435Sender(EndpointId(selected));
                stream.StartContinuous(CurrentClip,(float)Gain.Value/100,(float)Voice.Value/100);
                cooldown.Started();
                Compat.IsEnabled=false;
                Listen.IsEnabled=Wav.IsEnabled=false;
                CheckInput.IsEnabled=Setup.IsEnabled=false;
                RefreshPlayback();
                Toggle.Background=Brushes.Firebrick;
                Status.Text=$"正在傳送至「{selected.FriendlyName}」。";
                timer.Start();
            }
            catch(Exception ex){Stop();Status.Text=ex.Message;}
            return;
        }
        if (clockDevice == null || Mic.SelectedItem is not MMDevice mic) return;
        int id = ++generation;
        try
        {
            player.Close();
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "PAEAN");
            Directory.CreateDirectory(folder);
            recording = Path.Combine(folder, $"Mix-{DateTime.Now:yyyyMMdd-HHmmss-fff}.wav");
            bus = new AudioBus(clockDevice, mic, ex => Dispatcher.InvokeAsync(() =>
            {
                if (generation == id) { Stop(); Status.Text = ex.Message; }
            }), (float)Voice.Value / 100, recording);
            bus.Level = (float)Gain.Value / 100;
            CheckInput.IsEnabled=Setup.IsEnabled=false;
            Listen.IsEnabled = Wav.IsEnabled = Mic.IsEnabled = false;
            RefreshPlayback();
            Toggle.Background = Brushes.Firebrick;
            State.Foreground = Brushes.Teal;
            State.Text = "●  錄音中";
            Toggle.Content = "停止錄音";
            Status.Text = "錄音中，請一邊說話一邊按「播放」。停止錄音後即可回放。";
            timer.Start();
        }
        catch (Exception ex) { Stop(); Status.Text = ex.Message; }
    }

    void Stop()
    {
        generation++;
        timer.Stop();
        stream?.Dispose();
        stream=null;
        bus?.Dispose();
        bus = null;
        cooldown.Finish();
        Mic.IsEnabled = Wav.IsEnabled = true;
        Compat.IsEnabled=!loading;
        CheckInput.IsEnabled=Setup.IsEnabled=true;
        if (!Direct) Toggle.Content = "開始錄製混音";
        Toggle.Background = new SolidColorBrush(Color.FromRgb(23, 97, 188));
        if (!Direct) State.Text = "●  已停止";
        RefreshPlayback();
        State.Foreground = Brushes.SlateGray;
        Meter.Value = 0;
        Status.Text = Direct ? "音效已停止，麥克風仍可正常收音。" : "已停止混音。";
        if (recording != null && File.Exists(recording))
        {
            last = recording;
            Status.Text = "錄音已儲存 · " + last;
        }
        recording = null;
        Listen.IsEnabled = last != null;
        if(refreshAfterStop && events!=null)
        {
            var message=Status.Text;
            ScanDevices(this,new RoutedEventArgs());
            if(Mic.SelectedItem!=null)Status.Text=message;
        }
    }

    void EditCooldown(object sender, RoutedEventArgs e)
    {
        if (cooldown.Playing) return;
        var dialog = new CooldownDialog(cooldown) { Owner = this };
        if (dialog.ShowDialog() == true) RefreshPlayback();
    }

    void Settings(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("control.exe", "mmsys.cpl,,1") { UseShellExecute = true });

    void Replay(object sender, RoutedEventArgs e)
    {
        if (last == null) return;
        player.Open(new Uri(last));
        player.Play();
    }

    async void Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "音效|*.wav;*.mp3;*.ogg;*.aiff" };
        if (dialog.ShowDialog() != true) return;
        var button = (System.Windows.Controls.Button)sender;
        loading = true;
        button.IsEnabled = PlayButton.IsEnabled = Compat.IsEnabled = false;
        if (bus != null) { bus.Stop(); cooldown.Finish(); RefreshPlayback(); }
        if(stream!=null)Stop();
        if(Direct)Toggle.IsEnabled=false;
        try
        {
            (data,prepared,levelSummary)=await Task.Run(()=>{
                var decoded=cache.Get(dialog.FileName);
                var mix=VoiceMix.Prepare(decoded);
                return (decoded,mix,VoiceMix.Summary(decoded,mix));
            });
            ModeHint();
            ClipName.Text = Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "無法載入音效"); }
        finally
        {
            loading = false;
            button.IsEnabled = Compat.IsEnabled = true;
            RefreshPlayback();
        }
    }

    void Play(object sender, RoutedEventArgs e)
    {
        if(stream!=null){Stop();return;}
        if (bus == null || loading) return;
        if (cooldown.Playing)
        {
            bus.Stop();
            cooldown.Finish();
        }
        else if (cooldown.CanStart)
        {
            bus.Play(CurrentClip);
            cooldown.Started();
        }
        RefreshPlayback();
    }

    void Recorder(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe!App") { UseShellExecute = true }); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}









