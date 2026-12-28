using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Arkadia.Downloader;

internal class CoreTests
{
    private sealed class Sink : IProgress<string>
    {
        public readonly List<string> Lines = new List<string>();
        public void Report(string line) { lock (Lines) Lines.Add(line); }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static int Main(string[] args)
    {
        try
        {
            Run(args[0]).GetAwaiter().GetResult();
            Console.WriteLine("All core tests passed.");
            if (Array.IndexOf(args, "--deno-install") >= 0) TestDenoInstall().GetAwaiter().GetResult();
            if (Array.IndexOf(args, "--ffmpeg-install") >= 0) TestFFmpegInstall().GetAwaiter().GetResult();
            if (Array.IndexOf(args, "--app-update-live") >= 0) TestPublicAppUpdate().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private sealed class ConsoleStatus : IProgress<string>
    {
        public void Report(string message)
        {
            if (!message.StartsWith("Downloading Deno", StringComparison.Ordinal))
                Console.WriteLine(message);
        }
    }

    private static async Task TestDenoInstall()
    {
        string folder = Path.Combine(Path.GetTempPath(), "Arkadia real Deno test " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4)))
                await Engine.EnsureDenoAsync(folder, new ConsoleStatus(), timeout.Token);
            Assert(Engine.HasDeno(folder), "Verified Deno executable installed");
            string deno = Path.Combine(folder, "deno.exe");
            using (Process process = Process.Start(new ProcessStartInfo {
                FileName = deno, Arguments = "--version", UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            }))
            {
                Assert(process != null, "Deno process launched");
                if (!process.WaitForExit(15000))
                {
                    process.Kill();
                    throw new Exception("Deno --version timed out.");
                }
                string version = process.StandardOutput.ReadToEnd();
                Assert(process.ExitCode == 0 && version.StartsWith("deno ", StringComparison.OrdinalIgnoreCase),
                    "Installed Deno executes successfully: " + process.StandardError.ReadToEnd());
                Console.WriteLine("Official Deno archive verified and installed: " + version.Split('\n')[0].Trim());
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    private sealed class FFmpegStatus : IProgress<string>
    {
        public readonly List<string> Lines = new List<string>();
        public void Report(string message)
        {
            lock (Lines) Lines.Add(message);
            if (!message.StartsWith("Downloading ", StringComparison.Ordinal)) Console.WriteLine(message);
        }
    }

    private static string RunInstalledTool(string path, string arguments)
    {
        using (Process process = Process.Start(new ProcessStartInfo {
            FileName = path, Arguments = arguments, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        }))
        {
            Assert(process != null, "FFmpeg helper launched");
            Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000)) { process.Kill(); throw new Exception("FFmpeg helper test timed out."); }
            string output = outputTask.GetAwaiter().GetResult();
            string error = errorTask.GetAwaiter().GetResult();
            Assert(process.ExitCode == 0, "FFmpeg helper response: " + error);
            return output;
        }
    }

    private static string InstalledVersion(string path)
    {
        string output = RunInstalledTool(path, "-version");
        Assert(!String.IsNullOrWhiteSpace(output), "FFmpeg helper version response");
        return output.Split('\n')[0].Trim();
    }

    private static void TestRealBenchmark(string folder)
    {
        string ffmpeg = Path.Combine(folder, "ffmpeg.exe");
        string ffprobe = Path.Combine(folder, "ffprobe.exe");
        string source = Path.Combine(folder, "synthetic sample.mkv");
        string target = Path.Combine(folder, "compatible sample.mp4");
        RunInstalledTool(ffmpeg, "-hide_banner -v error -y -f lavfi -i testsrc2=size=160x96:rate=10 -t 64 -c:v mpeg4 -q:v 5 " + Engine.Quote(source));
        string probe = "-v error -show_entries stream=codec_type,codec_name,pix_fmt,color_transfer,profile,channels,width,height,avg_frame_rate:format=duration -of compact=p=0:nk=0 ";
        Engine.MediaInfo info = Engine.ParseProbe(RunInstalledTool(ffprobe, probe + Engine.Quote(source)));
        Assert(info.Width == 160 && info.Height == 96 && info.DurationSeconds >= 60 && !info.CopyVideo, "Actual FFprobe source properties");
        string sample = RunInstalledTool(ffmpeg, Engine.EncodeBenchmarkArguments(source, info, Engine.EncodeMode.Cpu));
        long mediaMicros = 0;
        foreach (string line in sample.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            long value;
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                Int64.TryParse(line.Substring("out_time_us=".Length), out value))
                mediaMicros = Math.Max(value, mediaMicros);
        }
        Assert(mediaMicros >= 5000000 && mediaMicros <= 9000000, "Real FFmpeg benchmark encodes bounded eight-second source sample");
        RunInstalledTool(ffmpeg, Engine.MP4Arguments(source, target, info));
        Engine.MediaInfo result = Engine.ParseProbe(RunInstalledTool(ffprobe, probe + Engine.Quote(target)));
        Assert(result.CopyVideo && result.CopyAudio && result.Width == 160 && result.Height == 96,
            "Real CPU conversion produces original-resolution compatible H.264 MP4");
        string encoders = RunInstalledTool(ffmpeg, "-hide_banner -encoders");
        string filters = RunInstalledTool(ffmpeg, "-hide_banner -filters");
        Console.WriteLine("Real FFmpeg CPU benchmark and MP4 conversion test passed.");
        Console.WriteLine("FFmpeg compiled capabilities: NVENC " + encoders.Contains("h264_nvenc") +
            ", CUDA scale filter " + filters.Contains("scale_cuda") + " (GPU driver not tested on CI).");
    }

