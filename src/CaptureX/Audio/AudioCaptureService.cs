using System;
using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using CaptureX.Models;

namespace CaptureX.Audio
{
    /// <summary>
    /// Captures the system's output ("what you hear") via WASAPI loopback and,
    /// optionally, mixes in a chosen microphone. Emits interleaved 32-bit float
    /// PCM ready to be piped into ffmpeg for lossless (PCM/FLAC/ALAC) encoding.
    /// </summary>
    public sealed class AudioCaptureService : IDisposable
    {
        public event Action<byte[]>? PcmDataAvailable;
        public WaveFormat OutputFormat { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

        private WasapiLoopbackCapture? _systemCapture;
        private WasapiCapture? _micCapture;
        private BufferedWaveProvider? _systemBuffer;
        private BufferedWaveProvider? _micBuffer;
        private MixingSampleProvider? _mixer;
        private Thread? _pumpThread;
        private volatile bool _pumping;
        private readonly object _sync = new();

        public static List<DeviceOption> GetMicrophones()
        {
            var list = new List<DeviceOption>();
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                list.Add(new DeviceOption { Id = dev.ID, Name = dev.FriendlyName });
            }
            return list;
        }

        /// <param name="mode">SystemOnly or SystemPlusMic.</param>
        /// <param name="micDeviceId">Required when mode is SystemPlusMic.</param>
        public void Start(AudioMode mode, string? micDeviceId)
        {
            using var enumerator = new MMDeviceEnumerator();
            var defaultRender = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

            // Fixed target format decided up front, then explicitly requested from BOTH
            // devices before they start. WASAPI's shared-mode audio engine performs the
            // rate/channel conversion itself when you set WaveFormat before StartRecording,
            // so both captured streams arrive already in this exact format - no need to
            // reconcile two different native device formats in managed code afterward,
            // which is what was producing corrupted/desynced audio previously (the pipe-
            // break crashes were a symptom of that mismatch, not the root cause itself).
            OutputFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

            _systemCapture = new WasapiLoopbackCapture(defaultRender) { WaveFormat = OutputFormat };
            _systemBuffer = new BufferedWaveProvider(_systemCapture.WaveFormat) { DiscardOnBufferOverflow = true };
            _systemCapture.DataAvailable += (_, e) => _systemBuffer.AddSamples(e.Buffer, 0, e.BytesRecorded);

            var mixerInputs = new List<ISampleProvider>
            {
                ToMixerInput(_systemBuffer, _systemCapture.WaveFormat)
            };

            if (mode == AudioMode.SystemPlusMic)
            {
                if (string.IsNullOrEmpty(micDeviceId))
                    throw new InvalidOperationException("A microphone device must be selected for System + Mic mode.");

                var micDevice = enumerator.GetDevice(micDeviceId);
                _micCapture = new WasapiCapture(micDevice) { WaveFormat = OutputFormat };
                _micBuffer = new BufferedWaveProvider(_micCapture.WaveFormat) { DiscardOnBufferOverflow = true };
                _micCapture.DataAvailable += (_, e) => _micBuffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                mixerInputs.Add(ToMixerInput(_micBuffer, _micCapture.WaveFormat));
            }

            _mixer = new MixingSampleProvider(mixerInputs) { ReadFully = true };

            _framesPumped = 0;

            _systemCapture.StartRecording();
            _micCapture?.StartRecording();

            // Pull mixed samples on a steady clock and push PCM bytes onward to the encoder pipe.
            _pumpClock.Restart();
            _pumping = true;
            // Its own thread, so other work in the app can never hold the sound up.
            _pumpThread = new Thread(() =>
            {
                while (_pumping)
                {
                    PumpMixedAudio();
                    Thread.Sleep(PumpIntervalMs);
                }
            }) { IsBackground = true, Name = "Audio pump", Priority = ThreadPriority.AboveNormal };
            _pumpThread.Start();
        }

        private ISampleProvider ToMixerInput(BufferedWaveProvider source, WaveFormat sourceFormat)
        {
            // Both captures now request OutputFormat directly (see Start() above), so this
            // is a defensive no-op in the normal case - kept in case a particular device
            // silently ignores the requested WaveFormat (rare, but not impossible on some
            // driver/hardware combinations).
            ISampleProvider sample = new SteadySampleProvider(source);
            if (sample.WaveFormat.SampleRate != OutputFormat.SampleRate)
                sample = new WdlResamplingSampleProvider(sample, OutputFormat.SampleRate);
            if (sample.WaveFormat.Channels == 1 && OutputFormat.Channels == 2)
                sample = new MonoToStereoSampleProvider(sample);
            return new ForceWaveFormatSampleProvider(sample, OutputFormat);
        }

