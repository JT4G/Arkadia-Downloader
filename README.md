# Arkadia Downloader

A native Windows desktop downloader, starting with TikTok. **v0.1.0**.

## Getting started

On Windows 10/11 x64 with the built-in .NET Framework 4.8 and Git, clone the repository then build and launch:

```powershell
Set-Location 'G:\Apps\Arkadia Downloader'
git clone https://github.com/JT4G/Arkadia-Downloader.git .
pwsh -NoProfile -File .\Build.ps1 -Test -Launch
```

If the repository is already cloned, use `git pull --ff-only` instead of cloning. The executable is written to `dist\Arkadia Downloader.exe`. Windows PowerShell (`powershell.exe`) also works if PowerShell 7 is not installed. No Python, .NET SDK, administrator rights or FFmpeg are required.

For a portable build, copy the executable to a writable folder; its `tools` subfolder will be created automatically when you install the engine. A successful GitHub Actions Windows build publishes the executable as an artifact.

## Using the app

1. Paste one or more individual TikTok video URLs (one per line). Standard video links and `vm.tiktok.com`, `vt.tiktok.com` and `www.tiktok.com/t/` short links are supported.
2. Browse for a download folder. It defaults to `Downloads\Arkadia Downloader` and is remembered between sessions.
3. Click **Download**. On first use, the app downloads the official Windows yt-dlp executable and checks its published SHA-256 before installing.
4. Watch the queue, cancel if needed, open the destination or double-click a completed video. **Copy log** copies the current session's diagnostics.

**Update engine** installs the latest stable [yt-dlp release](https://github.com/yt-dlp/yt-dlp/releases) from the official repository, verifying the SHA-256 before replacing the old executable. The app uses yt-dlp as a distinct subprocess and does not bundle it into the app. Public downloads are processed locally; no third-party downloader websites, accounts or browser cookies are used by the app.

## Current scope

- Single-file video/audio formats, preferring MP4. No FFmpeg/transcoding or unsupported separate audio/video merging.
- Public, accessible individual videos only. No private/login-only videos, profiles or live streams. Short links are resolved by the engine; accessibility depends on TikTok.
- Downloads are sequential; duplicates within a pasted batch are removed. Existing output files are not overwritten.
- Cancellation can leave resumable partial files. Queue and logs are in-memory and are cleared when the app closes. Folder preference is stored under local app data.
- TikTok may change its interfaces or block a request. Try **Update engine** and, if necessary, copy the diagnostic log.
- Download only content you own or have permission to save; respect applicable platform conditions and creators' rights.

## Development and testing

```powershell
pwsh -NoProfile -File .\Build.ps1 -Test
```

The native .NET Framework build uses Windows' built-in C# compiler. Tests cover URL normalization, malformed links, duplicate handling, progress parsing, checksum parsing, Windows argument quoting, process success/failure, missing output and cancellation using a fake local engine. The WPF smoke test loads and lays out the embedded XAML. A live TikTok download is a manual test and is not performed by CI.
