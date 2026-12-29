using System;
using System.IO;
using System.Text.Json;

namespace FightClip;

/// <summary>
/// JSONデータを安全に読み書きする。
/// 保存は一時ファイル経由で行い、直前の内容を .bak に残す。
/// 読み込めないファイルは上書きせず .corrupt-日時 として退避し、.bak から復元する。
/// </summary>
public static class JsonStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static void Save<T>(string path, T value)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, WriteOptions);
        string tempPath = path + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(json, 0, json.Length);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
            File.Replace(tempPath, path, path + ".bak", ignoreMetadataErrors: true);
        else
            File.Move(tempPath, path);
    }

    /// <summary>
    /// 初回起動などでファイルがなければ null を返す。
    /// バックアップから復元した場合は restored が true になる。
    /// 本体が使用中などで開けない場合や、復元できない場合は例外を投げる。
    /// </summary>
    public static T? Load<T>(string path, out bool restored) where T : class
    {
        restored = false;
        string backupPath = path + ".bak";
        JsonException? damage = null;

        if (File.Exists(path))
        {
            try
            {
                return Parse<T>(path);
            }
            catch (JsonException ex)
            {
                damage = ex;
                Quarantine(path);
            }
        }

        if (File.Exists(backupPath))
        {
            try
            {
                T value = Parse<T>(backupPath);
                File.Copy(backupPath, path);
                restored = true;
                return value;
            }
            catch (JsonException)
            {
                Quarantine(backupPath);
                throw;
            }
        }

        if (damage != null)
            throw damage;
        return null;
    }

    private static void Quarantine(string path)
        => File.Move(path, $"{path}.corrupt-{DateTime.Now:yyyyMMdd_HHmmss_fff}");

    private static T Parse<T>(string path) where T : class
        => JsonSerializer.Deserialize<T>(File.ReadAllText(path))
           ?? throw new JsonException("データが空です: " + path);
}
