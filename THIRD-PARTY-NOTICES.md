# Third-party notices

PackagePilot's own source code is licensed under the [Apache License 2.0](LICENSE). Binary releases
(portable ZIP and MSIX) also contain the third-party components listed below. Each is used under its own
licence; those licences are not changed by PackagePilot's licence.

The complete licence and notice files of the Microsoft components are shipped in the `licenses` folder of
every binary release. The full dependency inventory, including build-time and test-only packages, is in
[DEPENDENCIES.md](DEPENDENCIES.md).

## Components redistributed in binary releases

| Component | Version | Licence | Notice files in release |
|---|---|---|---|
| .NET runtime (Microsoft.NETCore.App) | 10.0 (self-contained) | MIT | `licenses/dotnet/LICENSE.txt`, `licenses/dotnet/THIRD-PARTY-NOTICES.txt` |
| Microsoft.Extensions.DependencyInjection (+ Abstractions) | 10.0.15 | MIT | below |
| Microsoft.Extensions.Logging (+ Abstractions, Options, Primitives) | 10.0.15 | MIT | below |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | below |
| Markdig | 1.6.0 | BSD-2-Clause | below |
| Windows App SDK (WinUI, Foundation, InteractiveExperiences, Base) | 2.7.0 | Microsoft Software License Terms – Microsoft Windows App SDK | `licenses/WindowsAppSDK/LICENSE.txt`, `NOTICE-WinUI.txt`, `NOTICE-Base.txt` |
| Microsoft Edge WebView2 loader (WebView2Loader.dll, via WinUI) | 1.0.3719.77 | BSD-style licence (Microsoft Corporation) | `licenses/WebView2/LICENSE.txt`, `licenses/WebView2/NOTICE.txt` |
| Windows SDK .NET projection (Microsoft.Windows.SDK.NET.dll) | 10.0.19041.57 | Microsoft Windows SDK licence terms (<https://aka.ms/WinSDKLicenseURL>) | see link |

### Windows App SDK terms that apply to binary releases

The Windows App SDK files are "distributable code" under section 3 of Microsoft's licence. Anyone who
distributes PackagePilot binaries must meet section 3(b): add significant primary functionality (PackagePilot
does), require distributors and end users to agree to terms that protect the distributable code and
Microsoft at least as much as Microsoft's licence, and indemnify Microsoft as described in section
3(b)(iii). By installing or using a PackagePilot binary release you agree that the Windows App SDK
components it contains are licensed to you under the Microsoft Software License Terms in
`licenses/WindowsAppSDK/LICENSE.txt`, not under the Apache License.

These obligations fall on the distributor. The project owner accepted them on 2026-11-04.

## Not included: Microsoft Win32 Content Prep Tool

PackagePilot runs Microsoft's Win32 Content Prep Tool (`IntuneWinAppUtil.exe`) to create `.intunewin`
files. The tool's licence (section 4(e)) does not permit redistribution, so PackagePilot never includes it.
Users download it from <https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool> and accept
Microsoft's licence terms themselves. PackagePilot checks the download's SHA-256 hash and Microsoft
Authenticode signature before using it.

## MIT licence (applies to the MIT components above)

Copyright (c) .NET Foundation and Contributors (.NET runtime, Microsoft.Extensions.*, CommunityToolkit.Mvvm)

```
The MIT License (MIT)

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

## BSD-2-Clause licence (Markdig)

Markdig renders the licence, notices and privacy documents inside the app.

```
Copyright (c) 2016-2026, Alexandre Mutel
All rights reserved.

Redistribution and use in source and binary forms, with or without modification
, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Fonts and icons

PackagePilot uses the Segoe UI Variable and Segoe Fluent Icons fonts that are part of Windows. The fonts
are not included in PackagePilot. The application icon and tile artwork are original works generated by
`tools/AssetGenerator` and are covered by PackagePilot's licence.
