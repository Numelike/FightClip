using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FightClip;

public static class ClipLibrary
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
        "FightClip", "clips.json");

    public static List<ClipItem> Load()
    {
        if (!File.Exists(FilePath)) return new List<ClipItem>();
        try { return JsonSerializer.Deserialize<List<ClipItem>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new List<ClipItem>(); }
    }

    public static void Save(IEnumerable<ClipItem> clips)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(clips, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void Add(ClipItem clip)
    {
        var clips = Load();
        clips.Add(clip);
        Save(clips);
    }

    public static List<ClipItem> ForVideo(Guid id) => Load().Where(x => x.SourceVideoId == id).ToList();
}
