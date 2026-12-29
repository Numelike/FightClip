using System;
using System.IO;
using System.Text.Json;

namespace FightClip;

public sealed class AppSettings
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FightClip");
    public static string SettingsPath => Path.Combine(Folder, "settings.json");
    public int CountdownSeconds { get; set; }
    public bool RecordPcAudio { get; set; } = true;
    public string FfmpegPath { get; set; } = "";
    public double DefaultPlaybackSpeed { get; set; } = 1.0;
    public double DefaultVolume { get; set; } = 100;
    public bool LoopPlayback { get; set; }
    // 再生画面の ←/→ と Shift+←/→ で動く秒数
    public double SeekSeconds { get; set; } = 5;
    public double FineSeekSeconds { get; set; } = 1;
    public string Language { get; set; } = "ja-JP";
    public string RecordingHotKey { get; set; } = "F9";
    // Win32 MOD_* flags: ALT=1, CTRL=2, SHIFT=4, WIN=8
    public int RecordingHotKeyModifiers { get; set; } = 0;

    public static AppSettings Load()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new() : new(); }
        catch { return new(); }
    }
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
    public static string ResolveFfmpeg(string configured = "")
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "FFmpeg", "ffmpeg.exe");
        if (File.Exists(bundled)) return bundled;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        string legacy = @"C:\Tools\ffmpeg-9.1-essentials_build\bin\ffmpeg.exe";
        if (File.Exists(legacy)) return legacy;
        return "ffmpeg";
    }
    public static bool IsFfmpegAvailable(string configured = "")
    {
        string path = ResolveFfmpeg(configured);
        if (Path.IsPathRooted(path)) return File.Exists(path);
        string? env = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(env)) return false;
        foreach (string dir in env.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(dir.Trim(), path + ".exe")) || File.Exists(Path.Combine(dir.Trim(), path))) return true;
        return false;
    }
}
