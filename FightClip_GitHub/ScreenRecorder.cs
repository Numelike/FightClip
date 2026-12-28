
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace FightClip;

public class ScreenRecorder : IDisposable
{
    private const int FrameRate = 60;
    private readonly string ffmpegPath;
    public ScreenRecorder(string ffmpegPath = "ffmpeg") { this.ffmpegPath = string.IsNullOrWhiteSpace(ffmpegPath) ? "ffmpeg" : ffmpegPath; }

    private Process? ffmpegProcess;
    private Thread? captureThread;

    private volatile bool isRecording;
    private Rectangle captureBounds;

    private string outputPath = "";
    private string videoTempPath = "";
    private string audioTempPath = "";

    private WasapiRecorder? audioRecorder;
    private WaveFileWriter? audioWriter;
    private TaskCompletionSource<bool>? audioStopped;

    private readonly object audioLock = new();

    public bool IsRecording => isRecording;

    public Task StartAsync(
        Rectangle bounds,
        string filePath,
        bool recordPcAudio)
    {
        if (isRecording || ffmpegProcess != null)
            throw new InvalidOperationException("すでに録画中です。");

        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new ArgumentException("録画範囲が正しくありません。");

        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("保存先が指定されていません。");

        captureBounds = bounds;
        outputPath = filePath;

        string? directory = Path.GetDirectoryName(outputPath);

        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("保存先フォルダーが正しくありません。");

        Directory.CreateDirectory(directory);

        videoTempPath = recordPcAudio
            ? Path.Combine(directory, Guid.NewGuid() + "_video.mp4")
            : outputPath;

        audioTempPath = recordPcAudio
            ? Path.Combine(directory, Guid.NewGuid() + "_audio.wav")
            : "";

        try
        {
            StartFfmpeg();

            if (recordPcAudio)
                StartAudioCapture();

            isRecording = true;

            captureThread = new Thread(CaptureLoop)
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };

            captureThread.Start();

            return Task.CompletedTask;
        }
        catch
        {
            isRecording = false;

            try
            {
                if (ffmpegProcess != null)
                {
                    ffmpegProcess.StandardInput.Close();
                    ffmpegProcess.WaitForExit(3000);
                    ffmpegProcess.Dispose();
                    ffmpegProcess = null;
                }
            }
            catch
            {
            }

            StopAudioCaptureAsync().GetAwaiter().GetResult();

            throw;
        }
    }

    private void StartFfmpeg()
    {
        string arguments =
            "-y " +
            "-loglevel error " +
            "-f rawvideo " +
            "-pixel_format bgr24 " +
            $"-video_size {captureBounds.Width}x{captureBounds.Height} " +
            $"-framerate {FrameRate} " +
            "-i - " +
            "-an " +
            "-c:v libx264 " +
            "-preset ultrafast " +
            "-pix_fmt yuv420p " +
            $"-r {FrameRate} " +
            $"\"{videoTempPath}\"";

        ProcessStartInfo startInfo = new()
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true
        };

        ffmpegProcess = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "FFmpegを起動できませんでした。");
    }

    private void StartAudioCapture()
    {
        audioRecorder = new WasapiRecorderBuilder()
            .WithLoopbackCapture()
            .WithMmcssThreadPriority("Audio")
            .Build();

        audioWriter = new WaveFileWriter(
            audioTempPath,
            audioRecorder.WaveFormat);

        audioStopped = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        audioRecorder.DataAvailable +=
            (buffer, flags, devicePosition, qpcPosition) =>
            {
                lock (audioLock)
                {
                    audioWriter?.Write(buffer);
                }
            };

        audioRecorder.RecordingStopped += (_, args) =>
        {
            if (args.Exception != null)
            {
                audioStopped.TrySetException(args.Exception);
            }
            else
            {
                audioStopped.TrySetResult(true);
            }
        };

        audioRecorder.StartRecording();
    }

    private void CaptureLoop()
    {
        if (ffmpegProcess == null)
            return;

        Stream stream = ffmpegProcess.StandardInput.BaseStream;

        int rowBytes = captureBounds.Width * 3;
        int frameSize = rowBytes * captureBounds.Height;

        byte[] buffer = new byte[frameSize];

        long frameInterval = Stopwatch.Frequency / FrameRate;

        Stopwatch stopwatch = Stopwatch.StartNew();

        try
        {
            using Bitmap bitmap = new(
                captureBounds.Width,
                captureBounds.Height,
                PixelFormat.Format24bppRgb);

            using Graphics graphics = Graphics.FromImage(bitmap);

            while (isRecording)
            {
                long frameStart = stopwatch.ElapsedTicks;

                graphics.CopyFromScreen(
                    captureBounds.Left,
                    captureBounds.Top,
                    0,
                    0,
                    captureBounds.Size);

                BitmapData bitmapData = bitmap.LockBits(
                    new Rectangle(
                        0,
                        0,
                        captureBounds.Width,
                        captureBounds.Height),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format24bppRgb);

                try
                {
                    for (int y = 0; y < captureBounds.Height; y++)
                    {
                        IntPtr rowPointer = IntPtr.Add(
                            bitmapData.Scan0,
                            y * bitmapData.Stride);

                        Marshal.Copy(
                            rowPointer,
                            buffer,
                            y * rowBytes,
                            rowBytes);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(bitmapData);
                }

                stream.Write(buffer, 0, buffer.Length);

                long nextFrameTime = frameStart + frameInterval;

                while (isRecording &&
                       stopwatch.ElapsedTicks < nextFrameTime)
                {
                    Thread.SpinWait(100);
                }
            }
        }
        catch (Exception ex)
        {
            isRecording = false;
            Debug.WriteLine($"録画エラー: {ex}");
        }
    }

    public async Task StopAsync()
    {
        if (ffmpegProcess == null && audioRecorder == null)
            return;

        isRecording = false;

        if (captureThread != null)
        {
            await Task.Run(() => captureThread.Join());
            captureThread = null;
        }

        await StopAudioCaptureAsync();

        if (ffmpegProcess != null)
        {
            try
            {
                ffmpegProcess.StandardInput.Close();

                await ffmpegProcess.WaitForExitAsync();

                if (ffmpegProcess.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        "FFmpegで動画を保存できませんでした。");
                }
            }
            finally
            {
                ffmpegProcess.Dispose();
                ffmpegProcess = null;
            }
        }

        if (!string.IsNullOrEmpty(audioTempPath))
        {
            await MuxAudioAsync();
        }
    }

    private async Task StopAudioCaptureAsync()
    {
        if (audioRecorder == null)
            return;

        WasapiRecorder recorder = audioRecorder;

        try
        {
            recorder.StopRecording();

            if (audioStopped != null)
                await audioStopped.Task;
        }
        finally
        {
            lock (audioLock)
            {
                audioWriter?.Dispose();
                audioWriter = null;
            }

            recorder.Dispose();

            audioRecorder = null;
            audioStopped = null;
        }
    }

    private async Task MuxAudioAsync()
    {
        string arguments =
            "-y " +
            "-loglevel error " +
            $"-i \"{videoTempPath}\" " +
            $"-i \"{audioTempPath}\" " +
            "-map 0:v:0 " +
            "-map 1:a:0 " +
            "-c:v copy " +
            "-c:a aac " +
            "-b:a 192k " +
            "-shortest " +
            $"\"{outputPath}\"";

        ProcessStartInfo startInfo = new()
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "音声の結合処理を開始できませんでした。");

        await process.WaitForExitAsync();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "録画した映像と音声を結合できませんでした。");
        }

        if (File.Exists(videoTempPath))
            File.Delete(videoTempPath);

        if (File.Exists(audioTempPath))
            File.Delete(audioTempPath);
    }

    public void Dispose()
    {
        if (ffmpegProcess != null || audioRecorder != null)
        {
            StopAsync().GetAwaiter().GetResult();
        }
    }
}
