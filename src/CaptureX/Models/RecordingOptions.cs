using System;

namespace CaptureX.Models
{
    /// <summary>What visual source is being captured.</summary>
    public enum CaptureSource
    {
        None,
        Screen           // "Screen" (Specific Window and Audio Only are CaptureX Pro features)
    }

    /// <summary>Which audio streams to capture.</summary>
    public enum AudioMode
    {
        None,
        SystemOnly,      // "Only System Sound"
        SystemPlusMic    // "System Sound + Mic" -> select mic input
    }

    /// <summary>Video codecs offered to the user. The standard CaptureX profile uses
    /// compressed video/audio; lossless recording can be introduced later as a Pro feature.</summary>
    public enum VideoCodecOption
    {
        None,
        H264_Lossless,   // Historical enum name; standard profile uses compressed H.264 (mp4)
        HEVC_Lossless,   // Historical enum name; standard profile uses compressed HEVC (mkv)
        AV1_Lossless     // Historical enum name; standard profile uses compressed AV1 (mkv)
    }

    /// <summary>A capture-capable audio device.</summary>
    public sealed class DeviceOption
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public override string ToString() => Name;
    }

    /// <summary>
    /// Aggregates every choice the user must make before "Start Recording" unlocks.
    /// Call <see cref="IsComplete"/> after every UI change to re-evaluate the button state.
    /// </summary>
    public sealed class RecordingOptions
    {
        public CaptureSource Source { get; set; } = CaptureSource.None;

        public AudioMode Audio { get; set; } = AudioMode.None;
        public DeviceOption? SelectedMic { get; set; }

        public VideoCodecOption VideoCodec { get; set; } = VideoCodecOption.None;

        public int FrameRate { get; set; } = 30;

        /// <summary>
        /// True only once every field required by the current combination of
        /// choices has been supplied. Drives the enabled/disabled state of the
        /// Start Recording button - nothing else should gate it.
        /// </summary>
        public bool IsComplete()
        {
            if (Source == CaptureSource.None) return false;

            if (Audio == AudioMode.None) return false;
            if (Audio == AudioMode.SystemPlusMic && SelectedMic == null) return false;

            if (VideoCodec == VideoCodecOption.None) return false;

            return true;
        }

        public bool NeedsMicPicker => Audio == AudioMode.SystemPlusMic;

        /// <summary>Container that fits the selected recording mode.</summary>
        public string ContainerExtension() => VideoCodec == VideoCodecOption.H264_Lossless ? "mp4" : "mkv";
    }
}
