using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace DatvTx.Core
{
    /// <summary>Which options an FFmpeg understands (asked once per program, from its option list).</summary>
    public static class FfmpegCaps
    {
        private static readonly Dictionary<string, string> _help = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>True when <paramref name="exe"/> lists the option (e.g. "readrate_catchup", FFmpeg 7.1 and later).</summary>
        public static bool Supports(string exe, string option)
        {
            if (string.IsNullOrEmpty(exe)) return false;
            string help;
            lock (_help)
            {
                if (!_help.TryGetValue(exe, out help))
                {
                    help = "";
                    try
                    {
                        var psi = new ProcessStartInfo(exe, "-hide_banner -h long")
                        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                        using (var p = Process.Start(psi))
                        {
                            var err = p.StandardError.ReadToEndAsync();
                            help = p.StandardOutput.ReadToEnd();
                            if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } }
                            help += err.Result;
                        }
                    }
                    catch { help = ""; }
                    _help[exe] = help;
                }
            }
            return help.IndexOf("-" + option + " ", StringComparison.Ordinal) >= 0;
        }

        /// <summary>How fast FFmpeg may read to make up a pause (1.05 = 5 % above real time).</summary>
        public const string CatchUp = "1.05";

        /// <summary>Adds -readrate_catchup after every -re: with -re alone, FFmpeg never makes up time lost to a pause
        /// (a slow frame, the disk, Windows), so the stream falls a little behind the channel (VK3IE's -186 ppm).</summary>
        public static string WithCatchUp(string args)
        {
            return System.Text.RegularExpressions.Regex.Replace(args ?? "", @"(?<=^|\s)-re(?=\s)", "-re -readrate_catchup " + CatchUp);
        }
    }
}
