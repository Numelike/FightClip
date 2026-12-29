using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FightClip;

public partial class CategoryManagerWindow : Window
{
    private readonly ObservableCollection<CategoryItem> categories;
    private readonly Action save;
    private readonly string settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FightClip", "category-manager-settings.json");
    private bool confirmDelete = true;
    private CategoryItem? selected;
    private Point dragStart;
    private CategoryItem? dragItem;

    public CategoryManagerWindow(ObservableCollection<CategoryItem> categories, Action save)
    {
        InitializeComponent();
        this.categories = categories;
        this.save = save;
        ManagerTree.ItemsSource = categories;
        try
        {
            if (File.Exists(settingsPath))
            {
                var settings = JsonSerializer.Deserialize<CategoryManagerSettings>(File.ReadAllText(settingsPath));
                confirmDelete = settings?.ConfirmDelete ?? true;
            }
        }
        catch
        {
            confirmDelete = true;
        }
        ConfirmDeleteCheckBox.IsChecked = confirmDelete;
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        => selected = e.NewValue as CategoryItem;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete) return;
        // テキスト入力中など、TreeView以外にフォーカスがある場合は誤削除しない。
        if (!IsKeyboardFocusWithin || Keyboard.FocusedElement is TextBox) return;
        DeleteSelectedCategory();
        e.Handled = true;
    }

    private void AddRoot_Click(object sender, RoutedEventArgs e)
    {
        string? name = AskName("親カテゴリー名");
        if (name == null) return;
        categories.Add(new CategoryItem { Name = name });
        save();
    }

    private void AddChild_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null) { MessageBox.Show("親カテゴリーを選択してください。"); return; }
        string? name = AskName("子カテゴリー名");
        if (name == null) return;
        selected.Children.Add(new CategoryItem { Name = name });
        save();
        ManagerTree.Items.Refresh();
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null) { MessageBox.Show("カテゴリーを選択してください。"); return; }
        string? name = AskName("新しいカテゴリー名", selected.Name);
        if (name == null) return;
        selected.Name = name;
        save();
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelectedCategory();

    private void DeleteSelectedCategory()
    {
        if (selected == null) { MessageBox.Show("カテゴリーを選択してください。"); return; }

        if (confirmDelete)
        {
            string message = selected.Children.Count > 0
                ? $"「{selected.Name}」と、その子カテゴリーをすべて削除します。\nよろしいですか？"
                : $"「{selected.Name}」を削除しますか？";
            if (MessageBox.Show(message, "削除確認",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        }

        var collection = FindCollection(categories, selected);
        collection?.Remove(selected);
        selected = null;
        save();
    }

    private void ConfirmDelete_Changed(object sender, RoutedEventArgs e)
    {
        if (ConfirmDeleteCheckBox == null) return;
        confirmDelete = ConfirmDeleteCheckBox.IsChecked == true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            File.WriteAllText(settingsPath, JsonSerializer.Serialize(
                new CategoryManagerSettings { ConfirmDelete = confirmDelete }));
        }
        catch
        {
            // 設定保存に失敗しても、現在の画面での切り替えは有効にする。
        }
    }

    private sealed class CategoryManagerSettings
    {
        public bool ConfirmDelete { get; set; } = true;
    }

    private static string? AskName(string title, string initial = "")
    {
        var dialog = new Window { Title = title, Width = 360, Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = (Brush)Application.Current.FindResource("Theme_202020"),
            Foreground = (Brush)Application.Current.FindResource("Theme_F0F2F6"), Owner = Application.Current.Windows
                .OfType<Window>().FirstOrDefault(w => w.IsActive) };
        var panel = new StackPanel { Margin = new Thickness(16) };
        var input = new TextBox { Text = initial, Margin = new Thickness(0, 0, 0, 12), Height = 32 };
        var ok = new Button { Content = "決定", Width = 80, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        ok.Click += (_, _) => dialog.DialogResult = true;
        panel.Children.Add(input); panel.Children.Add(ok); dialog.Content = panel;
        input.Focus();
        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(input.Text) ? input.Text.Trim() : null;
    }

    private void Tree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(ManagerTree);
        DependencyObject? d = e.OriginalSource as DependencyObject;
        while (d != null && d is not TreeViewItem) d = VisualTreeHelper.GetParent(d);
        dragItem = (d as TreeViewItem)?.DataContext as CategoryItem;
    }

    private void Tree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || dragItem == null) return;
        Point p = e.GetPosition(ManagerTree);
        if (Math.Abs(p.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        DragDrop.DoDragDrop(ManagerTree, dragItem, DragDropEffects.Move);
        dragItem = null;
    }

    private void Tree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(CategoryItem)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Tree_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(CategoryItem)) is not CategoryItem dragged) return;
        DependencyObject? d = e.OriginalSource as DependencyObject;
        while (d != null && d is not TreeViewItem) d = VisualTreeHelper.GetParent(d);
        if (d is not TreeViewItem targetNode || targetNode.DataContext is not CategoryItem target ||
            ReferenceEquals(dragged, target)) return;
        var from = FindCollection(categories, dragged);
        var to = FindCollection(categories, target);
        if (from == null || !ReferenceEquals(from, to)) return;
        int oldIndex = from.IndexOf(dragged), targetIndex = from.IndexOf(target);
        bool after = e.GetPosition(targetNode).Y >= targetNode.ActualHeight / 2;
        int newIndex = targetIndex + (after ? 1 : 0);
        from.RemoveAt(oldIndex);
        if (oldIndex < newIndex) newIndex--;
        from.Insert(Math.Clamp(newIndex, 0, from.Count), dragged);
        save();
        ManagerTree.Items.Refresh();
        e.Handled = true;
    }

    private static ObservableCollection<CategoryItem>? FindCollection(
        ObservableCollection<CategoryItem> items, CategoryItem target)
    {
        if (items.Contains(target)) return items;
        foreach (var item in items)
        {
            var found = FindCollection(item.Children, target);
            if (found != null) return found;
        }
        return null;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
