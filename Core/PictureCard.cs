using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DatvTx.Core
{
    /// <summary>
    /// "Pictures" input: one picture or a folder of pictures (JPG, PNG, BMP) shown as a slideshow, with an
    /// optional scrolling banner (callsign, locator, clock, transmission details) and the test-card tune.
    ///
    /// Each picture is first fitted to the picture size once (letterboxed, cached as BMP so it decodes for
    /// almost nothing). The slideshow is then an ffconcat list with one entry per frame: that keeps a steady
    /// frame rate in real time. (One entry per picture with a long duration makes FFmpeg deliver each
    /// picture's frames in a burst when the next picture arrives, which a live transmitter cannot use.)
    /// Mixed JPG/PNG/BMP and mixed sizes work because every cached picture has the same format and size.
    /// </summary>
    public static class PictureCard
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly string[] Exts = { ".jpg", ".jpeg", ".png", ".bmp" };

        public static string CacheFolder { get { return Path.Combine(Path.GetTempPath(), "datvtx-pictures"); } }

        public static bool IsPicture(string path)
        {
            string e = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return Exts.Contains(e);
        }

        /// <summary>The pictures for a path: the file itself, or the pictures in a folder in name order.</summary>
        public static List<string> Find(string path)
        {
            var r = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return r;
                path = path.Trim().Trim('"');
                if (Directory.Exists(path))
                    r.AddRange(Directory.GetFiles(path).Where(IsPicture).OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase));
                else if (File.Exists(path) && IsPicture(path))
                    r.Add(path);
            }
            catch { }
            return r;
        }

        /// <summary>Picture width and height from "1280x720" (even numbers).</summary>
        public static void Size(TxParams p, out int w, out int h)
        {
            w = 1280; h = 720;
            var m = System.Text.RegularExpressions.Regex.Match(p.ImageSize ?? "", @"^(\d+)\s*[xX:]\s*(\d+)$");
            if (m.Success) { w = int.Parse(m.Groups[1].Value, Inv); h = int.Parse(m.Groups[2].Value, Inv); }
            w -= w % 2; h -= h % 2;
        }

        /// <summary>
        /// FFmpeg input options: the slideshow (prepared now: pictures fitted and listed) and the tune.
        /// Falls back to the test card if no picture could be prepared.
        /// </summary>
        public static string InputArgs(TxParams p, AppSettings s)
        {
            string list = Prepare(p, s, s.FfmpegExe);
            if (list == null) return TestCard.InputArgs(p, s);
            return "-re -f concat -safe 0 -stream_loop -1 -i " + FfmpegBuilder.Q(list) + " " + AudioInput(p);
        }

        /// <summary>The chosen sound file on a loop (any cover picture in it ignored), else the test card tune.</summary>
        public static string AudioInput(TxParams p)
        {
            string f = (p.PictureAudioFile ?? "").Trim().Trim('"');
            bool use = false;
            try { use = f.Length > 0 && File.Exists(f); } catch { }
            return use ? "-re -vn -stream_loop -1 -i " + FfmpegBuilder.Q(f) : TestCard.AudioInput();
        }

        /// <summary>The video filter after the slideshow input: steady frame rate, 4:2:0, and the banner.</summary>
        public static string VideoFilter(TxParams p, AppSettings s)
        {
            int W, H;
            Size(p, out W, out H);
            double fps = p.Fps > 0 ? p.Fps : 25;
            var f = new List<string> { "fps=" + SyncTestCard.N(fps), "format=yuv420p" };
            if (s.PictureBanner)
            {
                double S = Math.Min(W / 1280.0, H / 720.0);
                Func<double, int> L = v => Math.Max(1, (int)Math.Round(v * S));
                int bh = L(56);
                string call = SyncTestCard.CleanText(string.IsNullOrWhiteSpace(s.Callsign) ? "DATV" : s.Callsign.Trim().ToUpperInvariant());
                string loc = TestCard.CleanLocator(s.Locator);
                string clock = TestCard.ClockText(s.TestCardTime, "%H\\\\\\:%M") + " " + TestCard.ClockLabel(s.TestCardTime);
                string msg = TestCard.CleanMessage(s.BannerMessage);
                string txt = call + (loc.Length > 0 ? "   -   " + loc : "") + "   -   " + (msg.Length > 0 ? msg + "   -   " : "") + clock + "   -   " + TestCard.Details(p) + "   -   " + call;
                int step = TestCard.ScrollStep(S, fps);
                // The clock in the text changes its width (tw) as the digits change; a cycle length that
                // depended on tw would make the text jump. An estimate that is never too short is used instead.
                int fs = L(32);
                int cycle = W + (int)Math.Ceiling(txt.Length * fs * 0.75) + fs * 2;
                f.Add("drawbox=x=0:y=" + (H - bh) + ":w=" + W + ":h=" + bh + ":color=black@0.6:t=fill");
                f.Add("drawtext=" + SyncTestCard.FontOption() + ":text='" + txt + "':fontsize=" + L(32)
                    + ":fontcolor=white:x='w-mod(n*" + step + "\\," + cycle + ")':y=(" + (H - bh / 2) + "-th/2)");
            }
            return string.Join(",", f);
        }

        /// <summary>Fits each picture to the picture size (cached) and writes the per-frame list. Returns the list path, or null.</summary>
        public static string Prepare(TxParams p, AppSettings s, string ffmpeg)
        {
            var pics = Find(p.InputFile);
            if (pics.Count == 0) return null;
            int W, H;
            Size(p, out W, out H);
            double fps = p.Fps > 0 ? p.Fps : 25;
            double secs = s.PictureSeconds > 0.2 ? Math.Min(s.PictureSeconds, 3600) : 10;
            string dir = CacheFolder;
            Directory.CreateDirectory(dir);

            var ready = new List<string>();
            foreach (string pic in pics)
            {
                string outFile = Path.Combine(dir, Key(pic, W, H) + ".bmp");
                if (!File.Exists(outFile) && !Fit(ffmpeg, pic, outFile, W, H)) continue;
                ready.Add(outFile);
            }
            if (ready.Count == 0) return null;

            // One entry per frame, so the frames come at the frame rate (see the class summary).
            int frames = Math.Max(1, (int)Math.Round(secs * fps));
            string dur = (1.0 / fps).ToString("0.000000", Inv);
            var sb = new StringBuilder("ffconcat version 1.0\n");
            foreach (string f in ready)
            {
                string line = "file '" + f.Replace('\\', '/').Replace("'", "'\\''") + "'\nduration " + dur + "\n";
                for (int i = 0; i < frames; i++) sb.Append(line);
            }
            string list = Path.Combine(dir, "slideshow-" + W + "x" + H + "-" + Process.GetCurrentProcess().Id + ".txt");
            File.WriteAllText(list, sb.ToString());
            return list;
        }

        private static string Key(string pic, int w, int h)
        {
            var fi = new FileInfo(pic);
            string k = Path.GetFullPath(pic) + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "|" + w + "x" + h;
            using (var sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(k))).Replace("-", "").Substring(0, 16).ToLowerInvariant();
        }

        private static bool Fit(string ffmpeg, string pic, string outFile, int w, int h)
        {
            string tmp = outFile + ".tmp.bmp";
            try
            {
                string vf = "scale=" + w + ":" + h + ":force_original_aspect_ratio=decrease,pad=" + w + ":" + h + ":(ow-iw)/2:(oh-ih)/2:black,setsar=1,format=bgr24";
                var psi = new ProcessStartInfo(ffmpeg, "-hide_banner -v error -y -i " + FfmpegBuilder.Q(pic) + " -vf " + FfmpegBuilder.Q(vf) + " -frames:v 1 " + FfmpegBuilder.Q(tmp))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                using (var pr = Process.Start(psi))
                {
                    pr.StandardOutput.ReadToEndAsync();
                    pr.StandardError.ReadToEndAsync();
                    if (!pr.WaitForExit(30000)) { try { pr.Kill(); } catch { } return false; }
                    if (pr.ExitCode != 0 || !File.Exists(tmp)) return false;
                }
                if (File.Exists(outFile)) File.Delete(outFile);
                File.Move(tmp, outFile);
                return true;
            }
            catch { try { File.Delete(tmp); } catch { } return false; }
        }
    }
}
