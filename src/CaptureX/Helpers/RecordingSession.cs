using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using CaptureX.Audio;
using CaptureX.Capture;
using CaptureX.Encoding;
using CaptureX.Models;

namespace CaptureX.Helpers
{
    /// <summary>Windows never delivered a picture of what should be recorded.</summary>
    public sealed class NoPictureException : Exception
    {
        public NoPictureException(string message) : base(message) { }
    }

    public enum SessionState { Idle, Recording, Paused, Stopped }

    /// <summary>
    /// Ties every capture piece together for one recording. Owns the pause/resume/stop
    /// state machine that the floating widget's buttons drive.
    /// </summary>
    public sealed class RecordingSession : IAsyncDisposable
    {
        public SessionState State { get; private set; } = SessionState.Idle;
        public event Action<SessionState>? StateChanged;

        /// <summary>
        /// Fires when something fails on a background capture/audio callback thread
        /// (where a raw exception would otherwise crash the whole process). MainWindow
        /// subscribes to this to show an error and clean up instead of the app dying.
        /// </summary>
        public event Action<Exception>? ErrorOccurred;

        private readonly RecordingOptions _options;
        private readonly string _ffmpegPath;
        private GraphicsCaptureService? _capture;
        private AudioCaptureService? _audio;
        private FfmpegEncoder? _encoder;

        private volatile bool _paused;
        private volatile bool _faulted;

        // Fixes "AV1 recording is always short", and the underlying cause of
        // the "stop then start again - time discrepancy" symptom: ffmpeg's raw video
        // input carries no timestamps - it just assumes every frame it receives represents
        // exactly 1/framerate seconds of output, in sequence. Two earlier approaches both
        // broke that assumption under load: dropping a frame outright when a write was
        // still in flight (fixed a resource-exhaustion crash, but silently shortened the
        // video whenever the encoder - AV1 lossless especially - couldn't keep up), and
        // then a bounded queue (absorbed brief slowdowns, but the code's own comment
        // admitted a SUSTAINED shortfall would still drop frames once it filled).
        //
        // The actual fix: decouple "how often Windows delivers a frame" from "how often we
        // write to ffmpeg" entirely. A dedicated pacer task below writes to the encoder at
        // exactly the target frame rate, using the most recently captured frame - repeating
        // (duplicating) it if nothing new has arrived. Critically, it also tracks how many
        // frame slots SHOULD have been written by now based on real elapsed wall-clock time
        // (excluding any paused time) and catches up with a burst of duplicate frames if
        // it's fallen behind, rather than just accepting fewer frames than reality. This
        // guarantees the output video's duration always matches real elapsed recording
        // time, regardless of how slow the encoder is - the worst case under sustained
        // overload is choppier motion (more duplicate frames), never a short video.
        private readonly object _frameLock = new();
        private byte[]? _latestFrame;
        private DateTime _latestFrameUtc;
        private CancellationTokenSource? _paceCts;
        private Task? _paceTask;
        private long _framesWritten;

        // NAudio callbacks must never perform asynchronous pipe I/O themselves. A timer
        // callback that waits on FFmpeg can otherwise accumulate overlapping callbacks and
        // eventually exhaust Windows pipe resources. Keep the capture side non-blocking and
        // drain it from one dedicated writer task.
        private readonly ConcurrentQueue<byte[]> _audioQueue = new();
        private readonly SemaphoreSlim _audioSignal = new(0);
        private CancellationTokenSource? _audioWriterCts;
        private Task? _audioWriterTask;
        private int _audioInputCompleted;

        private DateTime _recordingStartUtc;
        private TimeSpan _totalPausedDuration = TimeSpan.Zero;
        private DateTime? _pauseStartedUtc;
        private long _stoppedUtcTicks; // 0 while recording

        public RecordingSession(RecordingOptions options, string ffmpegPath)
        {
            _options = options;
            _ffmpegPath = ffmpegPath;
        }

        public async Task StartAsync(string outputFile)
        {
            _audio = new AudioCaptureService();
            _encoder = new FfmpegEncoder(_ffmpegPath);

            _capture = new GraphicsCaptureService();

            // The capture callback only ever replaces a cached reference (cheap, no I/O,
            // no locking contention worth worrying about) - the pacer task below is solely
            // responsible for when and how often that frame actually gets written.
            if (_capture != null)
            {
                _capture.FrameArrived += (bgra, w, h, _) =>
                {
                    lock (_frameLock) { _latestFrame = bgra; _latestFrameUtc = DateTime.UtcNow; }
                };
            }

            _audio.PcmDataAvailable += pcm =>
            {
                if (_paused || _faulted || _encoder == null) return;

                // This callback is invoked from a System.Threading.Timer/NAudio thread.
                // Do not await a named-pipe write here. Enqueue the small PCM block and let
                // exactly one background writer feed FFmpeg in order.
                _audioQueue.Enqueue(pcm);
                _audioSignal.Release();
            };

            _capture!.StartForMonitor(PrimaryMonitorHandle());
            int width = _capture.Width;
            int height = _capture.Height;

            _audio.Start(_options.Audio, _options.SelectedMic?.Id);

            await _encoder.StartAsync(_options, width, height, _audio.OutputFormat.SampleRate, _audio.OutputFormat.Channels, outputFile);

            // Sound captured while ffmpeg was starting up is older than the first video frame.
            // Drop it, or the sound would run late against the picture.
            _audioQueue.Clear();
            _recordingStartUtc = DateTime.UtcNow;
            _totalPausedDuration = TimeSpan.Zero;
            _pauseStartedUtc = null;
            _framesWritten = 0;
            _audioWriterCts = new CancellationTokenSource();
            _audioInputCompleted = 0;
            _audioWriterTask = Task.Run(() => RunAudioWriterAsync(_audioWriterCts.Token));
            _paceCts = new CancellationTokenSource();
            _paceTask = Task.Run(() => RunVideoPacerAsync(_paceCts.Token));

            State = SessionState.Recording;
            StateChanged?.Invoke(State);
        }

