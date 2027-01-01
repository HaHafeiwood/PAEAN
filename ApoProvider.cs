using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Paean;

// Prototype host for the same process only. Does not register an endpoint.
sealed class ApoProvider(ISampleProvider mic, ISampleProvider effects) : ISampleProvider
{
    internal static bool Available => File.Exists(Path.Combine(AppContext.BaseDirectory, "PaeanApo.dll"));
    [DllImport("PaeanApo.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern void PaeanMix([In, Out] float[] voice, [In] float[] sound, uint frames);
    readonly float[] voice = new float[8192];
    readonly float[] sound = new float[8192];
    public WaveFormat WaveFormat => mic.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        if ((count & 1) != 0) throw new ArgumentException("Expected stereo frames");
        for (int i = 0; i < count;)
        {
            int n = Math.Min(voice.Length, count - i);
            int a = mic.Read(voice, 0, n), b = effects.Read(sound, 0, n);
            Array.Clear(voice, a, n - a);
            Array.Clear(sound, b, n - b);
            PaeanMix(voice, sound, (uint)n / 2);
            // NAudio may expose a byte-backed WaveBuffer through its float[] view.
            Buffer.BlockCopy(voice, 0, buffer, (offset + i) * sizeof(float), n * sizeof(float));
            i += n;
        }
        return count;
    }
}

