# Third-party notices

CaptureX's own code is licensed under the MIT License (see `LICENSE`). It uses or
ships with the following third-party software, each under its own licence.

## FFmpeg (bundled as a separate program: `ffmpeg\ffmpeg.exe`)

CaptureX does not link to FFmpeg. It starts `ffmpeg.exe` as a separate process and
sends it raw video and audio over named pipes; FFmpeg does the encoding.

The installer bundles a Windows build of FFmpeg from gyan.dev ("release full" build).
That build is configured with `--enable-gpl --enable-version3` and includes libx264,
libx265 and SVT-AV1, so **the bundled `ffmpeg.exe` is licensed under the GNU General
Public License, version 3 (GPLv3)**. Its licence text is installed as
`ffmpeg\LICENSE` (copied from the build's own folder).

- FFmpeg project: https://ffmpeg.org
- Build used: https://www.gyan.dev/ffmpeg/builds/ (the exact build is named in the
  installed `ffmpeg\VERSION.txt`)
- Source code: the source of the exact FFmpeg, x264 and x265 versions used is attached to
  each CaptureX release on GitHub (`ffmpeg-<version>-source.tar.xz`). The build's own
  `README.txt`, installed next to `ffmpeg.exe`, lists every other library in it with its
  exact version. If you need the source of one of those, or an attachment is missing, open
  an issue and it will be provided, for at least three years after that release.

The GPL applies to `ffmpeg.exe` only, not to CaptureX's own code, because the two are
separate programs that communicate through pipes.

## NAudio 2.2.1 (NAudio, NAudio.Wasapi)

Copyright (c) 2020 Mark Heath. MIT License.
https://github.com/naudio/NAudio

## SharpDX 4.2.0 (SharpDX.Direct3D11, SharpDX.DXGI)

Copyright (c) 2010-2014 SharpDX - Alexandre Mutel. MIT License.
https://github.com/sharpdx/SharpDX

## C#/WinRT (`WinRT.Runtime.dll`, included through the .NET SDK)

Copyright (c) Microsoft Corporation. MIT License.
https://github.com/microsoft/CsWinRT

## .NET 8 Desktop Runtime

Bundled with the app, so nothing extra has to be installed.
Copyright (c) .NET Foundation and Contributors. MIT License.
https://github.com/dotnet/runtime
