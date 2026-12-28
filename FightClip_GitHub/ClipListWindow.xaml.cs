using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace FightClip;

public partial class ClipListWindow : Window
{
    private readonly ObservableCollection<ClipListEntry> entries = new();

    public ClipListWindow(VideoItem video)
    {
        InitializeComponent();
        HeaderText.Text = video.DisplayName + " のクリップ";
        foreach (var clip in ClipLibrary.ForVideo(video.Id).OrderByDescending(x => x.CreatedAt))
            entries.Add(new ClipListEntry(clip));
        ClipList.ItemsSource = entries;
    }

    private void OpenSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipListEntry selected) return;
        if (!File.Exists(selected.Item.OutputPath))
        {
            MessageBox.Show("書き出したクリップファイルが見つかりません。", "ファイルなし", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{selected.Item.OutputPath}\"") { UseShellExecute = true });
    }

    private sealed class ClipListEntry
    {
        public ClipItem Item { get; }
        public string Title => string.IsNullOrWhiteSpace(Item.Title) ? "名称未設定クリップ" : Item.Title;
        public string RangeText => $"{TimeSpan.FromSeconds(Item.StartSeconds):hh\\:mm\\:ss} ～ {TimeSpan.FromSeconds(Item.EndSeconds):hh\\:mm\\:ss}";
        public string ComboRecipe => string.IsNullOrWhiteSpace(Item.ComboRecipe) ? "（レシピなし）" : Item.ComboRecipe;
        public string Notes => Item.Notes;
        public ClipListEntry(ClipItem item) => Item = item;
    }
}
