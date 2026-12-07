# Third-party notices and credits

GPU Clocksmith is licensed under the GNU General Public License v3.0 (see [LICENSE](LICENSE)). It uses, or was informed by, the following third-party work. Each remains under its own licence.

## Packages bundled in the built app

| Component | Author | Licence | Used for |
|---|---|---|---|
| .NET 8 runtime (self-contained publish) | .NET Foundation and contributors | MIT | Runs the app without a separate .NET install |
| Microsoft.Web.WebView2 (SDK) | Microsoft | BSD 3-Clause | Hosting the web-drawn pages |
| Microsoft.Diagnostics.Tracing.TraceEvent | Microsoft | MIT | Frame-rate capture through Event Tracing for Windows |
| System.Diagnostics.EventLog | .NET Foundation | MIT | Crash guard (display-driver events) |
| Microsoft.Win32.SystemEvents | .NET Foundation | MIT | Sleep and resume notifications |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 0.9.6 | LibreHardwareMonitor and contributors | MPL-2.0 | System sensors (CPU, motherboard, drives, memory, GPU hot spot…) and case fan control |
| [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules), inside LibreHardwareMonitorLib | namazso and contributors | LGPL-2.1 | Small signed programs LibreHardwareMonitor loads into the PawnIO driver to read CPU and motherboard chips |
| [DiskInfoToolkit](https://github.com/Blacktempel/DiskInfoToolkit), [RAMSPDToolkit-NDD](https://github.com/Blacktempel/RAMSPDToolkit), [BlackSharp.Core](https://github.com/Blacktempel/BlackSharp) | Blacktempel (Florian K.) | MPL-2.0 | Drive and memory module sensors (used by LibreHardwareMonitor) |
| [HidSharp](https://www.zer7.com/software/hidsharp) | James F. Bellinger | Apache-2.0 | USB fan hubs and coolers (used by LibreHardwareMonitor) |
| Mono.Posix.NETStandard (with MonoPosixHelper) | Mono project | MIT | Dependency of LibreHardwareMonitor |
| System.Management, System.IO.Ports, System.Threading.AccessControl | .NET Foundation | MIT | Dependencies of LibreHardwareMonitor |

The licence text of each package ships inside its NuGet package. The WebView2 SDK, including its redistributable `WebView2Loader.dll`, is under a BSD 3-Clause licence. The TraceEvent package also contains two closed-source Microsoft helper DLLs (`KernelTraceControl.dll`, `msdia140.dll`); GPU Clocksmith's frame capture never uses them, so the build leaves them out and the CI build checks that they are absent. Every file bundled in GPU Clocksmith is therefore under an open-source licence.

The MPL-2.0 components are used unmodified, as published on NuGet; their source code is at the links above. MPL-2.0 and LGPL-2.1 cover only those components' own files: GPU Clocksmith's code stays under GPL-3.0, which is compatible with both.

## Not bundled, called at run time

| Component | Notes |
|---|---|
| NVIDIA NVML (`nvml.dll`) and NVAPI (`nvapi64.dll`) | Installed with the NVIDIA display driver. GPU Clocksmith does not include or redistribute any NVIDIA file. |
| Microsoft Edge WebView2 Runtime | Part of Windows 11; installed separately on Windows 10. |
| [PawnIO](https://pawnio.eu) driver by namazso | GPL-2.0 (with an exception for programs that talk to it only through its device interface, as LibreHardwareMonitor does). Not bundled: the installer offers to download its official signed setup from [its GitHub release](https://github.com/namazso/PawnIO.Setup/releases), and the app links to [pawnio.eu](https://pawnio.eu). Without it, CPU and motherboard sensors and case fan control are unavailable; everything else works. |

## Interface information from other projects

| Project | Licence | What GPU Clocksmith uses |
|---|---|---|
| [nvapi-rs](https://github.com/arcnmx/nvapi-rs) by arcnmx | MIT | The function IDs and structure layouts of NVAPI functions that NVIDIA does not publish (voltage/frequency curve, voltage, P-states, fan tachometer). No code was copied. These interfaces were originally worked out by the authors of nvapi-rs and similar projects; GPU Clocksmith relies on that published work and does no reverse engineering of its own. |
| [msiaf / aiup](https://github.com/hekmon/aiup) by hekmon | MIT | The documented layout of MSI Afterburner's curve (`VFCurve`) and fan-curve data, for the Afterburner import. No code was copied. |

The MIT licence of both projects requires their copyright notice to accompany copies of their software. No part of their software is copied into GPU Clocksmith; they are credited here because GPU Clocksmith depends on the information they published.

## Platform interfaces

Function signatures and structure layouts of public Windows and NVIDIA APIs (D3DKMT adapter queries, PDH counters, Task Scheduler XML, Event Tracing for Windows provider GUIDs and event IDs, NVML functions) are declared in GPU Clocksmith's own code from the vendors' public documentation, as any program calling those APIs must. No header files or SDK code are included.

## Build tools (not distributed)

| Tool | Licence |
|---|---|
| .NET 8 SDK | MIT |
| Pillow (used by `tools/write_ico.py` to make `Assets/app.ico`) | MIT-CMU (HPND) |
| Inno Setup 6 (Jordan Russell and Martijn Laan) | Inno Setup licence; installers made with it may be distributed freely, including commercially |

## Original work

Everything else in this repository was written for GPU Clocksmith: the C# code, the XAML theme and control templates, the HTML, CSS and JavaScript, every icon (hand-drawn SVG and XAML paths), the app icon and the installer script. No code was copied from MSI Afterburner, RivaTuner, NVIDIA SDKs or any other closed-source product, and no application was decompiled or disassembled to make it. Fonts are the Windows system fonts (Segoe UI); none are bundled.

## Trademarks

NVIDIA, GeForce, NVML and NVAPI are trademarks of NVIDIA Corporation. MSI Afterburner is a product of Micro-Star International. RivaTuner is a product of Guru3D. AMD, Radeon, Intel and Arc are trademarks of their owners. GPU Clocksmith is not affiliated with or endorsed by any of them; names are used only to describe compatibility.
