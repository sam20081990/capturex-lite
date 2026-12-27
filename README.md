<p align="center"><img src="docs/images/readme-header.png" alt="CaptureX: Record what matters." width="100%"></p>

# CaptureX Lite

A free, open-source screen recorder for Windows 11. Record your whole screen with
system sound (and your microphone, if you like) in H.264, HEVC or AV1, from a clean
card-style app with light and dark themes and frosted-glass looks.

<p align="center"><img src="docs/images/capturex-lite.png" alt="CaptureX Lite in the dark theme" width="46%"></p>

## Features

- **Whole-screen recording** using `Windows.Graphics.Capture`, the same Windows API
  behind Xbox Game Bar.
- **System sound only**, or **system sound + a microphone**, mixed into one track.
- **H.264 (MP4)**, **HEVC (MKV)** or **AV1 (MKV)** video, with AAC audio. AV1 uses
  your NVIDIA GPU's encoder when it has one.
- A small **floating pause/stop widget** that you can drag anywhere. Windows keeps it
  **out of the recording** (`WDA_EXCLUDEFROMCAPTURE`), so it never shows up in your video.
- **Window looks**: Frosted glass (Windows acrylic), Fade (with a transparency slider
  that stops before text gets hard to read) or Solid. The main window hides while you
  record, so the glass never appears in a recording. Press **Ctrl+Shift+0** to make
  it solid at once, or start it with `CaptureX.exe --solid`.
- **Light and dark** themes, and you choose where to save once you stop.

## Download

Get the installer, `CaptureX_Lite_Setup.exe`, from the
[Releases](../../releases) page and run it. Everything it needs is included. The
[user manual](docs/CaptureX_Lite_Manual.pdf) is in the Start menu too.

The installer isn't code-signed, so Windows may show "Windows protected your PC". Choose
**More info**, then **Run anyway**.

Requirements: Windows 11 (Windows 10 version 2004 or later works, with plain blur in
place of acrylic), x64.

## CaptureX Pro

**[Get CaptureX Pro on Gumroad](https://soumyadeep826.gumroad.com/l/capturex-pro)**: US$19.99 once, or
[US$1.99 a month or US$9.99 a year](https://soumyadeep826.gumroad.com/l/capturex-pro-subscription).
One licence works on one PC. Launch code **LAUNCH25** takes 25% off (the first payment, on a
subscription). Every purchase helps keep Lite free.

| | Lite (free) | Pro |
|---|---|---|
| Record the whole screen | Yes | Yes |
| System sound, or system sound + microphone | Yes | Yes |
| H.264, HEVC and AV1 video | Yes | Yes |
| Frosted glass, Fade and Solid looks | Yes | Yes |
| Record one window, even behind other windows | No | Yes |
| Audio only, in lossless FLAC or compact Opus | No | Yes |

## Build it yourself

On Windows, with an internet connection:

1. Install the [**.NET 8 SDK**](https://dotnet.microsoft.com/download/dotnet/8.0)
   (x64; the SDK, not just the Runtime).
2. On this page, choose **Code > Download ZIP** and unzip it.
3. Double-click **`Build_CaptureX.bat`**.

The first build downloads the two other things it needs:

- **ffmpeg** (about 265 MB), into `installer\ffmpeg\`. To use your own build instead, run
  `.\build.ps1 -FfmpegDir "C:\path\to\ffmpeg\bin"`.
- **Inno Setup**, which makes the installer. If you have version 6 or later on any drive,
  that one is used. Otherwise a private copy goes into `tools\inno-setup\`.

The installer lands in `dist\CaptureX_Lite_Setup.exe`. Add `-SkipInstaller` to stop
after `dotnet publish`; the app is then in
`src\CaptureX\bin\Release\net8.0-windows10.0.26100.0\win-x64\publish\`.

## How it works

| Job | How |
|---|---|
| Screen capture | `Windows.Graphics.Capture` + Direct3D 11 readback (SharpDX) |
| System sound | WASAPI loopback (NAudio) |
| Microphone | WASAPI capture (NAudio), mixed with the loopback |
| Encoding and muxing | `ffmpeg.exe`, fed raw frames and PCM over two named pipes |
| Widget kept out of the video | `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` |
| Glass looks | Acrylic blur through the window compositor, layered-window fade |

## Known limits

- DRM-protected video (some streaming apps) records as black. Windows does this on
  purpose and no recorder can get around it.
- Software AV1 is heavy on the CPU above 1080p.
- x64 only.

## Project layout

```
src/CaptureX/
  App.xaml(.cs)                       Start-up, splash, crash logging
  MainWindow.xaml(.cs)                Options, glass looks, Start/Stop, save dialog
  Models/RecordingOptions.cs          Choices and the gate on the Start button
  Capture/GraphicsCaptureService.cs   Screen capture
  Audio/AudioCaptureService.cs        Loopback + mic capture and mixing
  Encoding/FfmpegEncoder.cs           Pipes video and audio into ffmpeg
  Helpers/RecordingSession.cs         Runs capture, audio and encoder together
  Helpers/GlassManager.cs             Frosted / Fade / Solid window looks
  Licensing/StoreConfig.cs            Link to CaptureX Pro
  Widget/FloatingWidgetWindow.xaml    Floating pause/stop widget
installer/CaptureX.iss                Inno Setup script
```

## Licence

CaptureX Lite is released under the [MIT License](LICENSE). The bundled `ffmpeg.exe`
is a separate program under the GPL; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
for it and the other libraries used. The source code of FFmpeg, x264 and x265 is attached to
each release.

"CaptureX" and the CaptureX Pro edition are not covered by the MIT licence: the Pro
edition is a separate, paid product.
