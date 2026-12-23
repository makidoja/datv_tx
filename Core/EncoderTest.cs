using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DatvTx.Core
{
    /// <summary>
    /// "TEST" beside the codec: encodes a few seconds of the test card with every codec offered here, through the
    /// real command builder and the FFmpeg each codec would use, to show which ones work on this PC (a GPU codec
    /// needs the graphics card and a recent enough driver; a CPU codec needs to be in the FFmpeg build).
    /// </summary>
    public static class EncoderTest
    {
        public sealed class Result
        {
            public string Codec, Name;
            public bool Ok;
            public double Speed = double.NaN;   // encode speed (1.0 = real time) at the test settings
            public string Problem;              // why it failed, short
        }

        /// <summary>The settings each codec is tried at: 1280x720 at 25 fps for 333 kS QPSK 2/3.</summary>
        public static TxParams TestParams(string codec)
        {
            return new TxParams { Codec = codec, SymbolRateKs = 333, Fec = "2/3", Fps = 25, ImageSize = "1280x720", AudioBitrateK = 32, Input = InputType.TestCard };
        }

        public static async Task<List<Result>> RunAsync(AppSettings s, Action<Result> each, CancellationToken cancel)
        {
            var results = new List<Result>();
            string dir = Path.Combine(Path.GetTempPath(), "datvtx-encodertest");
            Directory.CreateDirectory(dir);
            foreach (var c in Codecs.ForPlatform())
            {
                if (cancel.IsCancellationRequested) break;
                var r = await Task.Run(() => One(s, c, dir, cancel));
                results.Add(r);
                if (each != null) each(r);
            }
            return results;
        }

        private static Result One(AppSettings s, Codecs.CodecChoice c, string dir, CancellationToken cancel)
        {
            var r = new Result { Codec = c.Value, Name = c.Name.Replace("  ", " ").Replace("  ", " ") };
            string outFile = Path.Combine(dir, c.Value + ".ts");
            try
            {
                if (File.Exists(outFile)) File.Delete(outFile);
                var p = TestParams(c.Value);
                var st = s.Clone();
                var plan = EncodePlan.Build(p, st, DvbCalc.TsBitrateK(p), false);
                string args = FfmpegBuilder.BuildArgs(p, st, plan, outFile, null, "-t 4 -y");
                // Read the test card in as fast as it can be made (no -re): the speed shows the headroom
                args = args.Replace("-re ", "");
                string exe = st.FfmpegExeFor(c.Value);
                if (!File.Exists(exe)) { r.Problem = "FFmpeg not found"; return r; }
                string output;
                int code = Run(exe, args, 45000, cancel, out output);
                long size = File.Exists(outFile) ? new FileInfo(outFile).Length : 0;
                r.Ok = code == 0 && size > 1000;
                var sp = Regex.Matches(output ?? "", @"speed=\s*([\d.]+)x");
                if (sp.Count > 0) { double v; if (double.TryParse(sp[sp.Count - 1].Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) r.Speed = v; }
                if (!r.Ok) r.Problem = code == -1 ? "timed out" : Why(output);
            }
            catch (Exception ex) { r.Problem = ex.Message; }
            finally { try { if (File.Exists(outFile)) File.Delete(outFile); } catch { } }
            return r;
        }

        /// <summary>A short reason from FFmpeg's output.</summary>
        public static string Why(string output)
        {
            string o = output ?? "";
            if (Regex.IsMatch(o, "Unknown encoder|Encoder not found|encoder.*not found", RegexOptions.IgnoreCase)) return "not in this FFmpeg build";
            if (Regex.IsMatch(o, "No NVENC capable devices|Cannot load nvcuda|nvEncodeAPI|Driver does not support the required nvenc API|CUDA_ERROR", RegexOptions.IgnoreCase)) return "no NVIDIA card, or the driver is too old";
            if (Regex.IsMatch(o, "amf|AMF", RegexOptions.None) && Regex.IsMatch(o, "Failed|not found|Error", RegexOptions.IgnoreCase)) return "no AMD card, or the driver is too old";
            if (Regex.IsMatch(o, "qsv|MFX|mfx|libvpl", RegexOptions.None) && Regex.IsMatch(o, "Failed|Error|not", RegexOptions.IgnoreCase)) return "no Intel graphics (Quick Sync), or the driver is too old";
            var lines = o.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("frame=", StringComparison.Ordinal)).ToList();
            string last = lines.LastOrDefault(l => Regex.IsMatch(l, "error|failed|invalid|not supported|unable|cannot", RegexOptions.IgnoreCase)) ?? lines.LastOrDefault() ?? "failed";
            last = Regex.Replace(last, @"^\[[^\]]+\]\s*", "");
            return last.Length > 90 ? last.Substring(0, 90) + "…" : last;
        }

        private static int Run(string exe, string args, int timeoutMs, CancellationToken cancel, out string output)
        {
            var psi = new ProcessStartInfo(exe, "-hide_banner " + args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true
            };
            using (var pr = Process.Start(psi))
            {
                var err = pr.StandardError.ReadToEndAsync();
                pr.StandardOutput.ReadToEndAsync();
                var sw = Stopwatch.StartNew();
                while (!pr.WaitForExit(200))
                {
                    if (cancel.IsCancellationRequested || sw.ElapsedMilliseconds > timeoutMs)
                    {
                        try { pr.Kill(); } catch { }
                        pr.WaitForExit(3000);
                        output = err.IsCompleted ? err.Result : "";
                        return -1;
                    }
                }
                pr.WaitForExit();
                output = err.Result;
                return pr.ExitCode;
            }
        }

        /// <summary>One line for the log / summary.</summary>
        public static string Line(Result r)
        {
            if (r.Ok)
                return "OK    " + r.Name + (double.IsNaN(r.Speed) ? "" : "   " + r.Speed.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "x real time" + (r.Speed < 1.1 ? " (too slow for these settings)" : ""));
            return "FAIL  " + r.Name + "   " + r.Problem;
        }
    }
}
