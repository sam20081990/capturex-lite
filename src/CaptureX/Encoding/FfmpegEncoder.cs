using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using CaptureX.Models;

namespace CaptureX.Encoding
{
    /// <summary>
    /// Screen-Recorder-Pro does not write its own video/audio codec - that would mean
    /// re-implementing HEVC/AV1/FLAC/ALAC from scratch. Instead, like most modern
    /// screen recorders, it streams raw BGRA frames and raw float PCM audio into a
    /// bundled ffmpeg.exe over two named pipes and lets ffmpeg do the (lossless)
    /// encoding and muxing. See /README.md for where to obtain ffmpeg.exe.
    /// </summary>
    public sealed class FfmpegEncoder : IDisposable
    {
        private Process? _ffmpeg;
        private NamedPipeServerStream? _videoPipe;
        private NamedPipeServerStream? _audioPipe;
        private readonly string _videoPipeName = "capturex_video_" + Guid.NewGuid().ToString("N");
        private readonly string _audioPipeName = "capturex_audio_" + Guid.NewGuid().ToString("N");
        private readonly string _ffmpegPath;

        public FfmpegEncoder(string ffmpegPath)
        {
            _ffmpegPath = ffmpegPath;
        }

        private readonly System.Text.StringBuilder _ffmpegLog = new();
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly SemaphoreSlim _audioWriteGate = new(1, 1);
        private readonly SemaphoreSlim _videoWriteGate = new(1, 1);
        private readonly TaskCompletionSource<bool> _audioConnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _stopGate = new(1, 1);
        private int _stopped;

        public async Task StartAsync(RecordingOptions options, int width, int height, int sampleRate, int channels, string outputFile)
        {
            // Explicit, generous buffer sizes: a single raw BGRA frame at 1920x1200 is
            // ~9MB, and 4K is ~33MB. The unspecified/default pipe buffer size .NET was
            // using before is far smaller than that, which is a real way for a large
            // transfer to fail outright (not just queue up) if ffmpeg is momentarily busy
            // encoding rather than draining the pipe. 64MB comfortably covers a full 4K
            // BGRA frame; 4MB is generous for the much smaller audio chunks.
            const int VideoPipeBufferBytes = 1024 * 1024;
            const int AudioPipeBufferBytes = 256 * 1024;

            _videoPipe = new NamedPipeServerStream(_videoPipeName, PipeDirection.Out, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, VideoPipeBufferBytes, VideoPipeBufferBytes);
            _audioPipe = new NamedPipeServerStream(_audioPipeName, PipeDirection.Out, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, AudioPipeBufferBytes, AudioPipeBufferBytes);

            string args = BuildArguments(options, width, height, sampleRate, channels, outputFile);

            _ffmpeg = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = _ffmpegPath,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardInput = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true, // A GUI app (no console)
                    // launching a console app like ffmpeg without redirecting BOTH stdio
                    // streams can cause the child to hang indefinitely the instant it
                    // writes anything to an unredirected stdout - there's no valid console
                    // handle for it to write to. This matches the exact symptom reported:
                    // ffmpeg prints its startup banner (which goes to stderr, so we saw it)
                    // then silently freezes before ever reaching the point of opening the
                    // input pipes, well within what should be a near-instant step.
                    CreateNoWindow = true
                }
            };
            _ffmpeg.Start();
            // Compressing video can use every processor. Let the screen, the sound and the app
            // being recorded go first, or the recording stutters on slower PCs.
            try { _ffmpeg.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }

            // Keep reading both of ffmpeg's outputs, or it stops once they fill up. Its normal
            // output isn't needed; its messages are kept for error reports.
            DrainOnOwnThread(_ffmpeg.StandardOutput, null);
            DrainOnOwnThread(_ffmpeg.StandardError, line => { lock (_ffmpegLog) { _ffmpegLog.AppendLine(line); } });

