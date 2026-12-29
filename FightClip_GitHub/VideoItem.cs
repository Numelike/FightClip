
using System;
using System.IO;
using System.ComponentModel;

namespace FightClip;

public class VideoItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    // 内容を書き換えた後に呼ぶと、一覧のこの動画の表示だけが更新される。
    public void NotifyChanged()
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    // 動画固有のID
    public Guid Id { get; set; } = Guid.NewGuid();

    // 元動画のフルパス
    public string FilePath { get; set; } = "";

    // FightClip内だけで使う表示名。空欄なら元ファイル名を表示する。
    public string DisplayTitle { get; set; } = "";

    // 自由形式の動画メモ（対戦レビュー等）
    public string Notes { get; set; } = "";

    public string ComboRecipe { get; set; } = "";
    public string StartCondition { get; set; } = "";
    public string Damage { get; set; } = "";

    // 複数タグ（旧データでは空配列として扱う）
    public System.Collections.Generic.List<string> Tags { get; set; } = new();

    // お気に入り
    public bool IsFavorite { get; set; }

    public string TagsDisplay => Tags == null || Tags.Count == 0 ? "" : string.Join("  ·  ", Tags);
    public string FavoriteGlyph => IsFavorite ? "★" : "☆";


    // FightClipが録画して管理しているファイルかどうか
    public bool IsManagedRecording { get; set; }

    // 自動生成サムネイルの保存先
    public string ThumbnailPath { get; set; } = "";

    // フル対戦動画向けの情報
    public string PlayerName { get; set; } = "";
    public string OpponentName { get; set; } = "";
    public string MatchResult { get; set; } = "";
    public DateTime? MatchDate { get; set; }

    public string DisplayName =>
        string.IsNullOrWhiteSpace(DisplayTitle) ? FileName : DisplayTitle;

    // 割り当てられたカテゴリーID
    // nullの場合は未分類
    public Guid? CategoryId { get; set; }

    // 動画ファイル名
    public string FileName =>
        Path.GetFileName(FilePath);

    // 元ファイルが存在するか
    public bool FileExists =>
        !string.IsNullOrWhiteSpace(FilePath)
        && File.Exists(FilePath);
}
