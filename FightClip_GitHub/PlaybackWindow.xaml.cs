using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FightClip;

public partial class PlaybackWindow : UserControl
{
    private VideoItem video = new();
    private readonly DispatcherTimer timer;
    private bool sliderUpdating, mediaReady, isPaused;
    private TimeSpan duration;
    public event EventHandler? BackRequested;
    public event EventHandler? PreviousVideoRequested;
    public event EventHandler? NextVideoRequested;
    public event Action<object?, VideoItem>? VideoCreated;
    public event EventHandler? VideoMetadataChanged;

    public PlaybackWindow()
    {
        InitializeComponent();
        var appSettings = AppSettings.Load();
        VolumeSlider.Value = Math.Clamp(appSettings.DefaultVolume, 0, 100);
        LoopCheck.IsChecked = appSettings.LoopPlayback;
        DisplaySection_Changed(this, new RoutedEventArgs());
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => UpdatePosition();
    }
    public void LoadVideo(VideoItem item)
    {
        video = item; mediaReady = false; isPaused = false;
        ClipPanel.Visibility = Visibility.Collapsed;
        var appSettings = AppSettings.Load();
        foreach (ComboBoxItem option in SpeedCombo.Items)
            if (double.TryParse(option.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double rate) && Math.Abs(rate - appSettings.DefaultPlaybackSpeed) < 0.001) { SpeedCombo.SelectedItem = option; break; }
        Player.Stop(); Player.Source = null;
        SourceText.Text = item.FilePath; RefreshMemoDisplay();
        Player.Source = new Uri(item.FilePath, UriKind.Absolute); timer.Start();
    }
    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (!Player.NaturalDuration.HasTimeSpan) return;
        duration = Player.NaturalDuration.TimeSpan; PositionSlider.Maximum = Math.Max(1, duration.TotalSeconds);
        DurationText.Text = "長さ：" + duration.ToString(@"hh\:mm\:ss"); TotalTimeText.Text = duration.ToString(@"hh\:mm\:ss"); mediaReady = true; Player.Play(); isPaused = false; UpdatePlayButton();
    }
    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (LoopCheck.IsChecked == true) { Player.Position = TimeSpan.Zero; Player.Play(); isPaused = false; }
        else { Player.Stop(); isPaused = true; }
        UpdatePlayButton();
    }
    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (!mediaReady) return;
        if (isPaused || Player.Position >= duration) { if (Player.Position >= duration) Player.Position = TimeSpan.Zero; Player.Play(); isPaused = false; }
        else { Player.Pause(); isPaused = true; }
        UpdatePlayButton();
    }
    private void UpdatePlayButton() { PlayPauseButton.Content = isPaused ? "▶  再生" : "Ⅱ  一時停止"; }
    private void Close_Click(object sender, RoutedEventArgs e) { StopPlayback(); BackRequested?.Invoke(this, EventArgs.Empty); }
    private void ToggleSidePanel_Click(object sender, RoutedEventArgs e)
    {
        bool show = SidePanel.Visibility == Visibility.Collapsed;
        SidePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SideColumn.Width = show ? new GridLength(245) : new GridLength(0);
        SideToggleButton.Content = show ? "右メニューを隠す" : "右メニューを表示";
    }
    private void PlaybackView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 秒数の入力中は、文字入力とカーソル移動を優先する。
        if (e.Key != Key.Escape && Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.Space) { PlayPause_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Left || e.Key == Key.Right)
        {
            if (mediaReady) Player.Position = TimeSpan.FromSeconds(Math.Clamp(Player.Position.TotalSeconds + (e.Key == Key.Left ? -5 : 5), 0, duration.TotalSeconds));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { Close_Click(this, new RoutedEventArgs()); e.Handled = true; }
    }
    private void SpeedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpeedCombo.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double rate)) Player.SpeedRatio = rate;
    }
    private void UpdatePosition()
    {
        if (!mediaReady) return; sliderUpdating = true; PositionSlider.Value = Player.Position.TotalSeconds; PositionText.Text = Player.Position.ToString(@"hh\:mm\:ss"); sliderUpdating = false;
    }
    private void PositionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (mediaReady && !sliderUpdating && PositionSlider.IsMouseCaptureWithin) { Player.Position = TimeSpan.FromSeconds(PositionSlider.Value); }
    }
    private void OpenClipExport_Click(object sender, RoutedEventArgs e)
    {
        if (!mediaReady) return;
        if (ClipPanel.Visibility == Visibility.Visible)
        {
            ClipPanel.Visibility = Visibility.Collapsed;
            return;
        }

        double current = Math.Clamp(Player.Position.TotalSeconds, 0, duration.TotalSeconds);
        ClipStartBox.Text = current.ToString("0.###", CultureInfo.InvariantCulture);
        ClipEndBox.Text = Math.Min(duration.TotalSeconds, current + 5).ToString("0.###", CultureInfo.InvariantCulture);
        ClipPanel.Visibility = Visibility.Visible;
        ClipStartBox.Focus();
        ClipStartBox.SelectAll();
    }

    private void SetClipStartNow_Click(object sender, RoutedEventArgs e)
    {
        if (!mediaReady) return;
        ClipStartBox.Text = Math.Clamp(Player.Position.TotalSeconds, 0, duration.TotalSeconds).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private void SetClipEndNow_Click(object sender, RoutedEventArgs e)
    {
        if (!mediaReady) return;
        ClipEndBox.Text = Math.Clamp(Player.Position.TotalSeconds, 0, duration.TotalSeconds).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private void CancelClip_Click(object sender, RoutedEventArgs e)
    {
        ClipPanel.Visibility = Visibility.Collapsed;
    }

    private void ExportClip_Click(object sender, RoutedEventArgs e)
    {
        if (!mediaReady) return;
        if (!double.TryParse(ClipStartBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double start) ||
            !double.TryParse(ClipEndBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double end) ||
            start < 0 || end <= start || end > duration.TotalSeconds)
        {
            MessageBox.Show($"開始・終了位置を正しく入力してください。終了位置は動画の長さ（{duration.TotalSeconds:0.###}秒）以内にしてください。", "入力エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ClipPanel.Visibility = Visibility.Collapsed;
        _ = ExportRangeAsync(start, end);
    }

    private void PreviousVideo_Click(object sender, RoutedEventArgs e) => PreviousVideoRequested?.Invoke(this, EventArgs.Empty);
    private void NextVideo_Click(object sender, RoutedEventArgs e) => NextVideoRequested?.Invoke(this, EventArgs.Empty);

    public void SetNavigationAvailability(bool canGoPrevious, bool canGoNext)
    {
        PreviousVideoButton.IsEnabled = canGoPrevious;
        NextVideoButton.IsEnabled = canGoNext;
    }
    private async Task ExportRangeAsync(double start, double end)
    {
        string folder = GetClipDirectory(); Directory.CreateDirectory(folder);
        string baseName = Path.GetFileNameWithoutExtension(video.FilePath) + "_" + TimeSpan.FromSeconds(start).ToString(@"hhmmss") + "_" + TimeSpan.FromSeconds(end).ToString(@"hhmmss");
        string output = Path.Combine(folder, MakeUniqueName(baseName) + ".mp4");
        bool resume = !isPaused; Player.Pause(); StatusText.Text = "動画を書き出しています…"; IsEnabled = false;
        try
        {
            var psi = new ProcessStartInfo { FileName = FindFfmpeg(), UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-hide_banner", "-i", video.FilePath, "-ss", start.ToString(CultureInfo.InvariantCulture), "-t", (end-start).ToString(CultureInfo.InvariantCulture), "-c:v", "mpeg4", "-q:v", "3", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", "-y", output }) psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("FFmpegを起動できませんでした。");
            string err = await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync();
            if (p.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0) throw new InvalidOperationException(err);
            var created = new VideoItem { FilePath = output, CategoryId = video.CategoryId, IsManagedRecording = true };
            VideoCreated?.Invoke(this, created); StatusText.Text = "切り出した動画を通常の動画として登録しました。";
            MessageBox.Show("切り出した動画をライブラリに登録しました。メモはこの新しい動画に個別に設定できます。", "完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { StatusText.Text = "書き出しに失敗しました。"; MessageBox.Show(ex.Message, "切り出しエラー", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { IsEnabled = true; if (resume) { Player.Play(); isPaused = false; } UpdatePlayButton(); }
    }
    private void DisplaySection_Changed(object sender, RoutedEventArgs e)
    {
        if (RecipePanel == null || MemoPanel == null || ShowRecipeCheck == null || ShowMemoCheck == null)
            return;

        RecipePanel.Visibility = ShowRecipeCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        MemoPanel.Visibility = ShowMemoCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshMemoDisplay()
    {
        RecipeDisplay.Text = string.IsNullOrWhiteSpace(video.ComboRecipe) ? "（コンボレシピ未登録）" : video.ComboRecipe;
        MemoSummary.Text = $"始動条件：{(string.IsNullOrWhiteSpace(video.StartCondition) ? "未登録" : video.StartCondition)}　｜　ダメージ：{(string.IsNullOrWhiteSpace(video.Damage) ? "未登録" : video.Damage)}";
        NotesDisplay.Text = string.IsNullOrWhiteSpace(video.Notes) ? "動画メモはまだありません。" : video.Notes;
    }
    private void EditVideoInfo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new VideoInfoWindow(video) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true) { RefreshMemoDisplay(); VideoMetadataChanged?.Invoke(this, EventArgs.Empty); }
    }
    private static string GetClipDirectory()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FightClip", "storage-settings.json");
        try { if (File.Exists(path)) { using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)); if (doc.RootElement.TryGetProperty("ClipsDirectory", out var v) && !string.IsNullOrWhiteSpace(v.GetString())) return v.GetString()!; } } catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "FightClip", "Clips");
    }
    private static string FindFfmpeg() => AppSettings.ResolveFfmpeg(AppSettings.Load().FfmpegPath);
    private static string MakeUniqueName(string name) { foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_'); string candidate = name; int i = 1; while (File.Exists(Path.Combine(GetClipDirectory(), candidate + ".mp4"))) candidate = name + "_" + i++; return candidate; }
    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Player == null) return;
        Player.Volume = Math.Clamp(VolumeSlider.Value / 100.0, 0, 1);
        VolumeText.Text = $"{VolumeSlider.Value:0}%";
    }
    public void StopPlayback() { timer.Stop(); Player.Stop(); Player.Close(); }
}
