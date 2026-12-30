using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace FightClip;

/// <summary>
/// カテゴリーの一覧を、ドラッグで同じ階層の中だけ並べ替える。
/// 動かしている間は、入る場所に線を引き、マウスのそばに行き先を文字で出す。
/// </summary>
public sealed class CategoryReorder
{
    private readonly TreeView tree;
    private readonly ObservableCollection<CategoryItem> roots;
    private readonly Action save;

    private Point pressPoint;
    private CategoryItem? pressed;
    private CategoryItem? dragged;
    private ObservableCollection<CategoryItem>? siblings;
    private Marker? marker;
    private int newIndex = -1;

    public CategoryReorder(TreeView tree, ObservableCollection<CategoryItem> roots, Action save)
    {
        this.tree = tree;
        this.roots = roots;
        this.save = save;
        tree.AllowDrop = true;
        tree.PreviewMouseLeftButtonDown += Tree_MouseDown;
        tree.PreviewMouseMove += Tree_MouseMove;
        tree.DragOver += Tree_DragOver;
        tree.DragLeave += (_, _) => marker?.Hide();
        tree.Drop += Tree_Drop;
    }

    private void Tree_MouseDown(object sender, MouseButtonEventArgs e)
    {
        pressed = null;
        pressPoint = e.GetPosition(tree);
        for (var source = e.OriginalSource as DependencyObject; source != null && source != tree; source = VisualTreeHelper.GetParent(source))
        {
            // 開閉の矢印とスクロールバーからは始めない。
            if (source is ToggleButton or ScrollBar) return;
            if (source is TreeViewItem item) { pressed = item.DataContext as CategoryItem; return; }
        }
    }

