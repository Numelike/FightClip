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

    public ScreenRecorder(string ffmpegPath = "ffmpeg")
    {
        this.ffmpegPath = string.IsNullOrWhiteSpace(ffmpegPath) ? "ffmpeg" : ffmpegPath;
    }

    private Process? ffmpegProcess;
    private Task<string>? ffmpegErrorTask;
    private Thread? captureThread;
    private Exception? captureException;
    private long framesWritten;
    private volatile bool isRecording;
    private Rectangle captureBounds;
    private string outputPath = "";
    private string videoTempPath = "";
    private string audioTempPath = "";
    private WasapiRecorder? audioRecorder;
    private WaveFileWriter? audioWriter;
    private TaskCompletionSource<bool>? audioStopped;
    private string audioFormatDescription = "未取得";
    private long audioBytesWritten;
    private bool audioInputIsFloat32;
    private readonly object audioLock = new();

    public bool IsRecording => isRecording;

    public Task StartAsync(Rectangle bounds, string filePath, bool recordPcAudio)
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
        captureException = null;
        framesWritten = 0;
        audioBytesWritten = 0;
        audioInputIsFloat32 = false;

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
                    if (!ffmpegProcess.HasExited)
                        ffmpegProcess.StandardInput.Close();
                    ffmpegProcess.WaitForExit(3000);
                    ffmpegProcess.Dispose();
                    ffmpegProcess = null;
                }
            }
            catch { }
            StopAudioCaptureAsync().GetAwaiter().GetResult();
            throw;
        }
    }

    private void StartFfmpeg()
    {
        string arguments =
            "-y -hide_banner -loglevel error " +
            "-f rawvideo -pixel_format bgr24 " +
            $"-video_size {captureBounds.Width}x{captureBounds.Height} " +
            $"-framerate {FrameRate} -i - -an " +
            // yuv420p requires even dimensions. Pad odd-sized selections instead of failing.
            "-vf \"pad=ceil(iw/2)*2:ceil(ih/2)*2\" " +
            "-c:v mpeg4 -q:v 3 -pix_fmt yuv420p " +
            $"-r {FrameRate} \"{videoTempPath}\"";

        ProcessStartInfo startInfo = new()
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        ffmpegProcess = Process.Start(startInfo)
            ?? throw new InvalidOperationException("FFmpegを起動できませんでした。");
        ffmpegErrorTask = ffmpegProcess.StandardError.ReadToEndAsync();
    }

    private void StartAudioCapture()
    {
        audioRecorder = new WasapiRecorderBuilder()
            .WithLoopbackCapture()
            .WithMmcssThreadPriority("Audio")
            .Build();

        WaveFormat inputFormat = audioRecorder.WaveFormat;
        audioFormatDescription = inputFormat.ToString();
        audioInputIsFloat32 = inputFormat.BitsPerSample == 32 &&
            (inputFormat.Encoding == WaveFormatEncoding.IeeeFloat ||
             inputFormat.ToString().Contains("IEEE_FLOAT", StringComparison.OrdinalIgnoreCase));

        // WASAPI loopback often returns 32-bit IEEE-float samples. Convert them
        // to ordinary 16-bit PCM WAV for reliable FFmpeg compatibility.
        WaveFormat outputFormat = audioInputIsFloat32
            ? new WaveFormat(inputFormat.SampleRate, 16, inputFormat.Channels)
            : inputFormat;
        audioWriter = new WaveFileWriter(audioTempPath, outputFormat);
        audioStopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        audioRecorder.DataAvailable += (buffer, flags, devicePosition, qpcPosition) =>
        {
            lock (audioLock)
            {
                if (audioWriter == null || buffer.Length == 0)
                    return;

                if (audioInputIsFloat32)
                {
                    ReadOnlySpan<byte> source = buffer;
                    int sampleCount = source.Length / sizeof(float);
                    byte[] pcm = new byte[sampleCount * sizeof(short)];
                    for (int i = 0; i < sampleCount; i++)
                    {
                        float sample = BitConverter.ToSingle(source.Slice(i * sizeof(float), sizeof(float)));
                        if (float.IsNaN(sample) || float.IsInfinity(sample)) sample = 0;
                        sample = Math.Clamp(sample, -1.0f, 1.0f);
                        short value = (short)Math.Round(sample * (sample < 0 ? 32768.0 : 32767.0));
                        BitConverter.TryWriteBytes(pcm.AsSpan(i * sizeof(short), sizeof(short)), value);
                    }
                    audioWriter.Write(pcm, 0, pcm.Length);
                    Interlocked.Add(ref audioBytesWritten, pcm.Length);
                }
                else
                {
                    audioWriter.Write(buffer);
                    Interlocked.Add(ref audioBytesWritten, buffer.Length);
                }
            }
        };

        audioRecorder.RecordingStopped += (_, args) =>
        {
            if (args.Exception != null)
                audioStopped.TrySetException(args.Exception);
            else
                audioStopped.TrySetResult(true);
        };
        audioRecorder.StartRecording();
    }

    private void CaptureLoop()
    {
        if (ffmpegProcess == null)
            return;

        Stream stream = ffmpegProcess.StandardInput.BaseStream;
        int rowBytes = checked(captureBounds.Width * 3);
        int frameSize = checked(rowBytes * captureBounds.Height);
        byte[] buffer = new byte[frameSize];
        long frameInterval = Stopwatch.Frequency / FrameRate;
        Stopwatch stopwatch = Stopwatch.StartNew();

        try
        {
            using Bitmap bitmap = new(captureBounds.Width, captureBounds.Height, PixelFormat.Format24bppRgb);
            using Graphics graphics = Graphics.FromImage(bitmap);
            while (isRecording)
            {
                long frameStart = stopwatch.ElapsedTicks;
                graphics.CopyFromScreen(captureBounds.Left, captureBounds.Top, 0, 0, captureBounds.Size);
                BitmapData bitmapData = bitmap.LockBits(
                    new Rectangle(0, 0, captureBounds.Width, captureBounds.Height),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format24bppRgb);
                try
                {
                    for (int y = 0; y < captureBounds.Height; y++)
                    {
                        IntPtr rowPointer = IntPtr.Add(bitmapData.Scan0, y * bitmapData.Stride);
                        Marshal.Copy(rowPointer, buffer, y * rowBytes, rowBytes);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(bitmapData);
                }

                stream.Write(buffer, 0, buffer.Length);
                Interlocked.Increment(ref framesWritten);
                long nextFrameTime = frameStart + frameInterval;
                while (isRecording && stopwatch.ElapsedTicks < nextFrameTime)
                    Thread.SpinWait(100);
            }
        }
        catch (Exception ex)
        {
            captureException = ex;
            isRecording = false;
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

        Exception? audioException = null;
        try
        {
            await StopAudioCaptureAsync();
        }
        catch (Exception ex)
        {
            audioException = ex;
        }

        string ffmpegError = "";
        if (ffmpegProcess != null)
        {
            try
            {
                if (!ffmpegProcess.HasExited)
                    ffmpegProcess.StandardInput.Close();
                await ffmpegProcess.WaitForExitAsync();
                if (ffmpegErrorTask != null)
                    ffmpegError = await ffmpegErrorTask;

                if (captureException != null)
                    throw new InvalidOperationException("画面キャプチャ中にエラーが発生しました。", captureException);
                if (ffmpegProcess.ExitCode != 0)
                    throw new InvalidOperationException(
                        $"FFmpegが終了コード {ffmpegProcess.ExitCode} で終了しました。\n{ffmpegError}");
            }
            finally
            {
                ffmpegProcess.Dispose();
                ffmpegProcess = null;
                ffmpegErrorTask = null;
            }
        }

        if (audioException != null)
            throw new InvalidOperationException("PC音声の録音に失敗しました。", audioException);

        if (!string.IsNullOrEmpty(audioTempPath))
            await MuxAudioAsync(ffmpegError);

        long outputBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        if (outputBytes <= 258)
            throw new InvalidOperationException(
                $"録画ファイルが正常に生成されませんでした。\n保存先: {outputPath}\nFFmpeg実行パス: {ffmpegPath}\n録画範囲: {captureBounds.Width}x{captureBounds.Height}\n書き込みフレーム数: {Interlocked.Read(ref framesWritten)}\n音声形式: {audioFormatDescription}\n音声データ書き込み量: {Interlocked.Read(ref audioBytesWritten)} bytes\n映像一時ファイル: {GetFileSize(videoTempPath)} bytes\n音声WAV: {GetFileSize(audioTempPath)} bytes\n出力ファイルサイズ: {outputBytes} bytes\nFFmpeg出力: {ffmpegError}");
    }

    private static long GetFileSize(string path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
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

    private async Task MuxAudioAsync(string videoFfmpegError)
    {
        long videoBytes = GetFileSize(videoTempPath);
        long audioBytes = GetFileSize(audioTempPath);
        long capturedAudioBytes = Interlocked.Read(ref audioBytesWritten);

        if (videoBytes <= 258)
            throw new InvalidOperationException(
                $"映像の一時ファイルが空、または不完全です。\n映像: {videoTempPath} ({videoBytes} bytes)\n録画フレーム数: {Interlocked.Read(ref framesWritten)}\n映像FFmpeg出力: {videoFfmpegError}");

        // Do not let an empty WAV make FFmpeg -shortest produce an empty MP4.
        // Preserve the valid video and report the captured audio byte count.
        if (audioBytes <= 44 || capturedAudioBytes <= 0)
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
            File.Move(videoTempPath, outputPath);
            if (File.Exists(audioTempPath)) File.Delete(audioTempPath);
            return;
        }

        string muxTempPath = outputPath + ".muxing.mp4";
        if (File.Exists(muxTempPath)) File.Delete(muxTempPath);

        string arguments =
            $"-y -hide_banner -loglevel error -i \"{videoTempPath}\" " +
            $"-i \"{audioTempPath}\" -map 0:v:0 -map 1:a:0 " +
            "-c:v copy -c:a aac -b:a 192k -shortest " +
            $"\"{muxTempPath}\"";
        ProcessStartInfo startInfo = new()
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("音声の結合処理を開始できませんでした。");
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string error = await errorTask;
        long muxBytes = GetFileSize(muxTempPath);

        if (process.ExitCode != 0 || muxBytes <= 258)
            throw new InvalidOperationException(
                $"録画した映像と音声を結合できませんでした。\n終了コード: {process.ExitCode}\n結合後ファイル: {muxBytes} bytes\nFFmpeg出力: {error}\n映像一時ファイル: {videoTempPath} ({videoBytes} bytes)\n音声WAV: {audioTempPath} ({audioBytes} bytes)\n音声データ書き込み量: {capturedAudioBytes} bytes\n音声形式: {audioFormatDescription}");

        if (File.Exists(outputPath)) File.Delete(outputPath);
        File.Move(muxTempPath, outputPath);
        if (File.Exists(videoTempPath)) File.Delete(videoTempPath);
        if (File.Exists(audioTempPath)) File.Delete(audioTempPath);
    }

    public void Dispose()
    {
        if (ffmpegProcess != null || audioRecorder != null)
            StopAsync().GetAwaiter().GetResult();
    }
}