            // Wait for the video pipe only, then let FFmpeg open the audio input in the
            // background. This preserves the existing deadlock fix.
            var videoConnectTask = _videoPipe!.WaitForConnectionAsync();
            var videoTimeoutTask = Task.Delay(TimeSpan.FromSeconds(20));
            var videoCompleted = await Task.WhenAny(videoConnectTask, videoTimeoutTask);
            if (videoCompleted == videoTimeoutTask || !videoConnectTask.IsCompletedSuccessfully)
            {
                string ffmpegOutput;
                lock (_ffmpegLog) { ffmpegOutput = _ffmpegLog.ToString(); }
                bool exited = false;
                int exitCode = -1;
                try
                {
                    exited = _ffmpeg.HasExited;
                    if (exited) exitCode = _ffmpeg.ExitCode;
                }
                catch { }
                string exitInfo = exited
                    ? $"ffmpeg exited immediately (code {exitCode})."
                    : "ffmpeg did not connect to the video capture pipe within 20 seconds.";
                string tail = ffmpegOutput.Length > 1200 ? ffmpegOutput[^1200..] : ffmpegOutput;
                _lifetimeCts.Cancel();
                try { if (!_ffmpeg.HasExited) _ffmpeg.Kill(); } catch { }
                _ = videoConnectTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw new InvalidOperationException($"Failed to start the encoder: {exitInfo}\n\nffmpeg output:\n{tail}");
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await _audioPipe!.WaitForConnectionAsync(_lifetimeCts.Token);
                    MarkAudioConnected();
                }
                catch { }
            }, _lifetimeCts.Token);
        }

        /// <summary>
        /// Reads one of ffmpeg's outputs until ffmpeg closes it, on a thread of its own.
        /// Windows can't read these pipes asynchronously, so ReadLineAsync holds a thread pool
        /// thread for the whole recording. The pool starts with one thread per processor and
        /// adds more only every few seconds, so on a PC with few processors that left nothing
        /// to pass on the picture and sound, which then stood still for seconds.
        /// </summary>
        private static void DrainOnOwnThread(System.IO.StreamReader output, Action<string>? onLine)
        {
            new Thread(() =>
            {
                try
                {
                    while (output.ReadLine() is { } line) onLine?.Invoke(line);
                }
                catch (Exception) { /* ffmpeg was closed - nothing more to read */ }
            }) { IsBackground = true, Name = "ffmpeg output" }.Start();
        }

        private string BuildAv1Arguments()
        {
            // Standard CaptureX uses compressed AV1 for practical file sizes and
            // real-time recording. Prefer NVIDIA hardware AV1 when available; otherwise
            // use the real-time SVT-AV1 fallback. Lossless encoding is intentionally not
            // part of the standard profile and can be introduced later for Pro.
            if (CanUseNvencAv1())
                return "-c:v av1_nvenc -preset p4 -rc vbr -cq 23 -b:v 0 -pix_fmt yuv420p";

            return "-c:v libsvtav1 -preset 10 -crf 23 -pix_fmt yuv420p";
        }

        private bool CanUseNvencAv1()
        {
            try
            {
                using var probe = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = _ffmpegPath,
                        Arguments = "-hide_banner -loglevel error -f lavfi -i color=c=black:s=128x128:r=1 -frames:v 1 -c:v av1_nvenc -preset p4 -rc vbr -cq 23 -b:v 0 -f null \"NUL\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true
                    }
                };
                probe.Start();
                if (!probe.WaitForExit(4000))
                {
                    try { probe.Kill(entireProcessTree: true); } catch { }
                    return false;
                }
                return probe.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        private string BuildArguments(RecordingOptions options, int width, int height, int sampleRate, int channels, string outputFile)
        {
            // Standard CaptureX records compressed video for manageable file sizes while
            // keeping real-time encoding practical. The enum names retain their historical
            // suffix for source compatibility; the actual encoding profiles are compressed.
            string videoCodecArgs = options.VideoCodec switch
            {
                VideoCodecOption.H264_Lossless => "-c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p",
                // Slower presets can't keep up with a live screen on 4 processors, and their
                // files are hardly smaller.
                VideoCodecOption.HEVC_Lossless => "-c:v libx265 -preset superfast -crf 22 -pix_fmt yuv420p",
                VideoCodecOption.AV1_Lossless => BuildAv1Arguments(),
                _ => throw new InvalidOperationException("No video codec selected.")
            };

            // Keep audio compressed as well so long recordings remain practical in size.
            // AAC is broadly compatible with MP4 and MKV and is inexpensive to encode.
            string audioCodecArgs = "-c:a aac -b:a 192k";

            return
                $"-y " +
                $"-f rawvideo -pix_fmt bgra -video_size {width}x{height} -framerate {options.FrameRate} -i \\\\.\\pipe\\{_videoPipeName} " +
                    $"-f f32le -ar {sampleRate} -ac {channels} -i \\\\.\\pipe\\{_audioPipeName} " +
                // H.264 and HEVC refuse odd sizes, so drop the last row or column if needed.
                $"-vf crop=trunc(iw/2)*2:trunc(ih/2)*2 {videoCodecArgs} " +
                // Captured sound reaches ffmpeg about 0.14 s after the picture (see
                // AudioCaptureService.SteadySampleProvider), so line the two up again.
                $"-af atrim=start=0.14,asetpts=PTS-STARTPTS {audioCodecArgs} " +
                $"-fps_mode cfr \"{outputFile}\"";
        }

        public async Task WriteVideoFrameAsync(byte[] bgraFrame, CancellationToken ct = default)
        {
            if (_videoPipe is not { IsConnected: true }) return;

            // Never ask Windows to service one enormous asynchronous named-pipe write.
            // At 4K BGRA a single frame is ~33 MB, and PipeStream.WriteAsync can fail with
            // ERROR_NOT_ENOUGH_MEMORY / "Insufficient system resources" when the OS has to
            // pin/manage that whole transfer at once. Chunking keeps each kernel operation
            // small while preserving the exact byte stream FFmpeg expects.
            await _videoWriteGate.WaitAsync(ct);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
                const int ChunkBytes = 256 * 1024;
                for (int offset = 0; offset < bgraFrame.Length; offset += ChunkBytes)
                {
                    int count = Math.Min(ChunkBytes, bgraFrame.Length - offset);
                    await _videoPipe.WriteAsync(bgraFrame.AsMemory(offset, count), linked.Token);
                }
            }
            finally
            {
                _videoWriteGate.Release();
            }
        }

        public async Task WriteAudioSamplesAsync(byte[] pcmFloat, CancellationToken ct = default)
        {
            // Audio callbacks arrive from NAudio independently of the video loop. Multiple
            // overlapping NamedPipe WriteAsync operations are not a valid way to feed one
            // pipe and were the direct cause of the earlier "Insufficient system resources"
            // / "pipe has been ended" failures. Serialize every audio write.
            await _audioWriteGate.WaitAsync(ct);
            try
            {
                if (_audioPipe == null) return;

                // FFmpeg opens the raw-video input first. Once the first video frame has been
                // written it proceeds to the audio input. Keep the first audio blocks instead
                // of silently dropping them while that connection is being established.
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
                try
                {
                    await _audioConnected.Task.WaitAsync(TimeSpan.FromSeconds(30), linked.Token);
                }
                catch (TimeoutException)
                {
                    string log;
                    lock (_ffmpegLog) { log = _ffmpegLog.ToString(); }
                    throw new InvalidOperationException("The video encoder did not start within 30 seconds.\n\n" +
                        (log.Length > 1200 ? log[^1200..] : log));
                }
                if (!_audioPipe.IsConnected) return;
                await _audioPipe.WriteAsync(pcmFloat, linked.Token);
            }
            finally
            {
                _audioWriteGate.Release();
            }
        }

        private void MarkAudioConnected()
        {
            _audioConnected.TrySetResult(true);
        }

        /// <summary>Nothing is being recorded any more, so ffmpeg may finish at full speed.</summary>
        public void HurryUp()
        {
            try { if (_ffmpeg != null) _ffmpeg.PriorityClass = ProcessPriorityClass.Normal; } catch { }
        }

        public async Task StopAsync()
        {
            await _stopGate.WaitAsync();
            try
            {
                if (Interlocked.Exchange(ref _stopped, 1) != 0)
                    return;

                // First cancel any producer currently blocked in a pipe write. This is a
                // producer-side cancellation only; FFmpeg itself must NOT be killed here.
                // Closing both input streams immediately afterwards gives FFmpeg a clean EOF
                // on both inputs, which is the normal way to finalize a pipe-fed recording.
                _lifetimeCts.Cancel();

                try { _videoPipe?.Dispose(); } catch { }
                try { _audioPipe?.Dispose(); } catch { }

                if (_ffmpeg == null)
                    return;

                // A fixed 5-second deadline was unsafe for long recordings: AV1/FLAC may
                // still have encoded or muxed buffered data after the input pipes close.
                // Killing FFmpeg at that point can leave the only recording incomplete.
                // Give FFmpeg a generous emergency window, but normally wait for its natural
                // exit so the container trailer/index is always written.
                const int GracefulFinalizeTimeoutSeconds = 300;

                bool exited = false;
                try
                {
                    exited = await Task.Run(() => _ffmpeg.WaitForExit(GracefulFinalizeTimeoutSeconds * 1000));
                }
                catch { }

                if (!exited)
                {
                    // This is an emergency fallback for a genuinely stuck/crashed FFmpeg.
                    // It is intentionally much longer than the old 5-second timeout. The
                    // output file is left in place for possible recovery rather than being
                    // deleted by the recording lifecycle.
                    try { _ffmpeg.Kill(entireProcessTree: true); } catch { }
                    try { await _ffmpeg.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
                }
            }
            finally
            {
                _stopGate.Release();
            }
        }

        public void Dispose()
        {
            _lifetimeCts.Cancel();
            _videoPipe?.Dispose();
            _audioPipe?.Dispose();
            _ffmpeg?.Dispose();
            _audioWriteGate.Dispose();
            _videoWriteGate.Dispose();
            _stopGate.Dispose();
            _lifetimeCts.Dispose();
        }

    }
}
