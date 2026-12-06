# Code signing GPTuner

Signing puts a verified publisher name on `GPTuner.exe`, the installer and the uninstaller, so Windows shows that name instead of "Unknown publisher". SmartScreen warnings fade as signed downloads build reputation.

The build is ready for either route below. Without a certificate it builds unsigned, exactly as before.

## Option A: free, through SignPath Foundation (open-source programme)

SignPath Foundation signs open-source projects for free. The certificate is issued to SignPath Foundation, so Windows shows **"SignPath Foundation"** as the publisher, not your name.

What GPTuner needs first:

1. The repository public, under its GPL-3.0 licence (already in place).
2. At least one published release, with what the app does described on the download page (the README and guide cover this).
3. Signed files built automatically from this repository: `.github/workflows/build.yml` already does that on GitHub Actions.
4. Multi-factor authentication on your GitHub and SignPath accounts.
5. A code signing policy linked from the project's home page: `CODE_SIGNING_POLICY.md` is a draft to finish and link from the README.

Then apply through <https://signpath.org> ("Apply"). If accepted, SignPath gives you a signing step to add to `build.yml`, and each release is approved by hand before it is signed. SignPath checks a project's reputation first, and its rules forbid changing system configuration without warning, so the README's risk section and the installer's uninstaller matter here.

## Option B: your own certificate (your name as publisher)

A certificate in your own name shows "Open Source Developer, Your Name" (Certum) or your name (other authorities) as publisher, and you sign on your own PC.

- **Certum Open Source Code Signing in the Cloud** is the cheapest certificate for an individual open-source developer. The key stays in Certum's cloud and is used through the SimplySign app. Certum checks your identity documents and the project's website address.
- Standard individual (IV) certificates from other authorities cost more, and since 2023 their keys must live on a hardware token or in a cloud service.
- Microsoft's Artifact Signing (formerly Trusted Signing) isn't open to individuals in the UK yet.

Certificates now last at most 459 days, so plan for a yearly renewal.

### Signing with your certificate

1. Install signtool: `winget install Microsoft.WindowsSDK.10.0.26100` (or any Windows 10/11 SDK).
2. Get your certificate working in Windows (for Certum: install SimplySign Desktop, sign in, and check the certificate appears in `certmgr.msc` under Personal → Certificates).
3. Copy `sign.example.bat` to `sign.local.bat` and set `CERT_NAME` to the certificate's subject name. `sign.local.bat` is ignored by git, so it never reaches the repository.
4. Run `build.bat`. It signs `publish\GPTuner.exe`, then Inno Setup signs the installer and the uninstaller with the same command.
5. Check: right-click `dist\GPTuner-Setup-<version>.exe` → Properties → Digital Signatures, or run `Get-AuthenticodeSignature .\dist\GPTuner-Setup-<version>.exe`.

Every signature is timestamped, so files signed while the certificate was valid stay valid after it expires.
