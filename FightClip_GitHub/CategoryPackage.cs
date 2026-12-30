using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace FightClip;

// ZIPの中の fightclip.json に書く内容。PC内の場所（フルパス）は入れない。
public sealed class PackageManifest
{
    public string Format { get; set; } = "";
    public int Version { get; set; }
    public DateTime ExportedAt { get; set; }
    public List<PackageCategory> Categories { get; set; } = new();
    public List<PackageVideo> Videos { get; set; } = new();
}

public sealed class PackageCategory
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public List<PackageCategory> Children { get; set; } = new();
}

public sealed class PackageVideo
{
    public Guid Id { get; set; }
    // null は未分類
    public Guid? CategoryId { get; set; }
    public string Entry { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTime? CreatedAtUtc { get; set; }
    public string DisplayTitle { get; set; } = "";
    public string ComboRecipe { get; set; } = "";
    public string StartCondition { get; set; } = "";
    public string Damage { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public string Notes { get; set; } = "";
    public bool IsFavorite { get; set; }
    public string PlayerName { get; set; } = "";
    public string OpponentName { get; set; } = "";
    public string MatchResult { get; set; } = "";
    public DateTime? MatchDate { get; set; }
}

/// <summary>カテゴリーと動画をひとつのZIPに書き出し、読み込む。画面には触らない。</summary>
public static class CategoryPackage
{
    public const string FormatName = "FightClip.CategoryPackage";
    public const int CurrentVersion = 1;
    private const string ManifestName = "fightclip.json";
    private const long MaxManifestSize = 64L * 1024 * 1024;
    private const int MaxCategoryDepth = 20;

    // ZIPは他の人から受け取ることもあるので、動画以外のファイルは取り出さない。
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".flv", ".mpg", ".mpeg", ".ts", ".m2ts", ".mts"
    };

    public static bool IsSupportedVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    public static PackageVideo Describe(VideoItem video, Guid? categoryId, bool includeNotes)
    {
        var result = new PackageVideo
        {
            Id = video.Id,
            CategoryId = categoryId,
            FileName = video.FileName,
            CreatedAtUtc = File.GetCreationTimeUtc(video.FilePath),
            DisplayTitle = video.DisplayTitle,
            ComboRecipe = video.ComboRecipe,
            StartCondition = video.StartCondition,
            Damage = video.Damage,
            Tags = video.Tags?.ToList() ?? new()
        };
        if (includeNotes)
        {
            result.Notes = video.Notes;
            result.IsFavorite = video.IsFavorite;
            result.PlayerName = video.PlayerName;
            result.OpponentName = video.OpponentName;
            result.MatchResult = video.MatchResult;
            result.MatchDate = video.MatchDate;
        }
        return result;
    }

    /// <summary>書き出す。途中で失敗・中止したときは、作りかけのファイルを残さない。</summary>
    public static void Export(string zipPath, PackageManifest manifest,
        IReadOnlyDictionary<Guid, string> sourcePaths, IProgress<double>? progress, CancellationToken cancel)
    {
        manifest.Format = FormatName;
        manifest.Version = CurrentVersion;

        // FightClipがない人でも中身を見つけられるよう、カテゴリーの名前のフォルダーに分ける。
        var folders = new Dictionary<Guid, string>();
        void AddFolders(IEnumerable<PackageCategory> categories, string parent)
        {
            foreach (PackageCategory category in categories)
            {
                string folder = parent + SafeName(category.Name, 40) + "/";
                folders[category.Id] = folder;
                AddFolders(category.Children, folder);
            }
        }
        AddFolders(manifest.Categories, "動画/");

        var usedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (PackageVideo video in manifest.Videos)
        {
            string folder = video.CategoryId is Guid id && folders.TryGetValue(id, out string? found) ? found : "動画/未分類/";
            string extension = Path.GetExtension(video.FileName);
            string name = SafeName(Path.GetFileNameWithoutExtension(video.FileName), 100);
            video.Entry = folder + name + extension;
            for (int i = 2; !usedEntries.Add(video.Entry); i++)
                video.Entry = $"{folder}{name} ({i}){extension}";
            total += new FileInfo(sourcePaths[video.Id]).Length;
        }

        EnsureFreeSpace(zipPath, total);
        string tempPath = zipPath + ".part";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
            {
                using (Stream output = zip.CreateEntry(ManifestName).Open())
                    JsonSerializer.Serialize(output, manifest, new JsonSerializerOptions { WriteIndented = true });

                long done = 0;
                foreach (PackageVideo video in manifest.Videos)
                {
                    // 動画はもう圧縮されているので、縮めずにそのまま入れる。
                    ZipArchiveEntry entry = zip.CreateEntry(video.Entry, CompressionLevel.NoCompression);
                    using var input = new FileStream(sourcePaths[video.Id], FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using Stream output = entry.Open();
                    Copy(input, output, long.MaxValue, ref done, total, progress, cancel);
                }
            }
            File.Move(tempPath, zipPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /// <summary>目録を読む。FightClipのZIPでないときは InvalidDataException を投げる。</summary>
    public static PackageManifest Read(string zipPath, out HashSet<string> entries)
    {
        using ZipArchive zip = OpenZip(zipPath);
        ZipArchiveEntry entry = zip.GetEntry(ManifestName)
            ?? throw new InvalidDataException("FightClipで書き出したZIPではありません。");
        if (entry.Length > MaxManifestSize)
            throw new InvalidDataException("ZIPの中の情報が大きすぎるため、読み込めません。");

        PackageManifest? manifest;
        try
        {
            using Stream stream = entry.Open();
            manifest = JsonSerializer.Deserialize<PackageManifest>(stream);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("ZIPの中の情報が壊れています。", ex);
        }

        if (manifest == null || manifest.Format != FormatName)
            throw new InvalidDataException("FightClipで書き出したZIPではありません。");
        if (manifest.Version > CurrentVersion)
            throw new InvalidDataException("新しい版のFightClipで書き出されたZIPです。FightClipを更新してから読み込んでください。");

        // 手で書き換えられた目録でも、あとの処理が困らない形にそろえる。
        var usedIds = new HashSet<Guid>();
        manifest.Categories = Normalize(manifest.Categories, usedIds, 1);
        var videoIds = new HashSet<Guid>();
        manifest.Videos = (manifest.Videos ?? new()).Where(v => v != null && videoIds.Add(v.Id)).ToList();
        foreach (PackageVideo video in manifest.Videos)
        {
            if (video.CategoryId is Guid id && !usedIds.Contains(id)) video.CategoryId = null;
            video.Entry ??= "";
            video.FileName ??= "";
            video.DisplayTitle ??= "";
            video.ComboRecipe ??= "";
            video.StartCondition ??= "";
            video.Damage ??= "";
            video.Notes ??= "";
            video.PlayerName ??= "";
            video.OpponentName ??= "";
            video.MatchResult ??= "";
            video.Tags = (video.Tags ?? new()).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        }
        entries = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        return manifest;
    }

    private static ZipArchive OpenZip(string path)
    {
        try { return ZipFile.OpenRead(path); }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("ZIPが壊れているか、途中までしかダウンロードできていません。", ex);
        }
    }

    private static List<PackageCategory> Normalize(List<PackageCategory>? categories, HashSet<Guid> usedIds, int depth)
    {
        var result = new List<PackageCategory>();
        foreach (PackageCategory category in categories ?? new())
        {
            if (category == null) continue;
            if (depth > MaxCategoryDepth)
                throw new InvalidDataException("カテゴリーの階層が深すぎるため、読み込めません。");
            if (category.Id == Guid.Empty || !usedIds.Add(category.Id))
                usedIds.Add(category.Id = Guid.NewGuid());
            category.Name = string.IsNullOrWhiteSpace(category.Name) ? "名前なし" : category.Name.Trim();
            category.Children = Normalize(category.Children, usedIds, depth + 1);
            result.Add(category);
        }
        return result;
    }

    /// <summary>
    /// 動画を folder に取り出し、動画のIDごとの保存先を返す。
    /// 途中で失敗・中止したときは、取り出した分を消す。
    /// </summary>
    public static Dictionary<Guid, string> Extract(string zipPath, IReadOnlyList<PackageVideo> videos,
        string folder, IProgress<double>? progress, CancellationToken cancel)
    {
        var result = new Dictionary<Guid, string>();
        if (videos.Count == 0) return result;

        bool folderExisted = Directory.Exists(folder);
        string? writing = null;
        try
        {
            using ZipArchive zip = ZipFile.OpenRead(zipPath);
            var entries = videos.Select(v => (Video: v, Entry: zip.GetEntry(v.Entry)
                ?? throw new InvalidDataException("ZIPの中に動画が見つかりません: " + v.FileName))).ToList();
            long total = entries.Sum(e => e.Entry.Length);

            Directory.CreateDirectory(folder);
            EnsureFreeSpace(folder, total);

            long done = 0;
            foreach ((PackageVideo video, ZipArchiveEntry entry) in entries)
            {
                // 保存先の名前は自分で組み立て、ZIPの中のフォルダー名は使わない。
                string extension = Path.GetExtension(video.Entry);
                if (!VideoExtensions.Contains(extension))
                    throw new InvalidDataException("動画ではないファイルです: " + video.Entry);
                string name = SafeName(Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(video.FileName) ? video.Entry : video.FileName), 100);
                string path = Path.Combine(folder, name + extension);
                for (int i = 2; File.Exists(path); i++)
                    path = Path.Combine(folder, $"{name} ({i}){extension}");

                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    writing = path;
                    using Stream input = entry.Open();
                    long before = done;
                    Copy(input, output, entry.Length, ref done, total, progress, cancel);
                    if (done - before != entry.Length)
                        throw new InvalidDataException("ZIPが途中で切れています: " + video.FileName);
                }
                // 「新しい順」の並びを、書き出した側と同じにする。
                if (video.CreatedAtUtc is DateTime created && created.Year is > 1980 and < 2200)
                    try { File.SetCreationTimeUtc(path, created); } catch { }
                result[video.Id] = path;
                writing = null;
            }
            return result;
        }
        catch
        {
            if (writing != null) TryDelete(writing);
            foreach (string path in result.Values) TryDelete(path);
            if (!folderExisted)
                try { Directory.Delete(folder); } catch { }
            throw;
        }
    }

    private static void Copy(Stream input, Stream output, long limit, ref long done, long total,
        IProgress<double>? progress, CancellationToken cancel)
    {
        var buffer = new byte[1024 * 1024];
        long copied = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            copied += read;
            if (copied > limit)
                throw new InvalidDataException("ZIPの中の動画の大きさが、記録と合いません。");
            output.Write(buffer, 0, read);
            done += read;
            progress?.Report(total <= 0 ? 1 : Math.Min(1, (double)done / total));
        }
        cancel.ThrowIfCancellationRequested();
    }

    private static void EnsureFreeSpace(string path, long needed)
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch { return; } // ネットワーク上の場所などでは調べられない。
        if (free < needed + 50L * 1024 * 1024)
            throw new IOException($"保存先の空き容量が足りません。約{FormatSize(needed)}必要です（空きは{FormatSize(free)}）。");
    }

    public static string FormatSize(long bytes)
        => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
         : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB"
         : $"{Math.Ceiling(bytes / 1024.0):0} KB";

    /// <summary>Windowsのファイル名やフォルダー名に使える形にする。</summary>
    public static string SafeName(string name, int maxLength)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string safe = new string((name ?? "").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (safe.Length > maxLength)
        {
            safe = safe[..maxLength];
            if (char.IsHighSurrogate(safe[^1])) safe = safe[..^1];
        }
        safe = safe.TrimEnd('.', ' ');
        if (safe.Length == 0) return "名前なし";
        string stem = safe.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        return reserved ? "_" + safe : safe;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
