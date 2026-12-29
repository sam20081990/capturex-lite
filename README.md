<p align="center"><img src="docs/images/readme-header.png" alt="CaptureX: Record what matters." width="100%"></p>

# CaptureX Lite

A free, open-source screen recorder for Windows 11. Record your whole screen with
system sound (and your microphone, if you like) in H.264, HEVC or AV1, from a clean
card-style app with light and dark themes and frosted-glass looks.

<p align="center"><img src="docs/images/capturex-lite.png" alt="CaptureX Lite in the dark theme with Frosted glass" width="46%"></p>

## Download

Get the installer, `CaptureX_Lite_Setup.exe`, from the
[Releases](../../releases) page and run it. Everything it needs is included. The
[user manual](docs/CaptureX_Lite_Manual.pdf) is in the Start menu too.

The installer isn't code-signed, so Windows may show "Windows protected your PC". Choose
**More info**, then **Run anyway**.

## System requirements

**Minimum** (1080p screen, H.264, 30 fps):

- 64-bit Windows 11, or Windows 10 version 2004 or later (with plain blur in place of acrylic)
- A 4-core processor (Intel Core i5 8th gen or AMD Ryzen 5 2600, or newer)
- 8 GB of RAM
- DirectX 11 graphics
- 500 MB of disk space, plus about 1 to 2 GB per hour of 1080p video

**Recommended** (1440p or 4K, or HEVC and AV1):

- A 6- to 8-core processor (Intel Core i5 12th gen or AMD Ryzen 5 5600, or newer)
- 16 GB of RAM
- An SSD for recordings
- AV1 encodes fastest on an NVIDIA RTX 40-series card

## Features

- **Whole-screen recording** for meetings, calls, training and walkthroughs.
- **System sound only**, or **system sound + a microphone**, mixed into one track.
- **H.264 (MP4)**, **HEVC (MKV)** or **AV1 (MKV)** video, with AAC audio. AV1 uses
  your NVIDIA GPU's encoder when it has one.
- A small **floating pause/stop widget** that you can drag anywhere. It never shows up in
  your video.
- **Window looks**: Frosted glass (Windows acrylic), Fade (with a transparency slider
  that stops before text gets hard to read) or Solid. The main window hides while you
  record, so the glass never appears in a recording. Press **Ctrl+Shift+0** to make
  it solid at once, or start it with `CaptureX.exe --solid`.
- **Light and dark** themes, and you choose where to save once you stop.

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

## Known limits

- DRM-protected video (some streaming apps) records as black. Windows does this on
  purpose and no recorder can get around it.
- Software AV1 is heavy on the CPU above 1080p.
- x64 only.

## Build it yourself

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), download this repository and
double-click `Build_CaptureX.bat`. The details, and how the app works inside, are in
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Licence

CaptureX Lite is released under the [MIT License](LICENSE). The bundled `ffmpeg.exe`
is a separate program under the GPL; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
for it and the other libraries used. The source code of FFmpeg, x264 and x265 is attached to
each release.

"CaptureX" and the CaptureX Pro edition are not covered by the MIT licence: the Pro
edition is a separate, paid product.
