using System.Globalization;
using System.Windows;
namespace FightClip;
public partial class ClipExportWindow : Window
{
    private readonly Func<double> getCurrentPosition;
    private readonly double videoDuration;
    public double StartSeconds { get; private set; }
    public double EndSeconds { get; private set; }
    public event Action<double, double>? ExportRequested;
    public ClipExportWindow(double current, double duration, Func<double>? currentPositionProvider = null)
    {
        InitializeComponent();
        getCurrentPosition = currentPositionProvider ?? (() => current);
        double currentPosition = Math.Clamp(current, 0, duration);
        Topmost = true;
        videoDuration = duration;
        StartBox.Text = currentPosition.ToString("0.###", CultureInfo.InvariantCulture);
        EndBox.Text = Math.Min(duration, currentPosition + 5).ToString("0.###", CultureInfo.InvariantCulture);
        CurrentPositionLabel.Text = $"現在の再生位置：{TimeSpan.FromSeconds(currentPosition).ToString(@"hh\:mm\:ss\.fff")}";
        DurationLabel.Text = $"動画全体の長さ：{TimeSpan.FromSeconds(duration).ToString(@"hh\:mm\:ss")}";
    }
    private void SetStartNow_Click(object sender, RoutedEventArgs e)
    {
        double now = Math.Clamp(getCurrentPosition(), 0, videoDuration);
        StartBox.Text = now.ToString("0.###", CultureInfo.InvariantCulture);
        CurrentPositionLabel.Text = $"現在の再生位置：{TimeSpan.FromSeconds(now).ToString(@"hh\:mm\:ss\.fff")}";
    }
    private void SetEndNow_Click(object sender, RoutedEventArgs e)
    {
        double now = Math.Clamp(getCurrentPosition(), 0, videoDuration);
        EndBox.Text = now.ToString("0.###", CultureInfo.InvariantCulture);
        CurrentPositionLabel.Text = $"現在の再生位置：{TimeSpan.FromSeconds(now).ToString(@"hh\:mm\:ss\.fff")}";
    }
    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(StartBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var start) ||
            !double.TryParse(EndBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var end) ||
            start < 0 || end <= start || end > videoDuration)
        { MessageBox.Show($"開始・終了位置を正しく入力してください。終了位置は動画の長さ（{videoDuration:0.###}秒）以内にしてください。", "入力エラー", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        StartSeconds = start; EndSeconds = end;
        ExportRequested?.Invoke(start, end);
        Close();
    }
}
