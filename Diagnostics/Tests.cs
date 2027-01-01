using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Paean;

static class Tests
{
    public static void Run()
    {
        CheckCooldown();
        var stepped=new float[96000*8];
        for(int i=0;i<stepped.Length/2;i++)
            stepped[2*i]=stepped[2*i+1]=(i<192000?.09f:.69f)*MathF.Sin(2*MathF.PI*440*(i%48000)/48000);
        var balanced=VoiceMix.Prepare(stepped);
        Check(balanced.Length==stepped.Length && balanced.All(v=>Math.Abs(v)<=.901f),"voice mode peak limit");
        Check(VoiceMix.Report("balanced",balanced)<VoiceMix.Report("raw",stepped)-5,"voice mode dynamics");
        Check(VoiceMix.Prepare(new float[9600]).All(v=>v==0),"no synthetic noise");
        Check(VoiceMix.Prepare([float.NaN,float.PositiveInfinity]).All(float.IsFinite),"invalid samples");
        var tones=MainWindow.TestTone();
        Check(MainWindow.AnalyzeTones(new AudioBus.Samples(tones),true)==12,"detect misrouted tones");
        Check(MainWindow.AnalyzeTones(new AudioBus.Samples(new float[tones.Length]),true)==0,"quiet alternate mic");
        Check(MainWindow.AnalyzeTones(new AudioBus.Samples([]),true)==12,"empty stream is not evidence of isolation");
        var loop=tones.Skip(48000).Concat(tones.Select(v=>v*.7f)).ToArray();
        Check(MainWindow.AnalyzeTones(new AudioBus.Samples(loop))==0,"partial then full tone sequence");
        Check(MainWindow.AnalyzeTones(new AudioBus.Samples(tones.Reverse().ToArray()))==12,"reject reversed tones");
        Check(MainWindow.AnalyzeTones(new AudioBus.Samples(tones.Skip(48000).ToArray()))==12,"reject missing first tone");
        if (ApoProvider.Available)
        {
            var live = new ApoProvider(new AudioBus.Samples([.25f,-.25f]), new AudioBus.Samples([.5f,.5f]));
            var bytes = new byte[8];
            Check(live.ToWaveProvider().Read(bytes,0,8)==8 && BitConverter.ToSingle(bytes,0)==.75f
                && BitConverter.ToSingle(bytes,4)==.25f, "byte-backed WASAPI buffer");
            var native = new ApoProvider(new AudioBus.Samples([.75f,-.75f,.25f,.25f]),
                new AudioBus.Samples([.75f,-.75f,.125f,.125f,.5f,.5f]));
            float[] result = new float[8200];
            native.Read(result, 2, 8196);
            Check(result.Take(9).SequenceEqual(new float[] {0,0,1,-1,.375f,.375f,.5f,.5f,0})
                && result.Skip(9).All(x => x == 0), "APOProcess");
        }
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.wav");
        try
        {
            using (var writer = new WaveFileWriter(path, new WaveFormat(24000, 16, 1)))
                for (int i = 0; i < 2400; i++)
                    writer.WriteSample(.25f * MathF.Sin(2 * MathF.PI * 440 * i / 24000));

            var raw = AudioBus.Decode(path);
            Check(Math.Abs(raw.Length - 9600) < 64, "resampling");
            Check(Math.Abs(raw.Max(x => Math.Abs(x)) - .25f) < .02, "original peak");
            for (int i = 0; i < raw.Length; i += 2) Check(raw[i] == raw[i + 1], "stereo");

            var mix = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) { ReadFully = true };
            mix.AddMixerInput(new AudioBus.Samples([.8f, -.8f]));
            mix.AddMixerInput(new AudioBus.Samples([.4f, -.4f, .2f, .2f]));
            var buffer = new float[6];
            new AudioBus.Limited(mix).Read(buffer, 0, 6);
            Check(buffer.SequenceEqual(new float[] { 1f, -1f, .2f, .2f, 0, 0 }), "mix and clamp");
            mix.AddMixerInput(new AudioBus.Samples(Enumerable.Repeat(.2f, 9600).ToArray()));
            mix.AddMixerInput(new AudioBus.Samples(Enumerable.Repeat(.3f, 9600).ToArray()));
            using (var writer = new WaveFileWriter(path, new WaveFormat(48000, 16, 2)))
            {
                var sink = new AudioBus.SilentRecorder(new AudioBus.Limited(mix), writer);
                var output = new float[9600];
                sink.Read(output, 0, output.Length);
                Check(output.All(x => x == 0), "silent output");
            }
            var saved = AudioBus.Decode(path);
            Check(saved.Length == 9600 && saved.All(x => Math.Abs(x - .5f) < .001f), "recorded mix");
        }
        finally { File.Delete(path); }
    }

    static void CheckCooldown()
    {
        var now = DateTimeOffset.UnixEpoch;
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            const string twoMinutes = "8|)(-|~~//&)%&&*(+7%6|9)/";
            const string off = "69~-6%|-|^*)/|%9*&/~+";
            const string reset = "-/^/^~~|)-^)6~*%%~)9&6+*9";
            PlaybackCooldown Open() => new(path, () => now);
            var cooldown = Open();
            cooldown.Finish();
            Check(cooldown.CanStart && !File.Exists(path), "idle stop");
            cooldown.Started();
            now += TimeSpan.FromMinutes(2);
            Check(!cooldown.CanStart && cooldown.Remaining == 0, "no cooldown during playback");
            cooldown.Finish();
            Check(!cooldown.CanStart && cooldown.Remaining == 480, "eight minutes from stop");
            now += TimeSpan.FromSeconds(479.999);
            cooldown.Finish();
            var reopened = Open();
            Check(reopened.Remaining == 1 && !reopened.CanStart, "restore without extending");
            now += TimeSpan.FromMilliseconds(1);
            Check(reopened.CanStart && cooldown.CanStart, "unlock at exactly eight minutes");
            File.WriteAllText(path, now.AddSeconds(460).UtcTicks.ToString());
            var active = Open();
            Check(active.Remaining == 460, "legacy deadline");
            Check(active.ChangeDuration("") != null && active.ChangeDuration("PAEAN.time=120") != null
                && Open().Remaining == 460, "reject empty and wrong keys");
            Check(active.ChangeDuration(twoMinutes) == null && active.Remaining == 100, "credit elapsed time");
            var saved = Open();
            Check(saved.DurationSeconds == 120 && saved.Remaining == 100, "persist protected duration");
            Check(saved.ChangeDuration("67") != null && saved.DurationSeconds == 120, "reset requires key");
            Check(saved.ChangeDuration(off) == null && Open().CanStart, "disable active cooldown");
            Check(saved.ChangeDuration("/-+&^6+&*9)/6~/&9&&&/^&8/|7~)") != null && saved.ChangeDuration("&~&67)69&&)*%8//7^%+&%(-") != null, "range");
            Check(saved.ChangeDuration(reset) == null && saved.CanStart, "reset while idle");
            saved.Started();
            Check(saved.ChangeDuration(off) != null, "no changes during playback");
            saved.Finish();
            Check(Open().Remaining == 480, "new playback uses restored default");
            File.WriteAllText(path, "invalid");
            Check(Open().DurationSeconds == 480, "corrupt settings fall back to default");
        }
        finally { File.Delete(path); }
    }

    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }
}
