# Third-party notices

MOZA G29 Bridge is built on the open-source parts below. The downloads include them, and
each download's `licenses` folder holds the full license files that the parts ship with.

| Part | Used for | License | In the download for |
| --- | --- | --- | --- |
| [HIDMaestro](https://github.com/hifihedgehog/HIDMaestro) 1.7.3 | The virtual Logitech G29 on Windows | MIT | Windows |
| [usbip-win2](https://github.com/vadimgrn/usbip-win2) 0.9.7.7, inside HIDMaestro | The virtual USB host controller driver HIDMaestro installs | BSD 2-Clause | Windows |
| [SharpDX](https://github.com/sharpdx/SharpDX) 4.2.0 (SharpDX, SharpDX.DirectInput) | Reading the MOZA wheel and its force feedback on Windows | MIT | Windows |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) 12.2.1 | The app's window and controls | MIT | Both |
| [Inter](https://github.com/rsms/inter) font, inside Avalonia.Fonts.Inter | The app's font | SIL Open Font License 1.1 | Both |
| [ANGLE](https://chromium.googlesource.com/angle/angle), inside Avalonia.Angle.Windows.Natives | Graphics on Windows | BSD 3-Clause | Windows |
| [SkiaSharp](https://github.com/mono/SkiaSharp) 3.119.4 and Skia | Drawing the app | MIT (SkiaSharp), BSD 3-Clause (Skia) | Both |
| [HarfBuzzSharp](https://github.com/mono/SkiaSharp) 8.3.1.3 and HarfBuzz | Text shaping | MIT (HarfBuzzSharp), MIT-style (HarfBuzz) | Both |
| [MicroCom.Runtime](https://github.com/kekekeks/MicroCom) | Used by Avalonia | MIT | Both |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) | Used by Avalonia on Linux | MIT | Linux |
| [.NET](https://github.com/dotnet/runtime) 10 runtime, and the Windows Desktop runtime on Windows | Runs the app, so your PC doesn't need .NET installed | MIT | Both |
| Windows SDK projection (Microsoft.Windows.SDK.NET, WinRT.Runtime) | Windows APIs HIDMaestro uses; added by the .NET SDK at build time | Microsoft's terms for the Windows SDK | Windows |

Not included, on purpose:

- **The G29 USB/IP profile** (`logitech-g29-usbip.json`) from
  [hicwic/g25-w11-driver](https://github.com/hicwic/g25-w11-driver). Its folder there is marked
  "all rights reserved", so it isn't in this repository or the downloads. On Windows the app offers to
  download it from that project onto your own PC.
- **GeForce NOW force-feedback captures** from the same project (GPL). They're only used by the
  developer checks, and each developer fetches them.

## Copyright lines and license texts

**HIDMaestro:** Copyright (c) 2026 HIDMaestro Contributors. MIT License; full text in
`lib/LICENSE-HIDMaestro.txt`.

**SharpDX:** Copyright (c) 2010-2016 Alexandre Mutel. MIT License.

**Avalonia** (https://github.com/AvaloniaUI/Avalonia): Copyright 2013-2026. MIT License.

**MicroCom.Runtime** (https://github.com/kekekeks/MicroCom): Copyright 2021. MIT License.

**Tmds.DBus.Protocol:** Copyright Tom Deseyn. MIT License.

**SkiaSharp, HarfBuzzSharp:** Copyright (c) Microsoft Corporation. MIT License; the native
libraries' own notices (Skia, HarfBuzz, FreeType, libpng and others) are in the download's
`licenses` folder.

**.NET:** Copyright (c) .NET Foundation and Contributors. MIT License; its third-party notices
are in the download's `licenses` folder.

**Inter:** Copyright 2020 The Inter Project Authors (https://github.com/rsms/inter). Licensed
under the SIL Open Font License, Version 1.1 (https://openfontlicense.org).

The MIT License, as it applies to each part marked MIT above:

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

**usbip-win2** (redistributed unmodified inside HIDMaestro.Core.dll, as the upstream release
asset `USBip-0.9.7.7-x64.exe`):

```
BSD 2-Clause License

Copyright (c) 2021-2026, Vadym Hrynchyshyn <vadimgrn@gmail.com>

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

HIDMaestro.Core.dll also carries Microsoft's driver-signing tools (`signtool.exe`, `Inf2Cat.exe`
and their DLLs), which HIDMaestro uses to sign its own driver on your PC. They're part of
HIDMaestro's published release and are passed on unchanged.

MOZA, Logitech, G29, NVIDIA and GeForce NOW are trademarks of their owners. This project isn't
made, endorsed or supported by any of them.
