# Building and changing CaptureX Lite

## Build it yourself

On Windows, with an internet connection:

1. Install the [**.NET 8 SDK**](https://dotnet.microsoft.com/download/dotnet/8.0)
   (x64; the SDK, not just the Runtime).
2. On the [main page](https://github.com/sam20081990/capturex-lite), choose **Code > Download ZIP** and unzip it.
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
