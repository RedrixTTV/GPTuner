# GPTuner

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-support%20GPTuner-FFDD00?logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/redrixgt)
[![Latest release](https://img.shields.io/github/v/release/RedrixTTV/GPTuner?label=download)](https://github.com/RedrixTTV/GPTuner/releases/latest)
[![Licence: GPL-3.0](https://img.shields.io/badge/licence-GPL--3.0-blue)](LICENSE)

A compact GPU tuner, monitor and in-game overlay for Windows. GPTuner covers what people usually run MSI Afterburner plus RivaTuner Statistics Server for, in one smaller app with a simpler interface, and adds tools Afterburner doesn't have: a VRAM stability test, a per-point curve editor with tilt tools, benchmark recording and A/B comparison, and a read-back check of every applied setting.

- **Download:** the installer is on the [Releases page](https://github.com/RedrixTTV/GPTuner/releases/latest).
- **Full guide:** [docs/GUIDE.md](docs/GUIDE.md) covers every page, setting, hotkey and command-line option.
- **Support the project:** if GPTuner is useful to you, you can [buy me a coffee](https://buymeacoffee.com/redrixgt) (also linked at the top right of the app's Settings page).

## At a glance

| Area | What you get |
|---|---|
| Tuning (NVIDIA) | Core and memory offsets, per-point V/F curve (Ctrl + F) with tilt, straighten, flatten and voltage ceiling, power limit in exact watts, temperature limit, core voltage, boost lock, clock and memory ranges |
| Fans | Auto, fixed or custom curve with hysteresis, per fan channel |
| Overlay | Built in, no statistics server: over the game or as a floating window on another monitor; FPS, frame time and lows from the same Windows events PresentMon uses, so nothing is injected into games |
| Monitoring | Live graphs, CSV logging, every NVIDIA sensor plus HWiNFO sensors; AMD, Intel and integrated GPUs are monitored too |
| Memory test | VRAM error test on the GPU (WebGPU), with an automatic search for the highest stable memory offset |
| Benchmark compare | Record run A and run B, then compare every reading side by side |
| Safety | One-time curve self-test, read-back of every write, applied-settings check, crash guard, re-apply after sleep, `--read-only` recovery start |
| Afterburner | Imports Afterburner's profiles, startup settings, curve and fan curve |

GPTuner only talks to the GPU through NVIDIA's own driver libraries. It never changes NVIDIA driver profiles, game settings or Windows settings.

## Use at your own risk

Overclocking, undervolting and changing power or fan settings can make a system unstable and, in rare cases, damage hardware or void a warranty. GPTuner limits every value to the range the driver reports and checks what it writes, but it comes with **no warranty** (see the licence). The installer is not code-signed yet, so Windows SmartScreen may warn on first run; [SIGNING.md](SIGNING.md) describes how signed builds are made, and [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md) is the project's signing policy.

## Build and install

On Windows, install the build tools once:

```
winget install Microsoft.DotNet.SDK.8
winget install JRSoftware.InnoSetup
```

Then double-click **build.bat**. To sign the build, see [SIGNING.md](SIGNING.md). It creates:

- `publish\GPTuner.exe`: the app, self-contained.
- `dist\GPTuner-Setup-<version>.exe`: the installer (shortcuts, optional start at sign-in, uninstaller).

The version lives in `version.txt` and nowhere else. `bump.bat` raises it before a release: 1.3.0 → 1.4.0 … 1.9.0 → 2.0.0 (never 1.10.0). `bump.bat patch` gives 1.3.1, `bump.bat major` 2.0.0.

GPTuner asks for administrator rights when it starts. The driver only accepts clock, power and fan changes from an elevated app, and Windows only allows frame-rate capture for one.

## GPUs

The switcher in the bottom-left corner lists every graphics adapter: discrete cards, integrated graphics and multi-GPU setups, from any vendor. Click it (or press Ctrl + Alt + G) to change which GPU the app shows. The accent colour follows the selected GPU's brand.

| GPU | What GPTuner does |
|---|---|
| NVIDIA GeForce | Full tuning, fan control, clock curve and every sensor (through NVML) |
| AMD Radeon, Intel Arc, integrated graphics | Monitoring: load and memory use (Windows GPU counters, as in Task Manager), plus temperature, core and memory clock and power where the driver reports them |

Every NVIDIA card keeps its own applied settings and fan mode, and all their fan curves keep running whichever GPU is on screen.

## Features

**Tune:** core and memory clock offsets, V/F curve toggle, power limit (exact watts and %), temperature limit, core voltage, Apply / Discard / Reset, 5 profiles (Ctrl + Alt + 1…5) and apply-at-startup with a chosen profile.

**Clock curve (Ctrl + F, or "Curve" next to Core clock).** A graph of the clock the card runs at each step of its stock curve:
- Drag the curve to shift every step (the core offset).
- Drag the flat line to set a **maximum clock**. A raised and capped curve is an undervolt, because the cap is reached at a lower voltage. The editor tells you which stock clock's voltage you end up using.
- **Hold at least** keeps the clock from dropping below a value.
- The undervolt helper sets everything from one sentence: "run at 2700 MHz using the voltage the card normally uses for 2550 MHz".

**Fan:** Auto, Fixed or a custom curve with hysteresis. The fans go back to Auto when GPTuner exits.

**Monitor:** live graphs (min, average, max, hover for values) and CSV logging.

**Overlay:** items, order, corner, size, background, label colour (default: match the GPU brand), a frame time graph, show-only-in-games, an exclude list, hide-from-capture and a toggle hotkey.

**Import from MSI Afterburner** (Settings). GPTuner finds Afterburner's install folder and the profile file for the selected GPU (matched by its PCI IDs, the way Afterburner names them). It then shows exactly what it found before changing anything:
- `[Startup]` and `[Profile1]`–`[Profile5]`: core offset, memory offset, power limit, temperature limit and fan mode/speed.
- The software fan curve from `MSIAfterburner.cfg`.
- Options to apply the startup settings now and at every start.

## Limits

- **Curve editing on a new card or driver needs the one-time self-test** described below. If the driver's layout doesn't match, editing stays off rather than guess.
- **Overlay in exclusive fullscreen:** the overlay shows over borderless and windowed games, or as a floating window on another monitor. Nothing is injected into games.
- **CPU temperatures need HWiNFO** running with "Shared Memory Support" on. GPTuner installs no kernel driver of its own.
- **AMD and Intel GPUs:** monitoring only.
- **Afterburner hotkeys, RivaTuner overlay settings, and curve-lock data saved inside Afterburner curves** aren't imported.

## Per-point voltage/frequency curve (Ctrl + F)

The curve editor has two tabs.

**Per-point curve.** This works like Afterburner's Ctrl+F editor: every point is the clock the GPU runs at one voltage.
- Drag a point, Shift-click to select a range, or Ctrl-drag to move the whole curve.
- ↑/↓ nudges the selection by 5 MHz (Shift: 15).
- **F** flattens every point above the selection: this is how you undervolt.
- **L** locks the GPU to the selected point's voltage.
- **Shift** adds a fixed amount to the selection or the whole curve.
- The readout tells you the peak clock, the voltage it's reached at, and how many mV of undervolt that is compared with stock.
- **Core voltage (%)** appears on the Tune page when the card allows it.

**Offset and limits.** One offset, plus a maximum clock and a hold-at-least clock (NVML locked clocks).

### How the curve is kept safe

These functions aren't in NVIDIA's public SDK. GPTuner uses the IDs and layouts published by the open-source nvapi-rs project (github.com/arcnmx/nvapi-rs, MIT licence), and every published structure size was checked against the sum of its fields. Because those layouts were mapped on older GPU generations:

1. **Check when GPTuner starts.** The curve must read back plausibly: voltages between 0.4 and 1.3 V and in order, and at least 10 points. Otherwise editing stays off.
2. **One-time self-test** per card and driver version. GPTuner lowers one mid-curve point by 15 MHz; a lower clock is always safe. It checks that the driver stored exactly that and changed nothing else, and learns the units by comparing the curve's top with the card's maximum clock. Then it restores the original and checks the restore. If anything is off, every point is reset to stock and editing stays off.
3. **Every write is a read-modify-write** of the exact structure the driver returned; only the offset fields change. Each write is read back and compared. On any mismatch the curve goes back to stock and editing is switched off until the self-test is run again.
4. **Voltage lock** is checked against the live core voltage. If the voltage doesn't follow, the lock is undone. GPTuner releases any lock when it closes.

The read-only diagnostic (Settings, or `GPTuner.exe --nvapi-probe`) is still there. It saves a full report of what the driver returns, which is useful if the self-test doesn't pass on your card.

## Performance controls added beyond Afterburner

- **Boost lock** (button next to Core clock, or a hotkey): holds the core at the curve's peak clock. **Lock clock (K)** in the curve editor holds it at any point's clock. Locks stay on across applies and are released when GPTuner closes.
- **Voltage ceiling:** pick a voltage in the curve editor and every point above it runs at that point's clock, so the GPU never needs more voltage than that.
- **Curve editor:**
  - undo/redo (Ctrl+Z / Ctrl+Y);
  - box selection (drag on empty space);
  - zoom (mouse wheel), pan (right-drag), double-click to reset the view;
  - ←/→ to move or extend the selection.
- **Memory clock range:** an "at most" or "at least" memory clock (NVML locked memory clocks), in the curve editor's Offset and limits tab.
- **Power limit in watts** as well as %.
- **Per-fan control:** with "Set each fan separately", every fan gets its own Auto, Fixed or Curve setting. Afterburner's separate fan 2 settings (`FanMode2`/`FanSpeed2`) import into this.
- **Partial profiles:** when saving, choose what the profile includes (core and curve, memory, power, temperature, voltage, fans). Applying it changes only those parts and keeps the rest.
- **Crash guard:** GPTuner watches Windows' log for display-driver crashes and resets (nvlddmkm 13/14/153, Display 4101). If one happens within 30 minutes of applying settings, it goes back to the previous settings and tells you the last ones were probably unstable.
- **Applied-settings check:** after every apply, and on a timer you choose in Settings, every value is read back from the driver and compared with what you set. The sidebar shows "Settings verified" or how many didn't take, with a per-setting list. Optional automatic re-apply when something drifts.
- **Clock offset routes:** NVML VF offsets, then NVML clock offsets (R555+), then NVAPI P-states with read-back, so the core and memory sliders work across old and new drivers.
- **Re-apply after sleep:** settings the driver drops on wake-up are put back.
- **Apply to identical GPUs:** with several cards of the same model and board, they all get the same settings.
- **Delay after sign-in:** how long Windows waits before starting GPTuner.
- **GPU details:** CUDA cores, memory bus, PCIe (max), rated boost, highest curve clock, power limit range, slowdown, shutdown and memory temperature limits, fans, VBIOS.
- **Command line** (`GPTuner.exe --help`):
  - `--list-gpus`, `--status`, `--vf-curve` (read-only reports);
  - `--apply-profile N`, `--reset`, `--boost-lock`, `--gpu N` (passed to the running GPTuner);
  - `--read-only`: start without applying any saved settings, to recover from a bad overclock.

### Not added, and why

mVolt+ also lists voltage-rail limits (NVVDD/MSVDD), VMIN/REL offsets, fabric/XBAR/SYS clocks, overcurrent protection, board input current and a BIOS override. Its documentation names Blackwell (RTX 50) as the main target and marks older cards as experimental. These controls need NVIDIA interfaces that aren't published, and there is no verified layout for them on the 4080 SUPER. GPTuner doesn't guess at commands that change voltages or power delivery.

## Sensors and the overlay

The **Sensors** page lists every reading. Tick **Show** to add one to the overlay, and **Graph** to add it to the Monitor page.

- **Built in:**
  - FPS, frame time, 1% and 0.1% lows, frames per watt;
  - GPU temperature, load, clocks, core voltage, power (W and %), fan (% and RPM), VRAM (MB and %), memory controller, video encoder and decoder, PCIe traffic, energy used this session;
  - CPU usage, busiest core, effective CPU clock, RAM (MB and %), disk read/write and network.
- **HWiNFO:** with HWiNFO running and its "Shared Memory Support" setting on, every HWiNFO sensor appears too: CPU package and core temperatures, GPU hot spot and memory junction, VRM, motherboard, fan RPMs and more. This is the same source Afterburner's HWiNFO plugin uses.

**Overlay modes**, with the same look in both:
- **Over the game:** click-through, in a corner of the main display.
- **Floating window:** like PresentMon's overlay. Drag it to any monitor, such as a second screen. It never takes focus from the game. Turn on "Lock window position" to make it click-through.
- **Game to follow:** Automatic follows the game in front, and keeps following it when you click the overlay or the desktop on another monitor. You can also pin a specific app.

## Afterburner import

GPTuner reads Afterburner's files in their published formats:

| Afterburner | GPTuner |
|---|---|
| `CoreClkBoost` (kHz) | Core offset |
| `VFCurve` (format 2.0: voltage, stock clock, offset per point) | Per-point curve, matched point by point by voltage. A curve with the same offset everywhere becomes a core offset. |
| `MemClkBoost` (kHz) | Memory offset. On the first apply it's checked against NVIDIA's own P-state offset, the value Afterburner writes, and NVML's units are corrected if they differ. |
| `PowerLimit`, `ThermalLimit` | Power and temperature limits |
| `CoreVoltageBoost` | Core voltage (%) |
| `FanMode` 0 / 1, `FanSpeed` | Auto or the software curve / fixed speed |
| `SwAutoFanControl`, `SwAutoFanControlCurve` (format 1.0) | Fan curve |

Curve and fan-curve layouts: as documented by open-source Afterburner profile tools (for example the MIT-licensed `msiaf` package in github.com/hekmon/aiup). Lock and reference-temperature data stored after the curve points by newer Afterburner versions isn't imported.

## How it works

| Part | Uses |
|---|---|
| NVIDIA tuning and sensors | NVML (`nvml.dll`, installed with every GeForce driver): offsets, power and temperature limits, fan control, locked clocks |
| Adapter list, AMD/Intel sensors | Windows D3DKMT adapter queries and the "GPU Engine" / "GPU Adapter Memory" performance counters |
| FPS, frame time, 1% low | Direct3D Present events through Event Tracing for Windows (Microsoft TraceEvent) |
| Overlay | Transparent, always-on-top window: click-through over the game, or a movable floating window |
| Voltage/frequency curve, voltage, voltage lock | NVAPI (`nvapi64.dll`), with the self-test and read-back checks above |
| HWiNFO sensors | HWiNFO's shared memory (`Global\\HWiNFO_SENS_SM2`), read using the sizes HWiNFO writes into its own header |

Settings and profiles: `%AppData%\GPTuner\settings.json`. Errors: `%AppData%\GPTuner\errors.log`. Settings found from older installs are imported on first start; see `%AppData%\GPTuner\migration.log`.

## Changing the look

The interface is moving from the web view to native WPF one page at a time (`NativePages` in MainWindow.Shell.cs lists the ported ones). Native colours, sizes and control styles are in `Ui/Theme.xaml`, matching `wwwroot/theme.css`; the accent per GPU brand is in `Ui/Theme.cs`. Open `wwwroot/index.html` in a browser to preview the web pages with a simulated RTX 4080 SUPER, Arc A770 and AMD integrated GPU.

## Project layout

```
Gpu/Nvml.cs, NvmlGpu.cs   NVIDIA: sensors, limits, offsets, power, temperature, locked clocks, fans
Gpu/Wddm.cs               every adapter via Windows (name, IDs, memory, temperature/clocks if reported)
Gpu/GpuCounters.cs        load and VRAM for any GPU (Task Manager's counters)
Gpu/GpuCatalog.cs         the GPU list: adapters matched to NVIDIA devices
Gpu/FanController.cs      Auto / Fixed / Curve with hysteresis
Import/AfterburnerImport.cs  reads Afterburner's profile and settings files
Monitoring/               FPS (ETW), CPU/RAM, metric list, CSV log
Osd/OverlayWindow.cs      the on-screen display
Shell/WindowsShell.cs     tray, hotkeys, start-at-sign-in task, dark title bar
Shell/Migration.cs        imports settings from older installs, clears their leftovers
MainWindow.xaml.cs        connects everything to the interface (native shell and web view)
MainWindow.Shell.cs       native window: sidebar, page switching, toasts, Afterburner import dialog
Ui/                       native pages and theme (Settings so far)
wwwroot/                  pages not ported yet (HTML/CSS/JS in WebView2, embedded mode)
version.txt, bump.bat     the version number and the script that raises it
```

## Licence and credits

GPTuner is free software under the [GNU General Public License v3.0](LICENSE). Third-party components and credits are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

GPTuner is not affiliated with or endorsed by NVIDIA, MSI, Guru3D/RivaTuner, HWiNFO or the mVolt project. Product names are used only to describe compatibility.
