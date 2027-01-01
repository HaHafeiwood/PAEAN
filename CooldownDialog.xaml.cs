using System.Windows;
using System.Windows.Media;

namespace Paean;

public partial class CooldownDialog : Window
{
    readonly PlaybackCooldown cooldown;

    internal CooldownDialog(PlaybackCooldown cooldown)
    {
        InitializeComponent();
        this.cooldown = cooldown;
        CurrentDuration.Text = $"目前換彈時間　{cooldown.DurationSeconds / 60:00}:{cooldown.DurationSeconds % 60:00}";
        KeyInput.TextChanged += (_, _) =>
        {
            bool valid = HomoKey.TryReadSeconds(KeyInput.Text, out int seconds);
            ApplyButton.IsEnabled = valid;
            Notice.Foreground = valid ? Brushes.Teal : Brushes.Firebrick;
            Notice.Text = !System.Security.Cryptography.Shake256.IsSupported ? "此系統不支援密鑰解碼。"
                : KeyInput.Text.Length == 0 ? ""
                : !valid ? "密鑰無效，請檢查格式及內容。"
                : seconds == 0 ? "套用後可連續播放。"
                : $"調整後　{seconds / 60:00}:{seconds % 60:00}（{seconds} 秒）";
        };
        Loaded += (_, _) => KeyInput.Focus();
    }

    void Apply(object sender, RoutedEventArgs e)
    {
        string? error = cooldown.ChangeDuration(KeyInput.Text);

        if (error == null) DialogResult = true;
        else
        {
            Notice.Foreground = Brushes.Firebrick;
            Notice.Text = error;
            KeyInput.SelectAll();
            KeyInput.Focus();
        }
    }
}
