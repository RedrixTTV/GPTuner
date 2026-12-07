# Code signing GPU Clocksmith

Signing puts a verified publisher name on `GPUClocksmith.exe`, the installer and the uninstaller, so Windows shows that name instead of "Unknown publisher". SmartScreen warnings fade as signed downloads build reputation.

GPU Clocksmith uses SignPath Foundation; your own certificate is the alternative. Without a certificate it builds unsigned, exactly as before.

## Chosen route: SignPath Foundation (free, open source)

SignPath Foundation signs open-source projects for free. The certificate is issued to SignPath Foundation, so Windows shows **"SignPath Foundation"** as the publisher.

GPU Clocksmith already meets the technical rules: GPL-3.0 for the project, open-source licences for every bundled file (two closed-source TraceEvent helper DLLs are left out of the build, and CI checks this), no network use, documented system changes, an uninstaller, and an automated GitHub Actions build that SignPath can sign.

Steps for the maintainer:

1. Turn on two-factor authentication on GitHub.
2. Publish a GitHub release for the current version (SignPath only takes projects that are already released). Use the installer from the latest Actions build.
3. Apply at <https://signpath.org/apply>. Project page: this repository. Code signing policy: [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).
4. Once accepted, set up the project in SignPath: project slug `GPU Clocksmith`, signing policy `release-signing`, and two artifact configurations, `exe` (signs `GPUClocksmith.exe` in the zip) and `setup` (signs `GPU-Clocksmith-Setup-*.exe`). Install SignPath's GitHub app on the repository and turn on two-factor authentication in SignPath.
5. In the repository's Settings → Secrets and variables → Actions, add the variable `SIGNPATH_ORGANIZATION_ID` and the secret `SIGNPATH_API_TOKEN`. If your slugs differ, also add the variables `SIGNPATH_PROJECT_SLUG`, `SIGNPATH_POLICY_SLUG`, `SIGNPATH_EXE_CONFIG` and `SIGNPATH_SETUP_CONFIG`.
6. Push a version tag (for example `v1.5.1`). The build signs `GPUClocksmith.exe`, builds the installer around it, then signs the installer. Approve each request in SignPath when it asks. The signed files are in the run's `GPU Clocksmith-<version>` artifact; attach them to the release.

Until step 5 is done, the same workflow keeps building unsigned files.

## Alternative: your own certificate (your name as publisher)

A certificate in your own name shows "Open Source Developer, Your Name" (Certum) or your name (other authorities) as publisher, and you sign on your own PC.

- **Certum Open Source Code Signing in the Cloud** is the cheapest certificate for an individual open-source developer. The key stays in Certum's cloud and is used through the SimplySign app. Certum checks your identity documents and the project's website address.
- Standard individual (IV) certificates from other authorities cost more, and since 2023 their keys must live on a hardware token or in a cloud service.
- Microsoft's Artifact Signing (formerly Trusted Signing) isn't open to individuals in the UK yet.

Certificates now last at most 459 days, so plan for a yearly renewal.

### Signing with your certificate

1. Install signtool: `winget install Microsoft.WindowsSDK.10.0.26100` (or any Windows 10/11 SDK).
2. Get your certificate working in Windows (for Certum: install SimplySign Desktop, sign in, and check the certificate appears in `certmgr.msc` under Personal → Certificates).
3. Copy `sign.example.bat` to `sign.local.bat` and set `CERT_NAME` to the certificate's subject name. `sign.local.bat` is ignored by git, so it never reaches the repository.
4. Run `build.bat`. It signs `publish\GPUClocksmith.exe`, then Inno Setup signs the installer and the uninstaller with the same command.
5. Check: right-click `dist\GPU-Clocksmith-Setup-<version>.exe` → Properties → Digital Signatures, or run `Get-AuthenticodeSignature .\dist\GPU-Clocksmith-Setup-<version>.exe`.

Every signature is timestamped, so files signed while the certificate was valid stay valid after it expires.
