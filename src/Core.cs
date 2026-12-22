using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Arkadia.Downloader
{
    internal static class VideoLinks
    {
        private static readonly Regex VideoPath = new Regex(@"^/@[A-Za-z0-9._]+/video/[0-9]+/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ShortPath = new Regex(@"^/[A-Za-z0-9_-]+/?$", RegexOptions.CultureInvariant);
        private static readonly Regex SharePath = new Regex(@"^/t/[A-Za-z0-9_-]+/?$", RegexOptions.CultureInvariant);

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
                host = "www.tiktok.com";
            }
            else if (host == "vm.tiktok.com" || host == "vt.tiktok.com")
            {
                if (!ShortPath.IsMatch(path)) return false;
            }
            else return false;
            url = "https://" + host + path;
            if (!VideoPath.IsMatch(path)) url += "/";
            return true;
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
                else if (seen.Add(url)) urls.Add(url);
            }
            return urls;
        }
    }

    internal sealed class DownloadResult
    {
        public bool Success;
        public string FilePath;
        public string Error;
    }

    internal static class Engine
    {
        public const string ProgressPrefix = "ARK_PROGRESS:";
        public const string FilePrefix = "ARK_FILE:";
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

        public static string Arguments(string url, string folder)
        {
            string normalized;
            if (!VideoLinks.TryNormalize(url, out normalized)) throw new ArgumentException("Invalid TikTok video URL.");
            string[] args = {
                "--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--no-playlist", "--playlist-items", "1", "--no-mtime", "--no-overwrites",
                "--windows-filenames", "--trim-filenames", "150", "--socket-timeout", "25",
                "--retries", "3", "--extractor-retries", "2", "--color", "no_color", "--encoding", "utf-8",
                "--format", "b[ext=mp4]/b", "--paths", "home:" + Path.GetFullPath(folder),
                "--output", "%(uploader_id|tiktok)s - %(title).80s [%(id)s].%(ext)s",
                "--newline", "--progress", "--no-simulate",
                "--progress-template", "download:" + ProgressPrefix + "%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
                "--print", "after_move:" + FilePrefix + "%(filepath)s", "--", normalized
            };
            return String.Join(" ", Array.ConvertAll(args, Quote));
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
                    web.Headers[HttpRequestHeader.UserAgent] = "Arkadia-Downloader/0.1.0";
                    status.Report("Getting official yt-dlp checksums…");
                    string checksums = await web.DownloadStringTaskAsync(new Uri(ReleaseBase + "SHA2-256SUMS"));
                    string expected = ExpectedHash(checksums);
                    web.Headers[HttpRequestHeader.UserAgent] = "Arkadia-Downloader/0.1.0";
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
                        FileName = executable, Arguments = Arguments(url, folder),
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
                        try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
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
    }
}
