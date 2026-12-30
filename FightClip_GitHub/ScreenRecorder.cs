using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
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
    private RecordingEntry recoveryEntry = new();
    private string? recoveryPath;
    private long audioFlushedFrames;
    private WasapiRecorder? audioRecorder;
    private WaveFileWriter? audioWriter;
    private Exception? audioCaptureException;
    private long audioStartTime;
    private long audioFramesWritten;
    private int audioOutputSampleRate;
    private int audioOutputBlockAlign;
    private long firstVideoFrameTime;
    private string audioFormatDescription = "未取得";
    private long audioBytesWritten;
    private bool audioInputIsFloat32;
    private readonly object audioLock = new();

    public bool IsRecording => isRecording;

    /// <summary>録画は保存できたが、利用者に伝えるべき問題があった場合の説明。</summary>
    public string? Warning { get; private set; }

    /// <summary>
    /// 録画の途中で画面の取り込みが続けられなくなったときに、取り込みスレッドから呼ばれる。
    /// 受け取った側が StopAsync を呼ぶと、そこまでの録画が保存される。
    /// </summary>
    public event Action<Exception>? CaptureFailed;

    // WASAPIのQPC時刻と同じ100ナノ秒単位の現在時刻。
    private static long Now()
        => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));

    public Task StartAsync(Rectangle bounds, string filePath, bool recordPcAudio, Guid? categoryId = null)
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
        videoTempPath = Path.Combine(directory, Guid.NewGuid() + "_video.mp4");
        audioTempPath = recordPcAudio
            ? Path.Combine(directory, Guid.NewGuid() + "_audio.wav")
            : "";
        captureException = null;
        framesWritten = 0;
        audioBytesWritten = 0;
        audioInputIsFloat32 = false;
        audioCaptureException = null;
        audioFramesWritten = 0;
        audioFlushedFrames = 0;
        Interlocked.Exchange(ref firstVideoFrameTime, 0);
        Warning = null;

        try
        {
            recoveryEntry = new RecordingEntry
            {
                OutputPath = outputPath,
                VideoPath = videoTempPath,
                AudioPath = audioTempPath,
                CategoryId = categoryId
            };
            SaveRecoveryEntry();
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
            try { CloseAudioCapture(); } catch { }
            DeleteRecoveryFiles();
            throw;
        }
    }

    private void StartFfmpeg()
    {
        string arguments =
            "-y -hide_banner -loglevel error " +
            // フレームが届いた実時刻を使う。取り込みが60fpsに届かなくても、
            // 不足分は直前のフレームで補われ、録画の長さは実時間と一致する。
            "-use_wallclock_as_timestamps 1 " +
            "-f rawvideo -pixel_format bgr24 " +
            $"-video_size {captureBounds.Width}x{captureBounds.Height} " +
            $"-framerate {FrameRate} -i - -an " +
            // yuv420p requires even dimensions. Pad odd-sized selections instead of failing.
            "-vf \"pad=ceil(iw/2)*2:ceil(ih/2)*2\" " +
            "-c:v mpeg4 -q:v 3 -pix_fmt yuv420p " +
            $"-fps_mode cfr -r {FrameRate} " +
            // ふつうのmp4は停止時に完成するため、途中で落ちると開けない。
            // 1秒ごとに区切って書き、落ちても直前まで残るようにする。停止時にふつうのmp4へ直す。
            "-movflags +empty_moov+default_base_moof -frag_duration 1000000 -flush_packets 1 " +
            $"\"{videoTempPath}\"";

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
        audioOutputSampleRate = outputFormat.SampleRate;
        audioOutputBlockAlign = outputFormat.BlockAlign;

        audioRecorder.DataAvailable += (buffer, flags, devicePosition, qpcPosition) =>
        {
            lock (audioLock)
            {
                if (audioWriter == null || buffer.Length == 0)
                    return;

                // PC音声が無音の間はデータが届かないことがあるため、
                // 録音時刻と書き込み済みの長さの差を無音で埋める。
                long packetFrames = buffer.Length / inputFormat.BlockAlign;
                long arrivalTime = Now();
                long packetTime = arrivalTime - packetFrames * 10_000_000 / inputFormat.SampleRate;
                bool timestampValid = (flags & AudioClientBufferFlags.TimestampError) == 0 &&
                    qpcPosition > 0 && Math.Abs(arrivalTime - qpcPosition) < 20_000_000;
                if (timestampValid)
                    packetTime = qpcPosition;
                // 時刻が不正なときは到着の遅れを無音と誤認しないよう、許容差を広げる。
                PadAudioUntil(packetTime, timestampValid ? 40 : 250);
                audioFramesWritten += packetFrames;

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

                // 途中で落ちても音声が残るよう、約1秒ごとにファイルへ書き出す。
                if (audioFramesWritten - audioFlushedFrames >= audioOutputSampleRate)
                {
                    audioWriter.Flush();
                    audioFlushedFrames = audioFramesWritten;
                }
            }
        };

        audioRecorder.RecordingStopped += (_, args) => audioCaptureException = args.Exception;
        audioStartTime = Now();
        audioRecorder.StartRecording();
    }

    // audioLock を保持した状態で呼び出す。
    private void PadAudioUntil(long time, int toleranceMilliseconds)
    {
        if (audioWriter == null)
            return;

        long targetFrames = (long)((time - audioStartTime) / 10_000_000.0 * audioOutputSampleRate);
        long missingFrames = targetFrames - audioFramesWritten;
        if (missingFrames <= (long)audioOutputSampleRate * toleranceMilliseconds / 1000)
            return;

        byte[] silence = new byte[audioOutputSampleRate / 10 * audioOutputBlockAlign];
        long remainingBytes = missingFrames * audioOutputBlockAlign;
        while (remainingBytes > 0)
        {
            int count = (int)Math.Min(silence.Length, remainingBytes);
            audioWriter.Write(silence, 0, count);
            remainingBytes -= count;
        }
        audioFramesWritten = targetFrames;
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
                // 最初のフレームをFFmpegが受け取った時刻が、映像の0秒になる。
                if (Interlocked.Increment(ref framesWritten) == 1)
                {
                    Interlocked.Exchange(ref firstVideoFrameTime, Now());
                    if (audioTempPath != "")
                        _ = Task.Run(SaveRecoveryEntry);
                }
                long nextFrameTime = frameStart + frameInterval;
                while (isRecording && stopwatch.ElapsedTicks < nextFrameTime)
                    Thread.SpinWait(100);
            }
        }
        catch (Exception ex)
        {
            captureException = ex;
            isRecording = false;
            CaptureFailed?.Invoke(ex);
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

        // 音声の終了処理に失敗しても、映像の保存は続ける。
        try
        {
            await Task.Run(CloseAudioCapture);
        }
        catch (Exception ex)
        {
            audioCaptureException ??= ex;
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

                if (ffmpegProcess.ExitCode != 0)
                    throw new InvalidOperationException(
                        $"FFmpegが終了コード {ffmpegProcess.ExitCode} で終了しました。\n{ffmpegError}", captureException);
                // 1コマでも取り込めていれば、そこまでの映像は使えるので保存を続ける。
                if (captureException != null && Interlocked.Read(ref framesWritten) == 0)
                {
                    DeleteRecoveryFiles();
                    throw new InvalidOperationException(
                        "画面を取り込めませんでした。\n" + captureException.Message, captureException);
                }
            }
            finally
            {
                ffmpegProcess.Dispose();
                ffmpegProcess = null;
                ffmpegErrorTask = null;
            }
        }

        if (captureException != null)
            Warning = "画面を取り込めなくなったため、録画が途中で止まりました。\n" +
                "止まるまでの録画は保存し、ライブラリに登録しました。\n" +
                "続きを録画するには、もう一度録画を開始してください。\n\n" +
                captureException.Message;
        else if (audioCaptureException != null)
            Warning = "録画中にPC音声の録音が止まりました。止まった後の部分は無音で保存されています。\n" +
                audioCaptureException.Message;

        // 一度も音が鳴らなかった場合は、音声なしの動画として保存する。
        if (audioTempPath != "" && Interlocked.Read(ref audioBytesWritten) == 0)
        {
            File.Delete(audioTempPath);
            audioTempPath = "";
        }
        if (GetFileSize(videoTempPath) > 0)
            await RecordingRecovery.FinishAsync(
                videoTempPath, audioTempPath, AudioLeadSeconds, outputPath, ffmpegPath);

        long outputBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        if (outputBytes <= 258)
            throw new InvalidOperationException(
                $"録画ファイルが正常に生成されませんでした。\n保存先: {outputPath}\nFFmpeg実行パス: {ffmpegPath}\n録画範囲: {captureBounds.Width}x{captureBounds.Height}\n書き込みフレーム数: {Interlocked.Read(ref framesWritten)}\n音声形式: {audioFormatDescription}\n音声データ書き込み量: {Interlocked.Read(ref audioBytesWritten)} bytes\n映像一時ファイル: {GetFileSize(videoTempPath)} bytes\n音声WAV: {GetFileSize(audioTempPath)} bytes\n出力ファイルサイズ: {outputBytes} bytes\nFFmpeg出力: {ffmpegError}");

        // 途中で失敗したときは控えを残し、次に起動したときにもう一度仕上げる。
        lock (recoveryLock)
        {
            RecordingRecovery.Delete(recoveryPath);
            recoveryPath = null;
        }
    }

    private readonly object recoveryLock = new();

    // 録音は映像より少し先に始まるので、結合のときにその差を切り落として頭をそろえる。
    private double AudioLeadSeconds => audioTempPath == "" ? 0 : Math.Max(0,
        (Interlocked.Read(ref firstVideoFrameTime) - audioStartTime) / 10_000_000.0);

    // 控えを書けなくても、録画は続ける。
    private void SaveRecoveryEntry()
    {
        lock (recoveryLock)
        {
            try
            {
                if (Interlocked.Read(ref firstVideoFrameTime) != 0)
                {
                    // 保存が済んで控えを消した後なら、書き直さない。
                    if (recoveryPath == null) return;
                    recoveryEntry.AudioLeadSeconds = AudioLeadSeconds;
                }
                recoveryPath = RecordingRecovery.Save(recoveryEntry, recoveryPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void DeleteRecoveryFiles()
    {
        lock (recoveryLock)
        {
            RecordingRecovery.Delete(recoveryPath);
            recoveryPath = null;
        }
        try
        {
            File.Delete(videoTempPath);
            if (audioTempPath != "") File.Delete(audioTempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static long GetFileSize(string path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    private void CloseAudioCapture()
    {
        WasapiRecorder? recorder = audioRecorder;
        audioRecorder = null;
        try
        {
            // Dispose は録音スレッドの終了まで待つ。
            recorder?.Dispose();
        }
        finally
        {
            lock (audioLock)
            {
                try
                {
                    // 一度も音が鳴らなかった場合は、音声なしの動画として保存する。
                    if (Interlocked.Read(ref audioBytesWritten) > 0)
                        PadAudioUntil(Now(), 0);
                }
                finally
                {
                    audioWriter?.Dispose();
                    audioWriter = null;
                }
            }
        }
    }

    public void Dispose()
    {
        if (ffmpegProcess != null || audioRecorder != null)
            StopAsync().GetAwaiter().GetResult();
    }
}
