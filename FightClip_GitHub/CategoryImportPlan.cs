using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace FightClip;

public sealed class CategoryImportRow : CategoryTransferRow
{
    public PackageCategory? Category { get; init; }
    public List<PackageVideo> NewVideos { get; } = new();
    // 登録はあるが動画ファイルがなくなっているもの。ファイルだけを戻す。
    public List<PackageVideo> LostVideos { get; } = new();
    public int AlreadyCount { get; set; }
    public int VideoCount { get; set; }
    // 消したカテゴリーに入っていた動画が残っている。カテゴリーを作り直せば元の場所に戻る。
    public bool HasOrphans { get; set; }

    // 利用者が「変更」で決めた行き先
    public bool IsMoved { get; private set; }
    private CategoryItem? movedExisting;
    private CategoryItem? movedParent;

    // 決まった行き先。Existing があればそこへ追加し、なければ新しく作る。
    public CategoryItem? Existing { get; set; }
    public CategoryItem? NewUnder { get; set; }
    public string NewName { get; set; } = "";

    private string destination = "";
    public string Destination
    {
        get => destination;
        set { destination = value; Notify(nameof(Destination)); }
    }

    public CategoryItem? MovedExisting => movedExisting;
    public CategoryItem? MovedParent => movedParent;

    public void MoveToExisting(CategoryItem category) { IsMoved = true; movedExisting = category; movedParent = null; }
    public void MoveToNew(CategoryItem? parent) { IsMoved = true; movedExisting = null; movedParent = parent; }
    public void ResetMove() { IsMoved = false; movedExisting = movedParent = null; }
}

public sealed record CategoryImportResult(int Added, int Restored, int NewCategories, List<VideoItem> Videos);

/// <summary>
/// ZIPの中のカテゴリーを、自分のどのカテゴリーに入れるかを決めて登録する。
/// 自動では、同じカテゴリー（以前に同じものを読み込んだ、または自分で書き出した）、
/// 同じ場所の同じ名前のカテゴリー、の順に探し、なければ新しく作る。
/// </summary>
public sealed class CategoryImportPlan
{
    private readonly ObservableCollection<CategoryItem> categories;
    private readonly ObservableCollection<VideoItem> library;

    public List<CategoryImportRow> Rows { get; } = new();
    public int UnusableCount { get; }

    public CategoryImportPlan(PackageManifest manifest, ISet<string> entries,
        ObservableCollection<CategoryItem> categories, ObservableCollection<VideoItem> library)
    {
        this.categories = categories;
        this.library = library;
        foreach (PackageCategory category in manifest.Categories)
            AddRow(category, null);

        var registered = library.GroupBy(v => v.Id).ToDictionary(g => g.Key, g => g.First());
        var rowsById = Rows.ToDictionary(r => r.CategoryId!.Value);
        CategoryImportRow? unclassified = null;
        foreach (PackageVideo video in manifest.Videos)
        {
            if (!entries.Contains(video.Entry) || !CategoryPackage.IsSupportedVideo(video.Entry))
            {
                UnusableCount++;
                continue;
            }
            CategoryImportRow row = video.CategoryId is Guid id
                ? rowsById[id]
                : unclassified ??= new CategoryImportRow { Name = "未分類" };
            row.VideoCount++;
            if (!registered.TryGetValue(video.Id, out VideoItem? existing)) row.NewVideos.Add(video);
            else if (!existing.FileExists) row.LostVideos.Add(video);
            else row.AlreadyCount++;
        }
        if (unclassified != null) Rows.Add(unclassified);

        foreach (CategoryImportRow row in Rows)
        {
            row.HasOrphans = row.Category != null && FindById(categories, row.Category.Id) == null &&
                library.Any(v => v.CategoryId == row.Category.Id);
            row.CountText = $"{row.VideoCount}本" + (row.AlreadyCount > 0 ? $"（登録済み{row.AlreadyCount}本）" : "");
        }
        foreach (CategoryImportRow row in Rows.Where(r => r.Parent == null))
            row.IsChecked = true;
        Resolve();
    }

    private void AddRow(PackageCategory category, CategoryImportRow? parent)
    {
        var row = new CategoryImportRow { CategoryId = category.Id, Category = category, Name = category.Name, Parent = parent };
        parent?.Children.Add(row);
        Rows.Add(row);
        foreach (PackageCategory child in category.Children)
            AddRow(child, row);
    }

    public IEnumerable<PackageVideo> SelectedVideos
        => Rows.Where(r => r.IsChecked).SelectMany(r => r.NewVideos.Concat(r.LostVideos));

    /// <summary>それぞれの行き先を決め直す。Rows は親が先に並んでいる。</summary>
    public void Resolve()
    {
        foreach (CategoryImportRow row in Rows)
        {
            row.Existing = row.NewUnder = null;
            row.NewName = row.Name;
            var parent = (CategoryImportRow?)row.Parent;

            if (row.IsMoved)
            {
                row.Existing = row.MovedExisting;
                row.NewUnder = row.MovedParent;
                if (row.Existing == null)
                    row.NewName = UniqueName(row.Name, row.NewUnder?.Children ?? categories);
            }
            else if (row.Category != null)
            {
                bool movedAbove = false;
                for (var above = parent; above != null; above = (CategoryImportRow?)above.Parent)
                    movedAbove |= above.IsMoved;

                // 自分で名前や場所を変えていても、同じカテゴリーなら見つかる。
                if (!movedAbove) row.Existing = FindById(categories, row.Category.Id);
                if (row.Existing == null && (parent == null || parent.Existing != null))
                    row.Existing = (parent?.Existing?.Children ?? categories).FirstOrDefault(c =>
                        string.Equals(c.Name.Trim(), row.Name, StringComparison.CurrentCultureIgnoreCase));
                if (row.Existing == null) row.NewUnder = parent?.Existing;
            }

            row.Destination = !row.IsNeeded ? "読み込まない"
                : row.Existing != null ? $"「{PathOf(row.Existing)}」に追加"
                : row.Category == null && !row.IsMoved ? "未分類のまま"
                : !ShouldCreate(row) ? "追加するものなし"
                : $"新しく作る：{NewPath(row)}";
        }
    }

