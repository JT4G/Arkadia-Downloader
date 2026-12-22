using System;
using System.IO;
using System.Threading;

internal static class FakeEngine
{
    public static int Main(string[] args)
    {
        string executable = Path.GetFileName(System.Reflection.Assembly.GetExecutingAssembly().Location).ToLowerInvariant();
        if (executable == "ffprobe.exe")
        {
            Console.WriteLine("codec_name=h264|profile=High|codec_type=video|pix_fmt=yuv420p|color_transfer=bt709");
            Console.WriteLine("codec_name=aac|profile=LC|codec_type=audio|channels=2");
            Console.WriteLine("duration=1.0");
            return 0;
        }
        if (executable == "ffmpeg.exe")
        {
            if (Array.IndexOf(args, "mp4") == -1) return 3;
            File.WriteAllBytes(args[args.Length - 1], new byte[] {4, 5, 6});
            Console.WriteLine("out_time_us=1000000");
            return 0;
        }
        // The fake engine verifies the real Windows process argument path and protocol.
        string target = null;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--paths" && args[i + 1].StartsWith("home:"))
                target = args[i + 1].Substring(5);
        if (target == null) { Console.Error.WriteLine("ERROR: missing destination"); return 2; }
        string url = args[args.Length - 1];
        if (url.EndsWith("/101")) { Console.Error.WriteLine("ERROR: fixture failed"); return 1; }
        if (url.EndsWith("/102")) { Thread.Sleep(30000); return 1; }
        if (url.EndsWith("/103")) return 0;
        Console.WriteLine("ARK_PROGRESS:  45.6%|1.2MiB/s|00:01");
        string file = Path.Combine(target, "test video.mp4");
        File.WriteAllBytes(file, new byte[] {1, 2, 3});
        Console.WriteLine("ARK_FILE:" + file);
        return 0;
    }
}
