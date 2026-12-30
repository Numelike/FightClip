using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace FightClip;

public partial class CategoryImportWindow : Window
{
    private readonly CategoryImportPlan plan;
    private readonly IReadOnlyList<CategoryItem> categories;
    private readonly string zipPath;
    private readonly string folder;
    private readonly Action<Exception> logError;
    private CancellationTokenSource? running;
    private bool updating;

    /// <summary>取り出した動画の保存先。DialogResult が true のときだけ使う。</summary>
    public Dictionary<Guid, string> Files { get; private set; } = new();

    public CategoryImportWindow(CategoryImportPlan plan, IReadOnlyList<CategoryItem> categories,
        string zipPath, string folder, Action<Exception> logError)
    {
        InitializeComponent();
        this.plan = plan;
        this.categories = categories;
        this.zipPath = zipPath;
        this.folder = folder;
        this.logError = logError;
        foreach (CategoryImportRow row in plan.Rows)
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(row.IsChecked)) UpdateRows(); };
        RowList.ItemsSource = plan.Rows;
        UpdateRows();
    }

    private void UpdateRows()
    {
        if (updating || running != null) return;
        updating = true;
        try
        {
            plan.Resolve();
            int count = plan.Rows.Where(r => r.IsChecked).Sum(r => r.NewVideos.Count);
            int lost = plan.Rows.Where(r => r.IsChecked).Sum(r => r.LostVideos.Count);
            int already = plan.Rows.Where(r => r.IsChecked).Sum(r => r.AlreadyCount);
            var lines = new List<string> { $"新しく入る動画：{count}本" };
            if (lost > 0) lines.Add($"なくなっていた動画ファイルを戻す：{lost}本");
            if (already > 0) lines.Add($"登録済みの{already}本は、今のまま変えません。");
            if (plan.UnusableCount > 0) lines.Add($"ZIPに動画が入っていない{plan.UnusableCount}本は読み込めません。");
            SummaryText.Text = string.Join("\n", lines);
            RunButton.IsEnabled = plan.HasWork;
        }
        finally { updating = false; }
    }

    private void Change_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CategoryImportRow row }) return;
        var picker = new CategoryTargetWindow(row.Name, categories, canCreate: row.Category != null) { Owner = this };
        if (picker.ShowDialog() != true) return;
        switch (picker.Choice)
        {
            case CategoryTargetChoice.Add: row.MoveToExisting(picker.Selected!); break;
            case CategoryTargetChoice.CreateInside: row.MoveToNew(picker.Selected); break;
            case CategoryTargetChoice.CreateTop: row.MoveToNew(null); break;
            default: row.ResetMove(); break;
        }
        UpdateRows();
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        using var cancel = new CancellationTokenSource();
        try
        {
            List<PackageVideo> videos = plan.SelectedVideos.ToList();
            running = cancel;
            SetBusy(true);
            SummaryText.Text = "読み込んでいます…";
            var progress = new Progress<double>(value => Progress.Value = value);
            Files = await Task.Run(() => CategoryPackage.Extract(zipPath, videos, folder, progress, cancel.Token));
            running = null;
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            running = null;
            SetBusy(false);
            UpdateRows();
        }
        catch (Exception ex)
        {
            running = null;
            logError(ex);
            SetBusy(false);
            UpdateRows();
            MessageBox.Show(this, "読み込めませんでした。カテゴリーと動画の登録は変わっていません。\n\n" + ex.Message,
                "読み込みエラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetBusy(bool busy)
    {
        Choices.IsEnabled = RunButton.IsEnabled = !busy;
        CloseButton.IsEnabled = true;
        CloseButton.Content = busy ? "中止" : "キャンセル";
        Progress.Value = 0;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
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
