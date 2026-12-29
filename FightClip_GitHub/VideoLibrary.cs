
using System;
using System.Collections.ObjectModel;
using System.IO;

namespace FightClip;

public class VideoLibrary
{
    private readonly string filePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FightClip",
        "videos.json");

    // 登録されている動画
    public ObservableCollection<VideoItem> Videos { get; private set; }
        = new();

    // 動画情報を読み込む。バックアップから復元した場合は true を返す。
    public bool Load()
    {
        var loadedVideos =
            JsonStore.Load<ObservableCollection<VideoItem>>(filePath, out bool restored);

        if (loadedVideos == null)
            return false;

        Videos.Clear();

        foreach (VideoItem video in loadedVideos)
        {
            Videos.Add(video);
        }

        return restored;
    }

    // 動画情報を保存する
    public void Save() => JsonStore.Save(filePath, Videos);
}