    private static async Task TestFFmpegInstall()
    {
        string folder = Path.Combine(Path.GetTempPath(), "Arkadia real FFmpeg mirror test " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            FFmpegStatus status = new FFmpegStatus();
            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4)))
                await Engine.EnsureFFmpegAsync(folder, status, timeout.Token);
            Assert(Engine.HasFFmpeg(folder), "Verified FFmpeg and FFprobe installed");
            Assert(status.Lines.Exists(v => v.Contains("GitHub archive SHA-256 verified and installed.")),
                "Official GitHub mirror actually used, not the slower fallback");
            string ffmpeg = InstalledVersion(Path.Combine(folder, "ffmpeg.exe"));
            string ffprobe = InstalledVersion(Path.Combine(folder, "ffprobe.exe"));
            Assert(ffmpeg.StartsWith("ffmpeg version") && ffprobe.StartsWith("ffprobe version"), "Both verified tools run");
            Console.WriteLine("Official FFmpeg GitHub archive verified and installed: " + ffmpeg);
            Console.WriteLine("Official FFprobe verified: " + ffprobe);
            FFmpegStatus again = new FFmpegStatus();
            await Engine.EnsureFFmpegAsync(folder, again, CancellationToken.None);
            Assert(again.Lines.Count == 0, "Existing portable FFmpeg reused without downloading");
            Console.WriteLine("Existing FFmpeg reuse test passed.");
            TestRealBenchmark(folder);
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void TestMirrorMetadata()
    {
        string digest = new string('a', 64);
        string asset = "{\"name\":\"ffmpeg-9.1-essentials_build.zip\",\"browser_download_url\":\"https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip\",\"digest\":\"sha256:" + digest + "\"}";
        string valid = "{\"tag_name\":\"9.1\",\"draft\":false,\"prerelease\":false,\"assets\":[" + asset + "]}";
        Engine.MirrorAsset result = Engine.ParseFFmpegMirrorRelease(valid);
        Assert(result.Version == "9.1" && result.DownloadUrl.EndsWith("/9.1/ffmpeg-9.1-essentials_build.zip") &&
            result.Sha256 == digest, "Valid stable FFmpeg mirror metadata");
        Engine.MirrorAsset future = Engine.ParseFFmpegMirrorRelease(valid.Replace("9.1", "10.2.3"));
        Assert(future.Version == "10.2.3" && future.DownloadUrl.Contains("ffmpeg-10.2.3-essentials_build.zip"),
            "FFmpeg mirror release selection is version-aware");
        foreach (string bad in new[] { "not JSON", "{}", valid.Replace("sha256:" + digest, "sha256:bad"),
            valid.Replace("sha256:" + digest, "sha512:" + digest),
            valid.Replace("github.com/GyanD/codexffmpeg", "evil.test/codexffmpeg"),
            valid.Replace("\"draft\":false", "\"draft\":true"),
            valid.Replace("\"prerelease\":false", "\"prerelease\":true"),
            valid.Replace("essentials_build.zip", "full_build.7z"),
            valid.Replace("\"digest\":\"sha256:" + digest + "\"", "\"digest\":null"),
            valid.Replace(asset, asset + "," + asset) })
        {
            bool rejected = false;
            try { Engine.ParseFFmpegMirrorRelease(bad); } catch (InvalidDataException) { rejected = true; }
            Assert(rejected, "Unsafe or invalid FFmpeg mirror metadata rejected: " + bad);
        }
    }

    private static void TestThreads()
    {
        const string canonical = "https://www.threads.com/@example/post/AbC123";
        const string share = "https://www.threads.com/share/Tok_123";
        const string best = "https://video.example.fbcdn.net/best.mp4?signature=example";
        string url;
        Assert(VideoLinks.TryNormalize("https://www.threads.com/@Example/post/AbC123?xmt=example&slof=1", out url) &&
            url == canonical && VideoLinks.Platform(url) == "Threads", "Threads post link");
        Assert(VideoLinks.TryNormalize("https://threads.net/t/AbC123/?igsh=example", out url) &&
            url == "https://www.threads.com/t/AbC123" && VideoLinks.ThreadsPostId(url) == "AbC123", "Legacy Threads link");
        Assert(VideoLinks.TryNormalize(share + "?xmt=example", out url) && url == share &&
            VideoLinks.ThreadsPostId(url) == null, "Opaque Threads share link");
        foreach (string bad in new[] { "http://threads.com/@example/post/AbC123", "https://threads.com.evil.test/@example/post/AbC123",
            "https://user@threads.com/@example/post/AbC123", "https://threads.com:444/@example/post/AbC123",
            "https://www.threads.com/@example", "https://www.threads.com/share/", "https://www.threads.com/search?q=test",
            "https://www.threads.com/@example/post/AbC123/extra" })
            Assert(!VideoLinks.TryNormalize(bad, out url), "Reject invalid Threads link: " + bad);
        List<int> invalid;
        Assert(VideoLinks.Parse(canonical + "\nhttps://threads.net/t/AbC123\n" + share, out invalid).Count == 2 &&
            invalid.Count == 0, "Known Threads IDs collapse; opaque share token remains");

        string meta = "<meta property=\"og:url\" content=\"" + canonical + "\">";
        Assert(ThreadsResolver.CanonicalUrl(share, canonical + "?xmt=example", meta) == canonical, "Share HTTP redirect");
        Assert(ThreadsResolver.CanonicalUrl(share, share, meta) == canonical, "Share canonical metadata");
        bool rejected = false;
        try { ThreadsResolver.CanonicalUrl(canonical, "https://www.threads.com/t/Other123", meta); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "Reject wrong post redirect");
        rejected = false;
        try { ThreadsResolver.CanonicalUrl(share, share, "<html></html>"); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "Reject unresolved share");
        foreach (string bad in new[] { "https://fbcdn.net.evil.test/a.mp4", "https://evilfbcdn.net/a.mp4", "http://video.fbcdn.net/a.mp4",
            "https://user@video.fbcdn.net/a.mp4", "https://video.fbcdn.net:1234/a.mp4", "https://127.0.0.1/a.mp4", "file:///C:/a.mp4" })
            Assert(!ThreadsResolver.IsMediaUrl(bad), "Reject invalid CDN: " + bad);
        Assert(ThreadsResolver.IsMediaUrl(best) && ThreadsResolver.IsMediaUrl("https://scontent.cdninstagram.com/a.mp4"), "Meta CDN hosts");
        string unrelated = "{\"code\":\"Other123\",\"video_versions\":[{\"width\":4000,\"height\":4000,\"url\":\"https://video.fbcdn.net/other.mp4\"}]}";
        string post = "{\"code\":\"AbC123\",\"user\":{\"username\":\"example\"},\"caption\":{\"text\":\"My / test: video?\"},\"video_versions\":[" +
            "{\"width\":720,\"height\":1280,\"url\":\"https://video.fbcdn.net/low.mp4\"}," +
            "{\"width\":1080,\"height\":1920,\"bitrate\":1000,\"url\":\"https://video.fbcdn.net/mid.mp4\"}," +
            "{\"width\":1080,\"height\":1920,\"bitrate\":2000,\"url\":\"" + best + "\"}," +
            "{\"width\":8000,\"height\":8000,\"url\":\"https://evil.test/unsafe.mp4\"}]}";
        string html = meta + "<script type=\"application/json\" data-sjs>{\"items\":[" + unrelated + "," + post + "]}</script>";
        ThreadsResolver.Video result = ThreadsResolver.ParsePost(canonical, html);
        Assert(result != null && result.Url == best && result.Width == 1080 && result.Height == 1920 &&
            result.PostId == "AbC123", "Exact post and highest resolution/bitrate");
        Assert(ThreadsResolver.FileName(result) == "Threads - @example - My test video [AbC123].mp4", "Safe Threads filename");
        Assert(ThreadsResolver.ParsePost(canonical, "<script type=\"application/json\">" + unrelated + "</script>") == null, "Never download another post");
        string carousel = "<script type=\"application/json\">{\"code\":\"AbC123\",\"carousel_media\":[{}, " +
            "{\"video_versions\":[{\"url\":\"" + best + "\"}]},{\"video_versions\":[{\"width\":4000,\"height\":4000,\"url\":\"https://video.fbcdn.net/other.mp4\"}]}]}</script>";
        Assert(ThreadsResolver.ParsePost(canonical, carousel).Url == best, "First video attachment, not largest different attachment");
        // Real-world public inline videos can have a different media code and
        // all three top-level media fields null. Preserve the requested post ID.
        string inline = "{\"code\":\"Linked456\",\"video_versions\":[" +
            "{\"width\":540,\"height\":960,\"url\":\"https://video.fbcdn.net/inline-low.mp4\"}," +
            "{\"width\":1080,\"height\":1920,\"bitrate\":1000,\"url\":\"https://video.fbcdn.net/inline-mid.mp4\"}," +
            "{\"width\":1080,\"height\":1920,\"bitrate\":2000,\"url\":\"" + best + "\"}]," +
            "\"video_dash_manifest\":\"<MPD/>\",\"carousel_media\":null}";
        string inlinePost = "{\"code\":\"AbC123\",\"video_versions\":null,\"video_dash_manifest\":null,\"carousel_media\":null," +
            "\"user\":{\"username\":\"example\"},\"text_post_app_info\":{\"linked_inline_media\":" + inline + "}}";
        string prefix = "<script type=\"application/json\">", suffix = "</script>";
        result = ThreadsResolver.ParsePost(canonical, prefix + "{\"items\":[" + unrelated + "," + inlinePost + "]}" + suffix);
        Assert(result != null && result.LinkedInline && result.Url == best && result.Width == 1080 &&
            result.Height == 1920 && result.PostId == "AbC123" && result.Username == "example",
            "Explicit linked inline media, highest resolution/bitrate, original post identity");
        string directAndInline = post.Substring(0, post.Length - 1) +
            ",\"text_post_app_info\":{\"linked_inline_media\":" + inline.Replace(best, "https://video.fbcdn.net/inline-only.mp4") + "}}";
        result = ThreadsResolver.ParsePost(canonical, prefix + directAndInline + suffix);
        Assert(result != null && !result.LinkedInline && result.Url == best, "Own video preferred over linked inline");
        string unrelatedQuote = inlinePost.Replace("linked_inline_media", "quoted_post");
        Assert(ThreadsResolver.ParsePost(canonical, prefix + unrelatedQuote + suffix) == null, "Do not recursively grab quoted videos");
        string unrelatedInline = inlinePost.Replace("\"AbC123\"", "\"DifferentPost\"");
        Assert(ThreadsResolver.ParsePost(canonical, prefix + unrelatedInline + suffix) == null, "Never use another post's inline video");
        string unsafeInline = inlinePost.Replace("https://video.fbcdn.net/", "https://evil.test/").Replace(best, "https://evil.test/unsafe.mp4");
        Assert(ThreadsResolver.ParsePost(canonical, prefix + unsafeInline + suffix) == null, "Reject inline non-Meta CDN URLs");
        string unavailableInline = inlinePost.Replace("\"code\":\"Linked456\"", "\"code\":\"Linked456\",\"text_post_app_info\":{\"is_post_unavailable\":true}");
        Assert(ThreadsResolver.ParsePost(canonical, prefix + unavailableInline + suffix) == null, "Reject explicitly unavailable inline attachment");
        Console.WriteLine("Threads linked inline media fixtures passed (quality, post identity, CDN allowlist and unrelated-video rejection).");
        // The public post DhbZjxCCAcu exposed three variants through
        // text_post_app_info.share_info.quoted_attachment_post, not video_versions.
        string quote = inline.Replace("\"Linked456\"", "\"Quoted789\"");
        string quotePost = "{\"code\":\"AbC123\",\"media_type\":19,\"video_versions\":null,\"carousel_media\":null," +
            "\"user\":{\"username\":\"example\"},\"text_post_app_info\":{\"share_info\":{\"quoted_attachment_post\":" + quote + "}}}";
        result = ThreadsResolver.ParsePost(canonical, prefix + "{\"items\":[" + unrelated + "," + quotePost + "]}" + suffix);
        Assert(result != null && result.QuotedAttachment && !result.LinkedInline && result.Url == best &&
            result.Width == 1080 && result.Height == 1920 && result.PostId == "AbC123" && result.Username == "example",
            "Explicit quoted video, best variant and original post identity");
        string ownAndQuote = post.Substring(0, post.Length - 1) +
            ",\"text_post_app_info\":{\"share_info\":{\"quoted_attachment_post\":" +
            quote.Replace(best, "https://video.fbcdn.net/quote-only.mp4") + "}}}";
        result = ThreadsResolver.ParsePost(canonical, prefix + ownAndQuote + suffix);
        Assert(result != null && !result.QuotedAttachment && result.Url == best, "Own video preferred over quote");
        string inlineAndQuote = inlinePost.Substring(0, inlinePost.Length - 2) +
            ",\"share_info\":{\"quoted_attachment_post\":" + quote + "}}}";
        result = ThreadsResolver.ParsePost(canonical, prefix + inlineAndQuote + suffix);
        Assert(result != null && result.LinkedInline && !result.QuotedAttachment, "Inline video preferred over quote");
        Assert(ThreadsResolver.ParsePost(canonical, prefix + quotePost.Replace("quoted_attachment_post", "recommended_post") + suffix) == null,
            "Reject unrelated nested attachment");
        Assert(ThreadsResolver.ParsePost(canonical, prefix + quotePost.Replace("\"AbC123\"", "\"OtherPost\"") + suffix) == null,
            "Reject quoted video in a different post");
        string unsafeQuote = quotePost.Replace("https://video.fbcdn.net/", "https://evil.test/").Replace(best, "https://evil.test/unsafe.mp4");
        Assert(ThreadsResolver.ParsePost(canonical, prefix + unsafeQuote + suffix) == null, "Reject quoted non-Meta CDN URLs");
        string unavailableQuote = quotePost.Replace("\"code\":\"Quoted789\"", "\"code\":\"Quoted789\",\"text_post_app_info\":{\"is_post_unavailable\":true}");
        Assert(ThreadsResolver.ParsePost(canonical, prefix + unavailableQuote + suffix) == null, "Reject unavailable quoted attachment");
        Console.WriteLine("Threads quoted attachment fixtures passed (quality, precedence, exact identity and CDN safety).");
        string og = "<meta property=\"og:video:secure_url\" content=\"" + best + "\"><meta property=\"og:video:type\" content=\"video/mp4\">";
        Assert(ThreadsResolver.ParsePost(canonical, meta + og).Url == best, "Exact Open Graph direct video");
        Assert(ThreadsResolver.ParsePost(canonical, og) == null, "Reject unbound Open Graph video");
        var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
        string embed = serializer.Serialize(new { provider_name = "Threads", html = "<blockquote data-text-post-permalink=\"" + canonical + "\"></blockquote>" });
        Assert(ThreadsResolver.IsPublicEmbed(canonical, embed), "Exact public oEmbed");
        Assert(!ThreadsResolver.IsPublicEmbed(canonical, embed.Replace("AbC123", "Other123")), "Reject unrelated public embed");
        Assert(!ThreadsResolver.IsPublicEmbed(canonical, "{\"error\":{\"message\":\"Unavailable\"}}"), "Reject unavailable oEmbed");
        Console.WriteLine("Threads link, public metadata, quality, filename and CDN safety fixtures passed.");
    }

    private static async Task TestPublicAppUpdate()
    {
        // A fresh runner tests a simulated older installation against the real,
        // public latest release, without credentials or executing the installer.
        using (var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4)))
        {
            AppUpdates.Ready ready = await AppUpdates.CheckAndDownloadAsync(new Version(0, 4, 3, 0),
                new ConsoleStatus(), deadline.Token);
            Assert(ready != null && ready.Release.Version >= new Version(0, 4, 4, 0) &&
                AppUpdates.VerifyFile(ready.Release, ready.Path), "Live public installer download and SHA-256");
            Console.WriteLine("Live anonymous Arkadia update download passed: v" + ready.Release.Version.ToString(3) +
                ", " + ready.Release.Size + " bytes, SHA-256 " + ready.Release.Sha256);
        }
    }

    private static void TestAppUpdates()
    {
        var notificationVersion = new Version(0, 4, 3, 0);
        Assert(AppUpdates.ShouldNotify(notificationVersion, null, false, true), "Prompt on active startup when verified");
        Assert(!AppUpdates.ShouldNotify(notificationVersion, null, true, true), "Defer while downloading");
        Assert(!AppUpdates.ShouldNotify(notificationVersion, null, false, false), "Defer while inactive or minimized");
        Assert(!AppUpdates.ShouldNotify(notificationVersion, notificationVersion, false, true), "Later suppresses repeated automatic prompt this session");
        Assert(AppUpdates.ShouldNotify(notificationVersion, new Version(0, 4, 2, 0), false, true), "Distinct release may prompt");
        Assert(!AppUpdates.ShouldNotify(null, null, false, true), "Never prompt without verified update");
        Console.WriteLine("Update notification lifecycle fixtures passed.");

        const string tag = "v0.4.1";
        const string asset = AppUpdates.AssetName;
        const string url = "https://github.com/JT4G/Arkadia-Downloader/releases/download/v0.4.1/" + asset;
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "Synthetic installer verification fixture");
            string digest = Engine.Sha256(file);
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            string response = json.Serialize(new {
                tag_name = tag, draft = false, prerelease = false,
                assets = new[] { new { name = asset, browser_download_url = url, digest = "sha256:" + digest,
                    size = new FileInfo(file).Length, state = "uploaded" } }
            });
            AppUpdates.Release found = AppUpdates.ParseLatest(response, new Version(0, 4, 0, 0));
            Assert(found != null && found.Version == new Version(0, 4, 1, 0) &&
                found.Sha256 == digest && AppUpdates.VerifyFile(found, file), "Stable update and exact hash verification");
            Assert(AppUpdates.ParseLatest(response, new Version(0, 4, 1, 0)) == null, "No reinstall");
            Assert(AppUpdates.ParseLatest(response, new Version(0, 5, 0, 0)) == null, "No downgrade");
            foreach (string bad in new[] { response.Replace("\"draft\":false", "\"draft\":true"),
                response.Replace("\"prerelease\":false", "\"prerelease\":true"), response.Replace(tag, tag + "-beta"),
                response.Replace("sha256:" + digest, "invalid"), response.Replace("github.com/JT4G", "github.com/Other"),
                response.Replace("\"uploaded\"", "\"new\"") })
            {
                bool rejected = false;
                try { AppUpdates.ParseLatest(bad, new Version(0, 4, 0, 0)); }
                catch (InvalidDataException) { rejected = true; }
                Assert(rejected, "Reject unverified, unrelated or unstable release");
            }
            Assert(AppUpdates.IsReleaseAssetHost(new Uri(url)) &&
                AppUpdates.IsReleaseAssetHost(new Uri("https://release-assets.githubusercontent.com/fixture")), "Approved update hosts");
            foreach (string bad in new[] { "http://release-assets.githubusercontent.com/file",
                "https://release-assets.githubusercontent.com.evil.test/file",
                "https://github.com/Other/Arkadia-Downloader/releases/download/v0.4.1/" + asset,
                "https://github.com/JT4G/Arkadia-Downloader/releases/download/v0.4.1/evil.exe",
                "https://user@objects.githubusercontent.com/file" })
                Assert(!AppUpdates.IsReleaseAssetHost(new Uri(bad)), "Reject untrusted installer URL");
            File.AppendAllText(file, "changed");
            Assert(!AppUpdates.VerifyFile(found, file), "Reject changed installer");
            Console.WriteLine("App update version, stable release metadata, trusted hosts and SHA-256 verification fixtures passed.");
        }
        finally { File.Delete(file); }
    }

    private static async Task Run(string fake)
    {
        Environment.SetEnvironmentVariable("ARKADIA_TEST_NVENC_MODE", null);
        TestMirrorMetadata();
        TestThreads();
        TestAppUpdates();
        string url;
        Assert(VideoLinks.TryNormalize("https://www.tiktok.com/@test/video/100?foo=bar", out url) &&
            url == "https://www.tiktok.com/@test/video/100", "Full video normalization");
        Assert(VideoLinks.TryNormalize(" https://vm.tiktok.com/Zabc123/ ", out url) && url == "https://vm.tiktok.com/Zabc123/", "Short link");
        Assert(VideoLinks.TryNormalize("https://www.tiktok.com/t/Zabc123/", out url), "Share link");
        const string yt = "dQw4w9WgXcQ";
        foreach (string input in new[] { "https://www.youtube.com/watch?v=" + yt + "&list=PLexample", "https://youtu.be/" + yt + "?si=abc", "https://m.youtube.com/shorts/" + yt, "https://youtube.com/live/" + yt })
            Assert(VideoLinks.TryNormalize(input, out url) && url == "https://www.youtube.com/watch?v=" + yt && VideoLinks.Platform(url) == "YouTube", "YouTube video normalization: " + input);
        foreach (string input in new[] { "https://twitter.com/test/status/12345?s=20", "https://x.com/test/status/12345", "https://mobile.twitter.com/i/web/status/12345/video/1" })
            Assert(VideoLinks.TryNormalize(input, out url) && url == "https://x.com/i/web/status/12345" && VideoLinks.Platform(url) == "X / Twitter", "X status normalization: " + input);
        Assert(VideoLinks.TryNormalize("https://x.com/test/status/12345/video/2", out url) && url.EndsWith("/video/2"), "X explicit video index");
        foreach (string bad in new[] {"https://tiktok.com.evil.test/@test/video/100", "https://www.tiktok.com/@test", "https://www.tiktok.com/@test/photo/100", "https://user@www.tiktok.com/@test/video/100", "http://www.tiktok.com/@test/video/100", "https://www.tiktok.com:123/@test/video/100", "https://youtube.com/playlist?list=PL123", "https://youtube.com/@test", "https://youtu.be/tooshort", "https://youtube.com.evil.test/watch?v=dQw4w9WgXcQ", "https://x.com/test", "https://x.com/test/status/abc", "https://twitter.com.evil.test/test/status/123"})
            Assert(!VideoLinks.TryNormalize(bad, out url), "Reject invalid link: " + bad);
        List<int> invalid;
        List<string> links = VideoLinks.Parse("https://tiktok.com/@test/video/100\r\nhttps://www.tiktok.com/@test/video/100?foo=1\r\ninvalid\r\n", out invalid);
        Assert(links.Count == 1 && invalid.Count == 1 && invalid[0] == 3, "Duplicate and invalid line handling");
        double percent; string detail;
        Assert(Engine.TryProgress("ARK_PROGRESS: 45.6%|1.2MiB/s|00:01", out percent, out detail) && percent == 45.6 && detail.Contains("ETA"), "Progress parsing");
        Assert(!Engine.TryProgress("ARK_PROGRESS: NA|NA|NA", out percent, out detail), "Unknown progress");
        Assert(!Engine.TryProgress("ARK_PROGRESS: NaN%|NA|NA", out percent, out detail), "Invalid progress");
        string sha = new string('a', 64);
        Assert(Engine.ExpectedHash(sha + " *yt-dlp.exe\n") == sha, "SHA checksum parser");
        Assert(Engine.SingleChecksum(sha + "  deno.zip\n") == sha && Engine.SingleChecksum(sha + "\r\n") == sha, "Helper SHA checksum parser");
        // Reproduce the exact PowerShell Get-FileHash format used by Deno Windows releases.
        string denoChecksum = "Algorithm : SHA256\r\nHash      : " + sha.ToUpperInvariant() + "\r\nPath      : C:\\a\\deno\\target\\release\\deno-x86_64-pc-windows-msvc.zip\r\n";
        Assert(Engine.SingleChecksum(denoChecksum) == sha, "Deno labelled PowerShell checksum");
        string table = "Algorithm       Hash         Path\r\n---------       ----         ----\r\nSHA256          " + sha.ToUpperInvariant() + "   C:\\release\\deno.zip\r\n";
        Assert(Engine.SingleChecksum(table) == sha, "PowerShell table checksum");
        Assert(Engine.SingleChecksum("\uFEFF" + denoChecksum) == sha, "Checksum containing UTF-8 BOM marker");
        foreach (Encoding encoding in new[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            List<byte> bytes = new List<byte>(encoding.GetPreamble());
            bytes.AddRange(encoding.GetBytes(denoChecksum));
            Assert(Engine.SingleChecksum(Engine.DecodeChecksum(bytes.ToArray())) == sha, "Decode Windows checksum " + encoding.WebName);
        }
        foreach (string invalidChecksum in new[] { "not a checksum", sha.Substring(1),
            denoChecksum.Replace("SHA256", "SHA1"), denoChecksum.Replace(sha.ToUpperInvariant(), new string('g', 64)),
            denoChecksum + "Hash : " + new string('b', 64), table + "SHA256 " + sha + " other.zip",
            "<html>Server error</html>" })
        {
            bool malformed = false;
            try { Engine.SingleChecksum(invalidChecksum); } catch (InvalidDataException) { malformed = true; }
            Assert(malformed, "Reject malformed or ambiguous checksum: " + invalidChecksum);
        }
        Assert(Engine.Quote("C:\\hello world\\") == "\"C:\\hello world\\\\\"", "Windows trailing slash quoting");
        string folder = Path.Combine(Path.GetTempPath(), "Arkadia test " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string tools = Path.GetDirectoryName(fake);
            string ytArgs = Engine.Arguments("https://youtu.be/" + yt, folder, tools);
            Assert(ytArgs.Contains("bv*+ba/b") && ytArgs.Contains("--ffmpeg-location") && ytArgs.Contains("deno:") &&
                ytArgs.Contains("--merge-output-format") && ytArgs.Contains("https://www.youtube.com/watch?v=" + yt), "YouTube merge and runtime options");
            string xArgs = Engine.Arguments("https://twitter.com/test/status/123", folder, tools);
            Assert(xArgs.Contains("bv*+ba/b") && xArgs.Contains("--ffmpeg-location") && !xArgs.Contains("deno:") && xArgs.Contains("https://x.com/i/web/status/123"), "X direct video options");
            string zipPath = Path.Combine(folder, "fixture.zip");
            using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (string filename in new[] {"ffmpeg-test/bin/ffmpeg.exe", "ffmpeg-test/bin/ffprobe.exe", "../../outside.txt"})
                {
                    using (Stream stream = zip.CreateEntry(filename).Open()) stream.WriteByte(42);
                }
            }
            string staged = Path.Combine(folder, "staged");
            Directory.CreateDirectory(staged);
            Engine.ExtractExecutables(zipPath, staged, true);
            Assert(File.Exists(Path.Combine(staged, "ffmpeg.exe")) && File.Exists(Path.Combine(staged, "ffprobe.exe")) &&
                Directory.GetFiles(staged).Length == 2, "Only expected ZIP executables extracted");
            Sink sink = new Sink();
            DownloadResult ok = await Engine.DownloadAsync(fake, "https://www.tiktok.com/@test/video/100", folder, sink, CancellationToken.None);
            Assert(ok.Success && File.Exists(ok.FilePath) && sink.Lines.Exists(v => v.StartsWith(Engine.ProgressPrefix)), "Successful process protocol");
            DownloadResult fail = await Engine.DownloadAsync(fake, "https://www.tiktok.com/@test/video/101", folder, sink, CancellationToken.None);
            Assert(!fail.Success && fail.Error.Contains("fixture failed"), "Error handling");
            DownloadResult missing = await Engine.DownloadAsync(fake, "https://www.tiktok.com/@test/video/103", folder, sink, CancellationToken.None);
            Assert(!missing.Success, "No false success if output missing");
            using (CancellationTokenSource token = new CancellationTokenSource())
            {
                token.CancelAfter(500);
                bool cancelled = false;
                try { await Engine.DownloadAsync(fake, "https://www.tiktok.com/@test/video/102", folder, sink, token.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                Assert(cancelled, "Process cancellation");
            }
            Assert(!Engine.IsOutputFile(folder, fake), "Reject output outside destination");
            DownloadResult youtube = await Engine.DownloadAsync(fake, "https://youtu.be/" + yt, folder, sink, CancellationToken.None);
            Assert(youtube.Success, "YouTube process protocol");
            DownloadResult x = await Engine.DownloadAsync(fake, "https://twitter.com/test/status/12345", folder, sink, CancellationToken.None);
            Assert(x.Success, "X process protocol");
            Engine.MediaInfo compatible = Engine.ParseProbe("codec_name=h264|profile=High|codec_type=video|pix_fmt=yuv420p|color_transfer=bt709\ncodec_name=aac|profile=LC|codec_type=audio|channels=2\nduration=3.5");
            Assert(compatible.HasVideo && compatible.HasAudio && compatible.CopyVideo && compatible.CopyAudio && compatible.DurationSeconds == 3.5, "Compatible codecs detected");
            Assert(Engine.MP4Arguments("source.mp4", "target.tmp", compatible).Contains("\"-c:v\" \"copy\""), "Lossless remux for compatible codecs");
            Engine.MediaInfo different = Engine.ParseProbe("codec_name=vp9|codec_type=video|pix_fmt=yuv420p|color_transfer=bt709|width=3840|height=2160|avg_frame_rate=30/1\ncodec_name=opus|codec_type=audio|channels=2\nduration=120");
            string convertArgs = Engine.MP4Arguments("source.webm", "target.tmp", different);
            Assert(convertArgs.Contains("libx264") && convertArgs.Contains("aac_low") && convertArgs.Contains("+faststart"), "Convert incompatible VP9/Opus to H.264/AAC");
            string nvencArgs = Engine.MP4Arguments("source.webm", "target.tmp", different, true);
            Assert(nvencArgs.Contains("h264_nvenc") && nvencArgs.Contains("\"-preset\" \"p6\"") &&
                nvencArgs.Contains("\"-cq\" \"18\"") && nvencArgs.Contains("aac_low") &&
                !nvencArgs.Contains("libx264"), "NVENC high-quality H.264/AAC arguments");
            Assert(different.CanUseNvdec && different.Width == 3840 && different.Height == 2160 &&
                different.FrameRate == "30/1", "Source geometry and frame rate are parsed");
            string direct = Engine.MP4Arguments("source.webm", "target.tmp", different, Engine.EncodeMode.NvdecNvenc);
            Assert(direct.Contains("\"-hwaccel\" \"cuda\"") &&
                direct.Contains("\"-hwaccel_output_format\" \"cuda\"") &&
                direct.IndexOf("-hwaccel_output_format", StringComparison.Ordinal) < direct.IndexOf("\"-i\"", StringComparison.Ordinal) &&
                direct.Contains("scale_cuda=format=nv12") && direct.Contains("h264_nvenc") &&
                direct.Contains("\"-preset\" \"p6\"") && direct.Contains("\"-cq\" \"18\"") &&
                !direct.Contains("pad=") && !direct.Contains("-pix_fmt"), "CUDA frames stay on GPU and quality profile is unchanged");
            foreach (string source in new[] {
                "codec_name=vp9|codec_type=video|pix_fmt=yuv420p10le|color_transfer=smpte2084|width=3840|height=2160",
                "codec_name=av1|codec_type=video|pix_fmt=yuv420p|color_transfer=bt709|width=1001|height=1080",
                "codec_name=av1|codec_type=video|pix_fmt=yuv420p10le|color_transfer=bt709|width=3840|height=2160",
                "codec_name=av1|codec_type=video|pix_fmt=yuv420p|color_transfer=bt709" })
                Assert(!Engine.ParseProbe(source).CanUseNvdec, "Unsupported source geometry, HDR or 10-bit preserves software filters");
            string benchmark = Engine.EncodeBenchmarkArguments("source.webm", different, Engine.EncodeMode.NvdecNvenc);
            Assert(benchmark.Contains("\"-ss\" \"30\"") && benchmark.Contains("\"-t\" \"8\"") &&
                benchmark.Contains("\"-f\" \"null\" \"-\"") && benchmark.Contains("h264_nvenc") &&
                benchmark.Contains("\"-an\"") && !benchmark.Contains("target.tmp"),
                "Same source benchmark encodes only eight seconds without a clip");
            Assert(Engine.NvencProbeArguments().Contains("h264_nvenc") && Engine.NvencProbeArguments().Contains("lavfi") &&
                Engine.NvencProbeArguments().Contains("1920x1080") && !Engine.NvencProbeArguments().Contains("128x128"),
                "Hardware probe performs a real encode at compatible Full HD dimensions");
            Assert(!Engine.MP4Arguments("source.mp4", "target.tmp", compatible, true).Contains("h264_nvenc"),
                "GPU mode never re-encodes an already-compatible video");
            string fakeTools = Path.Combine(folder, "tools");
            Directory.CreateDirectory(fakeTools);
            foreach (string name in new[] { "yt-dlp.exe", "ffprobe.exe", "ffmpeg.exe" }) File.Copy(fake, Path.Combine(fakeTools, name));
            string fakeDownloader = Path.Combine(fakeTools, "yt-dlp.exe");
            DownloadResult final = await Engine.DownloadCompatibleAsync(fakeDownloader, "https://youtu.be/" + yt, folder, sink, CancellationToken.None);
            Assert(final.Success && File.Exists(final.FilePath) && Path.GetExtension(final.FilePath) == ".mp4", "Publish verified MP4");
            DownloadResult second = await Engine.DownloadCompatibleAsync(fakeDownloader, "https://youtu.be/" + yt, folder, sink, CancellationToken.None);
            Assert(second.Success && final.FilePath != second.FilePath && File.Exists(final.FilePath), "Existing videos are never overwritten");
            Assert(File.ReadAllBytes(final.FilePath)[0] == 4 && !sink.Lines.Exists(v => v.Contains("Checking NVIDIA NVENC")),
                "Compatible source is remuxed without probing NVENC");
            try
            {
                foreach (string mode in new[] { "success", "probe-fail", "encode-fail", "verify-fail", "decode-fail" })
                {
                    Environment.SetEnvironmentVariable("ARKADIA_TEST_NVENC_MODE", mode);
                    Sink testSink = new Sink();
                    DownloadResult result = await Engine.DownloadCompatibleAsync(fakeDownloader, "https://youtu.be/" + yt,
                        folder, testSink, CancellationToken.None);
                    Assert(result.Success && Path.GetExtension(result.FilePath) == ".mp4", "Verified MP4 for NVENC scenario: " + mode);
                    byte encoder = File.ReadAllBytes(result.FilePath)[0];
                    Assert(encoder == (mode == "success" ? 13 : mode == "decode-fail" ? 11 : 12), "Correct GPU / CPU selection for " + mode);
                    Assert(testSink.Lines.Exists(v => v.Contains("Checking NVIDIA NVENC")), "Real probe used: " + mode);
                    Assert(testSink.Lines.Exists(v => v.Contains(mode == "success" || mode == "decode-fail" ? "NVIDIA NVENC GPU" : "CPU x264")),
                        "Actual verified encoder reported: " + mode);
                    if (mode == "encode-fail" || mode == "verify-fail")
                        Assert(testSink.Lines.Exists(v => v.Contains("retrying with CPU")), "Fallback without redownload: " + mode);
                    if (mode == "probe-fail")
                        Assert(testSink.Lines.Exists(v => v.Contains("hardware test unavailable")), "GPU unavailable uses CPU");
                    Assert(testSink.Lines.FindAll(v => v.StartsWith("ARK_FILE:")).Count == 1,
                        "The video is downloaded only once in " + mode);
                }
                foreach (string mode in new[] { "bench-gpu-fast", "bench-cpu-fast", "bench-cuda-fail", "bench-empty" })
                {
                    Environment.SetEnvironmentVariable("ARKADIA_TEST_NVENC_MODE", mode);
                    Sink testSink = new Sink();
                    DownloadResult result = await Engine.DownloadCompatibleAsync(fakeDownloader, "https://youtu.be/" + yt,
                        folder, testSink, CancellationToken.None);
                    Assert(result.Success, "Benchmark mode saved compatible output: " + mode);
                    byte expected = (byte)(mode == "bench-gpu-fast" ? 13 : mode == "bench-cuda-fail" ? 11 : 12);
                    Assert(File.ReadAllBytes(result.FilePath)[0] == expected, "Benchmark selects measured faster supported path: " + mode);
                    Assert(testSink.Lines.Exists(v => v.Contains("Benchmarking NVIDIA")), "Actual source benchmark used");
                    Assert(testSink.Lines.FindAll(v => v.StartsWith("ARK_FILE:")).Count == 1, "Benchmark never redownloads");
                    if (mode == "bench-empty") Assert(testSink.Lines.Exists(v => v.Contains("unavailable or incomplete")), "Empty sample rejected");
                    else Assert(testSink.Lines.Exists(v => v.Contains("Automatic encoder selected:")), "Benchmark decision logged");
                }
                foreach (string mode in new[] { "cancel-probe", "cancel-encode", "bench-cancel" })
                {
                    Environment.SetEnvironmentVariable("ARKADIA_TEST_NVENC_MODE", mode);
                    Sink cancelSink = new Sink();
                    int before = Directory.GetFiles(folder, "*.mp4").Length;
                    using (CancellationTokenSource cancellation = new CancellationTokenSource())
                    {
                        // The test subprocess deliberately sleeps during its probe or encode.
                        cancellation.CancelAfter(TimeSpan.FromSeconds(5));
                        bool cancelled = false;
                        try { await Engine.DownloadCompatibleAsync(fakeDownloader, "https://youtu.be/" + yt,
                            folder, cancelSink, cancellation.Token); }
                        catch (OperationCanceledException) { cancelled = true; }
                        Assert(cancelled && Directory.GetFiles(folder, "*.mp4").Length == before,
                            "GPU cancellation never publishes a partial file: " + mode);
                        Assert(cancelSink.Lines.Exists(v => v.Contains(mode == "cancel-probe" ? "Checking NVIDIA NVENC" : mode == "bench-cancel" ? "Benchmarking NVIDIA" : "using NVIDIA NVDEC + NVENC (GPU)")),
                            "Cancellation reached expected GPU stage");
                        Assert(!cancelSink.Lines.Exists(v => v.Contains("retrying with CPU")),
                            "Cancellation does not silently start a CPU retry");
                    }
                }
            }
            finally { Environment.SetEnvironmentVariable("ARKADIA_TEST_NVENC_MODE", null); }
        }
        finally { Directory.Delete(folder, true); }
    }
}