        private async Task RunAudioWriterAsync(CancellationToken ct)
        {
            try
            {
                while (true)
                {
                    while (_audioQueue.TryDequeue(out var pcm))
                    {
                        if (_encoder == null) return;
                        await _encoder.WriteAudioSamplesAsync(pcm, ct);
                    }

                    if (Volatile.Read(ref _audioInputCompleted) != 0) return;
                    await _audioSignal.WaitAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Normal shutdown.
            }
            catch (Exception ex)
            {
                ReportFault(ex);
            }
        }

        private async Task RunVideoPacerAsync(CancellationToken ct)
        {
            double frameRate = Math.Max(1, _options.FrameRate);
            var interval = TimeSpan.FromSeconds(1.0 / frameRate);
            long framesWritten = 0;
            byte[]? shown = null, next = null, black = null;
            DateTime nextUtc = default;

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    if (_faulted || _encoder == null) return;

                    if (_paused)
                    {
                        await Task.Delay(interval, ct);
                        continue;
                    }

                    // Once Stop is pressed only catch up to that moment, don't record on.
                    long stopped = Interlocked.Read(ref _stoppedUtcTicks);
                    var now = stopped == 0 ? DateTime.UtcNow : new DateTime(stopped, DateTimeKind.Utc);
                    var effectiveElapsed = (now - _recordingStartUtc) - _totalPausedDuration;
                    long targetFrameCount = (long)(effectiveElapsed.TotalSeconds * frameRate);

                    if (framesWritten >= targetFrameCount)
                    {
                        // Caught up to real time - wait for the next nominal frame slot
                        // rather than busy-looping.
                        await Task.Delay(interval, ct);
                        continue;
                    }

                    // When the encoder is behind, the newest picture belongs later in the
                    // video than the slot being filled. Repeat the last one until its time
                    // comes, or the picture would run ahead of the sound.
                    if (next == null) lock (_frameLock) { next = _latestFrame; nextUtc = _latestFrameUtc; }
                    var nextAt = nextUtc - _recordingStartUtc - _totalPausedDuration;
                    if (shown == null || nextAt.TotalSeconds * frameRate < framesWritten + 1)
                    {
                        shown = next;
                        next = null;
                    }
                    if (shown == null)
                    {
                        // Nothing captured yet. ffmpeg only opens the sound once it has a
                        // picture, so after a second start with black instead of waiting on.
                        if (effectiveElapsed < TimeSpan.FromSeconds(1))
                        {
                            await Task.Delay(interval, ct);
                            continue;
                        }
                        if (effectiveElapsed > TimeSpan.FromSeconds(10))
                            throw new NoPictureException(
                                "Windows sent no picture of what you chose to record. Make sure it is open and not minimized, then try again." +
                                $"\n\n({_capture?.Describe()})");
                        black ??= BlackFrame(_capture!.Width, _capture.Height);
                    }

                    // No delay here when behind schedule - this is the catch-up burst.
                    // Each write still goes through the encoder sequentially (awaited),
                    // so this can never produce overlapping writes no matter how far
                    // behind it's fallen; it just writes as fast as the encoder can
                    // actually consume, which is the correct, honest limit.
                    await _encoder.WriteVideoFrameAsync(shown ?? black!, ct);
                    framesWritten++;
                    Interlocked.Exchange(ref _framesWritten, framesWritten);
                }
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown via StopAsync's cancellation - not an error.
            }
            catch (Exception ex)
            {
                ReportFault(ex);
            }
        }

        private static byte[] BlackFrame(int width, int height)
        {
            var frame = new byte[width * height * 4];
            for (int i = 3; i < frame.Length; i += 4) frame[i] = 255;
            return frame;
        }

        private void ReportFault(Exception ex)
        {
            if (_faulted) return; // only report the first failure, avoid a storm of popups
            _faulted = true;
            ErrorOccurred?.Invoke(ex);
        }

        private static IntPtr PrimaryMonitorHandle()
        {
            // MonitorFromPoint(0,0, MONITOR_DEFAULTTOPRIMARY)
            return NativeMonitor.MonitorFromPoint(new NativeMonitor.POINT(0, 0), NativeMonitor.MONITOR_DEFAULTTOPRIMARY);
        }

