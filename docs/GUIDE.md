# GPTuner 1.5.0 — Complete Guide

Guide for GPTuner 1.5.0 · [Download](https://github.com/RedrixTTV/GPTuner/releases) · [Support the project](https://buymeacoffee.com/redrixgt)

GPTuner is one Windows app that does what most people run MSI Afterburner plus RivaTuner Statistics Server for: GPU tuning, fan control, live monitoring and an in-game overlay. On top of that it adds a VRAM stability test, benchmark recording and comparison, a read-back check of every applied setting, and automatic recovery from unstable settings.

## 1. What GPTuner is

GPTuner is a compact alternative to MSI Afterburner with its own built-in overlay, plus extras that mVolt+ users look for (a memory test, a per-point curve with tilt tools). It runs as one process: no separate statistics server, no injection into games.

| GPU | What GPTuner does |
| --- | --- |
| NVIDIA GeForce | Full tuning: core and memory offsets, per-point voltage/frequency curve, power and temperature limits, core voltage, boost lock, clock and memory ranges, fan control, every sensor |
| AMD Radeon, Intel Arc, integrated graphics | Monitoring only: load and VRAM use (the same counters as Task Manager), plus temperature, clocks and power where the driver reports them |

What GPTuner never touches:

- NVIDIA driver profiles (Control Panel settings)
- Game settings or game files
- Windows settings

It only talks to the GPU through NVIDIA's driver libraries, and nothing is injected into games, so anti-cheat systems are not affected.

The accent colour follows the selected GPU's brand: green for NVIDIA, blue for Intel Arc, red for AMD.

## 2. Installing, updating and first start

GPTuner needs Windows 10 or 11 (64-bit), administrator rights and, for its web-drawn pages, the Microsoft Edge WebView2 Runtime (built into Windows 11). The app itself is self-contained: .NET does not need to be installed.

### Requirements

| Item | Why |
| --- | --- |
| Windows 10 (19041 or later) or Windows 11, 64-bit | The app is built for win-x64 |
| Administrator rights | NVIDIA's driver only accepts clock, power and fan changes from an elevated app, and Windows only allows frame-rate capture (ETW) for one |
| NVIDIA GeForce driver | Provides nvml.dll and nvapi64.dll, which GPTuner calls. Nothing NVIDIA ships is bundled |
| WebView2 Runtime | Draws the pages not yet ported to native WPF. The installer warns if it is missing |
| HWiNFO (optional) | With "Shared Memory Support" on, adds CPU temperatures, GPU hot spot, memory junction, VRM, every fan RPM and more |

### Installer

Run `GPTuner-Setup-<version>.exe`. It installs to Program Files and offers three options:

- Create a desktop shortcut
- Create a Start menu shortcut
- Start GPTuner when I sign in (in the tray), off by default

Before installing, the installer:

1. Asks before reinstalling the same version.
2. Silently uninstalls older GPTuner installs registered differently (another installer ID, per-user, MSI).
3. Backs up `settings.json` first and puts it back if an old uninstaller removed it.
4. Removes duplicate per-user shortcuts and the old `wwwroot` folder.

Uninstalling removes the sign-in task and asks whether to also delete your settings, profiles, fan curve and overlay setup (default: keep them).

### First start and migration

On the first start of each new version, GPTuner runs a one-time migration and logs it to `%AppData%\GPTuner\migration.log`:

- Looks for settings left by older installs (next to the exe, Program Files, LocalAppData, an old per-user install, ProgramData, Documents). If there is no current settings file, the newest one found is imported. Old files are renamed to `settings.json.migrated`, never deleted.
- Removes old program copies and their browser caches.
- Replaces old Windows "Run" start-up entries with the sign-in task (start-with-Windows stays on).
- Deletes GPTuner shortcuts that point to a missing file.

Which cards appear first: cards GPTuner can tune start switched on; monitor-only cards (integrated, AMD, Intel) start off. A PC with no tunable card starts with its discrete cards on, so the app is never empty. Change this in Settings → Graphics cards.

### Only one copy runs

A second launch never starts a second copy, because two copies would fight over the fans. It brings the running window to the front instead, or passes its command-line command to the running copy (section 12).

## 3. The window, sidebar and tray

The window opens at 1400 × 920 (minimum 1000 × 680, never larger than 94% of the screen) and is split into a native sidebar on the left and the current page on the right.

The interface is moving from a web view to native WPF one page at a time. In 1.5.0 the window, the sidebar and the Settings page are native. Tune, Fan curve, Monitor, Sensors, Memory, Overlay and Benchmark compare are drawn by an embedded web view (WebView2), which only starts when one of those pages is first opened, and is hidden and suspended while Settings is showing. Both halves share the same look and the same messages, so this split is invisible in use.

### Sidebar, top to bottom

| Part | What it does |
| --- | --- |
| Pages | Tune, Fan curve, Monitor, Sensors, Memory, Overlay, Benchmark compare (only when recording is switched on), Settings |
| Live readings | GPU temperature, load and FPS of the game in front |
| Performance recording | Play and stop buttons, a timer while recording, and A and B markers showing which runs are saved (section 9) |
| Applied-settings check | A pill reading "Settings verified" (green), "N settings not applied" (red), "Checking settings…" or "Nothing applied yet", with the time of the last check. Click it for the per-setting list, Check again and Re-apply (section 11) |
| GPU switcher | The selected GPU's brand chip, name and "GPU 1 of 3 · Discrete". Click it for a list of every switched-on card; its footer shows the next-GPU hotkey (Ctrl + Alt + G by default) |
| Version | "GPTuner" with the version number |

Switching GPU drops any unapplied edits on the Tune page. Every NVIDIA card keeps its own applied settings and fan mode, and all their fan curves keep running whichever card is on screen.

### Closing, minimising and the tray

- With **Keep running when closed** on (default), the close button hides the window to the tray. The first time, a balloon explains that GPTuner is still running.
- Left-click the tray icon to open the window. Right-click for the menu: Open GPTuner, Profile 1–5, Reset to defaults, Show on-screen display, Start/Stop performance recording (only when recording is on), Exit.
- The tray tooltip shows the version and live readings, starting with "● REC" while recording.
- **Exit** releases everything GPTuner holds: the fans go back to the card's automatic curve, and any clock or voltage lock is released. Clock offsets stay on the card until reset or a restart.

Toasts (short messages such as "Settings applied to the GPU") appear in the bottom-right corner, above the Tune page's action bar.

## 4. Tune page

The Tune page is where clocks, limits, voltage, fans and profiles are set. Nothing reaches the card until you press **Apply**; until then the status pill reads "Changes not applied" and changed rows are marked with a dot.

### Header

- **Status pill:** No GPU · Monitoring only · Changes not applied · Profile N (the last profile applied) · Default settings · Tuned.
- **GPU name** with driver, VBIOS and PCIe link.
- **Tiles:** Temperature (°C), Load (%), Core (MHz), Power (W), Voltage (mV, marked "est." when estimated) and Fans (RPM of every fan that reports, for example "1457 / 1469 / 1433").
- **Monitoring-only bar** for non-NVIDIA cards, and a red **error bar** listing anything the driver refused on the last apply (Dismiss to hide it).

### Clocks and limits

The card's title row shows **Limit:** with what is holding the clock down right now: Power, Thermal, Hardware slowdown, Sync boost, Clock setting, Idle, or none. Power and Thermal show in a warning colour.

Every slider has a number box beside it. Double-click a slider to return it to the card's default. A slider the driver won't let you change is greyed out with the reason written under it.

| Control | Range and units | Notes |
| --- | --- | --- |
| Core clock | Offset in MHz, the driver's range | Live hint: current offset, core clock and voltage. Locked while the V/F curve is on (see below) |
| V/F curve toggle | On / off | On: the saved per-point curve sets the core clock and the slider shows the curve's live offset at the voltage the GPU is running ("Curve +110 MHz at 1049 mV · 2853 MHz"). Off: the curve is kept but ignored; only the core offset applies. Turning it on with no saved curve starts one from the current offset |
| Boost lock | Button | Asks for a clock to hold, defaulting to the peak your applied settings reach. Holds the curve point that reaches it (like Afterburner's L key); falls back to the driver's clock lock. Click again to release. Released when GPTuner closes |
| Curve | Button (Ctrl + F) | Opens the curve editor (section 5). A badge under the row summarises it: "Curve: custom per-point curve (74 points), capped at 3030 MHz" |
| Memory clock | Offset in MHz | Shown in Afterburner's units; GPTuner corrects NVML's units on the first apply if they differ |
| Power limit | Watts, plus % of default to one decimal | Set in exact watts, so the board's full maximum can be used (for example 357 W). Typing either box updates the other |
| Temperature limit | °C | The card's target temperature before it slows down |
| Core voltage | % (0–100) | Only shown when the card and driver allow it; lets the top of the curve use more voltage |

### Fan card

- Modes: **Auto** (the card's own curve, including fan stop), **Fixed** (one speed for every fan) and **Curve** (GPTuner's curve from the Fan curve page, with hysteresis). The live line shows current %, the speed GPTuner set, and every fan's RPM.
- **Set each fan separately** gives each fan channel its own mode, speed and curve, on tabs Fan 1, Fan 2…
- The driver controls fan channels, not individual fans. On many 3-fan cards two fans share a channel and always run together; the card explains this when it applies.
- Speeds below the card's minimum are raised to it. When GPTuner exits, every fan goes back to Auto.

### Profiles

Five profile slots. Click a slot to apply it (also Ctrl + Alt + 1–5 and the tray menu).

To save: tick the save option, type a name, choose what the profile includes, then click a slot. Right-click a slot in save mode to clear it. Include options:

- Core & curve (offset, per-point curve and its toggle, clock cap and floor)
- Memory (offset and memory clock range)
- Power
- Temperature
- Voltage
- Fans (every fan's mode, speed and curve)

A profile that includes everything replaces your settings. A partial profile changes only its parts and keeps the rest.

### GPU details

A collapsible card with what the driver reports: CUDA cores, memory bus, PCIe (max), rated boost clock, highest curve clock, memory clock (max), power limit range and default, slowdown, shutdown and memory temperature limits, fan count and manual range, VBIOS and UUID.

### Action bar

Docked at the bottom of the window on the Tune page:

| Control | What it does |
| --- | --- |
| Apply at startup | Re-apply your settings every time GPTuner starts |
| Startup choice | "Last applied settings", or Profile 1–5. A profile loads on its own, on top of the card's defaults, until you change it |
| Reset | Card defaults: no offsets, 100% power, default temperature target, automatic fans, curve and locks cleared |
| Discard changes | Throws away edits not yet applied |
| Apply | Sends everything to the card, then reads it back (section 11) |

## 5. Curve editor (Ctrl + F)

The curve editor opens from **Curve** on the Tune page or the curve hotkey, and works like Afterburner's Ctrl + F editor with extra tools. It has two tabs. Changes stay pending until **Apply** (in the editor or on the Tune page); **Reset to stock** clears every per-point offset.

### Per-point curve tab

Every point is the clock the GPU runs at one voltage. The graph shows the stock curve and your curve; the readout shows the peak clock, the voltage it is reached at, and how many mV of undervolt that is compared with stock.

**One-time self-test.** Before the first edit on a card and driver version, GPTuner runs a two-second test: it lowers one mid-curve point by 15 MHz (a lower clock is always safe), checks the driver stored exactly that and nothing else, learns the driver's units by comparing the curve's top with the card's maximum clock, then restores the original and checks the restore. If anything is off, every point is reset to stock and editing stays off ("Run self-test again" retries). The result is remembered per card and driver.

| Action | How |
| --- | --- |
| Move one point | Drag it, or select it and press ↑/↓ (5 MHz; Shift: 15 MHz) |
| Select | Click a point; Shift-click selects a range; drag on empty space for a box selection; Ctrl + A selects all; ←/→ select the neighbouring point (Shift extends) |
| Move the whole curve | Ctrl-drag |
| Add a fixed amount | Type MHz in the Shift box, then Shift: applies to the selection, or the whole curve with nothing selected |
| Tilt (T, or Alt-drag) | Drag either end of a selection: the other end stays put and the points between move in proportion to their distance, so the curve keeps its shape at a new angle. The tooltip shows the ramp, for example "0 MHz at 825 mV → +440 MHz at 950 mV" |
| Straighten (S) | Puts the selected points (three or more) on an exact straight line between the first and last |
| Flatten above (F) | Every point above the selection runs at its clock: the standard undervolt |
| Voltage ceiling | Type mV, then Set ceiling: the GPU never needs more than that voltage, every point above it runs at its clock |
| Lock voltage (L) | Holds the GPU at the selected point's voltage, checked against the live core voltage and undone if it doesn't follow |
| Lock clock (K) | Holds the core at the selected point's clock |
| Undo / redo | Ctrl + Z / Ctrl + Y |
| Zoom and pan | Mouse wheel zooms, right-drag pans, double-click empty space resets the view |

Per-point offsets snap to the driver's 5 MHz steps. Editing a point switches the Tune page's V/F curve toggle on.

### Offset and limits tab

- **Offset:** one core offset for the whole curve (disabled while a per-point curve is on).
- **Maximum clock** and **Hold at least:** a cap and a floor for the core clock (NVML locked clocks). A raised and capped curve is an undervolt, because the cap is reached at a lower voltage; the editor says which stock clock's voltage you end up using.
- **Memory clock range:** an "at most" and "at least" memory clock (NVML locked memory clocks), useful to stop the memory dropping during light loads.
- **Undervolt helper:** "Run at X MHz using the voltage the card normally uses for Y MHz", then Set curve.

If the card or driver doesn't allow a maximum or minimum clock, only the offset can be changed and the tab says so.

## 6. Fan curve, Monitor and Sensors pages

### Fan curve

The Fan curve page edits the curve used when a fan's mode is **Curve**: fan speed (%) against GPU temperature, from 20 to 100 °C.

- Drag points to move them. Double-click empty space to add a point; double-click a point to remove it. Speeds never fall as temperature rises.
- **Hysteresis** (0–10 °C, default 3): the fans only slow down after the GPU has cooled this many degrees, so they don't hunt up and down.
- **Use this curve** switches the fan mode to Curve; **Default curve** restores the built-in curve; **Apply** sends it.
- With "Set each fan separately" on, the page edits the curve of the fan tab chosen on the Tune page.

GPTuner runs the curve itself while it is running, and gives the fans back to the card when it closes.

### Monitor

Live graphs of the last five minutes, each with minimum, average and maximum. Hover a graph for the value at that moment.

- **Choose graphs…** opens the Sensors page, where any reading can be graphed. The default set: FPS, frame time, 1% low, GPU temperature, GPU load, core clock, core voltage, memory clock, power, fan, VRAM, CPU, CPU clock and RAM.
- **Log to file** saves every reading to a CSV file you can open in Excel, named `GPTuner_YYYY-MM-DD_HH-MM-SS.csv`, in `Documents\GPTuner Logs` by default. **Open folder** and **Change folder…** sit beside the switch.

Readings are taken at the update interval (Settings, 250–5000 ms, default 1000 ms).

### Sensors

Every reading GPTuner can see, grouped and searchable. Tick **Show** to add a reading to the overlay and **Graph** to add it to the Monitor page.

| Group | Readings |
| --- | --- |
| Frames | Frame rate, frame time, 1% low, 0.1% low, frames per watt |
| GPU | Temperature, usage, core clock, core voltage, memory clock, power draw (W and % of default), fan speed (% and RPM of fans 1–3), VRAM (MB and %), memory controller load, video engine, encoder and decoder load, PCIe receive and send, energy this session |
| System | CPU usage, busiest CPU core, CPU clock, RAM (MB and %), disk read and write, network download and upload |
| HWiNFO | Every sensor HWiNFO publishes: CPU package and core temperatures, GPU hot spot and memory junction, VRM, motherboard, every fan RPM and more |

**HWiNFO sensors** has its own switch and status line. It needs HWiNFO running with "Shared Memory Support" turned on in its settings. GPTuner installs no kernel driver of its own, so CPU temperatures come only from HWiNFO.

## 7. Memory page: VRAM stability test

The Memory page tests a VRAM overclock for errors on the GPU itself and shows a green **PASS** or red **FAIL**. It runs as WebGPU compute shaders inside the app, so nothing needs installing.

### How the test works

1. GPTuner allocates as much free video memory as it can (or half, if you choose), in blocks of up to 1 GB, leaving about 768 MB headroom. Close games and other GPU apps first so more can be tested.
2. Each pass writes a fresh pseudo-random pattern into every word (a new seed each pass, inverted on alternate passes), then reads all of it back twice and counts every word that came back wrong.
3. Bandwidth (GB/s) is measured for every pass and drawn as a graph.

A result is a **FAIL** if any word was wrong or the driver reset during the test. A **PASS** with falling bandwidth is flagged too: GDDR6X retries failed transfers, so too much offset shows up as lost speed before it shows as errors.

### Two modes

| Mode | Settings | What happens |
| --- | --- | --- |
| Test current setting | Duration: 1, 3, 5 (default), 10, 15 or 30 minutes | Tests the memory offset that is applied now. 5 minutes is a good first check; 30 minutes before you trust it in games |
| Find highest stable offset | Start at (default: current offset), Step (+25, +50 default, +100 MHz), Stop at (never past the driver's maximum), Time per step (30 s, 1 min default, 2 min, 5 min) | Raises the memory offset one step at a time and tests each. Stops at the first step with errors, a driver reset, or two steps in a row slower than the best. Recommends the fastest error-free step |

Each step of a search is listed with its bandwidth, errors and a PASS, FAIL, SLOWER or TESTING chip. **Stop** ends a test early.

When a test or search ends, your saved settings always come back. After a search, **Apply +X MHz** sets the offset it found as your memory offset. While a test runs, the applied-settings check pauses, because the test changes the offset on purpose.

### Results list

Every finished test is kept (newest first, up to 50): PASS or FAIL, offset, date and time, duration, GB tested, bandwidth, errors, notes and GPU name. **Clear** empties it.

### Notes

- WebGPU picks the GPU Windows assigns to high-performance apps. If that isn't the card selected in GPTuner, the page says so.
- If the app's WebView2 has no WebGPU, the page says so instead of running; updating the WebView2 Runtime fixes it.
- The test keeps running when the window is in the tray (the page is not suspended during a test).

## 8. Overlay (OSD)

The overlay shows your chosen readings on top of games, built in, with no separate statistics server. Toggle it with the switch on the Overlay page, Ctrl + Alt + O or the tray menu.

Frame rates come from the same Windows events PresentMon uses (Direct3D 9/10/11/12 Present events via Event Tracing for Windows). Nothing is injected into the game, so anti-cheat systems are not affected. Vulkan and OpenGL games are counted when the NVIDIA driver presents them through DXGI (the driver default).

### Items

**Shown items** lists every reading with a checkbox and up/down arrows to set the order. The default set: FPS, frame time, 1% low, GPU temperature, GPU load, core clock, memory clock, power, VRAM and CPU. **More sensors…** opens the Sensors page, where any built-in or HWiNFO reading can be added. A live **Preview** shows the overlay and the game it is following.

### Position and look

| Setting | Options |
| --- | --- |
| Mode | **Over the game:** click-through, in a corner of the main display. **Floating window:** a movable window, like PresentMon's overlay, that you can drag to any monitor; it never takes focus from the game |
| Corner | Top left (default), top right, bottom left, bottom right (Over the game only) |
| Distance from edge | 0–2000 px, default 16 |
| Size | 60–250%, default 100% |
| Background | 0–100% opacity, default 60% |
| Label colour | Match the GPU brand (default), white, NVIDIA green, AMD red, Intel blue, orange or yellow |
| Lock window position | Floating only: locked, clicks pass straight through it |
| Game to follow | Automatic (the game in front, and it keeps following when you click elsewhere, such as the overlay on another monitor), or a specific running app |
| Frame time graph | A small line under the readings; spikes are stutters. On by default |
| Only while a game is running | Hides the overlay on the desktop. On by default |
| Hide from screenshots and recordings | You see it; OBS, Game Bar and screenshots don't |
| Compatibility window | Only if the overlay shows as a black box: uses the older see-through window, which costs Windows' compositor more |
| Never show in these apps | Comma-separated process names. Default: chrome, msedge, firefox, opera, brave, explorer, discord, spotify, steamwebhelper |

### Where it works

The overlay sits above borderless and windowed games, which is the default in almost every current game. Exclusive fullscreen hides any normal window: switch the game to borderless, or use the floating window on a second monitor.

If frame capture fails to start, the page shows a bar with **Try again**.

## 9. Performance recording and Benchmark compare

Performance recording captures a benchmark run so two runs with different GPU settings can be compared side by side. It can be switched off completely in Settings; off, the sidebar box, the Benchmark compare page, the hotkey and the tray item disappear and nothing is recorded.

### Recording a run

1. Start your benchmark, then press **play** in the sidebar's Performance recording box, Ctrl + Alt + R, or the tray item. The box shows a red timer and the tray tooltip starts with "● REC".
2. Press **stop** (or the same hotkey) when the benchmark ends.
3. The first recording is **run A**. Change your GPU settings, run the same benchmark again and record it: that is **run B**. Recording again replaces B.

A run records, once per update interval: FPS, frame time, 1% and 0.1% lows, frames per watt, GPU temperature, load, core clock, core voltage, memory clock, power (W and %), fan (% and RPM), VRAM, memory controller load, CPU usage, busiest core, CPU clock, RAM, and any HWiNFO readings in use. It also saves the GPU settings in effect (core, memory, power limit, temperature limit, voltage, clock cap and floor, boost lock, fans, profile) and the game's process name. Lower the update interval before benchmarking for a finer timeline.

Runs are saved as `runA.json` and `runB.json` in `%AppData%\GPTuner\perf`. A run shorter than two samples is discarded; a recording in progress is saved if GPTuner exits.

### Benchmark compare page

- **Run cards** for A and B: start time, length, samples, game, GPU and every setting, with the settings that differ highlighted.
- **Results table:** average for each reading in A and B, the change in %, and B's minimum and maximum. Green is better and red is worse (higher FPS is better; lower frame time, power, temperature and fan speed are better); changes under 0.5% stay uncoloured. An extra row compares the lowest 1% of FPS samples.
- **Graphs** of A (grey) and B (accent) over each run's length: FPS, frame time, core clock, power, GPU temperature, core voltage, memory clock and fan, each titled with its range.

Both recordings are deleted when you leave the page after viewing them, so the next recording starts a new A. **Delete now** clears them straight away.

## 10. Settings page

Settings is the first page drawn natively in WPF. A small "Buy me a coffee" link at the top right opens the project's support page in your browser. Every change saves immediately to `%AppData%\GPTuner\settings.json`.

| Setting | Default | What it does |
| --- | --- | --- |
| Start with Windows | Off | Starts GPTuner in the tray when you sign in, through a Windows scheduled task ("GPTuner", highest privileges), so there is no permission prompt. Runs on battery too |
| Start minimised to tray | Off | Skips the window; fans and overlay keep running |
| Keep running when closed | On | The close button hides the window to the tray. Needed for the fan curve and overlay |
| Delay after sign-in | 10 s (0–120) | How long Windows waits before starting GPTuner, so the driver is ready |
| Crash guard | On | If the display driver crashes or resets within 30 minutes of an apply, go back to the previous settings and say which were unstable |
| Re-apply after sleep | On | Puts back clocks, curve and fan settings the driver drops when the PC wakes |
| Apply to identical GPUs | On | Cards of the same model and board get the same settings (shown only with more than one such card) |
| Settings applied at startup | Last applied settings | Or Profile 1–5, used when "Apply at startup" is on. Same choice as the Tune page's action bar |
| Performance recording and Benchmark compare | On | The whole recording feature (section 9) |
| Check applied settings | Every 30 s | Only after applying, every 10 s, 30 s, 1 minute or 5 minutes. Read-only |
| Re-apply when settings drift | Off | Re-applies when a check finds the driver no longer holds a value, at most once every 5 minutes per card |
| Update interval | 1000 ms (250–5000) | How often readings, graphs, the log and the overlay values update |

### Graphics cards

A switch for every graphics adapter. Switched-on cards appear in the GPU switcher and the next-GPU hotkey; switched-off cards are hidden and never read, tuned or fan-controlled. Switching a card off hands its fans back to the card's own curve and releases any clock or voltage lock straight away; applied offsets stay on the card. Switching on takes effect immediately.

### Import from MSI Afterburner

**Import…** opens the import dialog (section 13).

### Voltage/frequency curve diagnostic

**Run diagnostic** reads the GPU's curve, voltage and per-point offsets, saves a report as `%AppData%\GPTuner\curve-diagnostic_<date>.txt`, and changes nothing. It is the report to send if the self-test doesn't pass on a card. Also available as `GPTuner.exe --nvapi-probe`.

### Hotkeys

Hotkeys work while a game has focus. Click a box, press the keys; Esc clears it. A box marked in red is already used by another app.

| Action | Default |
| --- | --- |
| Show / hide overlay | Ctrl + Alt + O |
| Apply profile 1–5 | Ctrl + Alt + 1 … 5 |
| Reset to defaults | none |
| Switch to the next GPU | Ctrl + Alt + G |
| Open the curve editor | none |
| Toggle boost lock | none |
| Start / stop performance recording | Ctrl + Alt + R (only listed and registered while recording is on) |

### About

The version, and a summary of how GPTuner reaches the GPU (section 11).

## 11. How settings reach the card, and the safety checks

Every setting goes to the card through NVIDIA's own driver libraries, and GPTuner reads it back to confirm it took. Nothing is guessed: if a route doesn't work on a card or driver, that control is greyed out with the reason shown.

![GPTuner architecture: interface, host and driver interfaces. Only NVML and NVAPI can change the GPU.](architecture.png)

Only NVML and NVAPI (highlighted) can change the GPU, and every value written through them is read back. Everything else is a reading.

### Driver routes

| Setting | Route | Fallbacks |
| --- | --- | --- |
| Core and memory offsets | NVML VF offsets | NVML clock offsets (R555+ drivers), then NVAPI P-states with read-back; the old value is restored if the driver keeps something else |
| Power and temperature limits | NVML | none |
| Clock cap and floor, memory clock range | NVML locked clocks | none |
| Fans | NVML per fan | none; Auto hands control back to the card |
| Per-point curve, core voltage, voltage lock, curve-point boost lock | NVAPI, after the self-test | Boost lock falls back to NVML locked clocks |
| Core voltage reading | NVAPI | HWiNFO "GPU Core Voltage", then an estimate from the curve and live clock ("est.") |
| Fan RPM | NVML per fan (R555+) | HWiNFO (sees every fan), then NVAPI tachometer |
| AMD, Intel and integrated cards | Windows D3DKMT and PDH counters | read only |

The per-point curve functions are not in NVIDIA's public SDK. GPTuner uses the function IDs and layouts published by the open-source nvapi-rs project, and guards them as follows.

### Curve safety

1. **Plausibility check at start:** the curve must read back with voltages between 0.4 and 1.3 V, in order, and at least 10 points. Otherwise editing stays off.
2. **One-time self-test** per card and driver (section 5).
3. **Read-modify-write:** every write sends back the exact structure the driver returned, with only the offset fields changed, then reads it back and compares. On any mismatch the curve goes back to stock and editing is switched off until the self-test runs again.
4. **Voltage lock** is checked against the live core voltage and undone if the voltage doesn't follow. Locks are released when GPTuner closes.

### Applied-settings check

After every apply (1.5 s later) and then at the interval set in Settings, each value GPTuner set is read back and compared:

| Item | States |
| --- | --- |
| Core offset, memory offset, power limit (W), temperature limit, core voltage | Verified or Differs (or Refused if the driver rejected it) |
| V/F curve, point by point | "All 74 points match" or "N of 74 points differ"; only checked while the V/F curve toggle is on |
| Boost lock on a curve point | Verified against the driver's lock |
| Clock cap/floor, memory range, NVML boost lock | Sent: the driver can't report these back |
| Each fan | Verified when the driver's target is within 2% of what GPTuner sent; Auto fans show "card's own curve" |

The sidebar pill turns red with the number of settings that didn't take. With **Re-apply when settings drift** on, GPTuner re-applies automatically, at most once every 5 minutes per card. The check pauses during a Memory test.

### Recovery

- **Crash guard:** GPTuner watches Windows' event log for display-driver crashes and resets (nvlddmkm events 13, 14, 153; Display 4101). If one happens within 30 minutes of an apply, it goes back to the previous settings and says the last ones were probably unstable.
- **Re-apply after sleep:** settings the driver drops on wake-up are put back.
- **On exit or crash:** fans return to the card's automatic curve and locks are released. If GPTuner crashes, the fans are still handed back to the card.
- **Recovery start:** `GPTuner.exe --read-only` starts without applying any saved settings.

## 12. Hotkeys, tray menu and command line

GPTuner can be driven without opening its window: by global hotkeys (section 10), by the tray menu (section 3), or from the command line.

### Command line

Run `GPTuner.exe --help` for the list. Reports print to the console GPTuner was started from, or open in Notepad when there is none.

| Option | What it does |
| --- | --- |
| `--list-gpus` | Every GPU, discrete or integrated, what GPTuner can do with it, and whether it is switched off in GPTuner |
| `--status` | Temperature and target, load, P-state, core and memory clocks with offsets, power and limit, fan, VRAM and what is limiting the clock |
| `--vf-curve` | The voltage/frequency curve: mV, stock MHz, offset and resulting clock per point |
| `--apply-profile N` | Apply profile 1–5 (GPTuner keeps running in the tray) |
| `--reset` | Back to the card's defaults |
| `--boost-lock` | Toggle the boost lock |
| `--gpu N` | Show GPU N in the app |
| `--read-only` | Start without applying any saved settings, to recover from a bad overclock |
| `--tray` | Start in the tray |
| `--nvapi-probe` | Run the read-only curve diagnostic and open its report |

The first three are read-only reports and exit straight away. The action options (`--apply-profile`, `--reset`, `--boost-lock`, `--gpu`) are passed to the running GPTuner if there is one; otherwise GPTuner starts in the tray and carries them out. The installer also uses `--register-startup` to create the sign-in task.

These make GPTuner scriptable: for example, a shortcut to `GPTuner.exe --apply-profile 2` switches to a quiet profile.

## 13. Importing from MSI Afterburner

Settings → **Import…** brings over Afterburner's five profiles and startup settings for the selected NVIDIA card, plus its software fan curve. You see everything it found before anything changes.

### Steps

1. GPTuner finds Afterburner's install folder and the profile file for the selected GPU, matched by its PCI IDs the way Afterburner names them (`Profiles\VEN_….cfg`). If Afterburner isn't in its usual folder, or no profile matches the card, the dialog says so; **Choose another file…** picks one by hand.
2. The dialog lists the startup settings and each profile it found.
3. Two options, both on by default: **Apply Afterburner's startup settings now** and **Apply them every time GPTuner starts**.
4. **Import** copies the profiles into GPTuner's five slots (empty Afterburner slots leave GPTuner's alone) and saves the startup settings as the card's applied settings. **Cancel** or Esc changes nothing.

### What maps to what

| Afterburner | GPTuner |
| --- | --- |
| `CoreClkBoost` (kHz) | Core offset |
| `VFCurve` (format 2.0: voltage, stock clock, offset per point) | Per-point curve, matched point by point by voltage. A curve with the same offset everywhere becomes a plain core offset |
| `MemClkBoost` (kHz) | Memory offset. On the first apply it is checked against NVIDIA's own P-state offset (the value Afterburner writes) and NVML's units are corrected if they differ |
| `PowerLimit`, `ThermalLimit` | Power and temperature limits |
| `CoreVoltageBoost` | Core voltage (%) |
| `FanMode` 0 / 1, `FanSpeed` | Auto or the software curve / fixed speed |
| `FanMode2`, `FanSpeed2` | Per-fan settings for fan 2 |
| `SwAutoFanControl`, `SwAutoFanControlCurve` (format 1.0, in MSIAfterburner.cfg) | Fan curve |

Not imported: Afterburner hotkeys, RivaTuner overlay settings, and the lock and reference-temperature data newer Afterburner versions store after the curve points. The curve and fan-curve layouts follow open-source Afterburner profile tools such as the MIT-licensed `msiaf` package (github.com/hekmon/aiup).

## 14. Files, resource use, building and limits

### Files and folders

| Location | Contents |
| --- | --- |
| `C:\Program Files\GPTuner` | The app (installed copy) |
| `%AppData%\GPTuner\settings.json` | Every setting, profile, applied state per card, fan curves, overlay, hotkeys, self-test results, Memory test results. Written through a temporary file so a crash can't corrupt it |
| `%AppData%\GPTuner\errors.log` | Unexpected errors, with time stamps |
| `%AppData%\GPTuner\migration.log` | What the first-start migration found and did |
| `%AppData%\GPTuner\curve-diagnostic_<date>.txt` | Curve diagnostic reports |
| `%AppData%\GPTuner\perf\runA.json`, `runB.json` | Performance recordings, until compared |
| `%AppData%\GPTuner\WebView2` | The web view's cache |
| `Documents\GPTuner Logs\GPTuner_<date>.csv` | CSV logs, when logging is on (folder changeable) |
| Task Scheduler → "GPTuner" | The start-with-Windows task |

### Resource use

GPTuner is built to cost as little as possible while a game runs. Every reading is still taken at the update interval; each is just cheap:

- Frame capture filters by event ID inside Windows, so only Present events reach GPTuner, with 2 MB of buffers on a below-normal-priority thread.
- CPU, disk, network and AMD/Intel GPU counters come from one PDH query per reading.
- HWiNFO's shared memory stays open, and sensor names are decoded once.
- The overlay updates 4 times a second only while it is on screen and shows frame-rate items; otherwise it updates with each reading.
- A driver function that doesn't exist is tried once, not on every reading.
- The reading thread runs below normal priority. The tray tooltip refreshes at most every 3 s.
- The overlay is a directly composed Direct3D window, and only re-asserts "always on top" when something really covers it.
- The web view only starts when a web page is opened; it asks for less memory when minimised and is suspended in the tray (except during a Memory test), and the process trims its memory in the background.
- .NET runs without a background GC thread or culture data, so numbers always use "." as the decimal point.

### Building from source

1. Install the tools once: `winget install Microsoft.DotNet.SDK.8` and `winget install JRSoftware.InnoSetup`.
2. Double-click `build.bat`. It produces `publish\GPTuner.exe` (self-contained, single file) and `dist\GPTuner-Setup-<version>.exe`. Without Inno Setup, only the exe is built.
3. The version lives only in `version.txt`. `bump.bat` raises it (1.3.0 → 1.4.0 … 1.9.0 → 2.0.0, never 1.10.0); `bump.bat patch` and `bump.bat major` also work.

**Code signing (optional):** copy `sign.example.bat` to `sign.local.bat` and fill in your certificate; `build.bat` then signs `GPTuner.exe`, the installer and the uninstaller. Without that file the build is unsigned. `SIGNING.md` in the repository covers the certificate options, and `.github/workflows/build.yml` builds the same files on GitHub Actions.

Open `wwwroot/index.html` in a browser to preview the web pages with a simulated RTX 4080 SUPER, Arc A770 and AMD integrated GPU. Native colours and styles are in `Ui/Theme.xaml`, matching `wwwroot/theme.css`.

### Limits

- **AMD, Intel and integrated GPUs:** monitoring only.
- **Exclusive fullscreen** hides the overlay; use borderless or the floating window.
- **CPU temperatures** need HWiNFO with Shared Memory Support.
- **Curve editing** needs the one-time self-test to pass on each card and driver; otherwise it stays off rather than guess.
- **Fan channels:** the driver exposes channels, not fans; on many 3-fan cards two fans share a channel.
- **Not included:** mVolt+'s voltage-rail limits (NVVDD/MSVDD), VMIN/REL offsets, fabric/XBAR/SYS clocks, overcurrent protection, board input current and BIOS override. They need unpublished NVIDIA interfaces with no verified layout, and GPTuner does not guess at commands that change voltages or power delivery.

### Troubleshooting

| Symptom | Fix |
| --- | --- |
| A slider is greyed out | Read the line under it: it names the driver route that failed. Run the curve diagnostic and keep the report |
| Overlay shows as a black box | Overlay → Compatibility window |
| No FPS | Make sure the game is in front and not in the exclude list; use Try again on the Overlay page |
| Unstable after applying | Crash guard reverts automatically; otherwise start with `GPTuner.exe --read-only` and press Reset |
| "N settings not applied" | Open the pill for the list; another tuner may be overriding GPTuner. Re-apply, or turn on Re-apply when settings drift |
| Memory page says WebGPU is unavailable | Update the Microsoft Edge WebView2 Runtime |
