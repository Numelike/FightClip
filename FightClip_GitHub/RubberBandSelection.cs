using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FightClip;

/// <summary>
/// 押したままドラッグして、枠に触れた項目をまとめて選ぶ。
/// サムネイル表示（折り返し）は枠と重なったもの、縦一覧は通った行を選ぶ。
/// 縦一覧は画面外の行が作られていないので、位置ではなく行の番号で範囲を覚える。
/// </summary>
public sealed class RubberBandSelection
{
    private readonly ListBox list;
    private readonly FrameworkElement area;
    private readonly Canvas overlay;
    private readonly Border band;
    private readonly DispatcherTimer scrollTimer;

    private bool pressed;
    private bool pressedOnItem;
    private bool dragging;
    private Point start;
    private Point current;
    private Point panelStart;
    private int startIndex;
    private HashSet<object> before = new();

    public RubberBandSelection(ListBox list, FrameworkElement area, Canvas overlay)
    {
        this.list = list;
        this.area = area;
        this.overlay = overlay;
        band = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Visibility = Visibility.Collapsed
        };
        band.SetResourceReference(Border.BorderBrushProperty, "Theme_70A5FF");
        band.Background = new SolidColorBrush(Color.FromArgb(0x38, 0x70, 0xA5, 0xFF));
        overlay.Children.Add(band);

        scrollTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        scrollTimer.Tick += (_, _) => AutoScroll();

