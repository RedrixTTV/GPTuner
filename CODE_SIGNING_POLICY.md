# Code signing policy

> GPU Clocksmith has applied to the SignPath Foundation open-source programme. Releases are unsigned until it is accepted.

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## What is signed

Only files built by this repository's GitHub Actions workflow (`.github/workflows/build.yml`) from the public source in [RedrixTTV/GPU-Clocksmith](https://github.com/RedrixTTV/GPU-Clocksmith):

- `GPUClocksmith.exe`
- `GPU-Clocksmith-Setup-<version>.exe`

Every signing request is approved by hand. Nothing built elsewhere, and no third-party file, is signed with the project's certificate.

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [RedrixTTV](https://github.com/RedrixTTV) |
| Approvers (approve each signing request) | [RedrixTTV](https://github.com/RedrixTTV) |

All members use multi-factor authentication on GitHub and SignPath.

## Privacy

GPU Clocksmith does not send any information to any networked system. It talks only to the local GPU driver, the PawnIO driver (if installed) and Windows on your own PC. Settings, logs and recordings stay in `%AppData%\GPU Clocksmith` and the log folder you choose. The "Buy me a coffee" and "Get PawnIO" links open a web page in your browser only when you click them.

The installer connects to the internet only if you tick "Install the PawnIO driver": it then downloads PawnIO's official setup from its GitHub release (github.com/namazso/PawnIO.Setup) and runs it. Nothing about you or your PC is sent.

## What GPU Clocksmith changes on your system

GPU Clocksmith runs as administrator because NVIDIA's driver only accepts clock, power and fan changes from an elevated app. It changes GPU clock offsets, power and temperature limits, fan speeds and voltage settings only when you apply them, and hands the fans back to the card when it closes. Case fans (motherboard fan headers and fan hubs) are only changed when you set them on the Case fans page or pick quiet or full speed in the tray, and go back to the board's own control when GPU Clocksmith closes. The optional PawnIO driver, installed only if you tick it in the installer, is a separate program with its own uninstaller. It never changes NVIDIA driver profiles, game settings or Windows settings. The installer adds an uninstaller; the optional start-with-Windows option uses a scheduled task that the uninstaller removes.
