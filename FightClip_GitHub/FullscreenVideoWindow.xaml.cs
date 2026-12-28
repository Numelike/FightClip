using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
namespace FightClip;
public partial class FullscreenVideoWindow : Window
{
    private readonly TimeSpan startPosition; private readonly double rate; private readonly bool shouldPlay; private readonly DispatcherTimer timer;
    public TimeSpan LastPosition { get; private set; }
    public FullscreenVideoWindow(string path, TimeSpan position, double speed, bool resumePlayback = true)
    {
        InitializeComponent(); startPosition = position; rate = speed; shouldPlay = resumePlayback; LastPosition = position;
        Player.Source = new Uri(path, UriKind.Absolute); timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; timer.Tick += (_, _) => LastPosition = Player.Position;
    }
    private void Player_MediaOpened(object sender, RoutedEventArgs e) { Player.Position = startPosition; Player.SpeedRatio = rate; if (shouldPlay) Player.Play(); else Player.Pause(); timer.Start(); }
    private void Window_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); }
    private void Window_Closed(object? sender, EventArgs e) { if (Player.Source != null) LastPosition = Player.Position; timer.Stop(); Player.Stop(); Player.Close(); }
}
