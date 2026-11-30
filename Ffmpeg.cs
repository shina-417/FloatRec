using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FloatRec
{
    internal static class Ffmpeg
    {
        public static string TempDir => Path.Combine(Path.GetTempPath(), "FloatRec");

        /// <summary>ffmpeg.exe を探す（exeと同じフォルダ → PATH → winget の場所）</summary>
        public static string Locate()
        {
            var embedded = ExtractEmbedded();
            if (embedded != null) return embedded;

            var list = new List<string> { Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe") };

            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try { list.Add(Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe")); } catch { }
            }

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            list.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"));

            var found = list.FirstOrDefault(File.Exists);
            if (found != null) return found;

            var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(packages))
            {
                try { return Directory.EnumerateFiles(packages, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault(); }
                catch { }
            }
            return null;
        }

        /// <summary>exeに同梱した ffmpeg.exe を %LOCALAPPDATA%\FloatRec に取り出す（初回だけ）</summary>
        static string ExtractEmbedded()
        {
            try
            {
                var asm = typeof(Ffmpeg).Assembly;
                using var stream = asm.GetManifestResourceStream("ffmpeg.exe");
                if (stream == null) return null;

                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FloatRec");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, $"ffmpeg_{stream.Length}.exe");
                if (File.Exists(path) && new FileInfo(path).Length == stream.Length) return path;

                var tmp = path + ".tmp";
                using (var fs = File.Create(tmp)) stream.CopyTo(fs);
                File.Move(tmp, path, true);

                // 古いバージョンの ffmpeg を掃除
                foreach (var old in Directory.GetFiles(dir, "ffmpeg_*.exe"))
                    if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) { try { File.Delete(old); } catch { } }
                return path;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>2日以上前の一時ファイルを消す</summary>
        public static void CleanupOldTemp()
        {
            try
            {
                if (!Directory.Exists(TempDir)) return;
                foreach (var f in Directory.GetFiles(TempDir))
                {
                    try
                    {
                        if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-2)) File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static async Task<(bool ok, string error)> RunAsync(string ffmpeg, string args)
        {
            var psi = new ProcessStartInfo(ffmpeg, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            var err = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            return (p.ExitCode == 0, err);
        }

        static string Num(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        static string RangeArgs(double? start, double? duration) =>
            start.HasValue && duration.HasValue ? $"-ss {Num(start.Value)} -t {Num(duration.Value)} " : "";

        /// <summary>指定した範囲だけを切り出してMP4で保存（コマ単位で正確になるよう再エンコード）</summary>
        public static Task<(bool ok, string error)> TrimMp4Async(string ffmpeg, string input, string output, double start, double duration)
        {
            return RunAsync(ffmpeg,
                $"-y -hide_banner -loglevel error {RangeArgs(start, duration)}-i \"{input}\" " +
                $"-c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -movflags +faststart \"{output}\"");
        }

        public static Task<(bool ok, string error)> ToGifAsync(string ffmpeg, string input, string output, double? start = null, double? duration = null)
        {
            // 画面録画向けのGIF設定（15fps、パレット最適化）
            var vf = "fps=15,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle";
            return RunAsync(ffmpeg, $"-y -hide_banner -loglevel error {RangeArgs(start, duration)}-i \"{input}\" -vf \"{vf}\" -loop 0 \"{output}\"");
        }
    }

    /// <summary>ffmpeg の gdigrab で画面の一部を MP4 に録画する</summary>
    internal sealed class Recorder
    {
        readonly string _ffmpeg;
        readonly StringBuilder _err = new StringBuilder();
        Process _p;
        volatile bool _stopping;

        public string OutputPath { get; private set; }

        /// <summary>停止操作をしていないのに ffmpeg が終了した（エラー）</summary>
        public event Action<string> Failed;

        public Recorder(string ffmpeg) { _ffmpeg = ffmpeg; }

        public void Start(Native.RECT r, int fps)
        {
            Directory.CreateDirectory(Ffmpeg.TempDir);
            OutputPath = Path.Combine(Ffmpeg.TempDir, $"rec_{DateTime.Now:yyyyMMdd_HHmmss_fff}.mp4");

            var args =
                $"-y -hide_banner -loglevel error " +
                $"-f gdigrab -framerate {fps} -draw_mouse 1 " +
                $"-offset_x {r.Left} -offset_y {r.Top} -video_size {r.Width}x{r.Height} -i desktop " +
                $"-c:v libx264 -preset ultrafast -crf 18 -pix_fmt yuv420p -movflags +faststart " +
                $"\"{OutputPath}\"";

            var psi = new ProcessStartInfo(_ffmpeg, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            };

            _p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (_err) _err.AppendLine(e.Data); };
            _p.Exited += (s, e) =>
            {
                if (!_stopping) Failed?.Invoke(ErrorText());
            };
            _p.Start();
            _p.BeginErrorReadLine();
        }

        string ErrorText() { lock (_err) return _err.ToString(); }

        public async Task<(bool ok, string error)> StopAsync()
        {
            _stopping = true;
            try
            {
                if (!_p.HasExited)
                {
                    // ffmpeg は標準入力に q を送ると正常に終了してファイルを書き終える
                    await _p.StandardInput.WriteAsync('q');
                    await _p.StandardInput.FlushAsync();
                }
            }
            catch { }

            bool exited = await Task.Run(() => _p.WaitForExit(15000));
            if (!exited)
            {
                Kill();
                return (false, "ffmpeg が応答しませんでした。");
            }
            _p.WaitForExit();

            bool ok = _p.ExitCode == 0 && File.Exists(OutputPath) && new FileInfo(OutputPath).Length > 0;
            return (ok, ErrorText());
        }

        public void Kill()
        {
            _stopping = true;
            try { if (_p != null && !_p.HasExited) _p.Kill(); } catch { }
        }
    }
}
