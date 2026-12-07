# GPU Clocksmith

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-support%20GPU%20Clocksmith-FFDD00?logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/redrixgt)
[![Latest release](https://img.shields.io/github/v/release/RedrixTTV/GPU-Clocksmith?label=download)](https://github.com/RedrixTTV/GPU-Clocksmith/releases/latest)
[![Licence: GPL-3.0](https://img.shields.io/badge/licence-GPL--3.0-blue)](LICENSE)

**Free, open-source GPU overclocking, undervolting and monitoring tool for Windows**, with an in-game FPS overlay. GPU Clocksmith does what you'd normally use MSI Afterburner plus RivaTuner for, in one smaller app with a simpler interface: tune NVIDIA GeForce cards, edit the V/F curve point by point, set custom fan curves, and test VRAM overclocks for stability.

![GPU Clocksmith's Tune page](docs/images/tune.png)

**[Download](https://github.com/RedrixTTV/GPU-Clocksmith/releases/latest)** · **[Website](https://redrixttv.github.io/GPU-Clocksmith/)** · **[Full guide](docs/GUIDE.md)** · **[Buy me a coffee](https://buymeacoffee.com/redrixgt)**

## Features

| | |
|---|---|
| **Tuning** | Core and memory offsets, power limit in exact watts, temperature limit, core voltage, boost lock, clock and memory ranges |
| **V/F curve** | Per-point editor (Ctrl + F) with tilt, straighten, flatten and voltage ceiling, and an on/off toggle |
| **GPU fans** | Auto, fixed or your own curve, per fan channel |
| **Case fans** | Motherboard fan headers and fan hubs: auto, fixed or a curve on any temperature, plus quiet and full-speed modes from the tray |
| **Overlay** | Built in, over the game or as a floating window on another monitor. Nothing is injected into games |
| **Monitoring** | Live graphs, CSV logging, every GPU sensor, plus CPU, motherboard, drive and memory sensors (LibreHardwareMonitor) |
| **Tray readings** | Pin any reading (CPU or GPU temperature, fan speed…) to the notification area as its own icon |
| **Memory test** | Tests a VRAM overclock for errors and can find the highest stable offset |
| **Benchmark compare** | Record two runs and compare every reading side by side |
| **Profiles** | Five slots, hotkeys, apply at startup |
| **Safety** | Every setting is read back to confirm it took, plus crash recovery |
| **Afterburner import** | Brings over your Afterburner profiles, curve and fan curve |

## Supported GPUs

- **NVIDIA GeForce:** tuning and monitoring.
- **AMD, Intel and integrated GPUs:** monitoring only.

## Requirements

- Windows 10 (19041 or later) or Windows 11, 64-bit
- An NVIDIA driver for tuning
- Administrator rights (asked for at start)
- Optional: the free [PawnIO](https://pawnio.eu) driver, for CPU and motherboard sensors and case fan control (the installer offers to install it)

## Quick start

1. Run `GPU-Clocksmith-Setup-<version>.exe` from the [Releases page](https://github.com/RedrixTTV/GPU-Clocksmith/releases/latest).
2. Set your offsets and limits on the **Tune** page and press **Apply**.
3. Save them to a profile slot, and tick **Apply at startup** to keep them.
4. Turn on the overlay on the **Overlay** page, or press Ctrl + Alt + O in a game.

## A look around

| Curve editor | Memory test |
|---|---|
| ![Per-point curve editor](docs/images/curve-editor.png) | ![Memory test showing a pass](docs/images/memory.png) |
| **Overlay** | **Benchmark compare** |
| ![Overlay settings with a live preview](docs/images/overlay.png) | ![Two benchmark runs compared](docs/images/compare.png) |
| **Case fans** | **Sensors** |
| ![Case fan control with a curve per fan](docs/images/casefans.png) | ![Every sensor, with overlay, graph and tray ticks](docs/images/sensors.png) |

Every page is explained, with screenshots, in the **[guide](docs/GUIDE.md)**.

## Hotkeys

| Action | Default |
|---|---|
| Show / hide overlay | Ctrl + Alt + O |
| Apply profile 1–5 | Ctrl + Alt + 1 … 5 |
| Switch GPU | Ctrl + Alt + G |
| Start / stop recording | Ctrl + Alt + R |
| Reset, curve editor, boost lock | Set your own in Settings |

## Command line

| Option | Does |
|---|---|
| `--status`, `--list-gpus`, `--vf-curve` | Print a report |
| `--apply-profile N`, `--reset`, `--boost-lock`, `--gpu N` | Control the running GPU Clocksmith |
| `--read-only` | Start without applying saved settings (recovery) |
| `--tray` | Start in the tray |

## Safety

- Values are kept inside the range the driver reports, and every write is read back.
- Curve editing only turns on after a one-time self-test on your card.
- If the display driver crashes soon after you apply, GPU Clocksmith goes back to your previous settings.
- GPU fans return to the card's own control, and case fans to the motherboard's, when GPU Clocksmith closes.

**Use at your own risk.** Overclocking and undervolting can make a system unstable. GPU Clocksmith comes with no warranty (see the licence). Builds aren't code-signed yet, so Windows SmartScreen may warn on first run.

## Build from source

1. Install the tools once: `winget install Microsoft.DotNet.SDK.8` and `winget install JRSoftware.InnoSetup`.
2. Double-click `build.bat`. You get `publish\GPUClocksmith.exe` and `dist\GPU-Clocksmith-Setup-<version>.exe`.
3. The version lives in `version.txt`; `bump.bat` raises it.

GitHub Actions builds the same files on every version tag. Signing: [SIGNING.md](SIGNING.md) and [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

<details>
<summary>Project layout</summary>

```
Gpu/                 NVIDIA (NVML, NVAPI), any-vendor adapters, fans, V/F curve
Monitoring/          FPS (ETW), CPU/RAM, system sensors and case fans (LibreHardwareMonitor), metrics, CSV log, recording
Osd/                 the overlay window
Shell/               tray, hotkeys, start-at-sign-in task, settings migration
Import/              MSI Afterburner import
Ui/                  native WPF pages and theme
wwwroot/             pages still drawn by WebView2 (open index.html in a browser for a preview)
MainWindow*.cs       connects everything to the interface
installer/           Inno Setup script
```
</details>

## Files

Settings and profiles: `%AppData%\GPU Clocksmith\settings.json`. Logs (when on): `Documents\GPU Clocksmith Logs`.

## Licence and credits

Free software under the [GNU General Public License v3.0](LICENSE). Credits and third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

GPU Clocksmith is not affiliated with or endorsed by NVIDIA, MSI or Guru3D/RivaTuner. Product names are used only to describe compatibility.

If GPU Clocksmith is useful to you, you can [buy me a coffee](https://buymeacoffee.com/redrixgt) (also linked at the top right of the app's Settings page).
