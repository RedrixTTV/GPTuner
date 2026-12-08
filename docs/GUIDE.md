# GPU Clocksmith 1.7.0 — Complete Guide

Guide for GPU Clocksmith 1.7.1 · [Download](https://github.com/RedrixTTV/GPU-Clocksmith/releases) · [Support the project](https://buymeacoffee.com/redrixgt)

GPU Clocksmith is one Windows app for GPU tuning, fan control, live monitoring and an in-game overlay. It also tests VRAM overclocks, records and compares benchmark runs, and reads back every setting it applies.

## 1. What GPU Clocksmith is

A compact alternative to MSI Afterburner with its own built-in overlay, a per-point curve editor with tilt tools, and a memory test. It runs as one process: no separate statistics server, nothing injected into games.

| GPU | Support |
| --- | --- |
| NVIDIA GeForce | Tuning and monitoring |
| AMD, Intel and integrated GPUs | Monitoring only |

GPU Clocksmith only talks to the GPU. It never changes NVIDIA driver profiles, game settings or Windows settings. The accent colour follows the GPU brand: green for NVIDIA, blue for Intel, red for AMD.

## 2. Installing and first start

| You need | Why |
| --- | --- |
| Windows 10 (19041+) or 11, 64-bit | The app is built for it |
| Administrator rights | The driver only accepts changes from an elevated app |
| An NVIDIA driver | For tuning (GPU Clocksmith uses the driver's own files) |
| WebView2 Runtime | Built into Windows 11; the installer warns if it's missing |
| PawnIO driver (optional) | Free and open source: CPU and motherboard sensors, and case fan control |

**Installer options:** desktop shortcut, Start menu shortcut, start when I sign in (off by default), and install the PawnIO driver (shown only if it is missing; downloads its official setup from GitHub and runs it). It removes older GPU Clocksmith installs first and keeps your settings.

**Uninstalling** removes the sign-in task and asks whether to delete your settings too (default: keep them).

**First start of a new version:** settings from older installs are imported if you have none, old copies and dead shortcuts are cleaned up, and everything is logged to `%AppData%\GPU Clocksmith\migration.log`.

**Which cards show:** NVIDIA cards start switched on; monitor-only cards start off. Change it in Settings → Graphics cards.

**One copy only:** launching GPU Clocksmith again brings the running window forward (two copies would fight over the fans).

## 3. Window, sidebar and tray

The window opens at 1400 × 920 (never bigger than your screen). The sidebar is native; Tune, Fan curve, Case fans, Monitor, Sensors, Memory, Overlay and Benchmark compare are drawn by WebView2, which starts only when you open one of them.

| Sidebar part | What it does |
| --- | --- |
| Pages | Tune, Fan curve, Case fans, Monitor, Sensors, Memory, Overlay, Benchmark compare, Settings |
| Live readings | GPU temperature, load and the game's FPS |
| Performance recording | Play / stop, a timer, and A and B markers (section 9) |
| Settings check | "Settings verified" (green) or "N settings not applied" (red). Click for details (section 11) |
| GPU switcher | Pick a card (also Ctrl + Alt + G) |

![The settings check opened from the sidebar](images/sidebar-check.png)

![The GPU switcher](images/gpu-switcher.png)

**Closing and the tray**

- The close button hides GPU Clocksmith to the tray (Settings → Keep running when closed).
- Left-click the tray icon to open it. Right-click for: Open, Profile 1–5, Reset to defaults, Show on-screen display, Start/Stop recording, Case fans: quiet, Case fans: full speed, Exit.
- The tray tooltip shows live readings, with "● REC" while recording.
- **Case fans: quiet** and **Case fans: full speed** are toggles (shown when case fans were found). Pick the ticked one again to go back to each fan's own setting.
- **Tray readings:** any reading ticked under **Tray** on the Sensors page gets its own icon showing its value (for example 61 for a CPU at 61 °C). Hover for the name and exact value; right-click to open GPU Clocksmith or remove it. Up to 12.
- **Exit** gives the fans back to the card and releases locks. Clock offsets stay until reset or a restart.

## 4. Tune page

Set clocks, limits, voltage, fans and profiles here. Nothing reaches the card until you press **Apply**.

![The Tune page](images/tune.png)

**Header:** status pill (No GPU · Monitoring only · Changes not applied · Profile N · Default settings · Tuned), GPU name, driver, VBIOS and PCIe, and tiles for temperature, load, core clock, power, voltage (marked "est." when estimated) and every fan's RPM.

**Clocks and limits.** "Limit:" shows what is holding the clock back right now (Power, Thermal, Hardware slowdown, Sync boost, Clock setting, Idle or none). Double-click any slider to reset it. A greyed-out slider says why under it.

| Control | What it does |
| --- | --- |
| Core clock | Offset in MHz. Locked while the V/F curve is on |
| V/F curve | On: your saved curve sets the clock, and the slider shows its live offset. Off: the curve is kept but ignored |
| Boost lock | Holds the core at a clock you choose (default: your peak). Click again to release |
| Curve | Opens the curve editor (Ctrl + F) |
| Memory clock | Offset in MHz, in Afterburner's units |
| Power limit | Exact watts, with % of default beside it |
| Temperature limit | Target temperature in °C |
| Core voltage | 0–100 %, when the card allows it |

![Choosing a boost lock clock](images/boost-lock.png)

**Fan card:** Auto (the card's own curve), Fixed (one speed) or Curve (your curve from the Fan curve page). In Curve mode, **Fan stop below** (next to Edit curve) stops the fans while the GPU is under a temperature you choose, 0–45 °C. They start again once the GPU is the hysteresis amount warmer, and always at once if the core, hot spot or memory passes 60 °C. Most GeForce cards can't be set below about 30 % by software, so for those the fans are handed to the card's own control to stop, which works on cards with a zero-RPM mode. "Set each fan separately" gives each fan channel its own setting. On many 3-fan cards two fans share one channel. Fans go back to Auto when GPU Clocksmith exits.

**Profiles:** five slots. Click one to apply it (also Ctrl + Alt + 1–5 and the tray). To save, tick "Save current values to a slot", name it, choose what it includes (Core & curve, Memory, Power, Temperature, Voltage, Fans) and click a slot. Right-click a slot while saving to clear it. A partial profile only changes its own parts.

![Fan card, profiles and GPU details](images/tune-fans-profiles.png)

**GPU details** (collapsible): CUDA cores, memory bus, PCIe, rated boost, highest curve clock, memory clock, power range, temperature limits, fans, VBIOS, UUID.

**Action bar** (bottom of the window):

| Control | What it does |
| --- | --- |
| Apply at startup | Re-apply every time GPU Clocksmith starts |
| Startup choice | Last applied settings, or one profile on its own |
| Reset | Card defaults: no offsets, 100 % power, auto fans, no curve or locks |
| Discard changes | Drop edits you haven't applied |
| Apply | Send everything to the card, then read it back |

## 5. Curve editor (Ctrl + F)

Works like Afterburner's Ctrl + F editor, with extra tools. Changes wait for **Apply**; **Reset to stock** clears every point.

![The per-point curve editor](images/curve-editor.png)

**One-time self-test:** before the first edit on a card and driver, GPU Clocksmith lowers one point by 15 MHz, checks the driver stored exactly that, then puts it back. If anything is off, editing stays off.

| To | Do |
| --- | --- |
| Move a point | Drag it, or ↑/↓ (5 MHz; Shift: 15) |
| Select | Click; Shift-click for a range; drag a box; Ctrl + A; ←/→ |
| Move the whole curve | Ctrl-drag |
| Add a set amount | Type MHz, press Shift |
| Tilt (T or Alt-drag) | Drag an end of a selection: the other end stays put, the shape is kept |
| Straighten (S) | Turn a selection into an exact straight line |
| Flatten above (F) | Every point above runs at the selected clock (undervolt) |
| Voltage ceiling | Never go above a chosen voltage |
| Lock voltage (L) / clock (K) | Hold the selected point |
| Undo / redo | Ctrl + Z / Ctrl + Y |
| Zoom / pan | Wheel / right-drag; double-click resets |

**Offset and limits tab:** one core offset, a maximum clock and a minimum clock, a memory clock range, and an undervolt helper ("run at X MHz using the voltage for Y MHz").

![The Offset and limits tab](images/curve-limits.png)

## 6. Fan curve, Case fans, Monitor and Sensors

**Fan curve:** fan speed against temperature (20–100 °C). Drag points; double-click to add or remove one. Hysteresis (0–10 °C, default 3) stops the fans hunting. "Use this curve" switches the fan mode to Curve.

![The Fan curve page](images/fan.png)

**Case fans:** every fan header and fan hub channel LibreHardwareMonitor can drive (needs the PawnIO driver). GPU fans are not listed here; they stay on the Tune and Fan curve pages. Changes take effect at once.

| Setting | What it does |
| --- | --- |
| Normal / Quiet / Full speed | Normal: each fan follows its own setting. Quiet: every fan at the quiet speed. Full speed: every fan at 100 %. Also in the tray menu |
| Quiet speed | 20–100 % (default 35 %) |
| Quiet mode steps aside at | While the CPU or GPU is at or above this temperature (default 80 °C), fans follow their own settings again |
| Per fan: Auto | The motherboard's own control (as set in the BIOS) |
| Per fan: Fixed | One speed, within what the header allows |
| Per fan: Curve | Speed by temperature with hysteresis. **Follows:** CPU temperature, GPU temperature, the hotter of the two, or any temperature sensor |
| Use this setting for every case fan | Copies one fan's setting to all of them |

If a curve's temperature stops reading, that fan goes back to the motherboard's control. Every case fan goes back to the motherboard when GPU Clocksmith closes or crashes, and duties are written again after sleep.

![Case fan control with a curve per fan](images/casefans.png)

**Monitor:** graphs of the last five minutes with min, average and max. "Choose graphs…" picks readings on the Sensors page. "Log to file" writes a CSV to `Documents\GPU Clocksmith Logs` (folder changeable).

![The Monitor page](images/monitor.png)

**Sensors:** every reading, searchable. Tick **Show** for the overlay, **Graph** for the Monitor page and **Tray** for its own notification-area icon. **System sensors** (on by default) reads CPU, motherboard, memory, drive, power supply and extra GPU sensors through LibreHardwareMonitor; CPU and motherboard sensors need the PawnIO driver, and the page links to it when it is missing.

| Group | Readings |
| --- | --- |
| Frames | FPS, frame time, 1 % and 0.1 % lows, frames per watt |
| GPU | Temperature, load, clocks, voltage, power, fans (% and RPM), VRAM, memory load, video, encoder, decoder, PCIe, energy |
| System | CPU usage, busiest core, CPU clock, CPU temperature, RAM, disk, network |
| Hardware | Every LibreHardwareMonitor sensor: CPU temperatures, clocks, voltages and power; motherboard temperatures, voltages and fans; GPU hot spot and memory junction; memory, drives, network, power supply, fan hubs |

Units match the rest of GPU Clocksmith: °C, V, A, W, MHz, %, RPM, MB, GB, MB/s and Wh.

![The Sensors page](images/sensors.png)

## 7. Memory test

Tests a VRAM overclock on the GPU and shows a green **PASS** or red **FAIL**.

![A passed memory test](images/memory.png)

**How it works:** fills as much free video memory as it can with patterns, reads it all back twice per pass, and counts every wrong value. Bandwidth is graphed for every pass. Any error, or a driver reset, is a FAIL. Falling bandwidth is flagged too, because GDDR6X retries failed transfers before it shows errors.

| Mode | Settings |
| --- | --- |
| Test current setting | 1, 3, 5, 10, 15 or 30 minutes |
| Find highest stable offset | Start, step (+25/50/100 MHz), stop, time per step. Stops at the first errors or when it gets slower, then offers the fastest error-free offset |

Your saved settings always come back afterwards. Every result is kept in a list. Close games first so more memory can be tested.

## 8. Overlay

Shows your chosen readings over games. Toggle with Ctrl + Alt + O, the Overlay page or the tray. FPS comes from the same Windows events PresentMon uses: nothing is injected, so anti-cheat isn't affected.

![Overlay settings with a live preview](images/overlay.png)

| Setting | Options |
| --- | --- |
| Mode | Over the game (click-through, in a corner) or Floating window (drag to any monitor) |
| Items | Tick and order any reading; "More sensors…" adds system sensors |
| Corner, distance, size, background | Top left by default · 16 px · 100 % · 60 % |
| Label colour | GPU brand (default) or one of six colours |
| Lock window position | Floating only: clicks pass through |
| Game to follow | Automatic, or a specific app |
| Frame time graph | On by default |
| Only while a game is running | On by default |
| Hide from screenshots and recordings | You see it; OBS and screenshots don't |
| Compatibility window | Only if the overlay shows as a black box |
| Never show in these apps | Browsers, Discord, Spotify and others by default |

Works over borderless and windowed games. Exclusive fullscreen hides it: use borderless or the floating window.

## 9. Performance recording and Benchmark compare

Record a benchmark, change settings, record it again, and compare. Can be switched off in Settings.

1. Press **play** in the sidebar (or Ctrl + Alt + R) when the benchmark starts and **stop** when it ends. That's run **A**.
2. Change your settings and record the same benchmark again: run **B**. Recording again replaces B.
3. Open **Benchmark compare**.

Each run records FPS, lows, frame time, clocks, voltage, power, temperatures, fans, VRAM, CPU and RAM at your update interval, plus the settings in use and the game.

![Two runs compared](images/compare.png)

The page shows both runs' settings (differences highlighted), a results table (green better, red worse) and A-vs-B graphs. Both runs are deleted when you leave the page.

## 10. Settings

![The Settings page](images/settings.png)

| Setting | Default | What it does |
| --- | --- | --- |
| Start with Windows | Off | Starts in the tray at sign-in, no permission prompt |
| Start minimised to tray | Off | Skip the window |
| Keep running when closed | On | Close hides to the tray |
| Delay after sign-in | 10 s | Wait for the driver before starting |
| Crash guard | On | After a driver crash within 30 minutes of an apply, go back to the previous settings |
| Re-apply after sleep | On | Restore settings the driver drops on wake-up |
| Apply to identical GPUs | On | Same settings for identical cards |
| Settings applied at startup | Last applied | Or one profile |
| Performance recording | On | The whole recording feature |
| Check applied settings | Every 30 s | Or after applying only, 10 s, 1 min, 5 min |
| Re-apply when settings drift | Off | At most once every 5 minutes |
| Update interval | 1000 ms | 250–5000 ms |

Also on this page: **Graphics cards** (a switch per card), **Import from MSI Afterburner**, **Voltage/frequency curve diagnostic** (a read-only report), **Hotkeys** and **About**. The small "Buy me a coffee" link at the top right opens the support page in your browser.

| Hotkey | Default |
| --- | --- |
| Show / hide overlay | Ctrl + Alt + O |
| Apply profile 1–5 | Ctrl + Alt + 1 … 5 |
| Next GPU | Ctrl + Alt + G |
| Start / stop recording | Ctrl + Alt + R |
| Reset, curve editor, boost lock | Not set |

## 11. How settings reach the card

Only NVIDIA's own driver libraries can change the GPU, and every value written is read back.

![GPU Clocksmith architecture: interface, host, driver interfaces and LibreHardwareMonitor](architecture.png)

| Setting | Route |
| --- | --- |
| Core and memory offsets | NVML, with two fallbacks; the old value is restored if a write doesn't stick |
| Power, temperature, fans, clock ranges | NVML |
| Curve, core voltage, boost lock | NVAPI, after the self-test |
| Voltage reading | NVAPI, then system sensors, then an estimate |
| Fan RPM | NVML, then system sensors, then NVAPI |
| System sensors and case fans | LibreHardwareMonitor, through the PawnIO driver for CPU, motherboard and fan headers |
| Non-NVIDIA cards | Windows counters (read only) |

**Settings check:** 1.5 s after each apply, and then on your chosen interval, every value is read back. Each shows Verified, Differs, Refused or Sent (values the driver can't report, such as clock ranges). The curve is only checked while the V/F curve toggle is on, and checks pause during a memory test.

**Recovery:**

- **Crash guard** reverts after a display-driver crash (nvlddmkm 13, 14, 153; Display 4101) within 30 minutes of an apply.
- **Re-apply after sleep** restores dropped settings.
- If GPU Clocksmith crashes, the fans are still handed back to the card.
- `GPUClocksmith.exe --read-only` starts without applying anything.

## 12. Command line

`GPUClocksmith.exe --help` lists everything.

| Option | Does |
| --- | --- |
| `--list-gpus` | List GPUs and what GPU Clocksmith can do with each |
| `--status` | Clocks, offsets, limits, temperatures, fans |
| `--vf-curve` | Print the voltage/frequency curve |
| `--apply-profile N` | Apply profile 1–5 |
| `--reset` | Back to defaults |
| `--boost-lock` | Toggle the boost lock |
| `--gpu N` | Show GPU N |
| `--read-only` | Start without applying saved settings |
| `--tray` | Start in the tray |
| `--nvapi-probe` | Read-only curve diagnostic |

Commands go to the running GPU Clocksmith if there is one. Example: a shortcut to `GPUClocksmith.exe --apply-profile 2` switches to a quiet profile.

## 13. Importing from MSI Afterburner

Settings → **Import…** finds Afterburner's profile for your card and shows everything before changing anything. Choose whether to apply the startup settings now and at every start, then press **Import**.

![The Afterburner import dialog](images/import.png)

| Afterburner | GPU Clocksmith |
| --- | --- |
| Core and memory offsets | Core and memory offsets (memory units checked on first apply) |
| VF curve | Per-point curve (a flat offset becomes a core offset) |
| Power and temperature limits | Power and temperature limits |
| Core voltage | Core voltage |
| Fan mode, speed, fan 2 settings | Fan modes |
| Software fan curve | Fan curve |

Not imported: Afterburner hotkeys, RivaTuner overlay settings, and curve lock data.

## 14. Files, building and troubleshooting

| Location | Contents |
| --- | --- |
| `%AppData%\GPU Clocksmith\settings.json` | All settings, profiles and test results |
| `%AppData%\GPU Clocksmith\errors.log`, `migration.log` | Errors and migration log |
| `%AppData%\GPU Clocksmith\curve-diagnostic_<date>.txt` | Curve diagnostic reports |
| `%AppData%\GPU Clocksmith\perf\` | Recordings, until compared |
| `Documents\GPU Clocksmith Logs\` | CSV logs |

**Light on resources:** every reading is cheap (filtered frame capture, one counter query per reading, the sensor library kept open), the reading thread runs below normal priority, and the window's page sleeps in the tray. Numbers always use "." as the decimal point.

**Building:**

1. `winget install Microsoft.DotNet.SDK.8` and `winget install JRSoftware.InnoSetup`.
2. Run `build.bat` → `publish\GPUClocksmith.exe` and `dist\GPU-Clocksmith-Setup-<version>.exe`.
3. `version.txt` holds the version; `bump.bat` raises it.

Optional signing: copy `sign.example.bat` to `sign.local.bat` with your certificate, and `build.bat` signs the exe, installer and uninstaller. See `SIGNING.md`.

| Problem | Fix |
| --- | --- |
| A slider is greyed out | Read the line under it; run the curve diagnostic |
| Overlay is a black box | Overlay → Compatibility window |
| No FPS | Bring the game to the front; check the exclude list |
| Unstable after applying | Crash guard reverts; or start with `--read-only` and Reset |
| "N settings not applied" | Open the pill; another tuner may be overriding GPU Clocksmith |
| Memory test: WebGPU unavailable | Update the WebView2 Runtime |
| No CPU temperature or case fans | Install PawnIO (Sensors page → Get PawnIO), then restart GPU Clocksmith |
| A case fan header isn't listed | Some boards only allow fan control in the BIOS, or set the header to PWM/DC there |

**Limits:** non-NVIDIA cards are monitor-only; exclusive fullscreen hides the overlay; CPU and motherboard sensors and case fans need the PawnIO driver; curve editing needs the self-test to pass.
