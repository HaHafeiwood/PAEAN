using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Paean;

sealed class AudioBus : IDisposable
{
    readonly MixingSampleProvider mixer = new(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) { ReadFully = true };
    readonly WasapiOut output;
    WasapiCapture? capture;
    ISampleProvider? clip;
    public VolumeSampleProvider? Voice { get; private set; }
    readonly VolumeSampleProvider effects;
    public float Level { set => effects.Volume = value; }

    readonly Limited final;
    WaveFileWriter? writer;
    public float Peak => Interlocked.Exchange(ref final.Peak, 0);
    public bool Playing => mixer.MixerInputs.Any();
    public AudioBus(MMDevice endpoint, MMDevice microphone, Action<Exception> failed, float voiceLevel, string recording)
    {
        output = new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 50);
        try
        {
            capture = new WasapiCapture(microphone);
            var queue = new BufferedWaveProvider(capture.WaveFormat)
            {
                BufferDuration = TimeSpan.FromMilliseconds(250),
                DiscardOnBufferOverflow = true
            };
            capture.DataAvailable += (_, e) => queue.AddSamples(e.Buffer, 0, e.BytesRecorded);
            capture.RecordingStopped += (_, e) => { if (e.Exception != null) failed(e.Exception); };
            Voice = new VolumeSampleProvider(ConvertFormat(queue.ToSampleProvider()));
            Voice.Volume = voiceLevel;
            effects = new VolumeSampleProvider(mixer);
            output.PlaybackStopped += (_, e) => { if (e.Exception != null) failed(e.Exception); };
            final = new Limited(ApoProvider.Available
                ? new ApoProvider(Voice, effects)
                : new MixingSampleProvider(new ISampleProvider[] { Voice, effects }) { ReadFully = true });
            writer = new WaveFileWriter(recording, new WaveFormat(48000, 16, 2));
            var sink = new SilentRecorder(final, writer);
            output.Init(sink.ToWaveProvider());
            capture.StartRecording();
            output.Play();
        }
        catch { Dispose(); throw; }
    }

    public static ISampleProvider ConvertFormat(ISampleProvider source)
    {
        if (source.WaveFormat.Channels == 1) source = new MonoToStereoSampleProvider(source);
        if (source.WaveFormat.Channels != 2) throw new InvalidOperationException("請選用單聲道或雙聲道音訊。");
        return source.WaveFormat.SampleRate == 48000 ? source : new WdlResamplingSampleProvider(source, 48000);
    }

    public void Play(float[] data)
    {
        Stop();
        clip = new Samples(data);
        mixer.AddMixerInput(clip);
    }

    public void Stop()
    {
        if (clip != null) mixer.RemoveMixerInput(clip);
        clip = null;
    }

    public void Dispose()
    {
        capture?.Dispose();
        output.Dispose();
        writer?.Dispose();
    }

    internal sealed class SilentRecorder(ISampleProvider input, WaveFileWriter writer) : ISampleProvider
    {
        public WaveFormat WaveFormat => input.WaveFormat;
        public int Read(float[] buffer, int offset, int count)
        {
            int n = input.Read(buffer, offset, count);
            writer.WriteSamples(buffer, offset, n);
            Array.Clear(buffer, offset, n);
            return n;
        }
    }

    internal sealed class Samples(float[] data) : ISampleProvider
    {
        int position;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, data.Length - position);
            Array.Copy(data, position, buffer, offset, n);
            position += n;
            return n;
        }
    }

    internal sealed class Limited(ISampleProvider input) : ISampleProvider
    {
        public float Peak;
        public WaveFormat WaveFormat => input.WaveFormat;
        public int Read(float[] buffer, int offset, int count)
        {
            int n = input.Read(buffer, offset, count);
            for (int i = offset; i < offset + n; i++) buffer[i] = Math.Clamp(buffer[i], -1f, 1f);
            float peak = 0;
            for (int i = offset; i < offset + n; i++) peak = Math.Max(peak, Math.Abs(buffer[i]));
            Peak = Math.Max(Peak, peak);
            return n;
        }
    }

    public static float[] Decode(string path)
    {
        using WaveStream file = Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase)
            ? new NAudio.Vorbis.VorbisWaveReader(path) : new AudioFileReader(path);
        var source = ConvertFormat(file is ISampleProvider samples ? samples : file.ToSampleProvider());
        var data = new List<float>();
        var block = new float[8192];
        int n;
        while ((n = source.Read(block, 0, block.Length)) > 0)
        {
            if (data.Count + n > 96000 * 120) throw new InvalidOperationException("音效長度上限為 120 秒。");
            data.AddRange(block.AsSpan(0, n));
        }
        if (data.Count == 0) throw new InvalidOperationException("音檔沒有內容。");
        return data.ToArray();
    }
}