    private void Tree_MouseMove(object sender, MouseEventArgs e)
    {
        if (pressed == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { pressed = null; return; }
        Point point = e.GetPosition(tree);
        if (Math.Abs(point.X - pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        CategoryItem item = pressed;
        pressed = null;
        if (!Begin(item)) return;
        try { DragDrop.DoDragDrop(tree, item, DragDropEffects.Move); }
        finally { End(); }
    }

    private bool Begin(CategoryItem item)
    {
        siblings = FindCollection(roots, item);
        if (siblings == null) return false;
        dragged = item;
        // 動かしている本人は薄くして、元の場所が分かるようにする。
        if (FindContainer(tree, item) is TreeViewItem container) container.Opacity = 0.4;
        if (AdornerLayer.GetAdornerLayer(tree) is AdornerLayer layer)
            layer.Add(marker = new Marker(tree));
        return true;
    }

    private void End()
    {
        if (dragged != null && FindContainer(tree, dragged) is TreeViewItem container)
            container.ClearValue(UIElement.OpacityProperty);
        if (marker != null) AdornerLayer.GetAdornerLayer(tree)?.Remove(marker);
        marker = null;
        dragged = null;
        siblings = null;
        newIndex = -1;
    }

    private void Tree_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        Point point = e.GetPosition(tree);
        if (dragged != null) ScrollNearEdge(point.Y);
        e.Effects = Update(point) ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void Tree_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Update(e.GetPosition(tree))) Commit();
    }

    /// <summary>マウスの位置から入る場所を決めて、線と文字を出す。入れられない場所では false。</summary>
    private bool Update(Point point)
    {
        newIndex = -1;
        if (dragged == null || siblings == null) return false;

        CategoryItem? target = null;
        TreeViewItem? row = null;
        bool overItem = false;
        // 子の上にいるときは、その親のうち、同じ階層にいるものを目印にする。
        for (var source = tree.InputHitTest(point) as DependencyObject; source != null && source != tree; source = VisualTreeHelper.GetParent(source))
        {
            if (source is not TreeViewItem { DataContext: CategoryItem category } item) continue;
            overItem = true;
            if (!siblings.Contains(category)) continue;
            target = category;
            row = item;
            break;
        }

        bool after;
        if (target != null)
            after = tree.TranslatePoint(point, row!).Y >= row!.ActualHeight / 2;
        else if (!overItem && ReferenceEquals(siblings, roots) &&
            FindContainer(tree, roots[^1]) is TreeViewItem lastRow &&
            point.Y >= lastRow.TranslatePoint(new Point(0, lastRow.ActualHeight), tree).Y)
        {
            // いちばん下の空いている所は、最後に入れる。
            target = roots[^1];
            row = lastRow;
            after = true;
        }
        else
        {
            marker?.Show(null, 0, point, "ここには入りません（同じ階層の中だけで並べ替えできます）", false);
            return false;
        }

        int oldIndex = siblings.IndexOf(dragged);
        int index = siblings.IndexOf(target) + (after ? 1 : 0);
        if (oldIndex < index) index--;
        if (index == oldIndex)
        {
            marker?.Show(null, 0, point, "今と同じ場所", false);
            newIndex = oldIndex;
            return true;
        }

        newIndex = index;
        Point edge = row!.TranslatePoint(new Point(0, after ? row.ActualHeight : 0), tree);
        string text = index == 0 ? "いちばん上へ"
            : index == siblings.Count - 1 ? "いちばん下へ"
            : $"「{Neighbor(index - 1, oldIndex)}」と「{Neighbor(index, oldIndex)}」の間へ";
        marker?.Show(edge.Y, edge.X, point, text, true);
        return true;
    }

    // 動かすものを抜いた並びでの名前
    private string Neighbor(int index, int oldIndex)
    {
        string name = siblings![index >= oldIndex ? index + 1 : index].Name;
        return name.Length > 14 ? name[..14] + "…" : name;
    }

    private void Commit()
    {
        if (dragged == null || siblings == null || newIndex < 0) return;
        int oldIndex = siblings.IndexOf(dragged);
        if (oldIndex < 0 || oldIndex == newIndex) return;
        // 抜いて入れ直すと、選択や開閉の状態が消えるので Move を使う。
        siblings.Move(oldIndex, newIndex);
        save();
    }

    private void ScrollNearEdge(double y)
    {
        const double edge = 24;
        if (Find<ScrollViewer>(tree) is not ScrollViewer viewer) return;
        if (y < edge) viewer.LineUp();
        else if (y > tree.ActualHeight - edge) viewer.LineDown();
    }

    private static ObservableCollection<CategoryItem>? FindCollection(ObservableCollection<CategoryItem> items, CategoryItem target)
    {
        if (items.Contains(target)) return items;
        foreach (CategoryItem item in items)
            if (FindCollection(item.Children, target) is { } found) return found;
        return null;
    }

    private static TreeViewItem? FindContainer(ItemsControl parent, CategoryItem target)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(target) is TreeViewItem direct) return direct;
        foreach (object item in parent.Items)
            if (parent.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem child &&
                FindContainer(child, target) is TreeViewItem found) return found;
        return null;
    }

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

    /// <summary>入る場所の線と、行き先の文字。</summary>
    private sealed class Marker : Adorner
    {
        private double? lineY;
        private double lineX;
        private Point mouse;
        private string text = "";
        private bool allowed;

        public Marker(UIElement tree) : base(tree) => IsHitTestVisible = false;

        public void Show(double? y, double x, Point point, string message, bool canDrop)
        {
            lineY = y;
            lineX = x;
            mouse = point;
            text = message;
            allowed = canDrop;
            InvalidateVisual();
        }

        public void Hide() => Show(null, 0, mouse, "", false);

        protected override void OnRender(DrawingContext dc)
        {
            if (text.Length == 0) return;
            double width = AdornedElement.RenderSize.Width, height = AdornedElement.RenderSize.Height;
            var accent = (Brush)FindResource("Theme_70A5FF");
            if (lineY is double y)
            {
                y = Math.Clamp(y, 5, Math.Max(5, height - 5));
                double x = Math.Max(5, lineX + 5);
                dc.DrawLine(new Pen(accent, 3), new Point(x, y), new Point(width - 4, y));
                dc.DrawEllipse((Brush)FindResource("Theme_171B22"), new Pen(accent, 2.5), new Point(x, y), 4.5, 4.5);
            }

            var label = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(40, width - 24)
            };
            var box = new Size(label.Width + 20, label.Height + 10);
            double left = Math.Clamp(mouse.X + 16, 0, Math.Max(0, width - box.Width));
            double top = mouse.Y + 20;
            if (top + box.Height > height) top = Math.Max(0, mouse.Y - box.Height - 12);
            dc.DrawRoundedRectangle((Brush)FindResource(allowed ? "Theme_356FB8" : "Theme_454E5C"), null, new Rect(new Point(left, top), box), 6, 6);
            dc.DrawText(label, new Point(left + 10, top + 5));
        }
    }
}
