
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace FightClip
{
    public partial class CountdownWindow : Window
    {
        private readonly DispatcherTimer timer;
        private int remainingSeconds;

        // Windows API
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(
            ref RECT rect,
            uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(
            IntPtr hMonitor,
            ref MONITORINFO monitorInfo);

        private const uint MONITOR_DEFAULTTONEAREST = 2;

        // Windowsの座標情報
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        public CountdownWindow(int seconds, Rect selectedBounds)
        {
            InitializeComponent();

            remainingSeconds = seconds;

            // 選択範囲があるモニターを取得
            RECT selectedRect = new RECT
            {
                Left = (int)selectedBounds.Left,
                Top = (int)selectedBounds.Top,
                Right = (int)selectedBounds.Right,
                Bottom = (int)selectedBounds.Bottom
            };

            IntPtr monitor = MonitorFromRect(
                ref selectedRect,
                MONITOR_DEFAULTTONEAREST);

            MONITORINFO monitorInfo = new MONITORINFO
            {
                cbSize = Marshal.SizeOf<MONITORINFO>()
            };

            if (GetMonitorInfo(monitor, ref monitorInfo))
            {
                // 対象モニターの範囲に表示
                Left = monitorInfo.rcMonitor.Left;
                Top = monitorInfo.rcMonitor.Top;

                Width =
                    monitorInfo.rcMonitor.Right -
                    monitorInfo.rcMonitor.Left;

                Height =
                    monitorInfo.rcMonitor.Bottom -
                    monitorInfo.rcMonitor.Top;
            }
            else
            {
                // 取得できなかった場合の予備処理
                Left = SystemParameters.VirtualScreenLeft;
                Top = SystemParameters.VirtualScreenTop;
                Width = SystemParameters.PrimaryScreenWidth;
                Height = SystemParameters.PrimaryScreenHeight;
            }

            CountdownText.Text = remainingSeconds.ToString();

            timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };

            timer.Tick += Timer_Tick;

            Loaded += (s, e) => timer.Start();
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            remainingSeconds--;

            if (remainingSeconds <= 0)
            {
                timer.Stop();
                Close();
                return;
            }

            CountdownText.Text = remainingSeconds.ToString();
        }

        protected override void OnClosed(EventArgs e)
        {
            timer.Stop();
            base.OnClosed(e);
        }
    }
}
