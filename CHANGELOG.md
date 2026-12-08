# Changelog

GPU Clocksmith was called GPTuner up to version 1.5.0.

## 1.7.2
- Tray readings in the thousands now fit the icon: a CPU clock of 4642 MHz shows as 4.6 (the tooltip still has the full value). Two- and three-digit readings are unchanged.
- Lower CPU use: system sensors now refresh only the devices whose readings are in use. GPUs are always read; the CPU while its temperature is shown, logged, recorded or followed by a case fan; drives, network, memory and the rest only for readings in the overlay, graphs, tray or a case fan curve, or while the Sensors or Case fans page is on screen. Nothing is read for a page that's hidden in the tray.
- Fixed the driver check reporting a fan mismatch (0 % set, 30 % in the driver) while fan stop is active. The fans are on the card's own control then, which reports its lowest speed as the target even while its zero-RPM mode keeps them still. The check now shows "card's own control (fan stop)", and no longer triggers an automatic re-apply.

## 1.7.1
- **Fan stop** for the GPU fan curve: a tick box and slider next to "Edit curve" on the Tune page stop the fans while the GPU is below a temperature you choose (0–45 °C, default 30 °C). They start again once the GPU is the hysteresis amount warmer, and always at once if the GPU core, hot spot or memory passes 60 °C. On cards whose lowest manual fan speed is above 0 % (most GeForce cards), the fans are handed to the card's own control to stop, which stops them on cards with a zero-RPM mode. Saved with the fan settings in profiles. The Tune page shows "stopped (fan stop)" while it is active.
- Fixed a crash a few seconds after start on some NVIDIA cards, where two sensors share the same id.
- Fixed an error when closing pop-ups with a click.

