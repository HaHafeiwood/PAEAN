using System.IO;

namespace Paean;

// Access is serialized by the playback decoder.
sealed class SoundCache
{
    const int MaxSamples = 64 * 1024 * 1024 / sizeof(float);
    sealed record Entry(string Path, DateTime Modified, long Length, float[] Data);
    readonly LinkedList<Entry> entries = new();
    int samples;

    public float[] Get(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException($"找不到音檔 · {path}");
        var hit = entries.FirstOrDefault(x => x.Path == path && x.Modified == file.LastWriteTimeUtc
            && x.Length == file.Length);
        if (hit != null)
        {
            entries.Remove(hit);
            entries.AddFirst(hit);
            return hit.Data;
        }

        var data = AudioBus.Decode(path);
        if (data.Length > MaxSamples) return data;
        while (samples + data.Length > MaxSamples && entries.Last != null)
        {
            samples -= entries.Last.Value.Data.Length;
            entries.RemoveLast();
        }
        samples += data.Length;
        entries.AddFirst(new Entry(path, file.LastWriteTimeUtc, file.Length, data));
        return data;
    }
}
