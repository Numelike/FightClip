using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FightClip;

/// <summary>
/// 録画中の一時ファイルの控え。録画の開始時に書き、保存が済むと消す。
/// 起動時に残っていれば、録画中にアプリやPCが落ちたと分かり、続きから動画を仕上げられる。
/// </summary>
public class RecordingEntry
{
    public string OutputPath { get; set; } = "";
    public string VideoPath { get; set; } = "";
    public string AudioPath { get; set; } = "";
    // 録音が映像より先に始まった秒数。
    public double AudioLeadSeconds { get; set; }
    public Guid? CategoryId { get; set; }
    // 録画しているFightClip。別のFightClipが録画中のものに触らないために使う。
    public int ProcessId { get; set; }
    public DateTime ProcessStartTime { get; set; }
}

public static class RecordingRecovery
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FightClip", "Recording");

    /// <summary>控えを書き、そのファイル名を返す。</summary>
    public static string Save(RecordingEntry entry, string? path = null)
    {
        using Process current = Process.GetCurrentProcess();
        entry.ProcessId = current.Id;
        entry.ProcessStartTime = current.StartTime.ToUniversalTime();
        path ??= Path.Combine(Folder, Guid.NewGuid() + ".json");
        JsonStore.Save(path, entry);
        return path;
    }

    public static void Delete(string? path)
    {
        if (path == null) return;
        try
        {
            File.Delete(path);
            File.Delete(path + ".bak");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>落ちたときに残った録画の控えを探す。</summary>
    public static List<(string Path, RecordingEntry Entry)> FindInterrupted()
    {
        var found = new List<(string, RecordingEntry)>();
        if (!Directory.Exists(Folder)) return found;
        foreach (string path in Directory.GetFiles(Folder, "*.json"))
        {
            RecordingEntry? entry;
            try { entry = JsonStore.Load<RecordingEntry>(path, out _); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { continue; }
            if (entry != null && entry.OutputPath != "" && !IsOwnerRunning(entry))
                found.Add((path, entry));
        }
        return found;
    }

    private static bool IsOwnerRunning(RecordingEntry entry)
    {
        try
        {
            using Process owner = Process.GetProcessById(entry.ProcessId);
            return Math.Abs((owner.StartTime.ToUniversalTime() - entry.ProcessStartTime).TotalSeconds) < 1;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        // 状態を確かめられない相手は、動いているものとして触らない。
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    /// <summary>残った一時ファイルから動画を仕上げる。取り込めた映像がなければ false を返す。</summary>
    public static async Task<bool> RestoreAsync(RecordingEntry entry, string ffmpegPath)
    {
        // 仕上げの直後に落ちた場合は、動画がもうできている。
        if (!File.Exists(entry.VideoPath)) return File.Exists(entry.OutputPath);

        await WaitUntilClosedAsync(entry.VideoPath);
        if (!await HasFramesAsync(entry.VideoPath, ffmpegPath))
        {
            // 録画の開始直後に落ちて、1コマも書かれていないものは片付ける。
            if (new FileInfo(entry.VideoPath).Length > 64 * 1024)
                throw new InvalidDataException("映像を読み取れませんでした。");
            File.Delete(entry.VideoPath);
            if (entry.AudioPath != "") File.Delete(entry.AudioPath);
            return false;
        }
        await FinishAsync(entry.VideoPath, entry.AudioPath, entry.AudioLeadSeconds, entry.OutputPath, ffmpegPath);
        return true;
    }

    // アプリだけが落ちると、FFmpegが少しの間、映像の書き込みを続けていることがある。
    private static async Task WaitUntilClosedAsync(string path)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException) when (i < 20)
            {
                await Task.Delay(500);
            }
        }
    }

    private static async Task<bool> HasFramesAsync(string path, string ffmpegPath)
    {
        (int exitCode, _) = await RunAsync(ffmpegPath,
            $"-v error -xerror -i \"{path}\" -map 0:v:0 -frames:v 1 -f null -");
        return exitCode == 0;
    }

    /// <summary>
    /// 録画中の形式の映像と音声から、ふつうのmp4を作って一時ファイルを消す。
    /// audioPath が空か、見出しだけのファイルなら、音声なしの動画にする。
    /// </summary>
    public static async Task FinishAsync(
        string videoPath, string audioPath, double audioLeadSeconds, string outputPath, string ffmpegPath)
    {
        bool hasAudio = audioPath != "" && File.Exists(audioPath) && new FileInfo(audioPath).Length > 1024;
        string tempPath = outputPath + ".muxing.mp4";
        string lead = audioLeadSeconds.ToString("0.######", CultureInfo.InvariantCulture);

        // 音声の長さの記録は途中で落ちると古いままなので、ファイルの終わりまで読む。
        // apad で音声の不足を補い、-shortest で映像の長さに合わせる。映像は途中で切れない。
        string arguments = $"-y -hide_banner -loglevel error -i \"{videoPath}\" " + (hasAudio
            ? $"-ignore_length 1 -ss {lead} -i \"{audioPath}\" -map 0:v:0 -map 1:a:0 " +
              "-c:v copy -af apad -c:a aac -b:a 192k -shortest "
            : "-map 0:v:0 -c:v copy ") + $"\"{tempPath}\"";
        (int exitCode, string error) = await RunAsync(ffmpegPath, arguments);

        if (exitCode == 0 && File.Exists(tempPath) && new FileInfo(tempPath).Length > 258)
        {
            File.Move(tempPath, outputPath, true);
            File.Delete(videoPath);
        }
        else
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (hasAudio)
                throw new InvalidOperationException(
                    $"録画した映像と音声を結合できませんでした。\n終了コード: {exitCode}\nFFmpeg出力: {error}\n" +
                    $"映像一時ファイル: {videoPath}\n音声WAV: {audioPath}");
            // 録画中の形式のままでも再生はできるので、空き容量不足などで作り直せないときはそのまま使う。
            File.Move(videoPath, outputPath, true);
        }
        if (audioPath != "") File.Delete(audioPath);
    }

    private static async Task<(int ExitCode, string Error)> RunAsync(string ffmpegPath, string arguments)
    {
        using Process process = Process.Start(new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("FFmpegを起動できませんでした。");
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, error);
    }
}