        /// <summary>
        /// Windows delivers captured sound in blocks of about 50 ms, but the pump reads more
        /// often than that. Reading whatever is there would put short silences (crackle) into
        /// the sound until enough of a reserve has built up by accident. So whenever the buffer
        /// has run empty, wait <see cref="ReserveMs"/> after new sound arrives before using it.
        /// </summary>
        private sealed class SteadySampleProvider : ISampleProvider
        {
            private const int ReserveMs = 100;
            private const int MaxLatenessMs = 300;
            private readonly BufferedWaveProvider _buffer;
            private readonly ISampleProvider _samples;
            private readonly System.Diagnostics.Stopwatch _sinceArrival = new();
            private bool _empty = true;

            public WaveFormat WaveFormat => _samples.WaveFormat;

            public SteadySampleProvider(BufferedWaveProvider buffer)
            {
                _buffer = buffer;
                _samples = buffer.ToSampleProvider();
            }

            public int Read(float[] buffer, int offset, int count)
            {
                if (_empty)
                {
                    if (_buffer.BufferedBytes > 0 && !_sinceArrival.IsRunning) _sinceArrival.Restart();
                    if (_sinceArrival.ElapsedMilliseconds < ReserveMs)
                    {
                        Array.Clear(buffer, offset, count);
                        return count;
                    }
                    _sinceArrival.Reset();
                    _empty = false;
                }
                int read = _samples.Read(buffer, offset, count); // pads with silence if short
                _empty = _buffer.BufferedBytes == 0;

                // On a very busy PC sound can arrive long after its time was filled with
                // silence. Keeping it all would leave everything after it late, so skip ahead.
                if (_buffer.BufferedDuration.TotalMilliseconds > MaxLatenessMs)
                {
                    int reserve = _buffer.WaveFormat.ConvertLatencyToByteSize(ReserveMs);
                    var late = new byte[_buffer.BufferedBytes - reserve];
                    _buffer.Read(late, 0, late.Length);
                }
                return read;
            }
        }

        /// <summary>Passes samples through unchanged but reports a caller-supplied
        /// WaveFormat instance instead of the wrapped provider's own - used to guarantee
        /// every mixer input reports the exact same WaveFormat object reference.</summary>
        private sealed class ForceWaveFormatSampleProvider : ISampleProvider
        {
            private readonly ISampleProvider _source;
            public WaveFormat WaveFormat { get; }

            public ForceWaveFormatSampleProvider(ISampleProvider source, WaveFormat format)
            {
                _source = source;
                WaveFormat = format;
            }

            public int Read(float[] buffer, int offset, int count) => _source.Read(buffer, offset, count);
        }

        private const int PumpIntervalMs = 20;
        private readonly System.Diagnostics.Stopwatch _pumpClock = new();
        private long _framesPumped;

        /// <summary>
        /// Forwards as much mixed audio as real time says is due since the last call.
        /// The amount must come from a clock, not from counting timer ticks: Windows' default
        /// timer resolution is 15.6 ms, so a "20 ms" timer often fires only every 31 ms.
        /// Sending a fixed 20 ms per tick then loses a third of the sound, and because ffmpeg
        /// keeps both inputs in step, it holds back the video too and the recording ends short.
        /// </summary>
        private void PumpMixedAudio()
        {
            lock (_sync)
            {
                if (_mixer == null) return;
                long due = (long)(_pumpClock.Elapsed.TotalSeconds * OutputFormat.SampleRate) - _framesPumped;
                if (due <= 0) return;
                _framesPumped += due;
                var samples = new float[due * OutputFormat.Channels];
                int read = _mixer.Read(samples, 0, samples.Length);
                if (read <= 0) return;
                var bytes = new byte[read * 4];
                Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                PcmDataAvailable?.Invoke(bytes);
            }
        }

        /// <summary>
        /// Discards whatever audio has accumulated in the capture buffers. WASAPI capture
        /// keeps running and buffering even while the recording is "paused" (pausing only
        /// ever stops forwarding to the encoder) - without this, resuming would hand the
        /// mixer a backlog of stale audio from during the pause all at once, corrupting
        /// sync from that point on. Called by RecordingSession.Resume().
        /// </summary>
        public void ClearBufferedAudio()
        {
            _systemBuffer?.ClearBuffer();
            _micBuffer?.ClearBuffer();
        }

        public void Stop()
        {
            _pumping = false;
            _pumpThread?.Join(1000);
            _pumpThread = null;
            _systemCapture?.StopRecording();
            _micCapture?.StopRecording();
        }

        public void Dispose()
        {
            Stop();
            _systemCapture?.Dispose();
            _micCapture?.Dispose();
        }
    }
}