    private string NewPath(CategoryImportRow row)
    {
        if (row.NewUnder != null) return $"{PathOf(row.NewUnder)} / {row.NewName}";
        return !row.IsMoved && row.Parent is CategoryImportRow parent ? $"{NewPath(parent)} / {row.NewName}" : row.NewName;
    }

    /// <summary>取り出しが終わった動画を登録する。画面側で保存と一覧の更新をする。</summary>
    public CategoryImportResult Apply(IReadOnlyDictionary<Guid, string> files)
    {
        // 待っている間にカテゴリーが変わっていても、正しい場所へ入れる。
        Resolve();
        var ids = new Dictionary<CategoryImportRow, Guid?>();
        var made = new Dictionary<CategoryImportRow, CategoryItem>();
        foreach (CategoryImportRow row in Rows)
        {
            if (row.Existing != null) ids[row] = row.Existing.Id;
            else if ((row.Category == null && !row.IsMoved) || !ShouldCreate(row)) ids[row] = null;
            else
            {
                Guid id = row.Category?.Id ?? Guid.NewGuid();
                if (FindById(categories, id) != null) id = Guid.NewGuid();
                var created = new CategoryItem { Id = id, Name = row.NewName };
                ObservableCollection<CategoryItem> target =
                    row.NewUnder != null ? row.NewUnder.Children
                    : !row.IsMoved && row.Parent is CategoryImportRow parent ? made[parent].Children
                    : categories;
                target.Add(created);
                made[row] = created;
                ids[row] = id;
            }
        }

        int added = 0, restored = 0;
        var touched = new List<VideoItem>();
        foreach (CategoryImportRow row in Rows.Where(r => r.IsChecked))
        {
            foreach (PackageVideo source in row.NewVideos)
            {
                if (!files.TryGetValue(source.Id, out string? path)) continue;
                var video = new VideoItem
                {
                    Id = source.Id,
                    FilePath = path,
                    CategoryId = ids[row],
                    // FightClipが取り出したコピーなので、FightClipから消せるようにする。
                    IsManagedRecording = true,
                    DisplayTitle = source.DisplayTitle,
                    ComboRecipe = source.ComboRecipe,
                    StartCondition = source.StartCondition,
                    Damage = source.Damage,
                    Tags = source.Tags.ToList(),
                    Notes = source.Notes,
                    IsFavorite = source.IsFavorite,
                    PlayerName = source.PlayerName,
                    OpponentName = source.OpponentName,
                    MatchResult = source.MatchResult,
                    MatchDate = source.MatchDate
                };
                library.Add(video);
                touched.Add(video);
                added++;
            }
            foreach (PackageVideo source in row.LostVideos)
            {
                VideoItem? video = library.FirstOrDefault(v => v.Id == source.Id);
                if (video == null || !files.TryGetValue(source.Id, out string? path)) continue;
                // 自分で書いたメモやカテゴリーはそのまま残す。
                video.FilePath = path;
                video.IsManagedRecording = true;
                video.NotifyChanged();
                touched.Add(video);
                restored++;
            }
        }
        return new CategoryImportResult(added, restored, made.Count, touched);
    }

    // 全部が登録済みのカテゴリーを、空のまま新しく作らない。もともと空のものは作る。
    private static bool ShouldCreate(CategoryImportRow row)
        => (row.IsChecked && (row.NewVideos.Count > 0 || row.HasOrphans || (row.VideoCount == 0 && row.Children.Count == 0)))
           || row.Children.Cast<CategoryImportRow>().Any(c => !c.IsMoved && c.Existing == null && ShouldCreate(c));

    public bool HasWork => SelectedVideos.Any() ||
        Rows.Any(r => r.Existing == null && r.Category != null && ShouldCreate(r));

    private static string UniqueName(string name, IEnumerable<CategoryItem> siblings)
    {
        var used = siblings.Select(c => c.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        string result = name;
        for (int i = 2; used.Contains(result); i++)
            result = $"{name} ({i})";
        return result;
    }

    private static CategoryItem? FindById(IEnumerable<CategoryItem> items, Guid id)
    {
        foreach (CategoryItem item in items)
        {
            if (item.Id == id) return item;
            if (FindById(item.Children, id) is CategoryItem found) return found;
        }
        return null;
    }

    public string PathOf(CategoryItem target) => FindPath(categories, target, "") ?? target.Name;

    private static string? FindPath(IEnumerable<CategoryItem> items, CategoryItem target, string parent)
    {
        foreach (CategoryItem item in items)
        {
            string path = parent.Length == 0 ? item.Name : $"{parent} / {item.Name}";
            if (ReferenceEquals(item, target)) return path;
            if (FindPath(item.Children, target, path) is string found) return found;
        }
        return null;
    }
}
