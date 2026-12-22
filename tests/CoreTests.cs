using System;
using System.Collections.Generic;
using System.IO;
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
        try { Run(args[0]).GetAwaiter().GetResult(); Console.WriteLine("All core tests passed."); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static async Task Run(string fake)
    {
        string url;
        Assert(VideoLinks.TryNormalize("https://www.tiktok.com/@test/video/100?foo=bar", out url) &&
            url == "https://www.tiktok.com/@test/video/100", "Full video normalization");
        Assert(VideoLinks.TryNormalize(" https://vm.tiktok.com/Zabc123/ ", out url) && url == "https://vm.tiktok.com/Zabc123/", "Short link");
        Assert(VideoLinks.TryNormalize("https://www.tiktok.com/t/Zabc123/", out url), "Share link");
        foreach (string bad in new[] {"https://tiktok.com.evil.test/@test/video/100", "https://www.tiktok.com/@test", "https://www.tiktok.com/@test/photo/100", "https://user@www.tiktok.com/@test/video/100", "http://www.tiktok.com/@test/video/100", "https://www.tiktok.com:123/@test/video/100"})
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
        Assert(Engine.Quote("C:\\hello world\\") == "\"C:\\hello world\\\\\"", "Windows trailing slash quoting");
        string folder = Path.Combine(Path.GetTempPath(), "Arkadia test " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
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
        }
        finally { Directory.Delete(folder, true); }
    }
}
