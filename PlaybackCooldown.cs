using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Paean;

sealed class PlaybackCooldown
{
    public const int DefaultSeconds = 8 * 60;
    public const int MaxSeconds = 24 * 60 * 60;
    readonly Func<DateTimeOffset> now;
    readonly string? path;

    DateTimeOffset until;
    public bool Playing { get; private set; }
    public int DurationSeconds { get; private set; } = DefaultSeconds;

    public PlaybackCooldown(string? path, Func<DateTimeOffset>? clock = null)
    {
        this.path = path;
        now = clock ?? (() => DateTimeOffset.UtcNow);

        if (path == null || !File.Exists(path)) return;
        try
        {
            byte[] data = File.ReadAllBytes(path);
            // The first release stored only a decimal UTC deadline.
            if (long.TryParse(Encoding.UTF8.GetString(data), out long legacy))
            {
                if (legacy > 0 && legacy <= now().AddSeconds(DefaultSeconds).UtcTicks)
                    until = new DateTimeOffset(legacy, TimeSpan.Zero);
                return;
            }
            byte[] state = ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
            if (state.Length != 12) return;
            int duration = BitConverter.ToInt32(state, 0);
            long ticks = BitConverter.ToInt64(state, 4);
            if (duration is < 0 or > MaxSeconds || ticks < 0 || ticks > DateTimeOffset.MaxValue.Ticks) return;
            DurationSeconds = duration;
            until = new DateTimeOffset(Math.Min(ticks, now().AddSeconds(duration).UtcTicks), TimeSpan.Zero);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // Unreadable settings never grant a custom duration.
        }
    }

    public int Remaining => (int)Math.Ceiling(Math.Max(0, (until - now()).TotalSeconds));
    public bool CanStart => !Playing && Remaining == 0;
    public void Started() => Playing = true;

    public string? ChangeDuration(string code)
    {
        if (Playing) return "請先停止播放音效。";
        if (!Shake256.IsSupported) return "此 Windows 版本不支援密鑰解碼。";
        if (!HomoKey.TryReadSeconds(code, out int seconds))
            return "密鑰無效，請確認換彈時間介於 0 至 86400 秒。";
        var current = now();
        var deadline = until > current ? until.AddSeconds(seconds - DurationSeconds) : current;
        if (deadline < current) deadline = current;
        if (!Save(seconds, deadline)) return "無法儲存設定，換彈時間未變更。";
        until = deadline;
        DurationSeconds = seconds;
        return null;
    }

    public void Finish()
    {
        if (!Playing) return;
        Playing = false;
        until = now().AddSeconds(DurationSeconds);
        Save(DurationSeconds, until);
    }

    bool Save(int seconds, DateTimeOffset deadline)
    {
        if (path == null) return true;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] state = new byte[12];
            BitConverter.TryWriteBytes(state.AsSpan(), seconds);
            BitConverter.TryWriteBytes(state.AsSpan(4), deadline.UtcTicks);
            File.WriteAllBytes(temp, ProtectedData.Protect(state, null, DataProtectionScope.CurrentUser));
            File.Move(temp, path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}