        area.PreviewMouseLeftButtonDown += Area_MouseDown;
        area.PreviewMouseMove += Area_MouseMove;
        area.PreviewMouseLeftButtonUp += Area_MouseUp;
        area.PreviewKeyDown += Area_KeyDown;
        overlay.MouseMove += (_, e) => { if (dragging) MoveTo(e.GetPosition(overlay)); };
        overlay.MouseLeftButtonUp += (_, e) => { Finish(); e.Handled = true; };
        overlay.LostMouseCapture += (_, _) => Finish();
    }

    private void Area_MouseDown(object sender, MouseButtonEventArgs e)
    {
        pressed = false;
        if (e.ClickCount > 1) return;

        pressedOnItem = false;
        for (var source = e.OriginalSource as DependencyObject; source != null && source != area; source = ParentOf(source))
        {
            // お気に入りのボタンやスクロールバーの操作は邪魔しない。
            if (source is ButtonBase or ScrollBar) return;
            if (source is ListBoxItem) pressedOnItem = true;
        }
        Press(e.GetPosition(overlay));
        if (!pressedOnItem) list.Focus();
    }

    private void Area_MouseMove(object sender, MouseEventArgs e)
    {
        if (!pressed || dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed) { pressed = false; return; }
        Point point = e.GetPosition(overlay);
        if (Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        dragging = true;
        // 一覧が自分で行う「押したまま動かすと選択が移る」動作を止める。
        if (!Mouse.Capture(overlay)) { dragging = pressed = false; return; }
        scrollTimer.Start();
        MoveTo(point);
        e.Handled = true;
    }

    private void Area_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // 何もない所を押しただけなら、選択を外す。
        if (pressed && !dragging && !pressedOnItem && before.Count == 0) list.UnselectAll();
        pressed = false;
    }

    private void Area_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (dragging) Finish();
        list.UnselectAll();
        e.Handled = true;
    }

    private void Press(Point point)
    {
        if (ItemsPanel() is not Panel panel) return;
        pressed = true;
        start = current = point;
        panelStart = overlay.TranslatePoint(point, panel);
        startIndex = panel is VirtualizingStackPanel ? IndexAt(panel, point.Y) : -1;
        // CtrlかShiftを押していれば、今の選択に足す。
        before = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0
            ? list.SelectedItems.Cast<object>().ToHashSet() : new();
    }

    private void MoveTo(Point point)
    {
        if (ItemsPanel() is not Panel panel) return;
        current = point;
        // 画面の外まで動かしても、見えている範囲の端までとして扱う。
        var end = new Point(Math.Clamp(point.X, 0, overlay.ActualWidth), Math.Clamp(point.Y, 0, overlay.ActualHeight));
        var wanted = new HashSet<object>(before);
        Point from;

        if (panel is VirtualizingStackPanel)
        {
            int endIndex = IndexAt(panel, end.Y);
            int last = Math.Min(Math.Max(startIndex, endIndex), list.Items.Count - 1);
            for (int i = Math.Max(0, Math.Min(startIndex, endIndex)); i <= last; i++)
                wanted.Add(list.Items[i]);
            from = new Point(start.X, RowStart(panel));
        }
        else
        {
            var area = new Rect(panelStart, overlay.TranslatePoint(end, panel));
            foreach (UIElement child in panel.Children)
            {
                Vector offset = VisualTreeHelper.GetOffset(child);
                if (area.IntersectsWith(new Rect(offset.X, offset.Y, child.RenderSize.Width, child.RenderSize.Height)) &&
                    list.ItemContainerGenerator.ItemFromContainer(child) is object item && item != DependencyProperty.UnsetValue)
                    wanted.Add(item);
            }
            from = panel.TranslatePoint(panelStart, overlay);
        }

        foreach (object item in list.SelectedItems.Cast<object>().Where(i => !wanted.Contains(i)).ToList())
            list.SelectedItems.Remove(item);
        wanted.ExceptWith(list.SelectedItems.Cast<object>().ToList());
        foreach (object item in wanted)
            list.SelectedItems.Add(item);

        var shape = new Rect(from, end);
        Canvas.SetLeft(band, shape.X);
        Canvas.SetTop(band, shape.Y);
        band.Width = shape.Width;
        band.Height = shape.Height;
        band.Visibility = Visibility.Visible;
    }

    private void Finish()
    {
        pressed = false;
        if (!dragging) return;
        dragging = false;
        scrollTimer.Stop();
        band.Visibility = Visibility.Collapsed;
        overlay.ReleaseMouseCapture();
    }

    private void AutoScroll()
    {
        double over = current.Y < 0 ? current.Y : current.Y > overlay.ActualHeight ? current.Y - overlay.ActualHeight : 0;
        if (over == 0 || Find<ScrollViewer>(list) is not ScrollViewer viewer) return;
        // 縦一覧は行の単位、サムネイル表示は点の単位で動く。
        double step = ItemsPanel() is VirtualizingStackPanel ? 1 : Math.Clamp(Math.Abs(over) / 2, 8, 60);
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + Math.Sign(over) * step);
        list.UpdateLayout();
        MoveTo(current);
    }

    // 押し始めた行が画面の外へ流れたら、枠をその方向の端まで伸ばす。
    private double RowStart(Panel panel)
    {
        var rows = Rows(panel).ToList();
        if (rows.Count == 0) return start.Y;
        if (startIndex < rows[0].Index) return 0;
        foreach (var row in rows)
            if (row.Index == startIndex)
                return Math.Clamp(row.Top + Math.Min(startOffset, row.Height), 0, overlay.ActualHeight);
        return startIndex >= list.Items.Count ? Math.Min(start.Y, overlay.ActualHeight) : overlay.ActualHeight;
    }

    private double startOffset;

    private int IndexAt(Panel panel, double y)
    {
        int index = list.Items.Count;
        foreach (var row in Rows(panel))
        {
            if (y >= row.Top + row.Height) continue;
            index = row.Index;
            if (!dragging) startOffset = Math.Max(0, y - row.Top);
            break;
        }
        return index;
    }

    private IEnumerable<(int Index, double Top, double Height)> Rows(Panel panel)
        => panel.Children.Cast<UIElement>()
            .Select(child => (Index: list.ItemContainerGenerator.IndexFromContainer(child),
                Top: child.TranslatePoint(new Point(), overlay).Y, Height: child.RenderSize.Height))
            .Where(row => row.Index >= 0 && row.Top + row.Height > 0)
            .OrderBy(row => row.Index);

    private Panel? ItemsPanel() => Find<ItemsPresenter>(list) is ItemsPresenter presenter &&
        VisualTreeHelper.GetChildrenCount(presenter) > 0 ? VisualTreeHelper.GetChild(presenter, 0) as Panel : null;

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (Find<T>(child) is T found) return found;
        }
        return null;
    }

    // 文字の一部（Run）は見た目の部品ではないので、親のたどり方が違う。
    private static DependencyObject? ParentOf(DependencyObject source)
        => source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
}
