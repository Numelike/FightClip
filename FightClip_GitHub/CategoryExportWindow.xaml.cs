using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace FightClip;

public partial class CategoryExportWindow : Window
{
    private readonly IReadOnlyList<CategoryItem> categories;
    private readonly List<CategoryTransferRow> rows = new();
    private readonly Dictionary<CategoryTransferRow, List<VideoItem>> videosByRow = new();
    private readonly Dictionary<VideoItem, long> sizes = new();
    private readonly Dictionary<CategoryTransferRow, int> unusable = new();
    private readonly Action<Exception> logError;
    private CancellationTokenSource? running;

    public CategoryExportWindow(IReadOnlyList<CategoryItem> categories, IReadOnlyList<VideoItem> videos,
        CategoryItem? selected, Action<Exception> logError)
    {
        InitializeComponent();
        this.categories = categories;
        this.logError = logError;

        foreach (CategoryItem category in categories)
            AddRow(category, null);
        var known = rows.Select(r => r.CategoryId!.Value).ToHashSet();
        ILookup<Guid, VideoItem> byCategory = videos.ToLookup(v =>
            v.CategoryId is Guid id && known.Contains(id) ? id : Guid.Empty);
        if (byCategory[Guid.Empty].Any())
            rows.Add(new CategoryTransferRow { Name = "未分類" });

        foreach (CategoryTransferRow row in rows)
        {
            var usable = new List<VideoItem>();
            foreach (VideoItem video in byCategory[row.CategoryId ?? Guid.Empty])
            {
                var file = string.IsNullOrWhiteSpace(video.FilePath) ? null : new FileInfo(video.FilePath);
                if (file is not { Exists: true } || !CategoryPackage.IsSupportedVideo(video.FilePath)) continue;
                usable.Add(video);
                sizes[video] = file.Length;
            }
            videosByRow[row] = usable;
            unusable[row] = byCategory[row.CategoryId ?? Guid.Empty].Count() - usable.Count;
            row.CountText = $"{usable.Count}本";
            row.IsChecked = false;
            row.PropertyChanged += (_, _) => UpdateSummary();
        }
        if (selected != null && rows.FirstOrDefault(r => r.CategoryId == selected.Id) is CategoryTransferRow initial)
            initial.IsChecked = true;
        RowList.ItemsSource = rows;
        UpdateSummary();
    }

    private void AddRow(CategoryItem category, CategoryTransferRow? parent)
    {
        var row = new CategoryTransferRow { CategoryId = category.Id, Name = category.Name, Parent = parent };
        parent?.Children.Add(row);
        rows.Add(row);
        foreach (CategoryItem child in category.Children)
            AddRow(child, row);
    }

    private void UpdateSummary()
    {
        if (running != null) return;
        List<CategoryTransferRow> chosen = rows.Where(r => r.IsChecked).ToList();
        int count = chosen.Sum(r => videosByRow[r].Count);
        int missing = chosen.Sum(r => unusable[r]);
        SummaryText.Text = chosen.Count == 0
            ? "書き出すカテゴリーを選んでください。"
            : $"動画{count}本 / 約{CategoryPackage.FormatSize(chosen.SelectMany(r => videosByRow[r]).Sum(v => sizes[v]))}" +
              (missing > 0 ? $"\nファイルが見つからないなどの{missing}本は入りません。" : "");
        RunButton.IsEnabled = chosen.Count > 0;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SetAll(true);
    private void SelectNone_Click(object sender, RoutedEventArgs e) => SetAll(false);
    private void SetAll(bool value)
    {
        foreach (CategoryTransferRow row in rows.Where(r => r.Parent == null))
            row.IsChecked = value;
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        List<CategoryTransferRow> chosen = rows.Where(r => r.IsChecked).ToList();
        string name = chosen.Count == 1 || chosen.All(r => r == chosen[0] || IsUnder(r, chosen[0]))
            ? chosen[0].Name : "カテゴリー";
        var dialog = new SaveFileDialog
        {
            Title = "書き出すZIPの保存先",
            Filter = "ZIPファイル|*.zip",
            DefaultExt = ".zip",
            AddExtension = true,
            FileName = $"FightClip_{CategoryPackage.SafeName(name, 60)}_{DateTime.Now:yyyyMMdd}.zip"
        };
        if (dialog.ShowDialog(this) != true) return;
        await ExportAsync(dialog.FileName);
    }

    private async Task ExportAsync(string zipPath)
    {
        using var cancel = new CancellationTokenSource();
        try
        {
            var manifest = new PackageManifest
            {
                ExportedAt = DateTime.Now,
                Categories = Pick(categories)
            };
            var paths = new Dictionary<Guid, string>();
            foreach (CategoryTransferRow row in rows.Where(r => r.IsChecked))
                foreach (VideoItem video in videosByRow[row])
                {
                    if (!paths.TryAdd(video.Id, video.FilePath)) continue;
                    manifest.Videos.Add(CategoryPackage.Describe(video, row.CategoryId, IncludeNotesCheck.IsChecked == true));
                }

            running = cancel;
            SetBusy(true, "書き出しています…");
            var progress = new Progress<double>(value => Progress.Value = value);
            await Task.Run(() => CategoryPackage.Export(zipPath, manifest, paths, progress, cancel.Token));
            running = null;
            MessageBox.Show(this, $"動画{manifest.Videos.Count}本を書き出しました。\n\n{zipPath}\n\n" +
                "FightClipの「読み込み」で、カテゴリーごと取り込めます。",
                "書き出し完了", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            running = null;
            SetBusy(false, "");
            UpdateSummary();
        }
        catch (Exception ex)
        {
            running = null;
            logError(ex);
            SetBusy(false, "");
            UpdateSummary();
            MessageBox.Show(this, "書き出せませんでした。\n\n" + ex.Message, "書き出しエラー",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // 子だけを選んだときも、どこの子かが分かるように親の名前は入れる。
    private List<PackageCategory> Pick(IEnumerable<CategoryItem> source)
    {
        var result = new List<PackageCategory>();
        foreach (CategoryItem category in source)
            if (rows.First(r => r.CategoryId == category.Id).IsNeeded)
                result.Add(new PackageCategory { Id = category.Id, Name = category.Name, Children = Pick(category.Children) });
        return result;
    }

    private static bool IsUnder(CategoryTransferRow row, CategoryTransferRow ancestor)
    {
        for (CategoryTransferRow? above = row.Parent; above != null; above = above.Parent)
            if (above == ancestor) return true;
        return false;
    }

    private void SetBusy(bool busy, string message)
    {
        Choices.IsEnabled = IncludeNotesCheck.IsEnabled = RunButton.IsEnabled = !busy;
        CloseButton.IsEnabled = true;
        CloseButton.Content = busy ? "中止" : "キャンセル";
        Progress.Value = 0;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = message;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (running == null) Close();
        else Stop();
    }

    private void Stop()
    {
        running?.Cancel();
        CloseButton.IsEnabled = false;
        SummaryText.Text = "中止しています…";
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (running == null) return;
        e.Cancel = true;
        Stop();
    }
}
