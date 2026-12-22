using System;
using System.IO;
using System.Threading;

internal static class FakeEngine
{
    public static int Main(string[] args)
    {
        string executable = Path.GetFileName(System.Reflection.Assembly.GetExecutingAssembly().Location).ToLowerInvariant();
        string mode = Environment.GetEnvironmentVariable("ARKADIA_TEST_NVENC_MODE");
        if (executable == "ffprobe.exe")
        {
            string input = args[args.Length - 1];
            bool verify = Path.GetFileName(input) == "arkadia-mp4-output.tmp";
            bool invalid = verify && mode == "verify-fail" &&
                (File.ReadAllBytes(input)[0] == 11 || File.ReadAllBytes(input)[0] == 13);
            bool needsEncode = !verify && !String.IsNullOrEmpty(mode);
            if (invalid || needsEncode)
            {
                Console.WriteLine("codec_name=vp9|profile=Profile 0|codec_type=video|pix_fmt=yuv420p|color_transfer=bt709|width=1920|height=1080|avg_frame_rate=30/1");
                Console.WriteLine("codec_name=opus|codec_type=audio|channels=2");
            }
            else
            {
                Console.WriteLine("codec_name=h264|profile=High|codec_type=video|pix_fmt=yuv420p|color_transfer=bt709|width=1920|height=1080|avg_frame_rate=30/1");
                Console.WriteLine("codec_name=aac|profile=LC|codec_type=audio|channels=2");
            }
            Console.WriteLine(!verify && mode != null && mode.StartsWith("bench-") ? "duration=120.0" : "duration=1.0");
            return 0;
        }
        if (executable == "ffmpeg.exe")
        {
            bool gpu = Array.IndexOf(args, "h264_nvenc") >= 0;
            if (Array.IndexOf(args, "lavfi") >= 0)
            {
                if (!gpu) return 3;
                if (Array.IndexOf(args, "color=c=black:s=1920x1080:r=30") < 0)
                {
                    Console.Error.WriteLine("Fixture: Frame Dimension less than the minimum supported value.");
                    return 8;
                }
                if (mode == "probe-fail") { Console.Error.WriteLine("Fixture: NVIDIA driver unavailable"); return 4; }
                if (mode == "cancel-probe") { Thread.Sleep(30000); return 5; }
                return 0;
            }
            bool cuda = Array.IndexOf(args, "-hwaccel_output_format") >= 0;
            if (cuda && (Array.IndexOf(args, "scale_cuda=format=nv12") < 0 || Array.IndexOf(args, "-pix_fmt") >= 0))
                return 9;
            if (Array.IndexOf(args, "null") >= 0)
            {
                // Real benchmark arguments encode a bounded sample, never write a clip.
                if (Array.IndexOf(args, "-ss") < 0 || Array.IndexOf(args, "8") < 0 || Array.IndexOf(args, "-an") < 0) return 3;
                if (mode == "bench-cancel") { Thread.Sleep(30000); return 5; }
                if (mode == "bench-cuda-fail" && cuda) return 4;
                if (mode == "bench-empty" && gpu) { Console.WriteLine("out_time_us=0"); return 0; }
                bool slow = (mode == "bench-cpu-fast") ? gpu : !gpu;
                Thread.Sleep(slow ? 850 : 50);
                Console.WriteLine("out_time_us=8000000");
                return 0;
            }
            if (Array.IndexOf(args, "mp4") == -1) return 3;
            bool cpu = Array.IndexOf(args, "libx264") >= 0;
            File.WriteAllBytes(args[args.Length - 1], new byte[] { (byte)(gpu ? (cuda ? 13 : 11) : cpu ? 12 : 4), 5, 6 });
            if (gpu && (mode == "encode-fail" || (mode == "decode-fail" && cuda)))
            {
                Console.Error.WriteLine("Fixture: GPU cannot encode this source");
                return 4;
            }
            if (gpu && mode == "cancel-encode") { Thread.Sleep(30000); return 5; }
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
