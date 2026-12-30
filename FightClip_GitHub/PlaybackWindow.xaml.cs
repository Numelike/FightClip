using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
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
    public event Action<bool>? FullscreenChanged;

    private double seekSeconds = 5, fineSeekSeconds = 1;
    private double framesPerSecond = 60;
    private double? repeatStart, repeatEnd;
    private bool isFullscreen;
    private bool sidePanelBeforeFullscreen;
    private DateTime lastSeekTime;
    private Point lastMousePosition;
    private readonly DispatcherTimer hideControlsTimer;

    public PlaybackWindow()
    {
        InitializeComponent();
        var appSettings = AppSettings.Load();
        VolumeSlider.Value = Math.Clamp(appSettings.DefaultVolume, 0, 100);
        LoopCheck.IsChecked = appSettings.LoopPlayback;
        DisplaySection_Changed(this, new RoutedEventArgs());
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) => UpdatePosition();
        hideControlsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        hideControlsTimer.Tick += (_, _) => HideFullscreenControls();
    }
    public void LoadVideo(VideoItem item)
    {
        video = item; mediaReady = false; isPaused = false;
        ClipPanel.Visibility = Visibility.Collapsed;
        ClearRepeat();
        var appSettings = AppSettings.Load();
        seekSeconds = appSettings.SeekSeconds > 0 ? appSettings.SeekSeconds : 5;
        fineSeekSeconds = appSettings.FineSeekSeconds > 0 ? appSettings.FineSeekSeconds : 1;
        KeyHelpText.Text =
            $"Space：再生／一時停止\n← / →：{seekSeconds:0.##}秒 戻る／進む\nShift + ← / →：{fineSeekSeconds:0.##}秒 戻る／進む\n" +
            ", / .：1コマ 戻る／進む\nA / B：区間リピートの始点／終点\nF：全画面\nEsc：全画面を終了／ライブラリに戻る";
        _ = DetectFrameRateAsync(item);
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
        if (repeatStart is double start && repeatEnd != null) { Player.Position = TimeSpan.FromSeconds(start); Player.Play(); isPaused = false; }
        else if (LoopCheck.IsChecked == true) { Player.Position = TimeSpan.Zero; Player.Play(); isPaused = false; }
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
    public void PausePlayback()
    {
        if (!mediaReady || isPaused) return;
        Player.Pause(); isPaused = true; UpdatePlayButton();
    }

    private void UpdatePlayButton() { PlayPauseButton.Content = isPaused ? "▶  再生" : "Ⅱ  一時停止"; }
    private void Close_Click(object sender, RoutedEventArgs e) { if (isFullscreen) ToggleFullscreen(); StopPlayback(); BackRequested?.Invoke(this, EventArgs.Empty); }
    private void ToggleSidePanel_Click(object sender, RoutedEventArgs e)
    {
        SetSidePanel(SidePanel.Visibility == Visibility.Collapsed);
    }

    private void SetSidePanel(bool show)
    {
        SidePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SideColumn.Width = show ? new GridLength(245) : new GridLength(0);
        SideToggleButton.Content = show ? "右メニューを隠す" : "右メニューを表示";
    }
    private void PlaybackView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 秒数の入力中は、文字入力とカーソル移動を優先する。
        if (e.Key != Key.Escape && Keyboard.FocusedElement is TextBox) return;
        // 日本語入力がオンでも、実際に押されたキーで判定する。
        Key key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (key == Key.Left || key == Key.Right)
        {
            if (modifiers != ModifierKeys.None && modifiers != ModifierKeys.Shift) return;
            double amount = modifiers == ModifierKeys.Shift ? fineSeekSeconds : seekSeconds;
            SeekTo(Player.Position.TotalSeconds + (key == Key.Left ? -amount : amount));
            e.Handled = true;
            return;
        }
        if (modifiers != ModifierKeys.None) return;
        switch (key)
        {
            case Key.Space: if (!e.IsRepeat) PlayPause_Click(this, new RoutedEventArgs()); break;
            case Key.OemComma: StepFrame(-1); break;
            case Key.OemPeriod: StepFrame(1); break;
            case Key.A: SetRepeatStart_Click(this, new RoutedEventArgs()); break;
            case Key.B: SetRepeatEnd_Click(this, new RoutedEventArgs()); break;
            case Key.F: if (!e.IsRepeat) ToggleFullscreen(); break;
            case Key.Escape: if (isFullscreen) ToggleFullscreen(); else Close_Click(this, new RoutedEventArgs()); break;
            default: return;
        }
        e.Handled = true;
    }

    private void SeekTo(double seconds)
    {
        if (!mediaReady) return;
        Player.Position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, duration.TotalSeconds));
    }

    private void StepFrame(int direction)
    {
        if (!mediaReady) return;
        if (!isPaused) { Player.Pause(); isPaused = true; UpdatePlayButton(); }
        // コマの境目だと前後どちらが表示されるか不安定なので、コマの中央の時刻を指定する。
        double frame = Math.Floor(Player.Position.TotalSeconds * framesPerSecond + 0.001) + direction;
        double lastFrame = Math.Max(0, Math.Floor(duration.TotalSeconds * framesPerSecond) - 1);
        SeekTo((Math.Clamp(frame, 0, lastFrame) + 0.5) / framesPerSecond);
    }

    // コマ送りの幅を決めるため、動画のフレームレートをFFmpegで調べる。分からなければ60fpsとして扱う。
    private async Task DetectFrameRateAsync(VideoItem item)
    {
        framesPerSecond = 60;
        try
        {
            var psi = new ProcessStartInfo { FileName = FindFfmpeg(), UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (string arg in new[] { "-hide_banner", "-i", item.FilePath }) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process == null) return;
            string info = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Match match = Regex.Match(info, @"Video:.*?([\d.]+) fps");
            if (ReferenceEquals(video, item) && match.Success &&
                double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double rate) && rate > 0)
                framesPerSecond = rate;
        }
        catch { }
    }

    private void SetRepeatStart_Click(object sender, RoutedEventArgs e)
    {
        if (!mediaReady) return;
        repeatStart = Player.Position.TotalSeconds;
        if (repeatEnd <= repeatStart + 0.1) repeatEnd = null;
        UpdateRepeatText();
    }

    private void SetRepeatEnd_Click(object sender, RoutedEventArgs e)
    {
        if (!mediaReady) return;
        double end = Player.Position.TotalSeconds;
        double start = repeatStart ?? 0;
        if (end <= start + 0.1)
        {
            RepeatText.Text = "終点は、始点より後ろの位置で押してください。";
            return;
        }
        repeatStart = start;
        repeatEnd = end;
        UpdateRepeatText();
    }

    private void ClearRepeat_Click(object sender, RoutedEventArgs e) => ClearRepeat();

    private void ClearRepeat()
    {
        repeatStart = repeatEnd = null;
        UpdateRepeatText();
    }

    private void UpdateRepeatText()
    {
        static string Format(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"mm\:ss\.ff");
        ClearRepeatButton.IsEnabled = repeatStart != null;
        RepeatText.Text = repeatStart is not double start ? "始点と終点を決めると、その間を繰り返します。"
            : repeatEnd is double end ? $"{Format(start)} ～ {Format(end)} を繰り返し中"
            : $"始点 {Format(start)}　終点を決めてください。";
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void VideoFrame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2) { ToggleFullscreen(); e.Handled = true; }
    }

    private void ToggleFullscreen()
    {
        isFullscreen = !isFullscreen;
        if (isFullscreen)
        {
            sidePanelBeforeFullscreen = SidePanel.Visibility == Visibility.Visible;
            SetSidePanel(false);
            RecipePanel.Visibility = MemoPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            SetSidePanel(sidePanelBeforeFullscreen);
            DisplaySection_Changed(this, new RoutedEventArgs());
        }
        RootGrid.Margin = new Thickness(isFullscreen ? 0 : 16);
        VideoFrame.CornerRadius = new CornerRadius(isFullscreen ? 0 : 10);
        VideoFrame.BorderThickness = new Thickness(isFullscreen ? 0 : 1);
        FooterBar.Visibility = ClipButton.Visibility = isFullscreen ? Visibility.Collapsed : Visibility.Visible;
        FullscreenButton.Content = isFullscreen ? "全画面を終了" : "全画面";
        // 全画面中は操作バーを映像に重ね、マウスを動かしたときだけ表示する。
        Grid.SetRow(ControlBar, isFullscreen ? 0 : 1);
        ControlBar.VerticalAlignment = isFullscreen ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        ControlBar.Margin = isFullscreen ? new Thickness(24) : new Thickness(0, 12, 0, 0);
        ShowFullscreenControls();
        FullscreenChanged?.Invoke(isFullscreen);
        Focus();
    }

    private void PlaybackView_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        // レイアウトの変化でも発生するため、実際に動いたときだけ反応する。
        Point position = e.GetPosition(this);
        if (!isFullscreen || position == lastMousePosition) return;
        lastMousePosition = position;
        ShowFullscreenControls();
    }

    private void ShowFullscreenControls()
    {
        ControlBar.Visibility = Visibility.Visible;
        Cursor = null;
        hideControlsTimer.Stop();
        if (isFullscreen) hideControlsTimer.Start();
    }

    private void HideFullscreenControls()
    {
        if (!isFullscreen) { hideControlsTimer.Stop(); return; }
        if (ControlBar.IsMouseOver || PositionSlider.IsMouseCaptured) return;
        hideControlsTimer.Stop();
        ControlBar.Visibility = Visibility.Collapsed;
        Cursor = Cursors.None;
        Focus();
    }

    private void SpeedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpeedCombo.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double rate)) Player.SpeedRatio = rate;
    }
    private void UpdatePosition()
    {
        if (!mediaReady || PositionSlider.IsMouseCaptured) return;
        if (!isPaused && repeatStart is double start && repeatEnd is double end && Player.Position.TotalSeconds >= end)
            Player.Position = TimeSpan.FromSeconds(start);
        ShowPosition(Player.Position.TotalSeconds);
    }

    private void ShowPosition(double seconds)
    {
        sliderUpdating = true;
        PositionSlider.Value = seconds;
        PositionText.Text = TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.ff");
        sliderUpdating = false;
    }

    private void PositionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!mediaReady || sliderUpdating || !PositionSlider.IsMouseCaptured) return;
        ShowPosition(e.NewValue);
        // ドラッグ中に移動の指示が溜まらないよう間引く。離した位置へは必ず移動する。
        if ((DateTime.UtcNow - lastSeekTime).TotalMilliseconds < 80) return;
        lastSeekTime = DateTime.UtcNow;
        SeekTo(e.NewValue);
    }

    private void PositionSlider_LostMouseCapture(object sender, MouseEventArgs e) => SeekTo(PositionSlider.Value);
    private void OpenClipExport_Click(object sender, RoutedEventArgs e)
    {
        if (!mediaReady) return;
        if (ClipPanel.Visibility == Visibility.Visible)
        {
            ClipPanel.Visibility = Visibility.Collapsed;
            return;
        }

        double current = Math.Clamp(Player.Position.TotalSeconds, 0, duration.TotalSeconds);
        // 区間リピート中は、その区間をそのまま切り出しの初期値にする。
        double clipStart = repeatEnd != null ? repeatStart ?? 0 : current;
        double clipEnd = repeatEnd ?? Math.Min(duration.TotalSeconds, current + 5);
        ClipStartBox.Text = clipStart.ToString("0.###", CultureInfo.InvariantCulture);
        ClipEndBox.Text = clipEnd.ToString("0.###", CultureInfo.InvariantCulture);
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
        // 書き出し中に別の動画へ移っても、切り出し元の情報を使う。
        VideoItem source = video;
        string folder = GetClipDirectory(); Directory.CreateDirectory(folder);
        string baseName = Path.GetFileNameWithoutExtension(source.FilePath) + "_" + TimeSpan.FromSeconds(start).ToString(@"hhmmss") + "_" + TimeSpan.FromSeconds(end).ToString(@"hhmmss");
        string output = Path.Combine(folder, MakeUniqueName(baseName) + ".mp4");
        bool resume = !isPaused; Player.Pause(); StatusText.Text = "動画を書き出しています…"; IsEnabled = false;
        try
        {
            var psi = new ProcessStartInfo { FileName = FindFfmpeg(), UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-hide_banner", "-i", source.FilePath, "-ss", start.ToString(CultureInfo.InvariantCulture), "-t", (end-start).ToString(CultureInfo.InvariantCulture), "-c:v", "mpeg4", "-q:v", "3", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", "-y", output }) psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("FFmpegを起動できませんでした。");
            string err = await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync();
            if (p.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0) throw new InvalidOperationException(err);
            var created = new VideoItem { FilePath = output, CategoryId = source.CategoryId, IsManagedRecording = true };
            VideoCreated?.Invoke(this, created); StatusText.Text = "切り出した動画を通常の動画として登録しました。";
            MessageBox.Show("切り出した動画をライブラリに登録しました。メモはこの新しい動画に個別に設定できます。", "完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { StatusText.Text = "書き出しに失敗しました。"; MessageBox.Show(ex.Message, "切り出しエラー", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { IsEnabled = true; if (resume && ReferenceEquals(video, source) && Visibility == Visibility.Visible) { Player.Play(); isPaused = false; } UpdatePlayButton(); }
    }
    private void DisplaySection_Changed(object sender, RoutedEventArgs e)
    {
        if (isFullscreen) return;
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
