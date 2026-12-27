using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Arkadia.Downloader
{
    internal static class VideoLinks
    {
        private static readonly Regex VideoPath = new Regex(@"^/@[A-Za-z0-9._]+/video/[0-9]+/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ShortPath = new Regex(@"^/[A-Za-z0-9_-]+/?$", RegexOptions.CultureInvariant);
        private static readonly Regex SharePath = new Regex(@"^/t/[A-Za-z0-9_-]+/?$", RegexOptions.CultureInvariant);
        private static readonly Regex YouTubeId = new Regex(@"^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant);
        private static readonly Regex YouTubePath = new Regex(@"^/(?:shorts|live|embed)/([A-Za-z0-9_-]{11})/?$", RegexOptions.CultureInvariant);
        private static readonly Regex XStatus = new Regex(@"^/(?:[A-Za-z0-9_]+|i/web)/status/([0-9]+)(?:/video/([1-9][0-9]*))?/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ThreadsPost = new Regex(@"^/@([A-Za-z0-9._]{1,64})/post/([A-Za-z0-9_-]{1,64})/?$", RegexOptions.CultureInvariant);
        private static readonly Regex ThreadsShort = new Regex(@"^/(t|share)/([A-Za-z0-9_-]{1,128})/?$", RegexOptions.CultureInvariant);

        public static bool TryNormalize(string input, out string url)
        {
            url = null;
            Uri uri;
            if (!Uri.TryCreate((input ?? "").Trim(), UriKind.Absolute, out uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
                return false;
            string host = uri.Host.ToLowerInvariant(), path = uri.AbsolutePath.TrimEnd('/');

            if (host == "www.tiktok.com" || host == "tiktok.com" || host == "m.tiktok.com")
            {
                if (!VideoPath.IsMatch(path) && !SharePath.IsMatch(path)) return false;
                url = "https://www.tiktok.com" + path + (VideoPath.IsMatch(path) ? "" : "/");
                return true;
            }
            if (host == "vm.tiktok.com" || host == "vt.tiktok.com")
            {
                if (!ShortPath.IsMatch(path)) return false;
                url = "https://" + host + path + "/";
                return true;
            }
            if (host == "youtu.be" || host == "www.youtu.be")
            {
                string id = path.TrimStart('/');
                if (!YouTubeId.IsMatch(id)) return false;
                url = "https://www.youtube.com/watch?v=" + id;
                return true;
            }
            if (host == "youtube.com" || host == "www.youtube.com" || host == "m.youtube.com" || host == "music.youtube.com")
            {
                string id = null;
                if (path == "/watch")
                {
                    MatchCollection matches = Regex.Matches(uri.Query.TrimStart('?'), @"(?:^|&)v=([A-Za-z0-9_-]{11})(?=&|$)");
                    if (matches.Count == 1) id = matches[0].Groups[1].Value;
                }
                else
                {
                    Match match = YouTubePath.Match(path);
                    if (match.Success) id = match.Groups[1].Value;
                }
                if (id == null) return false;
                url = "https://www.youtube.com/watch?v=" + id;
                return true;
            }
            if (host == "threads.com" || host == "www.threads.com" || host == "threads.net" || host == "www.threads.net")
            {
                Match post = ThreadsPost.Match(path);
                Match share = ThreadsShort.Match(path);
                if (post.Success)
                    url = "https://www.threads.com/@" + post.Groups[1].Value.ToLowerInvariant() + "/post/" + post.Groups[2].Value;
                else if (share.Success)
                    url = "https://www.threads.com/" + share.Groups[1].Value + "/" + share.Groups[2].Value;
                else return false;
                return true;
            }
            if (host == "x.com" || host == "www.x.com" || host == "twitter.com" || host == "www.twitter.com" || host == "mobile.twitter.com" || host == "mobile.x.com")
            {
                Match match = XStatus.Match(path);
                if (!match.Success) return false;
                // Preserve an explicit /video/N selection; otherwise download the first attachment.
                url = "https://x.com/i/web/status/" + match.Groups[1].Value;
                if (match.Groups[2].Success && match.Groups[2].Value != "1") url += "/video/" + match.Groups[2].Value;
                return true;
            }
            return false;
        }

        // Share tokens are opaque and must be resolved before identifying a post.
        public static string ThreadsPostId(string input)
        {
            string normalized;
            if (!TryNormalize(input, out normalized) || Platform(normalized) != "Threads") return null;
            string path = new Uri(normalized).AbsolutePath;
            Match post = ThreadsPost.Match(path);
            if (post.Success) return post.Groups[2].Value;
            Match shortPost = ThreadsShort.Match(path);
            return shortPost.Success && shortPost.Groups[1].Value == "t" ? shortPost.Groups[2].Value : null;
        }

        public static string Platform(string normalized)
        {
            if (normalized.StartsWith("https://www.youtube.com/", StringComparison.Ordinal)) return "YouTube";
            if (normalized.StartsWith("https://www.threads.com/", StringComparison.Ordinal)) return "Threads";
            if (normalized.StartsWith("https://x.com/", StringComparison.Ordinal)) return "X / Twitter";
            return "TikTok";
        }

        public static List<string> Parse(string text, out List<int> invalidLines)
        {
            invalidLines = new List<int>();
            List<string> urls = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (String.IsNullOrWhiteSpace(lines[i])) continue;
                string url;
                if (!TryNormalize(lines[i], out url)) invalidLines.Add(i + 1);
                else
                {
                    string id = ThreadsPostId(url);
                    if (seen.Add(id == null ? url : "threads:" + id)) urls.Add(url);
                }
            }
            return urls;
        }
    }

    internal sealed class DownloadResult
    {
        public bool Success;
        public string FilePath;
        public string Error;
        public string ThreadsPostId;
        public bool AlreadySaved;
    }

    internal static class Engine
    {
        public const string ProgressPrefix = "ARK_PROGRESS:";
        public const string FilePrefix = "ARK_FILE:";
        public const string ResolvePrefix = "ARK_RESOLVE:";
        private const string ReleaseBase = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";

        // Quote for Windows CommandLineToArgvW / CRT parsing. No shell is used.
        public static string Quote(string arg)
        {
            StringBuilder result = new StringBuilder("\"");
            int slash = 0;
            foreach (char ch in arg)
            {
                if (ch == '\\') { slash++; continue; }
                if (ch == '"') { result.Append('\\', slash * 2 + 1); result.Append('"'); }
                else { result.Append('\\', slash); result.Append(ch); }
                slash = 0;
            }
            result.Append('\\', slash * 2);
            result.Append('"');
            return result.ToString();
        }

        public const string PostPrefix = "ARK_POST:";
        public const string ConvertPrefix = "ARK_MP4:";
        public const string DenoZipUrl = "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip";
        public const string FFmpegZipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
        public const string FFmpegMirrorApi = "https://api.github.com/repos/GyanD/codexffmpeg/releases/latest";
        private const string FFmpegMirrorBase = "https://github.com/GyanD/codexffmpeg/releases/download/";

        public static bool HasFFmpeg(string directory)
        {
            return File.Exists(Path.Combine(directory, "ffmpeg.exe")) && File.Exists(Path.Combine(directory, "ffprobe.exe"));
        }

        public static bool HasDeno(string directory)
        {
            return File.Exists(Path.Combine(directory, "deno.exe"));
        }

        public static string Arguments(string url, string folder, string toolsDirectory)
        {
            string normalized;
            if (!VideoLinks.TryNormalize(url, out normalized)) throw new ArgumentException("Invalid video URL.");
            string platform = VideoLinks.Platform(normalized);
            bool youtube = platform == "YouTube";
            List<string> args = new List<string> {
                "--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--no-playlist", "--playlist-items", "1",
                "--no-mtime", "--no-overwrites", "--windows-filenames", "--trim-filenames", "150",
                "--socket-timeout", "25", "--retries", "3", "--extractor-retries", "2", "--color", "no_color",
                "--encoding", "utf-8", "--match-filters", "!is_live",
                "--paths", "home:" + Path.GetFullPath(folder),
                "--output", platform == "TikTok" ? "%(uploader_id|tiktok)s - %(title).80s [%(id)s].%(ext)s" :
                    "%(extractor_key)s - %(uploader_id|video)s - %(title).80s [%(id)s].%(ext)s",
                "--newline", "--progress", "--no-simulate",
                "--progress-template", "download:" + ProgressPrefix + "%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
                "--progress-template", "postprocess:" + PostPrefix + "Merging source streams…",
                "--print", "after_move:" + FilePrefix + "%(filepath)s"
            };
            // Keep the best available source streams; the compatibility step creates the final MP4.
            // Matroska is an intermediate container, allowing source codecs to be merged without loss.
            args.AddRange(new[] { "--format", "bv*+ba/b", "--merge-output-format", "mkv",
                "--ffmpeg-location", toolsDirectory });
            if (youtube)
                args.AddRange(new[] { "--no-js-runtimes", "--js-runtimes", "deno:" + Path.Combine(toolsDirectory, "deno.exe") });
            args.Add("--"); args.Add(normalized);
            return String.Join(" ", args.ConvertAll(Quote).ToArray());
        }

        public static bool TryProgress(string line, out double percent, out string detail)
        {
            percent = 0; detail = "";
            if (!line.StartsWith(ProgressPrefix, StringComparison.Ordinal)) return false;
            string[] values = line.Substring(ProgressPrefix.Length).Split('|');
            string number = values[0].Trim().TrimEnd('%').Trim();
            if (!Double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out percent) ||
                Double.IsNaN(percent) || Double.IsInfinity(percent)) return false;
            percent = Math.Max(0, Math.Min(100, percent));
            detail = percent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
            if (values.Length > 1 && !String.IsNullOrWhiteSpace(values[1]) && values[1].Trim() != "Unknown" && values[1].Trim() != "NA") detail += "  |  " + values[1].Trim();
            if (values.Length > 2 && !String.IsNullOrWhiteSpace(values[2]) && values[2].Trim() != "Unknown" && values[2].Trim() != "NA") detail += "  |  ETA " + values[2].Trim();
            return true;
        }

        public static bool IsOutputFile(string folder, string candidate)
        {
            if (String.IsNullOrWhiteSpace(candidate)) return false;
            try
            {
                string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(candidate);
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full);
            }
            catch { return false; }
        }

        public static string ExpectedHash(string checksums)
        {
            foreach (string line in checksums.Split('\n'))
            {
                Match match = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?yt-dlp\.exe$");
                if (match.Success) return match.Groups[1].Value.ToLowerInvariant();
            }
            throw new InvalidDataException("The official SHA-256 list did not contain yt-dlp.exe.");
        }

        public static string Sha256(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        public static async Task InstallAsync(string enginePath, IProgress<string> status)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(enginePath));
            string temp = enginePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (WebClient web = new WebClient())
                {
                    web.Headers[HttpRequestHeader.UserAgent] = "Arkadia-Downloader/0.3.4";
                    status.Report("Getting official yt-dlp checksums…");
                    string checksums = await web.DownloadStringTaskAsync(new Uri(ReleaseBase + "SHA2-256SUMS"));
                    string expected = ExpectedHash(checksums);
                    web.Headers[HttpRequestHeader.UserAgent] = "Arkadia-Downloader/0.3.4";
                    web.DownloadProgressChanged += delegate(object sender, DownloadProgressChangedEventArgs e) {
                        status.Report("Downloading engine… " + e.ProgressPercentage + "%");
                    };
                    await web.DownloadFileTaskAsync(new Uri(ReleaseBase + "yt-dlp.exe"), temp);
                    status.Report("Verifying SHA-256…");
                    string actual = await Task.Run(() => Sha256(temp));
                    if (!String.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Engine checksum mismatch. Existing engine was not changed.");
                    if (File.Exists(enginePath)) File.Replace(temp, enginePath, null);
                    else File.Move(temp, enginePath);
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static string DecodeChecksum(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > 64 * 1024)
                throw new InvalidDataException("Invalid published SHA-256 checksum file.");
            // Windows PowerShell can emit UTF-16 or a UTF-8 BOM; honor the encoding marker.
            using (MemoryStream stream = new MemoryStream(bytes))
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        public static string SingleChecksum(string checksums)
        {
            if (String.IsNullOrWhiteSpace(checksums))
                throw new InvalidDataException("Invalid published SHA-256 checksum.");
            string value = checksums.Trim().TrimStart('\uFEFF').Trim().Replace("\r\n", "\n").Replace('\r', '\n');

            // GNU sha256sum format, with optional filename, or a bare hexadecimal digest.
            Match match = Regex.Match(value, @"\A([0-9a-fA-F]{64})(?:[ \t]+[^\n]+)?\z");
            if (match.Success) return match.Groups[1].Value.ToLowerInvariant();

            // Deno's Windows releases use PowerShell Get-FileHash's labelled output:
            // Algorithm : SHA256
            // Hash      : <64 uppercase hex characters>
            // Path      : <release archive path>
            MatchCollection algorithms = Regex.Matches(value, @"^[ \t]*Algorithm[ \t]*:[ \t]*([^\n]*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            MatchCollection hashes = Regex.Matches(value, @"^[ \t]*Hash[ \t]*:[ \t]*([^\n]*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (algorithms.Count == 1 && hashes.Count == 1 &&
                String.Equals(algorithms[0].Groups[1].Value.Trim(), "SHA256", StringComparison.OrdinalIgnoreCase))
            {
                string hash = hashes[0].Groups[1].Value.Trim();
                if (Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z")) return hash.ToLowerInvariant();
            }

            // Also support Get-FileHash's normal tabular output, with exactly one SHA256 row.
            match = Regex.Match(value,
                @"\AAlgorithm[ \t]+Hash[ \t]+Path[ \t]*\n[ \t]*-+[ \t]+-+[ \t]+-+[ \t]*\n[ \t]*SHA256[ \t]+([0-9a-fA-F]{64})(?:[ \t]+[^\n]+)?\z",
                RegexOptions.IgnoreCase);
            if (match.Success) return match.Groups[1].Value.ToLowerInvariant();

            throw new InvalidDataException("Invalid published SHA-256 checksum.");
        }

        // Extract only the specific executable(s), rather than any archive-controlled paths.
        // A staged archive is checked against the publisher's SHA-256 before extraction.
        public static void ExtractExecutables(string archive, string staging, bool ffmpeg)
        {
            string[] names = ffmpeg ? new[] { "ffmpeg.exe", "ffprobe.exe" } : new[] { "deno.exe" };
            using (ZipArchive zip = ZipFile.OpenRead(archive))
            {
                foreach (string name in names)
                {
                    ZipArchiveEntry found = null;
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        string entryPath = entry.FullName.Replace('\\', '/');
                        bool match = ffmpeg ? entryPath.EndsWith("/bin/" + name, StringComparison.OrdinalIgnoreCase) ||
                            entryPath.Equals("bin/" + name, StringComparison.OrdinalIgnoreCase) :
                            entryPath.Equals(name, StringComparison.OrdinalIgnoreCase);
                        if (!match) continue;
                        if (found != null) throw new InvalidDataException("Duplicate archive member: " + name);
                        found = entry;
                    }
                    if (found == null || found.Length == 0 || found.Length > 512L * 1024 * 1024)
                        throw new InvalidDataException("Missing or invalid executable in archive: " + name);
                    using (Stream input = found.Open())
                    using (FileStream output = File.Create(Path.Combine(staging, name)))
                        input.CopyTo(output);
                }
            }
        }

        internal sealed class MirrorAsset
        {
            public string Version, DownloadUrl, Sha256;
        }

        private static string JsonString(Dictionary<string, object> fields, string key)
        {
            object value;
            return fields.TryGetValue(key, out value) ? value as string : null;
        }

        public static MirrorAsset ParseFFmpegMirrorRelease(string json)
        {
            Dictionary<string, object> release;
            try
            {
                release = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 }.DeserializeObject(json)
                    as Dictionary<string, object>;
            }
            catch (ArgumentException ex) { throw new InvalidDataException("Invalid FFmpeg mirror release metadata.", ex); }
            catch (InvalidOperationException ex) { throw new InvalidDataException("Invalid FFmpeg mirror release metadata.", ex); }
            if (release == null) throw new InvalidDataException("Missing FFmpeg mirror release metadata.");
            string tag = JsonString(release, "tag_name");
            object draft, prerelease, assets;
            if (String.IsNullOrEmpty(tag) || !Regex.IsMatch(tag, @"\Av?[0-9]+(?:\.[0-9]+){1,3}\z") ||
                !release.TryGetValue("draft", out draft) || !(draft is bool) || (bool)draft ||
                !release.TryGetValue("prerelease", out prerelease) || !(prerelease is bool) || (bool)prerelease ||
                !release.TryGetValue("assets", out assets) || !(assets is object[]))
                throw new InvalidDataException("The FFmpeg mirror did not return a stable versioned release.");
            string version = tag.StartsWith("v", StringComparison.Ordinal) ? tag.Substring(1) : tag;
            string name = "ffmpeg-" + version + "-essentials_build.zip";
            string url = FFmpegMirrorBase + tag + "/" + name;
            MirrorAsset found = null;
            foreach (object entry in (object[])assets)
            {
                Dictionary<string, object> asset = entry as Dictionary<string, object>;
                if (asset == null || !String.Equals(JsonString(asset, "name"), name, StringComparison.Ordinal)) continue;
                if (found != null) throw new InvalidDataException("Ambiguous FFmpeg mirror archive.");
                string digest = JsonString(asset, "digest");
                if (!String.Equals(JsonString(asset, "browser_download_url"), url, StringComparison.Ordinal) ||
                    String.IsNullOrEmpty(digest) || !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z", RegexOptions.IgnoreCase))
                    throw new InvalidDataException("The FFmpeg mirror asset is missing a valid SHA-256 or official archive URL.");
                found = new MirrorAsset { Version = version, DownloadUrl = url, Sha256 = digest.Substring(7).ToLowerInvariant() };
            }
            if (found == null) throw new InvalidDataException("The stable FFmpeg essentials ZIP was not found in the publisher's GitHub release.");
            return found;
        }

        private static async Task<MirrorAsset> GetFFmpegMirrorAsync(IProgress<string> status, CancellationToken token)
        {
            status.Report("Checking official FFmpeg GitHub mirror…");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (WebClient web = new WebClient())
            using (timeout.Token.Register(() => web.CancelAsync()))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                web.Headers[HttpRequestHeader.UserAgent] = "Arkadia-Downloader/0.3.4";
                web.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                try
                {
                    byte[] payload = await web.DownloadDataTaskAsync(new Uri(FFmpegMirrorApi));
                    token.ThrowIfCancellationRequested();
                    if (payload.Length > 2 * 1024 * 1024) throw new InvalidDataException("FFmpeg mirror metadata exceeded its size limit.");
                    return ParseFFmpegMirrorRelease(Encoding.UTF8.GetString(payload));
                }
                catch (WebException ex)
                {
                    token.ThrowIfCancellationRequested();
                    if (timeout.IsCancellationRequested) throw new TimeoutException("FFmpeg mirror metadata request timed out.", ex);
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("FFmpeg mirror metadata request timed out.", ex);
                }
            }
        }

        private static async Task InstallHelperAsync(string directory, string zipUrl, string checksumUrl,
            string label, bool ffmpeg, IProgress<string> status, CancellationToken token, string expectedHash = null)
        {
            Directory.CreateDirectory(directory);
            string staging = Path.Combine(directory, "install-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            string archive = Path.Combine(staging, "helper.zip");
            try
            {
                token.ThrowIfCancellationRequested();
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (WebClient web = new WebClient())
                using (token.Register(() => web.CancelAsync()))
                {
                    web.Headers[HttpRequestHeader.UserAgent] = "Arkadia-Downloader/0.3.4";
                    string expected = expectedHash;
                    if (expected == null)
                    {
                        status.Report("Getting " + label + " checksum…");
                        byte[] checksumBytes = await web.DownloadDataTaskAsync(new Uri(checksumUrl));
                        token.ThrowIfCancellationRequested();
                        expected = SingleChecksum(DecodeChecksum(checksumBytes));
                    }
                    else if (!Regex.IsMatch(expected, @"\A[0-9a-fA-F]{64}\z"))
                        throw new InvalidDataException("Invalid published SHA-256 checksum.");
                    web.Headers[HttpRequestHeader.UserAgent] = "Arkadia-Downloader/0.3.4";
                    web.DownloadProgressChanged += delegate(object sender, DownloadProgressChangedEventArgs e) {
                        status.Report("Downloading " + label + "… " + e.ProgressPercentage + "%");
                    };
                    await web.DownloadFileTaskAsync(new Uri(zipUrl), archive);
                    token.ThrowIfCancellationRequested();
                    status.Report("Verifying " + label + "…");
                    string actual = await Task.Run(() => Sha256(archive));
                    if (!String.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(label + " checksum mismatch. Existing tools were not changed.");
                    status.Report("Installing " + label + "…");
                    await Task.Run(() => ExtractExecutables(archive, staging, ffmpeg));
                    token.ThrowIfCancellationRequested();
                    foreach (string name in ffmpeg ? new[] { "ffmpeg.exe", "ffprobe.exe" } : new[] { "deno.exe" })
                    {
                        string target = Path.Combine(directory, name), source = Path.Combine(staging, name);
                        if (File.Exists(target)) File.Replace(source, target, null);
                        else File.Move(source, target);
                    }
                }
            }
            catch { token.ThrowIfCancellationRequested(); throw; }
            finally { try { Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        public static async Task EnsureFFmpegAsync(string directory, IProgress<string> status, CancellationToken token)
        {
            // Avoid unnecessary downloads when both portable tools are already present.
            if (HasFFmpeg(directory)) return;
            try
            {
                MirrorAsset asset = await GetFFmpegMirrorAsync(status, token);
                status.Report("FFmpeg " + asset.Version + ": using publisher's GitHub mirror.");
                await InstallHelperAsync(directory, asset.DownloadUrl, null, "FFmpeg (GitHub)", true, status, token, asset.Sha256);
                status.Report("FFmpeg GitHub archive SHA-256 verified and installed.");
                return;
            }
            catch (WebException ex) { token.ThrowIfCancellationRequested(); status.Report("GitHub mirror unavailable: " + ex.Message); }
            catch (TimeoutException ex) { token.ThrowIfCancellationRequested(); status.Report("GitHub mirror unavailable: " + ex.Message); }
            catch (InvalidDataException ex) { token.ThrowIfCancellationRequested(); status.Report("GitHub mirror rejected: " + ex.Message); }

            token.ThrowIfCancellationRequested();
            status.Report("Falling back to FFmpeg publisher website (SHA-256 verification required).");
            await InstallHelperAsync(directory, FFmpegZipUrl, FFmpegZipUrl + ".sha256", "FFmpeg (publisher website)", true, status, token);
        }

        public static Task EnsureDenoAsync(string directory, IProgress<string> status, CancellationToken token)
        {
            return HasDeno(directory) ? Task.FromResult(0) :
                InstallHelperAsync(directory, DenoZipUrl, DenoZipUrl + ".sha256sum", "Deno", false, status, token);
        }

        private static void StopProcessTree(Process process)
        {
            try
            {
                if (process.HasExited) return;
                // FFmpeg is a child of yt-dlp during merging. Stop the whole tree, not just its parent.
                string taskkill = Path.Combine(Environment.SystemDirectory, "taskkill.exe");
                using (Process killer = Process.Start(new ProcessStartInfo {
                    FileName = taskkill, Arguments = "/PID " + process.Id.ToString(CultureInfo.InvariantCulture) + " /T /F",
                    UseShellExecute = false, CreateNoWindow = true
                }))
                    if (killer != null) killer.WaitForExit(5000);
                if (!process.HasExited) process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { try { if (!process.HasExited) process.Kill(); } catch { } }
        }

        public static Task<DownloadResult> DownloadAsync(string executable, string url, string folder, IProgress<string> output, CancellationToken token)
        {
            return Task.Run(delegate
            {
                token.ThrowIfCancellationRequested();
                string lastError = null, file = null;
                object gate = new object();
                using (Process process = new Process())
                {
                    process.StartInfo = new ProcessStartInfo {
                        FileName = executable, Arguments = Arguments(url, folder, Path.GetDirectoryName(executable)),
                        WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                    };
                    process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                        if (e.Data == null) return;
                        if (e.Data.StartsWith(FilePrefix, StringComparison.Ordinal))
                            lock (gate) file = e.Data.Substring(FilePrefix.Length).Trim();
                        output.Report(e.Data);
                    };
                    process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                        if (e.Data == null) return;
                        lock (gate) { if (e.Data.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0 || lastError == null) lastError = e.Data; }
                        output.Report(e.Data);
                    };
                    process.Start();
                    using (token.Register(delegate {
                        StopProcessTree(process);
                    }))
                    {
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        process.WaitForExit();
                    }
                    token.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0)
                        return new DownloadResult { Error = lastError ?? "Download engine exited with code " + process.ExitCode + "." };
                    if (!IsOutputFile(folder, file))
                        return new DownloadResult { Error = "The engine finished but no saved video could be verified. See Copy log." };
                    return new DownloadResult { Success = true, FilePath = Path.GetFullPath(file) };
                }
            });
        }

        internal sealed class MediaInfo
        {
            public string VideoCodec, PixelFormat, Transfer, AudioCodec, AudioProfile;
            public int AudioChannels, Width, Height;
            public string FrameRate;
            public double DurationSeconds;
            public bool HasVideo, HasAudio;
            public bool HDR { get { return Transfer == "smpte2084" || Transfer == "arib-std-b67"; } }
            public bool CopyVideo { get { return VideoCodec == "h264" && PixelFormat == "yuv420p" && !HDR; } }
            public bool CopyAudio { get { return !HasAudio || (AudioCodec == "aac" && AudioProfile == "LC" && AudioChannels > 0 && AudioChannels <= 2); } }
            // Use hardware frames only for ordinary even-size 8-bit SDR YUV 4:2:0.
            // HDR, 10-bit inputs and odd dimensions retain the existing software filters.
            public bool CanUseNvdec { get {
                return !CopyVideo && !HDR && Width > 0 && Height > 0 && Width % 2 == 0 && Height % 2 == 0 &&
                    (PixelFormat == "yuv420p" || PixelFormat == "nv12") &&
                    (VideoCodec == "av1" || VideoCodec == "vp9" || VideoCodec == "vp8" ||
                     VideoCodec == "hevc" || VideoCodec == "h264");
            } }
        }

        public static MediaInfo ParseProbe(string probe)
        {
            MediaInfo info = new MediaInfo();
            foreach (string line in probe.Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries))
            {
                Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string pair in line.Split('|'))
                {
                    int equals = pair.IndexOf('=');
                    if (equals > 0) fields[pair.Substring(0, equals)] = pair.Substring(equals + 1);
                }
                string type, value;
                if (fields.TryGetValue("duration", out value))
                {
                    double duration;
                    if (Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out duration) && duration > 0 && !Double.IsInfinity(duration))
                        info.DurationSeconds = duration;
                }
                if (!fields.TryGetValue("codec_type", out type)) continue;
                if (type == "video" && !info.HasVideo)
                {
                    info.HasVideo = true;
                    if (fields.TryGetValue("codec_name", out value)) info.VideoCodec = value;
                    if (fields.TryGetValue("pix_fmt", out value)) info.PixelFormat = value;
                    if (fields.TryGetValue("color_transfer", out value)) info.Transfer = value;
                    if (fields.TryGetValue("width", out value)) Int32.TryParse(value, out info.Width);
                    if (fields.TryGetValue("height", out value)) Int32.TryParse(value, out info.Height);
                    if (fields.TryGetValue("avg_frame_rate", out value)) info.FrameRate = value;
                }
                if (type == "audio" && !info.HasAudio)
                {
                    info.HasAudio = true;
                    if (fields.TryGetValue("codec_name", out value)) info.AudioCodec = value;
                    if (fields.TryGetValue("profile", out value)) info.AudioProfile = value;
                    if (fields.TryGetValue("channels", out value)) Int32.TryParse(value, out info.AudioChannels);
                }
            }
            return info;
        }

        internal enum EncodeMode { Cpu, Nvenc, NvdecNvenc }

        private static string EncoderName(EncodeMode mode)
        {
            return mode == EncodeMode.NvdecNvenc ? "NVIDIA NVENC GPU + NVDEC" :
                mode == EncodeMode.Nvenc ? "NVIDIA NVENC GPU (CPU decoding)" : "CPU x264";
        }

        private static string[] NvencVideoOptions(bool hardwareFrames = false)
        {
            // Keep the same high-quality CQ18/P6 profile and original resolution.
            List<string> args = new List<string> { "-c:v", "h264_nvenc", "-preset", "p6", "-tune", "hq",
                "-rc", "vbr", "-cq", "18", "-b:v", "0", "-profile:v", "high" };
            // CUDA hardware frames already carry an 8-bit NV12 surface. Forcing a
            // software pix_fmt here would require a download/copy or fail negotiation.
            if (!hardwareFrames) args.AddRange(new[] { "-pix_fmt", "yuv420p" });
            return args.ToArray();
        }

        private static void AppendInput(List<string> args, string source, EncodeMode mode)
        {
            if (mode == EncodeMode.NvdecNvenc)
                args.AddRange(new[] { "-hwaccel", "cuda", "-hwaccel_output_format", "cuda" });
            args.AddRange(new[] { "-i", source });
        }

        private static void AppendVideoEncoding(List<string> args, MediaInfo info, EncodeMode mode)
        {
            if (info.CopyVideo) { args.AddRange(new[] { "-c:v", "copy" }); return; }
            if (mode == EncodeMode.NvdecNvenc)
            {
                if (!info.CanUseNvdec) throw new ArgumentException("Source requires software video filters.");
                // Keep decoded frames on the GPU, with no scaling or CPU transfer.
                // The CUDA filter also ensures software decoder fallback is not mistaken
                // for a working zero-copy path. Any failure retries safely from source.
                args.AddRange(NvencVideoOptions(true));
                args.AddRange(new[] { "-vf", "scale_cuda=format=nv12" });
                return;
            }
            if (mode == EncodeMode.Nvenc) args.AddRange(NvencVideoOptions());
            else args.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p" });
            string pad = "pad=ceil(iw/2)*2:ceil(ih/2)*2";
            if (info.HDR)
            {
                string toneMap = "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p,";
                args.AddRange(new[] { "-vf", toneMap + pad, "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709" });
            }
            else args.AddRange(new[] { "-vf", pad });
        }

        public static string NvencProbeArguments()
        {
            // Listing FFmpeg encoders is insufficient: a real encode verifies the driver and device.
            // Use ordinary Full HD dimensions: small synthetic frames can be rejected by NVENC
            // even when the driver/device can encode normal videos, yielding a false negative.
            List<string> args = new List<string> {
                "-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i",
                "color=c=black:s=1920x1080:r=30", "-frames:v", "2", "-an"
            };
            args.AddRange(NvencVideoOptions());
            args.AddRange(new[] { "-f", "null", "-" });
            return String.Join(" ", args.ConvertAll(Quote).ToArray());
        }

        public static string MP4Arguments(string source, string target, MediaInfo info, bool useNvenc = false)
        {
            return MP4Arguments(source, target, info, useNvenc ? EncodeMode.Nvenc : EncodeMode.Cpu);
        }

        public static string MP4Arguments(string source, string target, MediaInfo info, EncodeMode mode)
        {
            if (!info.HasVideo) throw new InvalidDataException("The downloaded file contains no video stream.");
            if (info.CopyVideo) mode = EncodeMode.Cpu;
            List<string> args = new List<string> {
                "-hide_banner", "-nostdin", "-v", "warning", "-nostats", "-progress", "pipe:1", "-y"
            };
            AppendInput(args, source, mode);
            args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a:0?", "-map_metadata", "0", "-map_chapters", "-1" });
            AppendVideoEncoding(args, info, mode);
            if (info.CopyAudio) args.AddRange(new[] { "-c:a", "copy" });
            else args.AddRange(new[] { "-c:a", "aac", "-profile:a", "aac_low", "-b:a", "192k", "-ac", "2" });
            args.AddRange(new[] { "-movflags", "+faststart", "-f", "mp4", target });
            return String.Join(" ", args.ConvertAll(Quote).ToArray());
        }

        // Compare the exact same eight seconds of the already-downloaded original.
        // The null muxer discards encoded packets; no temporary clip or extra download.
        public static string EncodeBenchmarkArguments(string source, MediaInfo info, EncodeMode mode)
        {
            if (!info.HasVideo || info.CopyVideo || info.DurationSeconds < 60)
                throw new ArgumentException("A longer source requiring video encoding is needed.");
            List<string> args = new List<string> {
                "-hide_banner", "-nostdin", "-v", "warning", "-nostats", "-progress", "pipe:1",
                "-ss", Math.Min(info.DurationSeconds * 0.25, 120).ToString("0.###", CultureInfo.InvariantCulture)
            };
            AppendInput(args, source, mode);
            args.AddRange(new[] { "-map", "0:v:0", "-an", "-sn", "-dn", "-t", "8" });
            AppendVideoEncoding(args, info, mode);
            args.AddRange(new[] { "-f", "null", "-" });
            return String.Join(" ", args.ConvertAll(Quote).ToArray());
        }

        private sealed class UtilityResult
        {
            public int ExitCode;
            public string Output, Error;
        }

        private static Task<UtilityResult> RunUtilityAsync(string executable, string arguments, string directory,
            IProgress<string> reporter, CancellationToken token, Action<string> onOutput = null)
        {
            return Task.Run(delegate {
                token.ThrowIfCancellationRequested();
                StringBuilder stdout = new StringBuilder(), stderr = new StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = new ProcessStartInfo {
                        FileName = executable, Arguments = arguments, WorkingDirectory = directory,
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                    };
                    p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                        if (e.Data != null) { if (onOutput != null) onOutput(e.Data); else stdout.AppendLine(e.Data); }
                    };
                    p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                        if (e.Data == null) return;
                        if (stderr.Length > 30000) stderr.Remove(0, stderr.Length - 15000);
                        stderr.AppendLine(e.Data);
                        reporter.Report(e.Data);
                    };
                    p.Start();
                    using (token.Register(() => StopProcessTree(p)))
                    {
                        p.BeginOutputReadLine(); p.BeginErrorReadLine();
                        p.WaitForExit();
                    }
                    token.ThrowIfCancellationRequested();
                    return new UtilityResult { ExitCode = p.ExitCode, Output = stdout.ToString(), Error = stderr.ToString().Trim() };
                }
            });
        }

        private static async Task<bool> TestNvencAsync(string ffmpeg, string staging,
            IProgress<string> reporter, CancellationToken token)
        {
            reporter.Report(PostPrefix + "Checking NVIDIA NVENC hardware support (1080p test)…");
            using (CancellationTokenSource probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                probeTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    UtilityResult probe = await RunUtilityAsync(ffmpeg, NvencProbeArguments(), staging, reporter, probeTimeout.Token);
                    token.ThrowIfCancellationRequested();
                    if (probe.ExitCode == 0)
                    {
                        reporter.Report("NVENC hardware test passed.");
                        return true;
                    }
                    reporter.Report("NVENC hardware test unavailable (exit " + probe.ExitCode + "); using CPU encoding.");
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    reporter.Report("NVENC hardware test timed out; using CPU encoding.");
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    reporter.Report("NVENC hardware test could not start; using CPU encoding: " + ex.Message);
                }
            }
            return false;
        }

        private static async Task<double?> MeasureEncodeAsync(string ffmpeg, string source, string staging,
            MediaInfo info, EncodeMode mode, IProgress<string> reporter, CancellationToken token)
        {
            reporter.Report(PostPrefix + "Benchmarking " + EncoderName(mode) + " (8-second sample)…");
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(12));
                Stopwatch timer = Stopwatch.StartNew();
                try
                {
                    UtilityResult result = await RunUtilityAsync(ffmpeg, EncodeBenchmarkArguments(source, info, mode),
                        staging, reporter, limit.Token);
                    timer.Stop();
                    token.ThrowIfCancellationRequested();
                    // A zero exit status with an empty or truncated sample is not a successful benchmark.
                    long mediaMicros = 0;
                    foreach (string line in result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        long value;
                        if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                            Int64.TryParse(line.Substring("out_time_us=".Length), out value))
                            mediaMicros = Math.Max(mediaMicros, value);
                    }
                    if (result.ExitCode == 0 && mediaMicros >= 5000000)
                    {
                        double seconds = timer.Elapsed.TotalSeconds;
                        reporter.Report("Benchmark " + EncoderName(mode) + ": " + seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s.");
                        return seconds;
                    }
                    reporter.Report("Benchmark " + EncoderName(mode) + " unavailable or incomplete (exit " + result.ExitCode + ").");
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    reporter.Report("Benchmark " + EncoderName(mode) + " timed out.");
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    reporter.Report("Benchmark could not start: " + ex.Message);
                }
            }
            return null;
        }

        private static async Task<EncodeMode> SelectEncoderAsync(string ffmpeg, string source, string staging,
            MediaInfo info, IProgress<string> reporter, CancellationToken token)
        {
            if (info.CopyVideo || !await TestNvencAsync(ffmpeg, staging, reporter, token)) return EncodeMode.Cpu;
            EncodeMode gpu = info.CanUseNvdec ? EncodeMode.NvdecNvenc : EncodeMode.Nvenc;
            // The probe already verifies the encoder. Avoid spending more time on a
            // benchmark than on a short video. The real encode still has safe fallback.
            if (info.DurationSeconds < 60) return gpu;

            double? gpuSeconds = await MeasureEncodeAsync(ffmpeg, source, staging, info, gpu, reporter, token);
            if (!gpuSeconds.HasValue && gpu == EncodeMode.NvdecNvenc)
            {
                reporter.Report("Hardware decoding unavailable for this source; testing NVENC with CPU decoding.");
                gpu = EncodeMode.Nvenc;
                gpuSeconds = await MeasureEncodeAsync(ffmpeg, source, staging, info, gpu, reporter, token);
            }
            if (!gpuSeconds.HasValue)
            {
                reporter.Report("No usable GPU benchmark; selected CPU x264.");
                return EncodeMode.Cpu;
            }
            double? cpuSeconds = await MeasureEncodeAsync(ffmpeg, source, staging, info, EncodeMode.Cpu, reporter, token);
            // Prefer the path actually measured faster. Small differences are noise;
            // prefer CPU when within 10% to avoid an uncertain GPU speed advantage.
            EncodeMode selected = !cpuSeconds.HasValue || gpuSeconds.Value < cpuSeconds.Value * 0.9 ? gpu : EncodeMode.Cpu;
            reporter.Report("Automatic encoder selected: " + EncoderName(selected) + ".");
            return selected;
        }

        // An unsuccessful encode (including incompatible output) is never published. A failed
        // NVENC attempt may safely retry from the already downloaded, unmodified source.
        private static async Task<string> ConvertAndVerifyAsync(string ffmpeg, string ffprobe,
            string source, string converted, string staging, MediaInfo info, EncodeMode mode,
            IProgress<string> reporter, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(converted)) File.Delete(converted);
            string stage = info.CopyVideo ?
                (info.CopyAudio ? "Packaging compatible MP4 (lossless)…" : "Copying video and encoding compatible AAC audio…") :
                (mode == EncodeMode.NvdecNvenc ? "Encoding H.264 MP4 using NVIDIA NVDEC + NVENC (GPU)…" :
                    mode == EncodeMode.Nvenc ? "Encoding H.264 MP4 using NVIDIA NVENC (GPU, CPU decoding)…" :
                    "Encoding H.264 MP4 using CPU (x264)…");
            reporter.Report(PostPrefix + stage);
            Stopwatch timer = Stopwatch.StartNew();
            UtilityResult convert = await RunUtilityAsync(ffmpeg,
                MP4Arguments(source, converted, info, mode), staging, reporter, token, line => {
                    if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && info.DurationSeconds > 0)
                    {
                        long micros;
                        if (Int64.TryParse(line.Substring("out_time_us=".Length), out micros))
                        {
                            double percent = Math.Max(0, Math.Min(100, micros / (info.DurationSeconds * 1000000) * 100));
                            reporter.Report(ConvertPrefix + percent.ToString("0.0", CultureInfo.InvariantCulture));
                        }
                    }
                });
            if (convert.ExitCode != 0 || !File.Exists(converted) || new FileInfo(converted).Length == 0)
                return "MP4 conversion failed (FFmpeg exit " + convert.ExitCode + "). See Copy log.";
            string verifyArgs = String.Join(" ", Array.ConvertAll(new[] {
                "-v", "error", "-show_entries", "stream=codec_type,codec_name,pix_fmt,color_transfer,profile,channels,width,height,avg_frame_rate:format=duration",
                "-of", "compact=p=0:nk=0", converted
            }, Quote));
            UtilityResult verify = await RunUtilityAsync(ffprobe, verifyArgs, staging, reporter, token);
            MediaInfo checkedMedia = ParseProbe(verify.Output);
            if (verify.ExitCode != 0 || !checkedMedia.HasVideo || !checkedMedia.CopyVideo ||
                (info.HasAudio && !checkedMedia.HasAudio) || !checkedMedia.CopyAudio)
                return "The MP4 failed codec verification. No final file was published.";
            timer.Stop();
            reporter.Report("MP4 codec verification passed (" + (info.CopyVideo ? "video stream copied" : EncoderName(mode)) + ").");
            reporter.Report("MP4 processing time: " + timer.Elapsed.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) +
                " s; output " + checkedMedia.Width + "x" + checkedMedia.Height + " " +
                (new FileInfo(converted).Length / 1048576.0).ToString("0.00", CultureInfo.InvariantCulture) + " MiB.");
            return null;
        }

        public static async Task<DownloadResult> DownloadCompatibleAsync(string executable, string url, string folder,
            IProgress<string> reporter, CancellationToken token, Dictionary<string, string> completedThreads = null)
        {
            string normalized;
            if (!VideoLinks.TryNormalize(url, out normalized)) throw new ArgumentException("Invalid video URL.");
            // Keep incomplete source files and conversions out of the visible final destination.
            // A per-URL hash avoids collisions and lets yt-dlp resume a previously interrupted transfer.
            string key;
            using (SHA256 sha = SHA256.Create())
                key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(normalized))).Replace("-", "").ToLowerInvariant();
            string holding = Path.Combine(folder, ".arkadia-partials");
            string staging = Path.Combine(holding, key.Substring(0, 24));
            Directory.CreateDirectory(staging);
            try { File.SetAttributes(holding, File.GetAttributes(holding) | FileAttributes.Hidden); } catch { }
            DownloadResult source = VideoLinks.Platform(normalized) == "Threads"
                ? await ThreadsResolver.DownloadAsync(normalized, staging, reporter, token, completedThreads)
                : await DownloadAsync(executable, normalized, staging, reporter, token);
            if (source.AlreadySaved)
            {
                try { if (Directory.GetFileSystemEntries(staging).Length == 0) Directory.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                return source;
            }
            if (!source.Success) return source;
            token.ThrowIfCancellationRequested();

            string finalName = Path.GetFileNameWithoutExtension(source.FilePath) + ".mp4";
            string finalPath = Path.Combine(folder, finalName);
            string converted = Path.Combine(staging, "arkadia-mp4-output.tmp");
            string tools = Path.GetDirectoryName(executable);
            reporter.Report(PostPrefix + "Checking video and audio codecs…");
            string probeArguments = String.Join(" ", Array.ConvertAll(new[] {
                "-v", "error", "-show_entries", "stream=codec_type,codec_name,pix_fmt,color_transfer,profile,channels,width,height,avg_frame_rate:format=duration",
                "-of", "compact=p=0:nk=0", source.FilePath
            }, Quote));
            UtilityResult probe = await RunUtilityAsync(Path.Combine(tools, "ffprobe.exe"), probeArguments, staging, reporter, token);
            if (probe.ExitCode != 0) return new DownloadResult { Error = "FFprobe could not read the source video. See Copy log." };
            MediaInfo info = ParseProbe(probe.Output);
            if (!info.HasVideo) return new DownloadResult { Error = "The downloaded file has no video stream." };
            string ffmpeg = Path.Combine(tools, "ffmpeg.exe");
            string ffprobe = Path.Combine(tools, "ffprobe.exe");
            reporter.Report("Source video: " + info.Width + "x" + info.Height + " " + info.VideoCodec + " " +
                info.PixelFormat + ", frame rate " + info.FrameRate + ", " + (info.HDR ? "HDR" : "SDR") +
                ", " + info.DurationSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s.");
            EncodeMode mode = await SelectEncoderAsync(ffmpeg, source.FilePath, staging, info, reporter, token);

            // Never overwrite an existing output; pick a numbered filename instead.
            // Conversion happens in staging, then the verified MP4 is moved into the destination.
            try
            {
                string error = await ConvertAndVerifyAsync(ffmpeg, ffprobe, source.FilePath, converted, staging,
                    info, mode, reporter, token);
                if (error != null && mode == EncodeMode.NvdecNvenc && info.DurationSeconds < 60)
                {
                    token.ThrowIfCancellationRequested();
                    reporter.Report("NVIDIA hardware decoding attempt unsuccessful: " + error);
                    reporter.Report(PostPrefix + "NVIDIA NVENC failed — retrying with software decoding…");
                    mode = EncodeMode.Nvenc;
                    error = await ConvertAndVerifyAsync(ffmpeg, ffprobe, source.FilePath, converted, staging,
                        info, mode, reporter, token);
                }
                if (error != null && mode != EncodeMode.Cpu)
                {
                    token.ThrowIfCancellationRequested();
                    reporter.Report("NVIDIA NVENC attempt unsuccessful: " + error);
                    reporter.Report(PostPrefix + "NVIDIA NVENC failed — retrying with CPU encoding…");
                    error = await ConvertAndVerifyAsync(ffmpeg, ffprobe, source.FilePath, converted, staging,
                        info, EncodeMode.Cpu, reporter, token);
                }
                if (error != null) return new DownloadResult { Error = error };
                token.ThrowIfCancellationRequested();
                int suffix = 2;
                while (File.Exists(finalPath))
                    finalPath = Path.Combine(folder, Path.GetFileNameWithoutExtension(finalName) + " (" + suffix++ + ").mp4");
                File.Move(converted, finalPath);
                try { Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                if (completedThreads != null && source.ThreadsPostId != null)
                    completedThreads[source.ThreadsPostId] = finalPath;
                return new DownloadResult { Success = true, FilePath = finalPath };
            }
            finally
            {
                // A cancelled or failed conversion never leaves a partial MP4 in the destination.
                try { if (File.Exists(converted)) File.Delete(converted); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
