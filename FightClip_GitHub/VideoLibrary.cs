
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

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

    // 動画情報を読み込む
    public void Load()
    {
        if (!File.Exists(filePath))
            return;

        string json = File.ReadAllText(filePath);

        var loadedVideos =
            JsonSerializer.Deserialize<ObservableCollection<VideoItem>>(json);

        if (loadedVideos == null)
            return;

        Videos.Clear();

        foreach (VideoItem video in loadedVideos)
        {
            Videos.Add(video);
        }
    }

    // 動画情報を保存する
    public void Save()
    {
        string? directory = Path.GetDirectoryName(filePath);

        if (directory != null)
        {
            Directory.CreateDirectory(directory);
        }

        var options = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        string json = JsonSerializer.Serialize(Videos, options);

        File.WriteAllText(filePath, json);
    }
}
