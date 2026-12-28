# Arkadia Downloader

A native Windows desktop video downloader by [JT4G](https://jt4g.com). **v0.4.4**.

## Official Arkadia branding

This release uses the approved 28 December 2026 Arkadia crest from the official brand kit. The exact 256 px PNG powers the app and installer artwork; the original seven-frame Windows ICO is embedded in the EXE and MSI for the Start menu, desktop, taskbar and Installed Apps entries. Windows may retain a cached icon briefly after an upgrade. The MSI file itself uses the Windows Installer file-type icon in Explorer.

The checked-in assets are the original brand-kit files, not redrawn artwork. To reimport them from the approved ZIP, run `python scripts/Generate-Icon.py "Arkadia-Official-Brand-Kit.zip"`. The importer verifies both SHA-256 digests.

## Download for Windows

[**Latest public release**](https://github.com/JT4G/Arkadia-Downloader/releases/latest)

- **Arkadia-Downloader.exe** — standalone portable Windows x64 application. Keep it in a writable folder with its `tools` folder.
- **Arkadia-Downloader-Setup-x64.msi** — per-user Windows installer. Open it to start a guided setup. Choose the installation folder (the default is your local app-data Programs folder), optionally create a desktop shortcut, confirm installation and choose whether to launch Arkadia when setup finishes. A Start menu shortcut is always included. Reopen the same MSI to repair or uninstall the existing installation; upgrades retain the registered install folder and existing shortcut preference. No administrator privileges are required for a normal per-user installation. Uninstall via Windows Settings; existing downloads, helper tools and folder preferences are not deleted.
- **SHA256SUMS.txt**, **SECURITY-REPORT-EXE.json** and **SECURITY-REPORT-MSI.json** — checksums and the security reports for the exact published packages.

Installed copies automatically check the public GitHub stable release on startup. A newer installer is downloaded only from this repository's release assets and accepted only when its size and SHA-256 match GitHub's release metadata. Once the verified update is ready, a themed pop-up shows the installed and new versions and offers **Install now** or **Later**. It waits while downloads are active or the app is inactive/minimized, then appears once per launch. The footer link remains available to install after choosing Later or to retry a failed check. Arkadia never installs an update silently, runs a background service, requests an update token or changes antivirus settings. Portable copies do not perform automatic update checks. Releases are currently unsigned; a clean scan and checksum do not guarantee safety or replace publisher signing. Do not override security warnings.

## Getting started

On Windows 10/11 x64 with the built-in .NET Framework 4.8 and Git, clone the repository then build and launch:

```powershell
Set-Location 'G:\Apps\Arkadia Downloader'
git clone https://github.com/JT4G/Arkadia-Downloader.git .
pwsh -NoProfile -File .\Build.ps1 -Test -Launch
```

If the repository is already cloned, use `git pull --ff-only` instead of cloning. The executable is written to `dist\Arkadia Downloader.exe`. Windows PowerShell (`powershell.exe`) also works if PowerShell 7 is not installed. No Python, .NET SDK or administrator rights are required.

For a portable build, copy the executable to a writable folder; its `tools` subfolder will be created automatically when you install the engine. A successful GitHub Actions Windows build scans the exact distributable and publishes the executable, SHA-256 checksum and security report together as an artifact (main branch only). Existing portable v0.1 installations can be upgraded by replacing the EXE while keeping the tools folder.

## Supported links

| Platform | Individual video links |
| --- | --- |
| TikTok | Full video URLs and vm/vt/www short links |
| YouTube | Watch, youtu.be, Shorts, archived live and embed links |
| X / Twitter | x.com and twitter.com status links, including explicit /video/N links |
| Threads | Public threads.com and threads.net post links, /t/ links and /share/ links |

Paste links from different platforms in one queue. Arkadia always requests the best available source streams. Every completed download is published as an MP4 with H.264 4:2:0 video and AAC-LC audio (when audio exists). Compatible streams are copied without re-encoding; incompatible ones are converted at high quality (NVIDIA NVENC P6/HQ/CQ 18 when supported, otherwise CPU x264 CRF 18), maintaining source resolution except for padding odd dimensions. HDR is tone-mapped to SDR for playback compatibility. There is no quality setting.

Live broadcasts, channels, playlists, private content and login-required videos are not supported. Threads supports the first video directly attached to the exact public post, including its explicitly linked inline media and explicit quoted attachment (in that priority order after the post’s own video), selecting the highest-resolution available direct video variant (then bitrate). It does not search unrelated replies or arbitrary nested videos. Threads uses a native public-post metadata resolver, not yt-dlp or a third-party downloader. If the interactive page lacks video metadata, public link-preview metadata is used only after the official Threads oEmbed service confirms the exact post is publicly embeddable. If the public metadata is unavailable, the app reports a failure. For a multi-video X post, the default is its first video; an explicit supported /video/N link selects that attachment.

## Using the app

1. Paste one or more individual video URLs (one per line).
2. Browse for a download folder. It defaults to `Downloads\Arkadia Downloader` and is remembered between sessions.
3. Click **Download**. Arkadia automatically uses the best available quality and creates a compatible MP4.
4. Watch the queue, cancel if needed, open the destination or double-click a completed video. **Copy log** copies the current session's diagnostics.

The first download installs the official Windows yt-dlp executable after checking its published SHA-256. **Update yt-dlp** installs the latest stable release, checking the published checksum before replacing the old executable. It may be useful to update when platforms change.

The first download also installs the [Gyan FFmpeg essentials build](https://www.gyan.dev/ffmpeg/builds/) (for merging and creating compatible MP4 files). Arkadia prefers the publisher’s [official GitHub mirror](https://github.com/GyanD/codexffmpeg/releases/latest), selects its latest stable essentials ZIP and verifies the archive against the release asset SHA-256 digest. If that metadata, download or integrity check fails, it falls back to the original publisher website and its own published checksum; no unverified tool is installed. The first YouTube download installs the official [Deno](https://github.com/denoland/deno/releases) JavaScript runtime for YouTube processing. The tools are downloaded as required, checked against publisher SHA-256 files, and installed locally in the app’s tools folder. Initial setup downloads extra files and takes longer. You can delete a helper while the app is closed to reinstall it next time it is needed.

Tools are kept separate, not bundled or redistributed in the application. Downloads go directly through yt-dlp or Threads’ public media CDN; the app does not send links to third-party downloader services or import browser cookies.

## Current scope

- Public, accessible individual videos only. Source quality depends on the platform; all completed outputs are verified H.264/AAC MP4 files. Compatibility conversion can be lossy and take time, especially at 4K. Messaging apps may still have their own upload size or resolution limits.
- Downloads are sequential; identical normalized links within a pasted batch are removed. Threads links resolving to the same post reuse the successful download in that batch. Existing output files are never overwritten; a new numbered name is used when necessary.
- Cancellation stops the process tree and can leave resumable source files under the hidden `.arkadia-partials` subfolder. Only successful, codec-verified MP4s are published in the destination. Queue and logs are in-memory and cleared when the app closes. Folder preference is stored under local app data.
- Providers may change their interfaces, enforce access restrictions or block requests. Try **Update yt-dlp** and, if necessary, copy the diagnostic log. Live network downloads require a manual test.
- Download only content you own or have permission to save; respect applicable platform conditions and creators' rights.

## Development and testing

```powershell
pwsh -NoProfile -File .\Build.ps1 -Test
```

The native .NET Framework build uses Windows' built-in C# compiler. WiX Toolset 3.14 creates the per-user MSI; run `powershell -File .\Build-Installer.ps1` once the app is built. The CI installer test checks install, an upgrade from the real previous public MSI, preservation of helper tools, matching executable hashes, shortcut, startup and uninstall. Tests cover four-platform URL normalization, Threads public metadata and CDN allowlisting, malformed links, duplicate handling, best-stream and helper arguments, progress parsing, SHA-256 parsing, selective ZIP extraction, Windows argument quoting, codec detection, MP4 conversion arguments, final-file publication, collision handling, process success/failure, missing output and cancellation using fake local tools. The WPF smoke test creates a native window handle, checks Windows 11 dark caption attributes, lays out the embedded XAML and tests both buttons of the actual themed update dialog without running an installer. The native title bar uses matching dark colours on Windows 11 without changing the OS theme, respects high contrast and falls back to the standard system frame on older Windows versions.

### Automatic GPU acceleration

When a source video needs re-encoding, Arkadia performs a real two-frame 1920×1080 H.264 NVENC encode to check GPU and driver support. Ordinary even-size 8-bit SDR VP8/VP9/AV1/HEVC/H.264 sources can use NVDEC decoding and NVENC encoding with CUDA hardware frames kept on the GPU. HDR, 10-bit/odd-size sources and unsupported decoders retain software decoding and existing filters. NVENC uses the same P6/HQ/CQ 18 profile without a fixed bitrate or resolution cap; CPU x264 remains CRF 18.

For sources at least 60 seconds long, a bounded eight-second sample of the same downloaded original compares GPU and CPU processing time (maximum 12 seconds per attempt). No benchmark file or additional download is created. If hardware decoding fails the benchmark, Arkadia tests NVENC with software decoding. It selects GPU only if that sample is at least 10% faster than CPU, or CPU could not complete its sample while GPU succeeded. Short videos skip the comparison. Sample timing is an estimate and may not predict full-file processing exactly.

If GPU encoding or output verification fails, Arkadia retries from the original downloaded source without downloading again; short videos may retry software decoding before CPU encoding. Already-compatible video is copied without encoding. Source codec, geometry, sample timings, selected encoder, final processing time and output size are logged. No drivers or CUDA SDK are installed by the app. Actual performance, file size and visual quality vary by input and system.

### Deno installation regression test

Version 0.2.1 supports the Windows PowerShell `Get-FileHash` checksum format (including BOM-marked UTF-16). The official Deno ZIP must still pass a SHA-256 comparison before extraction. The optional network integration test is `pwsh -NoProfile -File .\Build.ps1 -Test -TestDenoInstall`; it installs Deno into a temporary test folder and confirms that the verified executable runs.

### FFmpeg mirror installation regression test

Run `pwsh -NoProfile -File .\Build.ps1 -Test -TestFFmpegInstall` to verify the real official GitHub asset digest, install FFmpeg and FFprobe temporarily, and test both binaries. Existing portable FFmpeg tools are reused unchanged.


## Public release workflow

Both the EXE and MSI are built and tested in the Windows workflow, scanned with Microsoft Defender, and checked again after installer testing. A main-branch push with a commit message beginning `Release v0.4.4:` (or a manual workflow dispatch with publish enabled) publishes the verified assets through a separate write-permitted release job. The job creates a draft, checks every upload, then publishes it as the latest public release. It refuses to overwrite existing releases or tags. For the next release, update the assembly, XAML, manifest, installer/script and workflow version together; do not reuse the release version.

## Release verification

The automated Windows build compiles and tests the app, then verifies the exact distributable before publishing. The verification reports contain the following information for each distributable (standalone executable and MSI):

- The scanned EXE or MSI.
- `SHA256SUMS.txt` — the SHA-256 digest of the executable.
- The corresponding security report — the scan result, Defender engine and security intelligence versions, source commit, checksum and Authenticode status.

Microsoft Defender security intelligence is updated before an explicit custom scan of the executable (ignoring hosted runner path exclusions). A failed scan, unavailable scanner, invalid signature, stale intelligence or changed executable blocks artifact publication. The check does not change antivirus settings. A clean scan is not a guarantee of safety. Do not override browser or antivirus warnings.

After unpacking a trusted GitHub build, compare its executable hash with the accompanying checksum:

```powershell
Get-FileHash -LiteralPath '.\Arkadia Downloader.exe' -Algorithm SHA256
Get-Content -LiteralPath '.\SHA256SUMS.txt'
Get-AuthenticodeSignature -LiteralPath '.\Arkadia Downloader.exe'
```

The current development builds are unsigned and the report explicitly records that status. The security gate supports requiring a trusted, timestamped Authenticode signature and an expected signer certificate. Once a legitimate code-signing certificate or managed signing service is configured, sign the built EXE **before** running the security gate so the checksum and scan cover the signed bytes. For example, with a trusted certificate already connected to SignTool and using a suitable RFC 3161 timestamp service:

```powershell
signtool sign /sha1 YOUR_CERTIFICATE_THUMBPRINT /fd SHA256 /tr https://timestamp.digicert.com /td SHA256 'dist\Arkadia Downloader.exe'
signtool verify /pa /v 'dist\Arkadia Downloader.exe'
.\scripts\Test-ReleaseSecurity.ps1 -RequireSignature -ExpectedSignerThumbprint YOUR_CERTIFICATE_THUMBPRINT
```

Do not commit signing keys, credentials or certificates with private keys. The current GitHub workflow needs no signing secret. When a signing service is ready, configure trusted signing in a protected release environment and require its signature in the gate; no certificate is provisioned automatically. Signing proves publisher identity and integrity, not that software is free of malware.
