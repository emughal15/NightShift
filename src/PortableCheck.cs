using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NightShift
{
    static class PortableCheck
    {
        public static int Run()
        {
            try
            {
                Console.OutputEncoding = Encoding.UTF8;
                string app = AppContext.BaseDirectory;
                if (!string.Equals(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()),
                    Path.TrimEndingDirectorySeparator(app), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("NightShift did not load its bundled .NET runtime.");
                string config = Path.Combine(app, "nightshift.json");
                if (!File.Exists(config)) throw new IOException("The portable default config is missing.");
                var cfg = Config.Load(config);
                string python = ClipperTemplate.PythonFor(cfg);
                string ffmpeg = cfg.FfmpegFor();
                if (python != Path.Combine(app, "python", "python.exe") || ffmpeg != Config.BundledFfmpeg)
                    throw new IOException("NightShift did not resolve its bundled Python and FFmpeg.");

                string scripts = Path.Combine(app, "tools", "clipper");
                Check(python, "-B", "-c", "import sys, av, ctranslate2, faster_whisper, numpy, requests, streamlink, yt_dlp" + (Edition.IsPro ? ", metapost, autopost; " : "; ") +
                    "assert sys.stdout.encoding == sys.stderr.encoding == 'utf-8'");
                Check(Path.Combine(app, "node", "node.exe"), "--version");
                Check(ffmpeg, "-version");
                Check(Path.Combine(Path.GetDirectoryName(ffmpeg), "ffprobe.exe"), "-version");
                Check(ffmpeg, "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=320x180:d=1",
                    "-c:v", "h264_mf", "-hw_encoding", "0", "-b:v", "1M", "-frames:v", "1", "-f", "null", "-");
                Check(python, "-B", Path.Combine(scripts, "clipper.py"), "--no-ai", "--self-test");
                if (Edition.IsPro) Check(python, "-B", Path.Combine(scripts, "livewatch.py"), "--no-ai", "--self-test-live");
                Console.WriteLine("PORTABLE SELF-CHECK: OK");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("PORTABLE SELF-CHECK: FAIL " + ex.Message);
                return 1;
            }
        }

        static void Check(string file, params string[] args)
        {
            var start = new ProcessStartInfo(file)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            Console.WriteLine("Checking " + file);
            using var process = Process.Start(start) ?? throw new IOException("Could not start " + file);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Console.Write(output.GetAwaiter().GetResult());
            Console.Error.Write(errors.GetAwaiter().GetResult());
            if (process.ExitCode != 0) throw new IOException($"{Path.GetFileName(file)} exited {process.ExitCode}.");
        }
    }
}
