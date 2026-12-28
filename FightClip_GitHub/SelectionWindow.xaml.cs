using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace FightClip
{
    public partial class SelectionWindow : Window
    {
        private const double ClickMovementThreshold = 5.0;
        private const int SmXVirtualScreen = 76;
        private const int SmYVirtualScreen = 77;
        private const int SmCxVirtualScreen = 78;
        private const int SmCyVirtualScreen = 79;

        private Point startPoint;
        private bool isDragging = false;
        private readonly Point instructionTargetScreenPoint;

        public Rect SelectedBounds { get; private set; }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint point);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public uint Flags;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        public SelectionWindow(Point instructionTargetScreenPoint)
        {
            InitializeComponent();
            this.instructionTargetScreenPoint = instructionTargetScreenPoint;

            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;

            Loaded += (s, e) =>
            {
                PositionInstructionOnTargetMonitor();
                Keyboard.Focus(this);
            };
        }

        private void PositionInstructionOnTargetMonitor()
        {
            // FightClipの中心点を含むモニターを求め、そのモニター上部中央に説明を置く。
            const uint MONITOR_DEFAULTTONEAREST = 2;
            IntPtr monitor = MonitorFromPoint(new NativePoint
            {
                X = (int)Math.Round(instructionTargetScreenPoint.X),
                Y = (int)Math.Round(instructionTargetScreenPoint.Y)
            }, MONITOR_DEFAULTTONEAREST);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;

            Point topLeft = PointFromScreen(new Point(info.Monitor.Left, info.Monitor.Top));
            Point bottomRight = PointFromScreen(new Point(info.Monitor.Right, info.Monitor.Bottom));
            double monitorWidth = bottomRight.X - topLeft.X;
            double x = topLeft.X + (monitorWidth - InstructionPanel.ActualWidth) / 2;
            Canvas.SetLeft(InstructionPanel, Math.Max(topLeft.X + 12, x));
            Canvas.SetTop(InstructionPanel, topLeft.Y + 24);
        }

        private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            startPoint = e.GetPosition(SelectionCanvas);
            isDragging = true;

            SelectionRectangle.Visibility = Visibility.Visible;
            Canvas.SetLeft(SelectionRectangle, startPoint.X);
            Canvas.SetTop(SelectionRectangle, startPoint.Y);
            SelectionRectangle.Width = 0;
            SelectionRectangle.Height = 0;

            SelectionCanvas.CaptureMouse();
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!isDragging)
                return;

            Point current = e.GetPosition(SelectionCanvas);
            double left = Math.Min(startPoint.X, current.X);
            double top = Math.Min(startPoint.Y, current.Y);
            double width = Math.Abs(current.X - startPoint.X);
            double height = Math.Abs(current.Y - startPoint.Y);

            Canvas.SetLeft(SelectionRectangle, left);
            Canvas.SetTop(SelectionRectangle, top);
            SelectionRectangle.Width = width;
            SelectionRectangle.Height = height;
        }

        private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!isDragging)
                return;

            isDragging = false;
            SelectionCanvas.ReleaseMouseCapture();

            Point endPoint = e.GetPosition(SelectionCanvas);
            double left = Math.Min(startPoint.X, endPoint.X);
            double top = Math.Min(startPoint.Y, endPoint.Y);
            double width = Math.Abs(endPoint.X - startPoint.X);
            double height = Math.Abs(endPoint.Y - startPoint.Y);

            // ほぼ動かさずにクリックした場合は、背後のウィンドウを自動選択する。
            if (width < ClickMovementThreshold && height < ClickMovementThreshold)
            {
                SelectWindowAtCursor();
                return;
            }

            if (width < 50 || height < 50)
            {
                MessageBox.Show(this, "もう少し大きな範囲を選択してください。",
                    "録画範囲が小さすぎます", MessageBoxButton.OK, MessageBoxImage.Warning);
                FinishSelection(false);
                return;
            }

            Point topLeft = SelectionCanvas.PointToScreen(new Point(left, top));
            Point bottomRight = SelectionCanvas.PointToScreen(new Point(left + width, top + height));
            SelectedBounds = new Rect(topLeft, bottomRight);

            FinishSelection(true);
        }

        private void SelectWindowAtCursor()
        {
            try
            {
                if (!GetCursorPos(out NativePoint cursorPoint))
                {
                    ShowSelectionError();
                    return;
                }

                IntPtr selectionWindowHandle = new WindowInteropHelper(this).Handle;
                IntPtr targetWindow = IntPtr.Zero;

                // 選択画面を隠さず、自分自身を除外して背後のウィンドウを探す。
                EnumWindowsProc callback = (hwnd, lParam) =>
                {
                    if (hwnd == selectionWindowHandle || !IsWindowVisible(hwnd))
                        return true;

                    if (!GetWindowRect(hwnd, out NativeRect rect))
                        return true;

                    bool containsPoint = cursorPoint.X >= rect.Left && cursorPoint.X < rect.Right
                        && cursorPoint.Y >= rect.Top && cursorPoint.Y < rect.Bottom;

                    if (!containsPoint)
                        return true;

                    targetWindow = hwnd;
                    return false;
                };

                EnumWindows(callback, IntPtr.Zero);

                if (targetWindow == IntPtr.Zero)
                {
                    SelectEntireVirtualDesktop();
                    return;
                }

                string className = GetWindowClassName(targetWindow);
                if (className == "Progman" || className == "WorkerW")
                {
                    SelectEntireVirtualDesktop();
                    return;
                }

                SelectClientArea(targetWindow);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "クリックしたウィンドウの範囲を取得できませんでした。\n\n" + ex.Message,
                    "範囲の自動選択エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
                FinishSelection(false);
            }
        }

        private void SelectClientArea(IntPtr hwnd)
        {
            if (!GetClientRect(hwnd, out NativeRect clientRect))
            {
                ShowSelectionError();
                return;
            }

            NativePoint topLeft = new() { X = clientRect.Left, Y = clientRect.Top };
            NativePoint bottomRight = new() { X = clientRect.Right, Y = clientRect.Bottom };

            if (!ClientToScreen(hwnd, ref topLeft) || !ClientToScreen(hwnd, ref bottomRight))
            {
                ShowSelectionError();
                return;
            }

            int width = bottomRight.X - topLeft.X;
            int height = bottomRight.Y - topLeft.Y;
            if (width < 50 || height < 50)
            {
                ShowSelectionError();
                return;
            }

            SelectedBounds = new Rect(topLeft.X, topLeft.Y, width, height);
            FinishSelection(true);
        }

        private void SelectEntireVirtualDesktop()
        {
            int x = GetSystemMetrics(SmXVirtualScreen);
            int y = GetSystemMetrics(SmYVirtualScreen);
            int width = GetSystemMetrics(SmCxVirtualScreen);
            int height = GetSystemMetrics(SmCyVirtualScreen);

            if (width < 50 || height < 50)
            {
                ShowSelectionError();
                return;
            }

            SelectedBounds = new Rect(x, y, width, height);
            FinishSelection(true);
        }

        private static string GetWindowClassName(IntPtr hwnd)
        {
            StringBuilder className = new(256);
            GetClassName(hwnd, className, className.Capacity);
            return className.ToString();
        }

        private void ShowSelectionError()
        {
            MessageBox.Show(this,
                "クリックした場所の録画範囲を取得できませんでした。\n" +
                "別の場所をクリックするか、ドラッグで範囲を指定してください。",
                "範囲を取得できません", MessageBoxButton.OK, MessageBoxImage.Warning);
            FinishSelection(false);
        }

        private void FinishSelection(bool result)
        {
            // Hide/Showせず、ShowDialogで表示中の状態のままDialogResultを設定する。
            DialogResult = result;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape)
                FinishSelection(false);
        }
    }
}