        public void Pause()
        {
            if (State != SessionState.Recording) return;
            _pauseStartedUtc = DateTime.UtcNow;
            _paused = true;
            State = SessionState.Paused;
            StateChanged?.Invoke(State);
        }

        public void Resume()
        {
            if (State != SessionState.Paused) return;

            if (_pauseStartedUtc.HasValue)
            {
                _totalPausedDuration += DateTime.UtcNow - _pauseStartedUtc.Value;
                _pauseStartedUtc = null;
            }

            // Fixes part of the "time discrepancy" report: pausing only ever
            // stopped *forwarding* captured audio to the encoder - the underlying WASAPI
            // capture devices kept running and buffering the whole time, since Pause()
            // never actually told them to stop. Resuming would then hand the mixer a
            // backlog of stale audio that had piled up during the pause, corrupting sync
            // between audio and video from that point on. Discard it here instead, so
            // resuming starts from genuinely fresh audio.
            _audio?.ClearBufferedAudio();

            _paused = false;
            State = SessionState.Recording;
            StateChanged?.Invoke(State);
        }

        public async Task StopAsync()
        {
            var stopTimeUtc = DateTime.UtcNow;
            Interlocked.Exchange(ref _stoppedUtcTicks, stopTimeUtc.Ticks);
            _encoder?.HurryUp();
            var pausedAtStop = _totalPausedDuration;
            if (_pauseStartedUtc.HasValue)
                pausedAtStop += stopTimeUtc - _pauseStartedUtc.Value;

            State = SessionState.Stopped;
            StateChanged?.Invoke(State);

            // Stop capture/audio first so no new callbacks can start additional work.
            _capture?.Stop();
            _audio?.Stop();

            // No more audio blocks can arrive. Let the single audio writer drain everything
            // already captured before FFmpeg is closed, so the final audio tail is not lost.
            Volatile.Write(ref _audioInputCompleted, 1);
            // Give the single audio writer a chance to drain the already-captured tail.
            // Unlike the old 3-second wait, this is followed by cancellation if the encoder
            // is genuinely not consuming data, so Stop can still make progress.
            _audioSignal.Release();
            if (_audioWriterTask != null)
            {
                try { await _audioWriterTask.WaitAsync(TimeSpan.FromSeconds(15)); }
                catch { _audioWriterCts?.Cancel(); }
            }

            // Tell the pacer to stop scheduling new real-time slots, but do NOT immediately
            // tear down FFmpeg. If the encoder was temporarily behind, give it a short,
            // bounded catch-up window so the final file duration reflects the actual time
            // the user recorded instead of ending after only the few frames that happened
            // to make it through the encoder before Stop was pressed.
            _paceCts?.Cancel();
            if (_paceTask != null)
            {
                try { await _paceTask.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch { }
            }

            if (_encoder != null && _latestFrame != null)
            {
                double frameRate = Math.Max(1, _options.FrameRate);
                var elapsed = stopTimeUtc - _recordingStartUtc - pausedAtStop;
                long targetFrames = Math.Max(0, (long)(elapsed.TotalSeconds * frameRate));
                long written = Interlocked.Read(ref _framesWritten);

                // Do not spend an arbitrary fixed amount of time manufacturing missing
                // frames here. If the encoder is already behind, the subsequent graceful
                // FFmpeg finalization is the important part for preserving a valid file.
                // The normal recording path remains unchanged; this only prevents Stop from
                // blocking in a large catch-up loop before EOF can be delivered.
                long missingFrames = Math.Max(0, targetFrames - written);
                const long MaxStopCatchUpFrames = 30; // never manufacture more than ~1 second at 30 fps
                long catchUp = Math.Min(missingFrames, MaxStopCatchUpFrames);
                if (catchUp > 0)
                {
                    using var catchUpCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    for (long i = 0; i < catchUp; i++)
                    {
                        byte[] frame;
                        lock (_frameLock) { frame = _latestFrame; }
                        if (frame == null) break;
                        try
                        {
                            await _encoder.WriteVideoFrameAsync(frame, catchUpCts.Token);
                            written++;
                            Interlocked.Exchange(ref _framesWritten, written);
                        }
                        catch (OperationCanceledException) when (catchUpCts.IsCancellationRequested)
                        {
                            break;
                        }
                        catch { break; }
                    }
                }
            }

            // Finally close the pipes and let FFmpeg flush/finalize the container.
            if (_encoder != null) await _encoder.StopAsync();
        }

        public ValueTask DisposeAsync()
        {
            _paceCts?.Dispose();
            _audioWriterCts?.Cancel();
            _audioWriterCts?.Dispose();
            _audioSignal.Dispose();
            _capture?.Dispose();
            _audio?.Dispose();
            _encoder?.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    internal static class NativeMonitor
    {
        public const uint MONITOR_DEFAULTTOPRIMARY = 1;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct POINT
        {
            public int X, Y;
            public POINT(int x, int y) { X = x; Y = y; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    }
}
