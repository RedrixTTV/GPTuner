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

GPU Clocksmith does not send any information to any networked system. It talks only to the local GPU driver, Windows and, if you run it, HWiNFO on your own PC. Settings, logs and recordings stay in `%AppData%\GPU Clocksmith` and the log folder you choose. The "Buy me a coffee" link in Settings opens a web page in your browser only when you click it.

## What GPU Clocksmith changes on your system

GPU Clocksmith runs as administrator because NVIDIA's driver only accepts clock, power and fan changes from an elevated app. It changes GPU clock offsets, power and temperature limits, fan speeds and voltage settings only when you apply them, and hands the fans back to the card when it closes. It never changes NVIDIA driver profiles, game settings or Windows settings. The installer adds an uninstaller; the optional start-with-Windows option uses a scheduled task that the uninstaller removes.