## 1.7.0
- **System sensors now come from LibreHardwareMonitor (MPL-2.0) instead of HWiNFO.** Nothing else needs to run: CPU, motherboard, memory, drive, power supply and fan hub sensors, plus GPU hot spot and memory junction, appear under the Sensors page's "Hardware" groups in the same units as before (°C, V, A, W, MHz, %, RPM, MB, GB, MB/s, Wh). The GPU core voltage and per-fan RPM fallbacks work as before. CPU and motherboard sensors need the free PawnIO driver; the installer offers to install it, and the Sensors and Case fans pages link to it. All HWiNFO code is gone. HWiNFO sensors that were on the overlay or graphs are removed (their keys can't be matched); the Sensors page says how many, so you can tick the new ones.
- New reading: **CPU temperature** (the CPU package or Tctl/Tdie sensor), for the overlay, graphs, logs and tray.
- **New Case fans page:** control motherboard fan headers and fan hubs. Each fan: Auto (the board's own control), Fixed, or a Curve on the CPU, the GPU, the hotter of the two or any temperature sensor, with hysteresis. "Use this setting for every case fan" copies one fan's setting to the rest. Case fans go back to the motherboard when GPU Clocksmith closes or crashes, and are written again after sleep.
- **Quiet and full speed for case fans**, on the Case fans page and as toggles in the tray menu. Quiet mode runs every case fan at a speed you choose (default 35 %) and steps aside while the CPU or GPU is at or above a limit (default 80 °C).
- **Tray readings:** a new "Tray" tick on the Sensors page puts any reading in the notification area as its own icon showing the value (up to 12). Hover for the exact value; right-click to open GPU Clocksmith or remove it.
- The installer installs `LICENSE.txt` and `THIRD-PARTY-NOTICES.md` next to the program.

## 1.6.0
- Renamed from GPTuner to **GPU Clocksmith**, to avoid any confusion with AI chat tools: the app has no connection to them. The program is now `GPUClocksmith.exe`, installed in `Program Files\GPU Clocksmith`, with settings in `%AppData%\GPU Clocksmith` and logs in `Documents\GPU Clocksmith Logs`. Nothing else about how it works has changed.
- Upgrading from GPTuner is automatic: the installer removes GPTuner (keeping its settings) and keeps start-with-Windows on if it was. On first start, GPU Clocksmith copies your profiles, fan curve, overlay layout, curve calibrations and recordings from `%AppData%\GPTuner`, and replaces the old sign-in task, Run entries and dead shortcuts.
- The project moved to <https://github.com/RedrixTTV/GPU-Clocksmith> (old links redirect) and its website to <https://redrixttv.github.io/GPU-Clocksmith/>.

## 1.5.0
- Removed: Additional clock domains (processor and video clock offsets on the Tune page). They didn't work reliably, so the sliders, their read-back check and their part in profiles are gone. Core and memory offsets, including their NVAPI P-state fallback, are unchanged. An offset already set on one of those domains stays on the card until the next restart.
- A small "Buy me a coffee" link at the top right of Settings opens the project's support page in your browser (handed to Explorer, so the browser doesn't run as administrator).
- Optional code signing: with `sign.local.bat` (copied from `sign.example.bat`), build.bat signs GPTuner.exe and Inno Setup signs the installer and uninstaller. Without it the build is unsigned, as before. See SIGNING.md.
- GitHub Actions workflow that builds GPTuner.exe and the installer from the repository (needed for SignPath Foundation's free open-source signing), and a code signing policy. Once SignPath is set up (see SIGNING.md) the workflow signs GPTuner.exe and the installer.
- Every bundled file is now under an open-source licence: two closed-source helper DLLs from the TraceEvent package, which GPTuner never used, are left out of the build.
- Licence: GPL-3.0, with third-party notices and credits.

## 1.4.0
Lower CPU use. Every reading is still taken at your update interval, so nothing on screen, in the overlay, the history charts, the CSV log or fan control changes; each one is just much cheaper:
- Frame-rate capture: Windows now filters by event ID before anything reaches GPTuner, so only frame "Present" events arrive. Before, every DirectX event of every program on the PC (hundreds of kinds) was delivered, decoded and thrown away. Its buffers went from 64 MB to 2 MB, and its thread runs below normal priority.
- CPU clock, busiest core, disk, network, and AMD/Intel GPU load and VRAM come from one PDH query per reading. .NET's PerformanceCounter re-read whole counter objects (every counter of every instance) several times per second; "GPU Engine" alone can have thousands of instances. The System.Diagnostics.PerformanceCounter package is gone.
- HWiNFO: its shared memory stays open (reopened every 10 s in case HWiNFO restarts), and sensor names and units are decoded once instead of for every reading on every update; only the values are read.
- The overlay's 4-per-second updates only run while it's on screen and shows frame-rate items (FPS, frame time, lows, FPS per watt, frame-time graph). Otherwise it updates with each reading, so a hidden or "only in games" overlay with no game in front costs nothing between readings.
- NVIDIA readings: a function the installed driver doesn't have is tried once instead of throwing an exception on every reading.
- The tray tooltip refreshes at most every 3 s (immediately when recording starts or stops).
- The reading thread runs below normal priority, so it never competes with a game.

## 1.3.0
- Native interface, stage 1 of moving off WebView2. The window, sidebar (live readings, performance recording, applied-settings check, GPU switcher) and the Settings page, including the Afterburner import dialog, the curve diagnostic and hotkey recording, are now WPF, with the same layout, wording and colours. Pages not ported yet (Tune, Fan curve, Monitor, Sensors, Memory, Overlay, Benchmark compare) are still drawn by the web view, without its own sidebar. The web view only starts when one of those pages is opened, and is hidden and suspended while a native page shows.
- Settings stay in your user folder (`%AppData%\GPTuner`, settings and profiles in settings.json). On its first start GPTuner 1.3.0 looks for settings left by older installs (next to the exe, Program Files, LocalAppData, an old per-user install, ProgramData, Documents), imports the newest one if there is no current file, and renames the old ones to `settings.json.migrated`. It also removes old program copies and their browser caches, replaces old Windows "Run" start-up entries with the sign-in task (start-with-Windows stays on), and deletes GPTuner shortcuts that point to a missing file. Everything is listed in `%AppData%\GPTuner\migration.log`.
- The installer uninstalls older GPTuner installs that were registered differently (another installer ID, per-user, MSI) before installing, backs up settings.json first and puts it back if an old uninstaller removed it, and clears duplicate per-user shortcuts.
- One version number for everything: `version.txt`, read by the app, build.bat and the installer. `bump.bat` raises it: 1.3.0 → 1.4.0 … 1.9.0 → 2.0.0 (never 1.10.0); `bump.bat patch` and `bump.bat major` also work.
- Lower compositor (DWM) load:
  - The overlay is now a normal Direct3D window with a transparent background that DWM composes as it is. The old AllowsTransparency window drew on the GPU, copied the whole bitmap back to system memory and re-sent it to DWM on every update. The old window stays available as OSD → Compatibility window, in case a system shows a black box.
  - The overlay no longer resizes when a value gains a digit (each resize made DWM reallocate its surface), and only re-asserts "always on top" when a visible top-most window really covers it, instead of on every reading.
  - The page had looping CSS animations (the pulsing "on" dot on Tune and OSD, the "checking" and "running" dots), which made it draw at the monitor's refresh rate whenever it was open. Measured in the browser preview: about 60 frames a second idle, now about 1. Markers now blink once a second from a timer.
  - Readings only rewrite text, tooltips and markup that changed, so unchanged areas aren't redrawn.
  - A minimised window stops drawing and is suspended (it already was in the tray); readings aren't sent to it.
- Fixed a small leak: with the curve editor open, every reading added another click handler to its hidden self-test button.
- New Settings → Graphics cards list with a switch for every card. Cards switched on appear in the GPU switcher (and the next-GPU hotkey); cards switched off are hidden and never read, tuned or fan-controlled.
- Cards GPTuner can tune start on; monitor-only cards (integrated, AMD, Intel) start off and appear once switched on. A PC with no tunable card starts with its discrete cards on, so GPTuner isn't empty on first run.
- Switching a card off hands its fans back to the card's own curve and releases any clock or voltage lock straight away; applied offsets stay on the card, as when GPTuner closes. Switching on takes effect immediately. `--list-gpus` marks cards that are off.

## 1.1.0
- Performance recording: play and stop buttons in the sidebar (also Ctrl+Alt+R and the tray menu) record FPS, 1%/0.1% lows, frame time, clocks, voltage, power, temperatures, fans, VRAM, CPU and RAM, plus the GPU settings in use. The first recording is run A, the latest is run B.
- Benchmark compare page: both runs' settings side by side (differences highlighted), a results table with the change for every metric (green better, red worse), and A-vs-B graphs. Both recordings are deleted once you leave the page after viewing them.
- The whole feature can be switched off in Settings; off, the button, page, hotkey and tray item disappear and nothing is recorded.
- Curve editor: Tilt tool (T, or Alt-drag an end of a selection). The other end stays fixed and the points in between move in proportion, so the curve keeps its shape at a new angle. Straighten (S) puts a selection on an exact line if you want that instead.
- Lower resource use: the sampler no longer wakes 4 times a second when the overlay is off; sensor readings are shared instead of copied each tick; minimised or in the tray the page asks for less memory; in the tray the page is suspended (except during a Memory test) and the process trims its memory; fewer WebView2 helper processes; leaner .NET garbage collection settings.

## 1.0.9
- New Memory tab: a VRAM stability test that runs on the GPU (WebGPU compute shaders). It fills as much free video memory as it can with changing patterns, reads it all back twice per pass and counts every wrong value; a green PASS or red FAIL shows at the top like the Tune page's status. "Find highest stable offset" raises the memory offset step by step and stops at the first errors, a driver reset, or two steps slower than the best (GDDR6X retries failed transfers, so lost bandwidth is the early warning). Your saved settings always come back afterwards; you can then apply the offset it found. Results are kept in a list.
- Startup profile picker next to "Apply at startup". A chosen profile loads on its own (on top of the card's defaults, not your last settings) until you change it.
- Boost lock asks for the clock to hold, defaulting to the peak your applied settings reach (curve or offset, under any clock cap). With the curve readable it holds the matching curve point (like Afterburner's L key) instead of NVML's clock lock, which held some cards well below their boost.
- The applied-settings check no longer counts the V/F curve when the "V/F curve" toggle is off.
- Tune page: Voltage (mV) and Fan RPM tiles; the Fan card explains when the driver exposes fewer fan channels than the card has fans.
- Window opens at 1400 × 920 (smaller if the screen is), GPU details has a gap above it, and sliders shrink instead of pushing their number boxes out of the card.

## 1.0.8
- Power limit is now set in exact watts, so the card's full maximum can be used (e.g. 357 W on a 4080 SUPER whose BIOS allows it, instead of stopping at a rounded percentage). The % box shows one decimal and converts both ways.
- V/F curve toggle on the Core clock row. On: the saved curve sets the core clock point by point, the slider is locked and shows the curve's live offset at the voltage the GPU is running ("Curve +110 MHz at 1049 mV · 2853 MHz"). Off: the curve is kept but ignored, and only the core clock offset applies. Switching on with no curve starts one from the current offset; editing a point switches it on.
- Core voltage reading now falls back through NVAPI → HWiNFO (GPU Core Voltage) → an estimate from the V/F curve and live clock (marked "est.").
- Fan RPM per fan: NVML (R555+ drivers) → HWiNFO (reads every fan, including the third fan on 3-fan cards that share a control channel) → NVAPI tachometer. RPMs show on the Fan card; Fan 2 and Fan 3 RPM are new Monitor/overlay metrics.
- Additional clock domains: every P0 clock domain the driver lists beyond core and memory (processor, video…) is shown. Domains the driver marks editable get an offset slider limited to the driver's range; each write is read back and undone on a mismatch; others show as locked. Included in profiles and the applied-settings check.

## 1.0.7
- Fixed: Core clock and Memory clock could be greyed out. NVIDIA is retiring NVML's original offset calls, so GPTuner now tries three routes in order: NVML's VF offsets, NVML's newer clock-offset call (R555+), then NVAPI P-states. Every write through NVAPI is read back, and the old value is restored if the driver kept something else.
- A greyed-out slider now says why underneath it (which interface failed and how). With a custom V/F curve active, the core row explains that the curve sets the core clock, and the Curve button stays clickable.
- "Apply at startup", Reset, Discard and Apply are docked at the bottom of the window instead of floating over the page; toasts sit above them.
- Applied-settings check in the sidebar: after every apply (and every 30 s by default) each value is read back from the driver and compared with what you set: core and memory offsets, power and temperature limits, the V/F curve point by point, core voltage, and every fan. Values the driver can't report (clock ranges, boost lock) are shown as sent. Click it for the list, "Check again" or "Re-apply".
- Settings: how often to check, and an option to re-apply automatically when settings drift (at most once every 5 minutes).
- Layout fixes: long GPU names, hero tiles, slider headers, GPU details values and toasts no longer overlap or clip at small window sizes.

## 1.0.6
- Fixed three build errors: an `out` parameter captured in a lambda (VfCurve.cs, CS1628) and two `L()` calls without an argument (NvApiProbe.cs, CS7036).
- Fixed two build warnings: a possible null WebView2 reference, and DPI settings moved from app.manifest to the project file (ApplicationHighDpiMode).

## 1.0.5
- Fixed: desktop, Start menu and startup shortcuts (and Task Manager) showed a blank white icon. The icon file is now in the standard Windows format (BMP frames, PNG only at 256 px), shortcuts use the exe's own icon, and the installer tells Explorer to refresh its icons.
- The version is shown at the bottom of the sidebar, in the title bar, the tray tooltip and Settings.
- Fixed the build error "Inconsistent accessibility: parameter type 'NvApi'" (CS0051).
- Boost lock and clock lock; voltage ceiling; memory clock range; power limit in watts.
- Per-fan control (Afterburner's fan 2 settings import into it).
- Curve editor: undo/redo, box selection, zoom and pan, arrow-key selection.
- Partial profiles (choose which parts a profile changes).
- Crash guard, re-apply after sleep, apply to identical GPUs, adjustable delay after sign-in.
- GPU details card; command line (--status, --list-gpus, --vf-curve, --apply-profile, --reset, --boost-lock, --read-only).

## 1.0.4
- Per-point voltage/frequency curve editor with a one-time self-test and read-back checks.
- Sensors page with HWiNFO sensors; any reading can go in the overlay or be graphed.
- Floating overlay window for a second monitor; follows the last game in front.
- MSI Afterburner import rewritten to its documented formats (fan mode, fan curve, curve, voltage boost, memory units).

## 1.0.3
- Read-only voltage/frequency curve diagnostic.

## 1.0.2
- Renamed to GPTuner. GPU switcher for multiple and integrated GPUs (NVIDIA, AMD, Intel), brand-coloured accent, clock curve editor (offset and limits), MSI Afterburner import.

## 1.0.0
- First release.
