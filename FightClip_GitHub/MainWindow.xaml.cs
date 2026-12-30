using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Data;
using System.Globalization;
using System.Windows.Interop;
using Microsoft.Win32;
using DrawingRectangle = System.Drawing.Rectangle;

namespace FightClip;

/// <summary>
/// サムネイルをメモリに読み込んでファイルハンドルを解放する。
/// これにより、表示中のサムネイルも完全削除できる。
/// </summary>
public sealed class ThumbnailImageConverter : IValueConverter
{
    // 一覧を作り直すたびにディスクから読み直さないよう、最近使った画像を覚えておく。
    private const int CacheLimit = 600;
    private static readonly Dictionary<string, BitmapImage> cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> cacheOrder = new();

    public static void Forget(string path) => cache.Remove(path);

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path))
            return null;
        if (cache.TryGetValue(path, out BitmapImage? cached))
            return cached;
        if (!File.Exists(path))
            return null;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            cache[path] = image;
            cacheOrder.Enqueue(path);
            if (cacheOrder.Count > CacheLimit)
                cache.Remove(cacheOrder.Dequeue());
            return image;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public partial class MainWindow : Window
{
    public ObservableCollection<CategoryItem> Categories { get; set; }
        = new();

    public ObservableCollection<VideoItem> Videos { get; set; }
        = new();

    // 画面に表示する動画一覧
    private readonly ObservableCollection<VideoItem> displayedVideos = new();
    // 表示すべき動画の全体。多いときは、残りを少しずつ displayedVideos に足していく。
    private List<VideoItem> listedVideos = new();
    private const int FirstBatchSize = 40;
    private const int NextBatchSize = 20;
    private int fillGeneration;
    private bool refreshSuspended;
    private readonly Dictionary<string, DateTime> createdTimeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Threading.SemaphoreSlim thumbnailSlots = new(2);
    private int pendingThumbnails;

    private CategoryItem? selectedCategory;
    private VideoItem? playbackVideo;
    private Point categoryDragStartPoint;
    private CategoryItem? categoryDragItem;
    private readonly string listViewSettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FightClip", "list-view-settings.json");
    private sealed class ListViewSettings
    {
        public int ViewMode { get; set; }
        public bool ShowTitle { get; set; } = true;
        public bool ShowRecipe { get; set; } = true;
        public bool ShowStart { get; set; } = true;
        public bool ShowDamage { get; set; } = true;
        public bool ShowNotes { get; set; }
        public int SortIndex { get; set; }
        public int FilterIndex { get; set; }
    }
    private ListViewSettings listViewSettings = new();

    private readonly string categoryFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FightClip",
        "categories.json");

    private readonly VideoLibrary videoLibrary = new();

    private ScreenRecorder? screenRecorder;
    private bool recordingSessionActive;
    private bool recordingStarting;
    private bool recordingStopping;
    private bool closeAfterRecording;
    // 読み込みに失敗したデータを、空の内容で上書きしないための印。
    private bool categorySaveBlocked;
    private bool videoSaveBlocked;
    private bool uiInitialized;
    private bool refreshInProgress;
    private bool suppressFilterSelectionChanged;
    private bool categorySelectionUpdatePending;
    private string? recordingOutputPath;
    private Guid? recordingCategoryId;

    private const int HotKeyId = 0xFC01;
    private const int WmHotKey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    private HwndSource? windowSource;
    private System.Drawing.Icon? titleBarIcon;
    private bool hotKeyRegistered;
    private bool selectionInProgress;
    private Rect? selectedCaptureBounds;

    private readonly string storageSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FightClip", "storage-settings.json");

    private sealed class StorageSettings
    {
        public string RootDirectory { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "FightClip");
        public string RecordingsDirectory { get; set; } = "";
        public string ClipsDirectory { get; set; } = "";
        public string ThumbnailsDirectory { get; set; } = "";
        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(RecordingsDirectory)) RecordingsDirectory = Path.Combine(RootDirectory, "Recordings");
            if (string.IsNullOrWhiteSpace(ClipsDirectory)) ClipsDirectory = Path.Combine(RootDirectory, "Clips");
            if (string.IsNullOrWhiteSpace(ThumbnailsDirectory)) ThumbnailsDirectory = Path.Combine(RootDirectory, "Thumbnails");
        }
    }

    private StorageSettings storageSettings = new();
    private AppSettings appSettings = new();

    private void LoadStorageSettings()
    {
        try
        {
            if (File.Exists(storageSettingsPath))
                storageSettings = JsonSerializer.Deserialize<StorageSettings>(File.ReadAllText(storageSettingsPath)) ?? new StorageSettings();
            storageSettings.Normalize();
        }
        catch { storageSettings = new StorageSettings(); storageSettings.Normalize(); }
    }

    private void SaveStorageSettings()
    {
        storageSettings.Normalize();
        Directory.CreateDirectory(Path.GetDirectoryName(storageSettingsPath)!);
        File.WriteAllText(storageSettingsPath, JsonSerializer.Serialize(storageSettings, new JsonSerializerOptions { WriteIndented = true }));
    }

    private void StorageSettings_Click(object sender, RoutedEventArgs e)
    {
        storageSettings.Normalize();
        var recordings = new Microsoft.Win32.OpenFolderDialog { Title = "録画動画の保存先を選択", InitialDirectory = Directory.Exists(storageSettings.RecordingsDirectory) ? storageSettings.RecordingsDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) };
        if (recordings.ShowDialog(this) != true) return;
        var clips = new Microsoft.Win32.OpenFolderDialog { Title = "切り出し動画の保存先を選択", InitialDirectory = Directory.Exists(storageSettings.ClipsDirectory) ? storageSettings.ClipsDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) };
        if (clips.ShowDialog(this) != true) return;
        var thumbnails = new Microsoft.Win32.OpenFolderDialog { Title = "サムネイルの保存先を選択", InitialDirectory = Directory.Exists(storageSettings.ThumbnailsDirectory) ? storageSettings.ThumbnailsDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) };
        if (thumbnails.ShowDialog(this) != true) return;
        storageSettings.RecordingsDirectory = recordings.FolderName;
        storageSettings.ClipsDirectory = clips.FolderName;
        storageSettings.ThumbnailsDirectory = thumbnails.FolderName;
        storageSettings.RootDirectory = Path.GetDirectoryName(recordings.FolderName) ?? storageSettings.RootDirectory;
        SaveStorageSettings();
        MessageBox.Show("録画・切り出し・サムネイルの保存先を個別に更新しました。既存ファイルは移動しません。", "保存先設定", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private readonly string captureSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FightClip",
        "capture-settings.json");

    private sealed class CaptureSettings
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(
        IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public MainWindow()
    {
        InitializeComponent();

        EmbeddedPlayer.Visibility = Visibility.Collapsed;
        CategoryTree.ItemsSource = Categories;
        VideoList.ItemsSource = displayedVideos;
        _ = new RubberBandSelection(VideoList, VideoArea, SelectionOverlay);
        // ContextMenu は XAML の Click 接続ではなくコード側で生成し、
        // WPF の生成済み接続IDがずれて起動時に InvalidCastException になるのを防ぐ。
        CategoryTree.ContextMenu = CreateRootCategoryContextMenu();

        Videos.CollectionChanged += (_, _) => RefreshVideoList();

        LoadCategories();
        LoadVideos();
        LoadCaptureSettings();
        LoadStorageSettings();
        appSettings = AppSettings.Load();
        CountdownComboBox.SelectedIndex = appSettings.CountdownSeconds switch { 3 => 1, 5 => 2, 10 => 3, _ => 0 };
        RecordPcAudioCheckBox.IsChecked = appSettings.RecordPcAudio;
        LoadListViewSettings();
        UpdateCaptureStatus();
        foreach (VideoItem existing in Videos)
            if (string.IsNullOrWhiteSpace(existing.ThumbnailPath) || !File.Exists(existing.ThumbnailPath))
                _ = GenerateThumbnailAsync(existing);
        EmbeddedPlayer.VideoCreated += EmbeddedPlayer_VideoCreated;
        EmbeddedPlayer.VideoMetadataChanged += (_, _) => { playbackVideo?.NotifyChanged(); SaveVideos(); RefreshVideoList(); };
        EmbeddedPlayer.PreviousVideoRequested += (_, _) => NavigatePlayback(-1);
        EmbeddedPlayer.NextVideoRequested += (_, _) => NavigatePlayback(1);
        EmbeddedPlayer.FullscreenChanged += SetFullscreen;

        // XAMLと初期データの読み込みが終わってから一覧更新を有効にする。
        uiInitialized = true;
        ApplyListViewSettings();
        RefreshVideoList();

        Loaded += async (_, _) => await RestoreInterruptedRecordingsAsync();
        SourceInitialized += MainWindow_SourceInitialized;
        Closed += MainWindow_Closed;
    }

    private void LoadListViewSettings()
    {
        try
        {
            if (File.Exists(listViewSettingsPath))
                listViewSettings = JsonSerializer.Deserialize<ListViewSettings>(File.ReadAllText(listViewSettingsPath)) ?? new ListViewSettings();
            ViewModeComboBox.SelectedIndex = Math.Clamp(listViewSettings.ViewMode, 0, ViewModeComboBox.Items.Count - 1);
            SortComboBox.SelectedIndex = Math.Clamp(listViewSettings.SortIndex, 0, SortComboBox.Items.Count - 1);
            FilterComboBox.SelectedIndex = Math.Clamp(listViewSettings.FilterIndex, 0, FilterComboBox.Items.Count - 1);
            ShowTitleCheck.IsChecked = listViewSettings.ShowTitle;
            ShowRecipeCheck.IsChecked = listViewSettings.ShowRecipe;
            ShowStartCheck.IsChecked = listViewSettings.ShowStart;
            ShowDamageCheck.IsChecked = listViewSettings.ShowDamage;
            ShowNotesCheck.IsChecked = listViewSettings.ShowNotes;
        }
        catch { listViewSettings = new ListViewSettings(); }
    }

    private void SaveListViewSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(listViewSettingsPath)!);
            File.WriteAllText(listViewSettingsPath, JsonSerializer.Serialize(listViewSettings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { LogError(ex); }
    }

    private void ApplyListViewSettings()
    {
        if (ViewModeComboBox == null) return;
        // 表示モードごとに ItemsPanel も切り替える。
        // サムネイルは折り返しグリッド、リスト／詳細は横幅いっぱいの縦一覧。
        bool thumbnailMode = ViewModeComboBox.SelectedIndex == 0;
        VideoList.ItemsPanel = (ItemsPanelTemplate)FindResource(
            thumbnailMode ? "ThumbnailItemsPanelTemplate" : "VerticalItemsPanelTemplate");
        VideoList.ItemTemplate = ViewModeComboBox.SelectedIndex switch
        {
            1 => (DataTemplate)FindResource("CompactVideoTemplate"),
            2 => (DataTemplate)FindResource("DetailVideoTemplate"),
            _ => (DataTemplate)FindResource("ThumbnailVideoTemplate")
        };
        ApplyDisplayFields();
    }

    private void ApplyDisplayFields()
        => ListDisplayOptions.Current.Update(
            listViewSettings.ShowTitle, listViewSettings.ShowRecipe, listViewSettings.ShowStart,
            listViewSettings.ShowDamage, listViewSettings.ShowNotes);

    private void ViewModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!uiInitialized) return;
        listViewSettings.ViewMode = ViewModeComboBox.SelectedIndex;
        ApplyListViewSettings();
        SaveListViewSettings();
    }

    private void DisplayFields_Changed(object sender, RoutedEventArgs e)
    {
        if (!uiInitialized) return;
        listViewSettings.ShowTitle = ShowTitleCheck.IsChecked == true;
        listViewSettings.ShowRecipe = ShowRecipeCheck.IsChecked == true;
        listViewSettings.ShowStart = ShowStartCheck.IsChecked == true;
        listViewSettings.ShowDamage = ShowDamageCheck.IsChecked == true;
        listViewSettings.ShowNotes = ShowNotesCheck.IsChecked == true;
        ApplyDisplayFields();
        SaveListViewSettings();
    }

    // エラーをデスクトップに記録
    private void LogError(Exception ex)
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                "FightClip_error.txt");

            File.AppendAllText(
                path,
                $"[{DateTime.Now}]\n{ex}\n\n");
        }
        catch
        {
            MessageBox.Show("エラーログを保存できませんでした。");
        }
    }

    private static void ShowRestoredMessage(string dataName)
        => MessageBox.Show(
            $"{dataName}のファイルが読み込めなかったため、ひとつ前に保存した内容から復元しました。\n" +
            "直前の変更が失われている場合があります。",
            "データを復元しました",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

    // カテゴリーをファイルから読み込む
    private void LoadCategories()
    {
        try
        {
            var loadedCategories =
                JsonStore.Load<ObservableCollection<CategoryItem>>(categoryFilePath, out bool restored);

            if (loadedCategories == null)
                return;

            Categories.Clear();

            foreach (CategoryItem category in loadedCategories)
            {
                Categories.Add(category);
            }

            if (restored)
                ShowRestoredMessage("カテゴリー");
        }
        catch (Exception ex)
        {
            LogError(ex);
            categorySaveBlocked = true;

            MessageBox.Show(
                "カテゴリーの読み込みに失敗しました。\n" +
                "元のデータを守るため、アプリを再起動するまでカテゴリーの変更は保存されません。\n\n" +
                "エラー内容はデスクトップのFightClip_error.txtに記録しました。",
                "読み込みエラー",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    // カテゴリーをファイルに保存する
    private void SaveCategories()
    {
        try
        {
            if (categorySaveBlocked)
                return;

            JsonStore.Save(categoryFilePath, Categories);
        }
        catch (Exception ex)
        {
            LogError(ex);

            MessageBox.Show(
                "カテゴリーの保存に失敗しました。\n\n" +
                "エラー内容はデスクトップのFightClip_error.txtに記録しました。",
                "保存エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    // 動画情報を読み込む
    private void LoadVideos()
    {
        try
        {
            bool restored = videoLibrary.Load();

            Videos.Clear();

            foreach (VideoItem video in videoLibrary.Videos)
            {
                Videos.Add(video);
            }

            RefreshVideoList();

            if (restored)
                ShowRestoredMessage("動画情報");
        }
        catch (Exception ex)
        {
            LogError(ex);
            videoSaveBlocked = true;

            MessageBox.Show(
                "動画情報の読み込みに失敗しました。\n" +
                "元のデータを守るため、アプリを再起動するまで動画情報の変更は保存されません。\n\n" +
                "エラー内容はデスクトップのFightClip_error.txtに記録しました。",
                "読み込みエラー",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    // 動画情報を保存する
    private void SaveVideos()
    {
        try
        {
            if (videoSaveBlocked)
                return;

            videoLibrary.Videos.Clear();

            foreach (VideoItem video in Videos)
            {
                videoLibrary.Videos.Add(video);
            }

            videoLibrary.Save();
        }
        catch (Exception ex)
        {
            LogError(ex);

            MessageBox.Show(
                "動画情報の保存に失敗しました。\n\n" +
                "エラー内容はデスクトップのFightClip_error.txtに記録しました。",
                "保存エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    // カテゴリーの階層をたどって表示名を取得
    private string? FindCategoryPath(
        IEnumerable<CategoryItem> categories,
        CategoryItem target,
        string parentPath = "")
    {
        foreach (CategoryItem category in categories)
        {
            string currentPath = string.IsNullOrEmpty(parentPath)
                ? category.Name
                : $"{parentPath} / {category.Name}";

            if (ReferenceEquals(category, target))
            {
                return currentPath;
            }

            string? childPath = FindCategoryPath(
                category.Children,
                target,
                currentPath);

            if (childPath != null)
            {
                return childPath;
            }
        }

        return null;
    }

    // 動画一覧を更新。すべての動画・カテゴリー内の両方にソートを適用する。
    private void RefreshVideoList()
    {
        // XAML初期化中・再入中・終了処理中は一覧を更新しない。
        if (!uiInitialized || refreshSuspended || refreshInProgress || VideoCountText == null || VideoListTitle == null)
            return;

        refreshInProgress = true;
        try
        {
            // ObservableCollection を列挙したまま UI コレクションを更新しない。
            // 検索中のカテゴリー切替・移動で再入や列挙中変更が起きるのを防ぐ。
            List<VideoItem> sourceVideos = Videos.ToList();
            Guid? categoryId = selectedCategory?.Id;
            int filterIndex = FilterComboBox?.SelectedIndex ?? 0;
            int sortIndex = SortComboBox?.SelectedIndex ?? 0;
            string query = SearchBox?.Text?.Trim() ?? string.Empty;

            IEnumerable<VideoItem> filteredVideos = sourceVideos.Where(video =>
                categoryId == null || video.CategoryId == categoryId);

            if (filterIndex == 2)
                filteredVideos = filteredVideos.Where(v => v.IsFavorite);

            if (!string.IsNullOrWhiteSpace(query))
            {
                filteredVideos = filteredVideos.Where(v =>
                    (v.DisplayName ?? string.Empty).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    (v.ComboRecipe ?? string.Empty).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    (v.StartCondition ?? string.Empty).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    (v.Damage ?? string.Empty).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    (v.Notes ?? string.Empty).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    (v.PlayerName ?? string.Empty).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    (v.OpponentName ?? string.Empty).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    (v.MatchResult is not (null or "未設定") && v.MatchResult.Contains(query, StringComparison.CurrentCultureIgnoreCase)) ||
                    (v.Tags ?? new List<string>()).Any(t =>
                        !string.IsNullOrEmpty(t) && t.Contains(query, StringComparison.CurrentCultureIgnoreCase)));
            }

            // 「すべての動画」画面では未分類だけに絞り込める。
            // 削除済みカテゴリーに入っていた動画も未分類として扱う。
            if (categoryId == null && filterIndex == 1)
                filteredVideos = filteredVideos.Where(video =>
                    video.CategoryId == null ||
                    FindCategoryById(Categories, video.CategoryId.Value) == null);

            IEnumerable<VideoItem> sortedVideos = sortIndex switch
            {
                1 => filteredVideos.OrderBy(GetVideoCreatedTime),
                2 => filteredVideos.OrderBy(video => video.DisplayName, StringComparer.CurrentCultureIgnoreCase),
                3 => filteredVideos.OrderByDescending(video => video.DisplayName, StringComparer.CurrentCultureIgnoreCase),
                4 => filteredVideos.OrderByDescending(GetDamageValue),
                5 => filteredVideos.OrderBy(GetDamageValue),
                6 => filteredVideos.OrderBy(v => v.ComboRecipe ?? string.Empty, StringComparer.CurrentCultureIgnoreCase),
                _ => filteredVideos.OrderByDescending(GetVideoCreatedTime)
            };

            // UI更新前に必ず実体化。Clear() による列挙元への影響を遮断する。
            List<VideoItem> result = sortedVideos.ToList();
            ShowVideos(result);

            UpdatePlaybackNavigation();
            VideoCountText.Text = $"{result.Count}本の動画";
            if (categoryId == null)
            {
                VideoListTitle.Text = filterIndex switch
                {
                    1 => "すべての動画（未分類のみ）",
                    2 => "★ お気に入り",
                    _ => "すべての動画"
                };
            }
            else
            {
                CategoryItem? currentCategory = FindCategoryById(Categories, categoryId.Value);
                VideoListTitle.Text = currentCategory == null
                    ? "すべての動画"
                    : FindCategoryPath(Categories, currentCategory) ?? currentCategory.Name;
            }
        }
        catch (Exception ex)
        {
            LogError(ex);
            // 一覧の更新失敗でアプリ全体を終了させない。
            try
            {
                fillGeneration++;
                listedVideos = new List<VideoItem>();
                displayedVideos.Clear();
                VideoCountText.Text = "動画一覧を更新できませんでした";
            }
            catch { }
        }
        finally
        {
            refreshInProgress = false;
        }
    }

    // 一覧の中身を差し替える。変わった分だけを反映し、スクロール位置をなるべく保つ。
    private void ShowVideos(List<VideoItem> videos)
    {
        bool filled = displayedVideos.Count == listedVideos.Count;
        listedVideos = videos;
        if (filled && TryApplyDifference(videos))
            return;

        int generation = ++fillGeneration;
        displayedVideos.Clear();
        foreach (VideoItem video in videos.Take(FirstBatchSize))
            displayedVideos.Add(video);
        if (videos.Count > FirstBatchSize)
            _ = FillRemainingAsync(videos, generation);
    }

    private bool TryApplyDifference(List<VideoItem> videos)
    {
        var before = displayedVideos.ToHashSet();
        var after = videos.ToHashSet();
        int changes = before.Count(v => !after.Contains(v)) + after.Count(v => !before.Contains(v));
        if (changes > FirstBatchSize || !displayedVideos.Where(after.Contains).SequenceEqual(videos.Where(before.Contains)))
            return false;

        for (int i = displayedVideos.Count - 1; i >= 0; i--)
            if (!after.Contains(displayedVideos[i]))
                displayedVideos.RemoveAt(i);
        for (int i = 0; i < videos.Count; i++)
            if (!before.Contains(videos[i]))
                displayedVideos.Insert(i, videos[i]);
        return true;
    }

    // 操作を妨げないよう、手が空いたときに残りを足していく。
    private async Task FillRemainingAsync(List<VideoItem> videos, int generation)
    {
        for (int i = FirstBatchSize; i < videos.Count; i += NextBatchSize)
        {
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if (generation != fillGeneration)
                return;
            foreach (VideoItem video in videos.Skip(i).Take(NextBatchSize))
                displayedVideos.Add(video);
        }
    }

    // 選択中のカテゴリーが（親ごと）削除されたら「すべての動画」に戻す。
    private void ClearDeletedCategorySelection()
    {
        if (selectedCategory == null || FindCategoryById(Categories, selectedCategory.Id) != null)
            return;
        selectedCategory = null;
        UpdateUnclassifiedFilterVisibility();
    }

    private static CategoryItem? FindCategoryById(
        IEnumerable<CategoryItem> categories, Guid id)
    {
        foreach (CategoryItem category in categories)
        {
            if (category.Id == id)
                return category;
            CategoryItem? child = FindCategoryById(category.Children, id);
            if (child != null)
                return child;
        }
        return null;
    }

    private static double GetDamageValue(VideoItem video)
    {
        string digits = new string((video.Damage ?? "").Where(c => char.IsDigit(c) || c == '.').ToArray());
        return double.TryParse(digits, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double value) ? value : -1;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (uiInitialized) RefreshVideoList();
    }

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is VideoItem video)
        {
            video.IsFavorite = !video.IsFavorite;
            video.NotifyChanged();
            SaveVideos(); RefreshVideoList();
        }
    }

    private void ToggleFavoriteMenu_Click(object sender, RoutedEventArgs e)
    {
        var video = GetContextVideo(sender);
        if (video == null) return;
        video.IsFavorite = !video.IsFavorite;
        video.NotifyChanged();
        SaveVideos(); RefreshVideoList();
    }

    // 動画ファイルの作成日時を取得
    private DateTime GetVideoCreatedTime(VideoItem video)
    {
        if (createdTimeCache.TryGetValue(video.FilePath ?? "", out DateTime cached))
            return cached;

        try
        {
            if (!string.IsNullOrWhiteSpace(video.FilePath) &&
                File.Exists(video.FilePath))
            {
                return createdTimeCache[video.FilePath] = File.GetCreationTime(video.FilePath);
            }
        }
        catch
        {
            // ファイル情報を取得できない場合は最小日時として扱う。
        }

        return DateTime.MinValue;
    }

    // 未分類フィルターは「すべての動画」画面でのみ表示する。
    private void UpdateUnclassifiedFilterVisibility()
    {
        if (UnclassifiedFilterItem == null || FilterComboBox == null)
            return;

        bool showUnclassified = selectedCategory == null;
        if (!showUnclassified && FilterComboBox.SelectedIndex == 1)
        {
            suppressFilterSelectionChanged = true;
            try { FilterComboBox.SelectedIndex = 0; }
            finally { suppressFilterSelectionChanged = false; }
        }

        UnclassifiedFilterItem.Visibility = showUnclassified
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // 未分類フィルター
    private void FilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!uiInitialized || suppressFilterSelectionChanged) return;
        if (selectedCategory != null && FilterComboBox.SelectedIndex == 1)
        {
            FilterComboBox.SelectedIndex = 0;
            return;
        }
        listViewSettings.FilterIndex = FilterComboBox.SelectedIndex;
        SaveListViewSettings();
        RefreshVideoList();
    }

    private void VideoList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int count = VideoList.SelectedItems.Count;
        SelectionBadge.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        SelectionBadgeText.Text = $"{count}本を選択中（右クリックでまとめて操作 / Escで解除）";
    }

    // 動画行ごとに右クリックメニューを設定する。中身は、開くときの選択に合わせて作る。
    private void VideoListItem_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ListBoxItem item || item.ContextMenu != null)
            return;

        item.ContextMenu = new ContextMenu();
        item.ContextMenuOpening += (_, _) => FillVideoMenu(item.ContextMenu, item.DataContext as VideoItem);
    }

    private void FillVideoMenu(ContextMenu menu, VideoItem? video)
    {
        menu.Items.Clear();
        if (video == null) return;
        List<VideoItem> targets = GetTargetVideos(video);
        int count = targets.Count;
        bool single = count == 1;
        string prefix = single ? "" : $"{count}本を";

        void Add(string header, RoutedEventHandler handler, bool enabled = true)
        {
            MenuItem menuItem = CreateVideoMenuItem(header, handler);
            menuItem.IsEnabled = enabled;
            menu.Items.Add(menuItem);
        }

        Add("再生", OpenVideo_Click, single);
        Add("動画情報を編集", EditVideoInfo_Click, single);
        menu.Items.Add(new Separator());
        Add(single ? "カテゴリーを移動" : $"{count}本のカテゴリーを移動", MoveSelectedVideos_Click);
        if (single)
            Add("お気に入りを切り替え", ToggleFavorite_Click);
        else
        {
            Add($"{count}本をお気に入りに追加", (s, _) => SetFavorites(s, true), targets.Any(v => !v.IsFavorite));
            Add($"{count}本をお気に入りから外す", (s, _) => SetFavorites(s, false), targets.Any(v => v.IsFavorite));
        }
        menu.Items.Add(new Separator());
        Add("保存場所を開く", OpenVideoLocation_Click, single);
        Add(prefix + "ライブラリから登録解除", UnregisterVideo_Click);

        // 外部から取り込んだ動画のファイルは、FightClipからは消さない。
        int managed = targets.Count(v => v.IsManagedRecording);
        if (managed > 0)
        {
            string managedPrefix = single ? "" : $"{managed}本を";
            menu.Items.Add(new Separator());
            Add(managedPrefix + "ゴミ箱に移動", MoveManagedVideoToRecycleBin_Click);
            Add(managedPrefix + "完全削除", DeleteManagedVideoPermanently_Click);
        }
    }

    // 右クリックした動画が選択に入っていれば選択全体、そうでなければその1本を対象にする。
    // 検索で非表示になった項目や、前の表示状態の選択が混ざらないようにする。
    private List<VideoItem> GetTargetVideos(VideoItem? contextVideo)
    {
        HashSet<VideoItem> registered = Videos.ToHashSet();
        HashSet<VideoItem> selected = VideoList.SelectedItems.OfType<VideoItem>().ToHashSet();
        List<VideoItem> targets = listedVideos.Where(v => selected.Contains(v) && registered.Contains(v)).ToList();
        if (contextVideo == null || targets.Contains(contextVideo)) return targets;
        return registered.Contains(contextVideo) ? new List<VideoItem> { contextVideo } : targets;
    }

    private void SetFavorites(object sender, bool favorite)
    {
        foreach (VideoItem video in GetTargetVideos(GetContextVideo(sender)).Where(v => v.IsFavorite != favorite))
        {
            video.IsFavorite = favorite;
            video.NotifyChanged();
        }
        SaveVideos();
        RefreshVideoList();
    }

    private void RemoveFromLibrary(IEnumerable<VideoItem> videos)
    {
        // 1本ごとに一覧を作り直さない。
        refreshSuspended = true;
        try
        {
            foreach (VideoItem video in videos)
                Videos.Remove(video);
        }
        finally { refreshSuspended = false; }
        SaveVideos();
        RefreshVideoList();
    }

    private static MenuItem CreateVideoMenuItem(string header, RoutedEventHandler handler)
    {
        var menuItem = new MenuItem { Header = header };
        menuItem.Click += handler;
        return menuItem;
    }

    // 右クリック対象が未選択なら、その動画だけを選択する。
    // すでに複数選択されている動画上で右クリックした場合は選択を維持する。
    private void VideoList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source != null && source is not ListBoxItem)
            source = VisualTreeHelper.GetParent(source);

        if (source is ListBoxItem item && !item.IsSelected)
        {
            VideoList.SelectedItems.Clear();
            item.IsSelected = true;
        }
    }

    // 選択動画をまとめてカテゴリ移動
    private void MoveSelectedVideos_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            List<VideoItem> targets = GetTargetVideos(GetContextVideo(sender));
            if (targets.Count == 0)
                return;

            Guid? destination = ShowCategoryPicker();
            if (destination == Guid.Empty)
                return; // キャンセル

            // ダイアログ表示中に対象が削除されていないか再確認する。
            targets = targets.Where(video => Videos.Contains(video)).ToList();
            if (targets.Count == 0)
                return;

            foreach (VideoItem video in targets)
                video.CategoryId = destination;

            SaveVideos();
            RefreshVideoList();
            MessageBox.Show($"{targets.Count}本の動画をカテゴリ移動しました。", "カテゴリ変更",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(
                "カテゴリー移動中にエラーが発生しました。詳細はデスクトップのFightClip_error.txtを確認してください。\n\n" + ex.Message,
                "カテゴリー移動エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // null=未分類、Guid.Empty=キャンセル、それ以外=カテゴリID
    private Guid? ShowCategoryPicker()
    {
        Window dialog = new Window
        {
            Title = "移動先カテゴリを選択",
            Width = 390,
            Height = 500,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(37, 37, 37)),
            Foreground = Brushes.White,
            ResizeMode = ResizeMode.NoResize
        };

        var root = new DockPanel { Margin = new Thickness(14) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "移動", Width = 80, Margin = new Thickness(0, 10, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "キャンセル", Width = 90, Margin = new Thickness(0, 10, 0, 0), IsCancel = true };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var tree = new TreeView { Background = new SolidColorBrush(Color.FromRgb(48, 48, 48)), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
        var unclassified = new TreeViewItem { Header = "未分類", Tag = null, IsSelected = true };
        tree.Items.Add(unclassified);
        AddCategoryPickerItems(tree.Items, Categories);
        root.Children.Add(tree);
        dialog.Content = root;

        Guid? result = Guid.Empty;
        ok.Click += (_, _) =>
        {
            if (tree.SelectedItem is TreeViewItem item)
            {
                result = item.Tag is Guid id ? id : null;
                dialog.DialogResult = true;
            }
        };
        cancel.Click += (_, _) => { result = Guid.Empty; dialog.DialogResult = false; };
        bool? accepted = dialog.ShowDialog();
        return accepted == true ? result : Guid.Empty;
    }

    private void AddCategoryPickerItems(ItemCollection parent, IEnumerable<CategoryItem> categories)
    {
        foreach (CategoryItem category in categories)
        {
            var item = new TreeViewItem { Header = new TextBlock { Text = category.Name, Foreground = Brushes.White }, Tag = category.Id, Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(48, 48, 48)) };
            AddCategoryPickerItems(item.Items, category.Children);
            parent.Add(item);
        }
    }

    private void VideoList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VideoList.SelectedItem is VideoItem video)
            OpenVideoInPlayback(video);
    }

    private void OpenVideoInPlayback(VideoItem video)
    {
        if (!video.FileExists)
        {
            MessageBox.Show("動画ファイルが見つかりません。", "再生", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        playbackVideo = video;
        LibraryView.Visibility = Visibility.Collapsed;
        EmbeddedPlayer.Visibility = Visibility.Visible;
        EmbeddedPlayer.LoadVideo(video);
        UpdatePlaybackNavigation();
        EmbeddedPlayer.Focus();
    }

    private WindowState stateBeforeFullscreen;

    private void SetFullscreen(bool fullscreen)
    {
        if (fullscreen)
        {
            stateBeforeFullscreen = WindowState;
            SidebarColumn.Width = new GridLength(0);
            // 最大化したまま枠を消すとタスクバーが残るため、一度通常表示に戻す。
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            SidebarColumn.Width = new GridLength(230);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = stateBeforeFullscreen;
        }
    }

    private void NavigatePlayback(int direction)
    {
        if (playbackVideo == null) return;
        int currentIndex = listedVideos.IndexOf(playbackVideo);
        int targetIndex = currentIndex + direction;
        if (currentIndex < 0 || targetIndex < 0 || targetIndex >= listedVideos.Count) return;
        OpenVideoInPlayback(listedVideos[targetIndex]);
    }

    private void UpdatePlaybackNavigation()
    {
        if (EmbeddedPlayer == null) return;
        int currentIndex = playbackVideo == null ? -1 : listedVideos.IndexOf(playbackVideo);
        EmbeddedPlayer.SetNavigationAvailability(
            currentIndex > 0,
            currentIndex >= 0 && currentIndex < listedVideos.Count - 1);
    }

    private void EmbeddedPlayer_VideoCreated(object? sender, VideoItem created)
    {
        if (Videos.Any(v => string.Equals(v.FilePath, created.FilePath, StringComparison.OrdinalIgnoreCase))) return;
        Videos.Add(created); SaveVideos(); RefreshVideoList(); _ = GenerateThumbnailAsync(created);
    }

    private void EmbeddedPlayer_BackRequested(object? sender, EventArgs e)
    {
        EmbeddedPlayer.StopPlayback();
        EmbeddedPlayer.Visibility = Visibility.Collapsed;
        playbackVideo = null;
        EmbeddedPlayer.SetNavigationAvailability(false, false);
        LibraryView.Visibility = Visibility.Visible;
    }

    // ソート方法を変更
    private void SortComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (!uiInitialized)
            return;

        listViewSettings.SortIndex = SortComboBox.SelectedIndex;
        SaveListViewSettings();
        RefreshVideoList();
    }

    // すべての動画を表示
    private void ShowAllVideos_Click(
        object sender,
        RoutedEventArgs e)
    {
        // TreeView側の選択状態も解除する
        if (selectedCategory != null)
        {
            TreeViewItem? container =
                FindTreeViewItem(CategoryTree, selectedCategory);

            if (container != null)
            {
                container.IsSelected = false;
            }
        }

        selectedCategory = null;
        UpdateUnclassifiedFilterVisibility();
        if (EmbeddedPlayer.Visibility == Visibility.Visible)
        {
            EmbeddedPlayer.StopPlayback();
            EmbeddedPlayer.Visibility = Visibility.Collapsed;
            LibraryView.Visibility = Visibility.Visible;
        }
        RefreshVideoList();
    }

    // 動画をインポート
    private void ImportVideo_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            OpenFileDialog dialog = new OpenFileDialog
            {
                Title = "インポートする動画を選択",
                Filter =
                    "動画ファイル|*.mp4;*.mkv;*.avi;*.mov;*.wmv|" +
                    "すべてのファイル|*.*",
                Multiselect = true
            };

            if (dialog.ShowDialog() != true)
                return;

            int importedCount = 0;

            refreshSuspended = true;
            foreach (string filePath in dialog.FileNames)
            {
                bool alreadyRegistered = false;

                foreach (VideoItem existingVideo in Videos)
                {
                    if (string.Equals(
                        existingVideo.FilePath,
                        filePath,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        alreadyRegistered = true;
                        break;
                    }
                }

                if (alreadyRegistered)
                    continue;

                var importedVideo = new VideoItem
                {
                    FilePath = filePath,
                    CategoryId = selectedCategory?.Id,
                    IsManagedRecording = false
                };
                Videos.Add(importedVideo);
                _ = GenerateThumbnailAsync(importedVideo);

                importedCount++;
            }
            refreshSuspended = false;
            RefreshVideoList();

            if (importedCount > 0)
            {
                SaveVideos();

                MessageBox.Show(
                    $"{importedCount}件の動画を登録しました。",
                    "インポート完了",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    "新しく登録できる動画はありませんでした。",
                    "インポート",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(ex.ToString(), "動画インポートエラー");
        }
        finally
        {
            refreshSuspended = false;
        }
    }

    // カテゴリー選択
    // カテゴリーはドラッグ＆ドロップで同じ階層内の順番を変更できる。
    private void CategoryTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        categoryDragStartPoint = e.GetPosition(CategoryTree);
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source != null && source is not TreeViewItem)
            source = VisualTreeHelper.GetParent(source);

        categoryDragItem = (source as TreeViewItem)?.DataContext as CategoryItem;
    }

    private void CategoryTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || categoryDragItem == null)
            return;

        Point current = e.GetPosition(CategoryTree);
        if (Math.Abs(current.X - categoryDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - categoryDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        DragDrop.DoDragDrop(CategoryTree, categoryDragItem, DragDropEffects.Move);
        categoryDragItem = null;
    }

    private void CategoryTree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(CategoryItem))
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void CategoryTree_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(CategoryItem)) ||
            e.Data.GetData(typeof(CategoryItem)) is not CategoryItem dragged)
            return;

        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source != null && source is not TreeViewItem)
            source = VisualTreeHelper.GetParent(source);

        if (source is not TreeViewItem targetTreeItem ||
            targetTreeItem.DataContext is not CategoryItem target ||
            ReferenceEquals(dragged, target))
            return;

        ObservableCollection<CategoryItem>? sourceCollection = FindCategoryCollection(Categories, dragged);
        ObservableCollection<CategoryItem>? targetCollection = FindCategoryCollection(Categories, target);

        // 異なる階層間への移動は誤操作を防ぐため行わず、同じ階層内だけ並び替える。
        if (sourceCollection == null || !ReferenceEquals(sourceCollection, targetCollection))
        {
            e.Handled = true;
            return;
        }

        int oldIndex = sourceCollection.IndexOf(dragged);
        int targetIndex = sourceCollection.IndexOf(target);
        if (oldIndex < 0 || targetIndex < 0)
            return;

        Point dropPoint = e.GetPosition(targetTreeItem);
        bool insertAfter = dropPoint.Y >= targetTreeItem.ActualHeight / 2.0;
        int newIndex = targetIndex + (insertAfter ? 1 : 0);

        sourceCollection.RemoveAt(oldIndex);
        if (oldIndex < newIndex)
            newIndex--;
        newIndex = Math.Clamp(newIndex, 0, sourceCollection.Count);
        sourceCollection.Insert(newIndex, dragged);

        SaveCategories();
        CategoryTree.SelectedItemChanged -= CategoryTree_SelectedItemChanged;
        CategoryTree.SelectedItemChanged += CategoryTree_SelectedItemChanged;
        e.Handled = true;
    }

    private static ObservableCollection<CategoryItem>? FindCategoryCollection(
        ObservableCollection<CategoryItem> items,
        CategoryItem target)
    {
        if (items.Contains(target))
            return items;

        foreach (CategoryItem item in items)
        {
            ObservableCollection<CategoryItem>? found = FindCategoryCollection(item.Children, target);
            if (found != null)
                return found;
        }

        return null;
    }

    private void OpenCategoryManager_Click(object sender, RoutedEventArgs e)
    {
        var window = new CategoryManagerWindow(Categories, SaveCategories)
        {
            Owner = this
        };
        window.ShowDialog();
        CategoryTree.Items.Refresh();
        ClearDeletedCategorySelection();
        RefreshVideoList();
    }

    private void CategoryTree_SelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        // TreeView の選択変更イベント中に ComboBox や ListBox を更新すると、
        // WPF の選択・レイアウト処理と一覧再構築が重なって不安定になることがある。
        // 選択対象だけ先に確定し、画面更新はイベント処理が終わってから Dispatcher で行う。
        selectedCategory = e.NewValue as CategoryItem;

        if (!uiInitialized || categorySelectionUpdatePending)
            return;

        categorySelectionUpdatePending = true;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() =>
            {
                categorySelectionUpdatePending = false;
                try
                {
                    // 遅延実行中に別カテゴリーへ移動していても、最新の selectedCategory を使う。
                    UpdateUnclassifiedFilterVisibility();

                    if (EmbeddedPlayer.Visibility == Visibility.Visible)
                    {
                        EmbeddedPlayer.StopPlayback();
                        EmbeddedPlayer.Visibility = Visibility.Collapsed;
                        LibraryView.Visibility = Visibility.Visible;
                    }

                    RefreshVideoList();
                }
                catch (Exception ex)
                {
                    LogError(ex);
                    MessageBox.Show(
                        "カテゴリーの切り替え中にエラーが発生しました。詳細はデスクトップのFightClip_error.txtを確認してください。\n\n" + ex.Message,
                        "カテゴリー切り替えエラー",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }));
    }

    // 右クリックしたカテゴリーを選択状態にする
    private void CategoryTree_PreviewMouseRightButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;

        while (source != null && source is not TreeViewItem)
        {
            source = VisualTreeHelper.GetParent(source);
        }

        if (source is TreeViewItem item)
        {
            item.IsSelected = true;
            item.Focus();
            selectedCategory = item.DataContext as CategoryItem;
            item.ContextMenu = CreateCategoryContextMenu();
        }
        else
        {
            CategoryTree.ContextMenu = CreateRootCategoryContextMenu();
        }
    }

    private ContextMenu CreateRootCategoryContextMenu()
    {
        var menu = new ContextMenu();
        var add = new MenuItem { Header = "新しいカテゴリーを追加" };
        add.Click += AddRootCategory_Click;
        menu.Items.Add(add);
        var import = new MenuItem { Header = "カテゴリーを読み込む…" };
        import.Click += ImportCategories_Click;
        menu.Items.Add(import);
        return menu;
    }

    private ContextMenu CreateCategoryContextMenu()
    {
        var menu = new ContextMenu();
        var addChild = new MenuItem { Header = "子カテゴリーを追加" };
        addChild.Click += AddChildCategory_Click;
        var rename = new MenuItem { Header = "名前を変更" };
        rename.Click += RenameCategory_Click;
        var delete = new MenuItem { Header = "カテゴリーを削除", Foreground = new SolidColorBrush(Color.FromRgb(0xE4, 0x77, 0x77)) };
        delete.Click += DeleteCategory_Click;
        menu.Items.Add(addChild);
        menu.Items.Add(rename);
        var export = new MenuItem { Header = "このカテゴリーを書き出す…" };
        export.Click += (sender, _) => ShowCategoryExport(GetContextCategory(sender));
        menu.Items.Add(export);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        return menu;
    }

    // 読み込みに失敗したデータや録画中の状態で、書き出し・読み込みを始めない。
    private bool CanTransferCategories(string title)
    {
        string? reason =
            categorySaveBlocked || videoSaveBlocked ? "カテゴリーか動画情報を読み込めていないため、今は使えません。アプリを再起動してからお試しください。"
            : recordingSessionActive || recordingStarting || recordingStopping ? "録画中は使えません。録画を止めてからお試しください。"
            : null;
        if (reason == null) return true;
        MessageBox.Show(this, reason, title, MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void ExportCategories_Click(object sender, RoutedEventArgs e) => ShowCategoryExport(selectedCategory);

    private void ShowCategoryExport(CategoryItem? initial)
    {
        if (!CanTransferCategories("カテゴリーの書き出し")) return;
        if (Categories.Count == 0 && Videos.Count == 0)
        {
            MessageBox.Show(this, "書き出せるカテゴリーと動画がまだありません。", "カテゴリーの書き出し",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        EmbeddedPlayer.PausePlayback();
        new CategoryExportWindow(Categories, Videos, initial, LogError) { Owner = this }.ShowDialog();
    }

    private void ImportCategories_Click(object sender, RoutedEventArgs e)
    {
        const string title = "カテゴリーの読み込み";
        if (!CanTransferCategories(title)) return;
        var dialog = new OpenFileDialog { Title = "FightClipで書き出したZIPを選択", Filter = "ZIPファイル|*.zip" };
        if (dialog.ShowDialog(this) != true) return;
        EmbeddedPlayer.PausePlayback();
        ImportCategoryPackage(dialog.FileName, title);
    }

    private void ImportCategoryPackage(string zipPath, string title)
    {
        try
        {
            PackageManifest manifest = CategoryPackage.Read(zipPath, out HashSet<string> entries);
            var plan = new CategoryImportPlan(manifest, entries, Categories, Videos);
            storageSettings.Normalize();
            string folder = Path.Combine(storageSettings.RecordingsDirectory, "Imported",
                CategoryPackage.SafeName(Path.GetFileNameWithoutExtension(zipPath), 60));
            var window = new CategoryImportWindow(plan, Categories, zipPath, folder, LogError) { Owner = this };
            if (window.ShowDialog() != true) return;

            CategoryImportResult result;
            refreshSuspended = true;
            try { result = plan.Apply(window.Files); }
            finally { refreshSuspended = false; }
            SaveCategories();
            SaveVideos();
            RefreshVideoList();
            foreach (VideoItem video in result.Videos)
                _ = GenerateThumbnailAsync(video);

            var lines = new List<string>();
            if (result.Added > 0) lines.Add($"動画{result.Added}本を登録しました。");
            if (result.Restored > 0) lines.Add($"なくなっていた動画ファイルを{result.Restored}本戻しました。");
            if (result.NewCategories > 0) lines.Add($"カテゴリーを{result.NewCategories}個作りました。");
            if (window.Files.Count > 0) lines.Add($"\n動画の保存先:\n{folder}");
            MessageBox.Show(this, string.Join("\n", lines), "読み込み完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, "このZIPは読み込めませんでした。\n\n" + ex.Message, title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // 右クリックメニューから操作対象のカテゴリーを取得
    private CategoryItem? GetContextCategory(object sender)
    {
        if (sender is not MenuItem menuItem)
            return null;

        ContextMenu? contextMenu = menuItem.Parent as ContextMenu;

        if (contextMenu == null)
            return null;

        return contextMenu.PlacementTarget is FrameworkElement target
            ? target.DataContext as CategoryItem
            : null;
    }

    // カテゴリー名入力ダイアログ
    private string? ShowCategoryNameDialog(
        string title,
        string initialName = "")
    {
        try
        {
            Window dialog = new Window
            {
                Title = title,
                Width = 350,
                Height = 170,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(37, 37, 37)),
                Foreground = Brushes.White
            };

            TextBox textBox = new TextBox
            {
                Text = initialName,
                Height = 32,
                FontSize = 14,
                Padding = new Thickness(8, 5, 8, 5),
                Background = new SolidColorBrush(Color.FromRgb(56, 56, 56)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 15)
            };

            Button okButton = new Button
            {
                Content = "決定",
                Width = 80,
                Height = 32,
                Background = new SolidColorBrush(Color.FromRgb(217, 74, 74)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };

            Button cancelButton = new Button
            {
                Content = "キャンセル",
                Width = 80,
                Height = 32,
                Background = new SolidColorBrush(Color.FromRgb(56, 56, 56)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            buttons.Children.Add(cancelButton);
            buttons.Children.Add(okButton);

            StackPanel layout = new StackPanel
            {
                Margin = new Thickness(20)
            };

            layout.Children.Add(textBox);
            layout.Children.Add(buttons);

            dialog.Content = layout;

            string? result = null;
            bool accepted = false;

            okButton.Click += (s, e) =>
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(textBox.Text))
                    {
                        MessageBox.Show(
                            dialog,
                            "カテゴリー名を入力してください。",
                            "入力エラー",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);

                        return;
                    }

                    result = textBox.Text.Trim();
                    accepted = true;
                    dialog.Close();
                }
                catch (Exception ex)
                {
                    LogError(ex);
                    MessageBox.Show(ex.ToString(), "エラー");
                }
            };

            dialog.Loaded += (s, e) =>
            {
                textBox.Focus();
                textBox.SelectAll();
            };

            dialog.ShowDialog();

            return accepted ? result : null;
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(ex.ToString(), "ダイアログエラー");
            return null;
        }
    }

    // 新しいカテゴリーを追加
    private void AddRootCategory_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            string? name = ShowCategoryNameDialog("新しいカテゴリー");

            if (name == null)
                return;

            Categories.Add(new CategoryItem
            {
                Name = name
            });

            SaveCategories();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(ex.ToString(), "カテゴリー追加エラー");
        }
    }

    // 子カテゴリーを追加
    private void AddChildCategory_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            CategoryItem? parentCategory = GetContextCategory(sender);

            if (parentCategory == null)
                return;

            string? name = ShowCategoryNameDialog("子カテゴリーを追加");

            if (name == null)
                return;

            parentCategory.Children.Add(new CategoryItem
            {
                Name = name
            });

            SaveCategories();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(ex.ToString(), "子カテゴリー追加エラー");
        }
    }

    // カテゴリー名を変更
    private void RenameCategory_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            CategoryItem? category = GetContextCategory(sender);

            if (category == null)
                return;

            string? name = ShowCategoryNameDialog(
                "カテゴリー名を変更",
                category.Name);

            if (name == null)
                return;

            category.Name = name;

            SaveCategories();
            RefreshVideoList();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(ex.ToString(), "名前変更エラー");
        }
    }

    // カテゴリーを削除
    private void DeleteCategory_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            CategoryItem? categoryToDelete = GetContextCategory(sender);

            if (categoryToDelete == null)
                return;

            MessageBoxResult result = MessageBox.Show(
                $"「{categoryToDelete.Name}」を削除しますか？\n\n" +
                "子カテゴリーもすべて削除されます。\n" +
                "動画ファイル自体は削除されません。",
                "カテゴリーの削除",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes)
                return;

            TreeViewItem? container =
                FindTreeViewItem(CategoryTree, categoryToDelete);

            if (container != null)
            {
                container.IsSelected = false;
            }

            if (selectedCategory == categoryToDelete)
            {
                selectedCategory = null;
            }

            if (RemoveCategory(Categories, categoryToDelete))
            {
                SaveCategories();
                ClearDeletedCategorySelection();
                RefreshVideoList();
            }
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(ex.ToString(), "カテゴリー削除エラー");
        }
    }

    // カテゴリーに対応するTreeViewItemを探す
    private TreeViewItem? FindTreeViewItem(
        ItemsControl parent,
        CategoryItem target)
    {
        foreach (object item in parent.Items)
        {
            TreeViewItem? container =
                parent.ItemContainerGenerator.ContainerFromItem(item)
                as TreeViewItem;

            if (container == null)
                continue;

            if (ReferenceEquals(item, target))
                return container;

            TreeViewItem? child =
                FindTreeViewItem(container, target);

            if (child != null)
                return child;
        }

        return null;
    }

    // 階層をたどってカテゴリーを削除
    private bool RemoveCategory(
        ObservableCollection<CategoryItem> items,
        CategoryItem target)
    {
        if (items.Remove(target))
            return true;

        foreach (CategoryItem item in items)
        {
            if (RemoveCategory(item.Children, target))
                return true;
        }

        return false;
    }
    // 保存済みの録画範囲を読み込む
    private void LoadCaptureSettings()
    {
        try
        {
            if (!File.Exists(captureSettingsPath))
                return;

            string json = File.ReadAllText(captureSettingsPath);
            CaptureSettings? settings =
                JsonSerializer.Deserialize<CaptureSettings>(json);

            if (settings == null || settings.Width < 50 || settings.Height < 50)
                return;

            selectedCaptureBounds = new Rect(
                settings.X, settings.Y, settings.Width, settings.Height);
        }
        catch (Exception ex)
        {
            LogError(ex);
            selectedCaptureBounds = null;
        }
    }

    // 録画範囲を保存する
    private void SaveCaptureSettings(Rect bounds)
    {
        string? directory = Path.GetDirectoryName(captureSettingsPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        CaptureSettings settings = new()
        {
            X = bounds.X,
            Y = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height
        };

        File.WriteAllText(
            captureSettingsPath,
            JsonSerializer.Serialize(settings, new JsonSerializerOptions
            {
                WriteIndented = true
            }));
    }

    private string FormatRecordingHotKey()
    {
        var parts = new List<string>(); int m = appSettings.RecordingHotKeyModifiers;
        if ((m & 2) != 0) parts.Add("Ctrl"); if ((m & 1) != 0) parts.Add("Alt");
        if ((m & 4) != 0) parts.Add("Shift"); if ((m & 8) != 0) parts.Add("Win");
        parts.Add(string.IsNullOrWhiteSpace(appSettings.RecordingHotKey) ? "F9" : appSettings.RecordingHotKey);
        return string.Join(" + ", parts);
    }

    private void UpdateCaptureStatus()
    {
        if (CaptureStatusText == null)
            return;

        CaptureStatusText.Text = selectedCaptureBounds.HasValue
            ? $"録画範囲設定済み  /  {FormatRecordingHotKey()}：録画開始・停止"
            : "録画範囲未選択  /  先に範囲を選択してください";
    }

    private void ApplyTitleBarSmallIcon()
    {
        try
        {
            // Window.Icon（大きいアイコン）は従来のままにしてタスクバー表示を維持。
            // タイトルバー用の小さいアイコンだけ、暗い背景付きの専用アイコンに差し替える。
            var resource = Application.GetResourceStream(new Uri("Assets/FightClipExplorer.ico", UriKind.Relative));
            if (resource == null) return;

            titleBarIcon = new System.Drawing.Icon(resource.Stream, 16, 16);
            resource.Stream.Dispose();
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
                SendMessage(handle, 0x0080, IntPtr.Zero, titleBarIcon.Handle); // WM_SETICON / ICON_SMALL
        }
        catch
        {
            // アイコン読込に失敗してもアプリ本体の起動は妨げない。
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        ApplyTitleBarSmallIcon();
        windowSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        windowSource?.AddHook(WindowProc);

        if (!RegisterConfiguredHotKey())
        {
            MessageBox.Show(this,
                $"録画ホットキー（{appSettings.RecordingHotKey}）を登録できませんでした。\n別のアプリで使用中の可能性があります。オプションから別のキーを設定してください。",
                "ホットキー登録エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool RegisterConfiguredHotKey()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return false;
        if (hotKeyRegistered) { UnregisterHotKey(handle, HotKeyId); hotKeyRegistered = false; }
        if (!Enum.TryParse<Key>(appSettings.RecordingHotKey, out var key)) key = Key.F9;
        int virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey <= 0) virtualKey = 0x78;
        hotKeyRegistered = RegisterHotKey(handle, HotKeyId,
            ModNoRepeat | (uint)Math.Max(0, appSettings.RecordingHotKeyModifiers), (uint)virtualKey);
        return hotKeyRegistered;
    }

    // 録画中に閉じられたら、保存とライブラリ登録を終えてから閉じる。
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || (!recordingSessionActive && !recordingStopping))
            return;

        e.Cancel = true;
        closeAfterRecording = true;
        CaptureStatusText.Text = "録画を保存しています。終わると自動で閉じます。";
        _ = StopRecordingAsync();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;

        if (hotKeyRegistered && handle != IntPtr.Zero)
            UnregisterHotKey(handle, HotKeyId);

        windowSource?.RemoveHook(WindowProc);
        windowSource = null;
    }

    private IntPtr WindowProc(
        IntPtr hwnd,
        int msg,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == HotKeyId)
        {
            handled = true;

            if (selectionInProgress || recordingStarting || recordingStopping)
                return IntPtr.Zero;

            if (recordingSessionActive)
            {
                _ = StopRecordingAsync();
            }
            else if (selectedCaptureBounds.HasValue)
            {
                _ = StartRecordingAsync(selectedCaptureBounds.Value);
            }
            else
            {
                if (!IsVisible)
                    Show();

                Activate();
                MessageBox.Show(
                    this,
                    "先に「録画範囲を選択」から録画範囲を設定してください。",
                    "録画範囲が未設定です",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        return IntPtr.Zero;
    }

    // 録画範囲の選択。選択した範囲は次回起動時も再利用する。
    private void RecordAreaButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (recordingSessionActive || recordingStarting || selectionInProgress)
            return;

        try
        {
            selectionInProgress = true;
            // Hideする前にFightClipウィンドウ中心の画面座標を取得しておく。
            Point instructionTarget = PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
            Hide();

            SelectionWindow selectionWindow = new(instructionTarget);
            bool? result = selectionWindow.ShowDialog();

            if (result == true)
            {
                selectedCaptureBounds = selectionWindow.SelectedBounds;
                SaveCaptureSettings(selectedCaptureBounds.Value);
                UpdateCaptureStatus();
            }
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(
                "録画範囲を設定できませんでした。\n\n" + ex.Message,
                "範囲選択エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            selectionInProgress = false;

            if (!IsVisible)
                Show();

            Activate();
        }
    }

    // グローバルホットキーから録画を開始する
    private async Task StartRecordingAsync(Rect selectedBounds)
    {
        if (recordingSessionActive || recordingStarting || screenRecorder != null)
            return;

        // カウントダウン中の再入（二重録画）を防ぐ。
        recordingStarting = true;
        try
        {
            int countdownSeconds = CountdownComboBox.SelectedIndex switch
            {
                1 => 3,
                2 => 5,
                3 => 10,
                _ => 0
            };

            if (countdownSeconds > 0)
            {
                CountdownWindow countdownWindow =
                    new(countdownSeconds, selectedBounds);
                countdownWindow.ShowDialog();
            }

            storageSettings.Normalize();
            string recordingsDirectory = storageSettings.RecordingsDirectory;

            Directory.CreateDirectory(recordingsDirectory);

            string outputPath = Path.Combine(
                recordingsDirectory,
                $"FightClip_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");

            recordingOutputPath = outputPath;
            recordingCategoryId = selectedCategory?.Id;

            DrawingRectangle captureRectangle = new(
                (int)Math.Round(selectedBounds.X),
                (int)Math.Round(selectedBounds.Y),
                (int)Math.Round(selectedBounds.Width),
                (int)Math.Round(selectedBounds.Height));

            bool recordPcAudio = RecordPcAudioCheckBox.IsChecked == true;

            var recorder = new ScreenRecorder(AppSettings.ResolveFfmpeg(appSettings.FfmpegPath));
            // 取り込みが途中で止まったら、すぐに録画を終えて、そこまでを保存する。
            recorder.CaptureFailed += ex => Dispatcher.BeginInvoke(new Action(() =>
            {
                LogError(ex);
                if (ReferenceEquals(screenRecorder, recorder))
                    _ = StopRecordingAsync();
            }));
            screenRecorder = recorder;
            await screenRecorder.StartAsync(
                captureRectangle,
                outputPath,
                recordPcAudio,
                recordingCategoryId);

            recordingSessionActive = true;

            RecordButton.Content = $"■ 録画中（{FormatRecordingHotKey()}で停止）";
            RecordButton.Background =
                new SolidColorBrush(Color.FromRgb(70, 150, 90));
            CountdownComboBox.IsEnabled = false;
            RecordPcAudioCheckBox.IsEnabled = false;
            CaptureStatusText.Text = $"● 録画中  /  {FormatRecordingHotKey()}：停止して保存";
        }
        catch (Exception ex)
        {
            recordingSessionActive = false;

            try
            {
                screenRecorder?.Dispose();
            }
            catch (Exception disposeException)
            {
                LogError(disposeException);
            }

            screenRecorder = null;
            recordingOutputPath = null;
            recordingCategoryId = null;

            RecordButton.Content = "● 録画範囲を選択";
            RecordButton.Background =
                new SolidColorBrush(Color.FromRgb(217, 74, 74));
            CountdownComboBox.IsEnabled = true;
            RecordPcAudioCheckBox.IsEnabled = true;
            UpdateCaptureStatus();

            LogError(ex);
            MessageBox.Show(
                "録画を開始できませんでした。\n\n" + ex.Message,
                "録画エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            recordingStarting = false;
        }
    }

    // 録画中にアプリやPCが落ちたときの録画を仕上げて、ライブラリに登録する。
    private async Task RestoreInterruptedRecordingsAsync()
    {
        // 登録しても保存できない状態では、控えを残して次の起動に任せる。
        if (videoSaveBlocked) return;

        int restored = 0;
        var errors = new List<string>();
        try
        {
            foreach ((string path, RecordingEntry entry) in RecordingRecovery.FindInterrupted())
            {
                try
                {
                    if (await RecordingRecovery.RestoreAsync(
                        entry, AppSettings.ResolveFfmpeg(appSettings.FfmpegPath)))
                    {
                        if (!Videos.Any(v => string.Equals(v.FilePath, entry.OutputPath, StringComparison.OrdinalIgnoreCase)))
                        {
                            var video = new VideoItem
                            {
                                FilePath = entry.OutputPath,
                                CategoryId = entry.CategoryId,
                                IsManagedRecording = true
                            };
                            Videos.Add(video);
                            SaveVideos();
                            _ = GenerateThumbnailAsync(video);
                        }
                        restored++;
                    }
                    RecordingRecovery.Delete(path);
                }
                catch (Exception ex)
                {
                    LogError(ex);
                    // 読み取れない映像は何度試しても同じなので、知らせるのは一度だけにする。映像は消さない。
                    bool retry = ex is not InvalidDataException;
                    if (!retry) RecordingRecovery.Delete(path);
                    errors.Add($"{Path.GetFileName(entry.OutputPath)}\n{ex.Message}\n残っている映像: {entry.VideoPath}" +
                        (retry ? "\n次に起動したとき、もう一度試します。" : ""));
                }
            }
        }
        catch (Exception ex)
        {
            LogError(ex);
        }

        if (restored > 0)
            MessageBox.Show(this,
                $"前回、録画中にアプリが終了したため、途中までの録画を{restored}本復元してライブラリに登録しました。\n" +
                "終了する直前の数秒は、入っていないことがあります。",
                "録画の復元", MessageBoxButton.OK, MessageBoxImage.Information);
        if (errors.Count > 0)
            MessageBox.Show(this,
                "前回、途中で終わった録画を復元できませんでした。\n\n" + string.Join("\n\n", errors),
                "録画の復元", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // 録画停止・保存・ライブラリ登録
    private async Task StopRecordingAsync()
    {
        if (screenRecorder == null || recordingStopping)
            return;

        recordingStopping = true;
        RecordButton.IsEnabled = false;
        string? warning = null;
        string? error = null;

        try
        {
            await screenRecorder.StopAsync();

            if (!string.IsNullOrWhiteSpace(recordingOutputPath) &&
                File.Exists(recordingOutputPath))
            {
                bool alreadyRegistered = false;

                foreach (VideoItem existingVideo in Videos)
                {
                    if (string.Equals(
                        existingVideo.FilePath,
                        recordingOutputPath,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        alreadyRegistered = true;
                        break;
                    }
                }

                if (!alreadyRegistered)
                {
                    var recordedVideo = new VideoItem
                    {
                        FilePath = recordingOutputPath,
                        CategoryId = recordingCategoryId,
                        IsManagedRecording = true
                    };
                    Videos.Add(recordedVideo);
                    SaveVideos();
                    _ = GenerateThumbnailAsync(recordedVideo);
                }

                CaptureStatusText.Text = $"録画を保存しました  /  {FormatRecordingHotKey()}：次の録画を開始";
            }
            else
            {
                throw new FileNotFoundException(
                    "録画ファイルが見つかりませんでした。",
                    recordingOutputPath);
            }

            warning = screenRecorder.Warning;
        }
        catch (Exception ex)
        {
            LogError(ex);
            CaptureStatusText.Text = "録画の保存に失敗しました";
            error = "録画の保存またはライブラリ登録に失敗しました。\n\n" + ex.Message;
        }
        finally
        {
            screenRecorder?.Dispose();
            screenRecorder = null;
            recordingOutputPath = null;
            recordingCategoryId = null;
            recordingSessionActive = false;

            RecordButton.Content = "● 録画範囲を選択";
            RecordButton.Background =
                new SolidColorBrush(Color.FromRgb(217, 74, 74));
            RecordButton.IsEnabled = true;
            CountdownComboBox.IsEnabled = true;
            RecordPcAudioCheckBox.IsEnabled = true;

            UpdateCaptureStatus();
            recordingStopping = false;
        }

        // 知らせを閉じるまで「録画中」の表示が残らないよう、表示を戻してから出す。
        if (error != null)
            MessageBox.Show(error, "録画エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        else if (!string.IsNullOrWhiteSpace(warning))
            MessageBox.Show(warning, "録画について", MessageBoxButton.OK, MessageBoxImage.Warning);

        if (closeAfterRecording)
            _ = Dispatcher.BeginInvoke(new Action(Close));
    }


    private VideoItem? GetContextVideo(object sender)
    {
        if (sender is not MenuItem menuItem)
            return null;

        // ContextMenu は通常の Visual/Logical Tree から切り離されるため、
        // PlacementTarget の DataContext だけに依存せず、メニュー生成時の対象を保持する。
        if (menuItem.Tag is VideoItem directVideo)
            return directVideo;

        if (menuItem.Parent is ContextMenu contextMenu)
        {
            if (contextMenu.Tag is VideoItem taggedVideo)
                return taggedVideo;
            if (contextMenu.PlacementTarget is FrameworkElement target &&
                target.DataContext is VideoItem targetVideo)
                return targetVideo;
        }

        return null;
    }

    private async void OpenVideo_Click(object sender, RoutedEventArgs e)
    {
        VideoItem? video = GetContextVideo(sender);
        if (video == null || !video.FileExists)
        {
            MessageBox.Show("動画ファイルが見つかりません。", "再生", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        OpenVideoInPlayback(video);
        await Task.CompletedTask;
    }

    private void EditVideoInfo_Click(object sender, RoutedEventArgs e)
    {
        VideoItem? video = GetContextVideo(sender);
        if (video == null) return;
        var dialog = new VideoInfoWindow(video) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            video.NotifyChanged();
            SaveVideos();
            RefreshVideoList();
        }
    }

    private void UnregisterVideo_Click(object sender, RoutedEventArgs e)
    {
        List<VideoItem> targets = GetTargetVideos(GetContextVideo(sender));
        if (targets.Count == 0) return;
        string message = targets.Count > 1
            ? $"選んだ{targets.Count}本の動画をFightClipのライブラリから登録解除します。\n動画ファイル自体は削除しません。よろしいですか？"
            : targets[0].IsManagedRecording
            ? "この動画をFightClipのライブラリから登録解除します。\n録画ファイル自体は削除しません。よろしいですか？"
            : "外部動画をFightClipのライブラリから登録解除します。\n元ファイルは削除されません。よろしいですか？";
        if (MessageBox.Show(message, "登録解除の確認", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        RemoveFromLibrary(targets);
    }

    private void MoveManagedVideoToRecycleBin_Click(object sender, RoutedEventArgs e)
        => DeleteManagedVideos(sender, permanently: false);

    private void DeleteManagedVideoPermanently_Click(object sender, RoutedEventArgs e)
        => DeleteManagedVideos(sender, permanently: true);

    private void DeleteManagedVideos(object sender, bool permanently)
    {
        List<VideoItem> chosen = GetTargetVideos(GetContextVideo(sender));
        if (chosen.Count == 0) return;
        int external = chosen.Count(v => !v.IsManagedRecording);
        List<VideoItem> targets = chosen.Where(v => v.IsManagedRecording && v.FileExists).ToList();
        int missing = chosen.Count - external - targets.Count;
        if (targets.Count == 0)
        {
            MessageBox.Show(missing > 0
                ? "動画ファイルが見つかりません。"
                : "外部から取り込んだ動画はFightClipから削除できません。登録解除のみ可能です。",
                "削除できません", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string subject = targets.Count == 1 ? "このFightClip録画ファイル" : $"FightClip録画ファイル{targets.Count}本";
        string message = permanently
            ? $"この操作は取り消せません。{subject}を完全に削除します。よろしいですか？"
            : $"{subject}をWindowsのゴミ箱へ移動します。よろしいですか？";
        if (external > 0) message += $"\n\n外部から取り込んだ{external}本は対象外です。そのまま残ります。";
        if (missing > 0) message += $"\n\nファイルが見つからない{missing}本は対象外です。";
        if (MessageBox.Show(message, permanently ? "完全削除の最終確認" : "録画ファイル削除の確認", MessageBoxButton.YesNo,
            permanently ? MessageBoxImage.Stop : MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var deleted = new List<VideoItem>();
        var errors = new List<string>();
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (VideoItem video in targets)
            {
                try
                {
                    if (permanently)
                        File.Delete(video.FilePath);
                    else
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                            video.FilePath,
                            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    deleted.Add(video);
                }
                catch (Exception ex)
                {
                    LogError(ex);
                    errors.Add($"{video.DisplayName}\n{ex.Message}");
                    continue;
                }
                // 動画が消えていれば、サムネイルを消せなくても登録は外す。
                if (permanently && !string.IsNullOrWhiteSpace(video.ThumbnailPath))
                    try { File.Delete(video.ThumbnailPath); } catch (Exception ex) { LogError(ex); }
            }
        }
        finally { Mouse.OverrideCursor = null; }

        if (deleted.Count > 0) RemoveFromLibrary(deleted);
        if (errors.Count > 0)
            MessageBox.Show($"{errors.Count}本を{(permanently ? "完全削除" : "ゴミ箱へ移動")}できませんでした。\n\n" +
                string.Join("\n\n", errors.Take(5)) + (errors.Count > 5 ? $"\n\nほか{errors.Count - 5}本" : ""),
                "削除エラー", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private bool thumbnailsChanged;

    private async Task GenerateThumbnailAsync(VideoItem video)
    {
        pendingThumbnails++;
        // 動画が多いときにFFmpegを大量に同時起動しないよう、2本ずつ処理する。
        await thumbnailSlots.WaitAsync();
        try
        {
            if (!video.FileExists) return;
            if (!string.IsNullOrWhiteSpace(video.ThumbnailPath) && File.Exists(video.ThumbnailPath)) return;
            storageSettings.Normalize();
            string folder = storageSettings.ThumbnailsDirectory;
            Directory.CreateDirectory(folder);
            string thumb = Path.Combine(folder, video.Id.ToString("N") + ".jpg");
            string ffmpeg = FindFfmpeg();
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = $"-y -ss 00:00:01 -i \"{video.FilePath}\" -frames:v 1 -vf scale=320:-1 \"{thumb}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(psi);
            if (process == null) return;
            string thumbnailError = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0 || !File.Exists(thumb))
            {
                var fallback = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = $"-y -i \"{video.FilePath}\" -frames:v 1 -vf scale=320:-1 \"{thumb}\"",
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
                };
                using var fallbackProcess = Process.Start(fallback);
                if (fallbackProcess != null) { await fallbackProcess.StandardError.ReadToEndAsync(); await fallbackProcess.WaitForExitAsync(); }
            }
            if (File.Exists(thumb))
            {
                video.ThumbnailPath = thumb;
                ThumbnailImageConverter.Forget(thumb);
                video.NotifyChanged();
                thumbnailsChanged = true;
            }
        }
        catch (Exception ex) { LogError(ex); }
        finally
        {
            thumbnailSlots.Release();
            pendingThumbnails--;
            // 1枚ごとではなく、まとめて保存する。
            if (thumbnailsChanged && (pendingThumbnails == 0 || pendingThumbnails % 20 == 0))
            {
                SaveVideos();
                if (pendingThumbnails == 0) thumbnailsChanged = false;
            }
        }
    }

    private string FindFfmpeg() => AppSettings.ResolveFfmpeg(appSettings.FfmpegPath);

    // 動画ファイルの保存場所をエクスプローラーで開き、対象ファイルを選択する
    private void OpenVideoLocation_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            if (sender is not MenuItem menuItem ||
                menuItem.Parent is not ContextMenu contextMenu ||
                contextMenu.PlacementTarget is not FrameworkElement target ||
                target.DataContext is not VideoItem video)
            {
                MessageBox.Show(
                    "対象の動画情報を取得できませんでした。",
                    "保存場所を開く",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(video.FilePath) ||
                !File.Exists(video.FilePath))
            {
                MessageBox.Show(
                    "動画ファイルが見つかりません。",
                    "保存場所を開く",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{video.FilePath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(
                "保存場所を開けませんでした。\n\n" + ex.Message,
                "保存場所を開くエラー",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }


    private void About_Click(object sender, RoutedEventArgs e)
    {
        var about = new AboutWindow { Owner = this };
        about.ShowDialog();
    }

    private ExtraWindow? extraWindow;
    private int logoClicks;
    private DateTime lastLogoClick;

    private void Logo_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // 1秒以上あいたら数え直す。
        DateTime now = DateTime.UtcNow;
        logoClicks = now - lastLogoClick < TimeSpan.FromSeconds(1) ? logoClicks + 1 : 1;
        lastLogoClick = now;
        if (logoClicks < 7) return;
        logoClicks = 0;

        // 録画と範囲選択の邪魔をしない。
        if (recordingSessionActive || recordingStarting || recordingStopping || selectionInProgress) return;
        if (extraWindow != null) { extraWindow.Activate(); return; }

        EmbeddedPlayer.PausePlayback();
        extraWindow = new ExtraWindow { Owner = this };
        extraWindow.Closed += (_, _) => extraWindow = null;
        extraWindow.Show();
    }

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        if (recordingSessionActive) { MessageBox.Show("録画中はオプションを変更できません。", "オプション", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        storageSettings.Normalize();
        var dialog = new OptionsWindow(appSettings, updated =>
        {
            appSettings = updated;
            CountdownComboBox.SelectedIndex = updated.CountdownSeconds switch { 3 => 1, 5 => 2, 10 => 3, _ => 0 };
            RecordPcAudioCheckBox.IsChecked = updated.RecordPcAudio;
            if (!RegisterConfiguredHotKey())
                MessageBox.Show(this, "指定したホットキーを登録できませんでした。別のアプリで使用中の可能性があります。", "ホットキー登録エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            UpdateCaptureStatus();
        }, storageSettings.RecordingsDirectory, storageSettings.ClipsDirectory, storageSettings.ThumbnailsDirectory) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            storageSettings.RecordingsDirectory = dialog.RecordingsDirectory;
            storageSettings.ClipsDirectory = dialog.ClipsDirectory;
            storageSettings.ThumbnailsDirectory = dialog.ThumbnailsDirectory;
            storageSettings.RootDirectory = Path.GetDirectoryName(dialog.RecordingsDirectory) ?? storageSettings.RootDirectory;
            SaveStorageSettings();
        }
    }

}