using System;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace DatvTx.Core
{
    /// <summary>
    /// What the FFmpeg in use can do, asked once per FFmpeg and remembered. Linux uses the system's FFmpeg, which on
    /// Ubuntu 22.04 / Mint 21 is 4.4: some newer options would make it refuse to start.
    /// </summary>
    public static class FfmpegCaps
    {
        private static readonly ConcurrentDictionary<string, string> Help = new ConcurrentDictionary<string, string>();

        /// <summary>True if <paramref name="filter"/> in this FFmpeg has the option <paramref name="option"/> (unknown → true).</summary>
        public static bool FilterHasOption(string ffmpegExe, string filter, string option)
        {
            string text = Help.GetOrAdd((ffmpegExe ?? "ffmpeg") + "|" + filter, _ => Ask(ffmpegExe, "-hide_banner -h filter=" + filter));
            if (string.IsNullOrEmpty(text)) return true;   // couldn't ask: assume a current FFmpeg
            return text.IndexOf(" " + option + " ", StringComparison.Ordinal) >= 0 || text.IndexOf(" " + option + "\t", StringComparison.Ordinal) >= 0;
        }

        /// <summary>True when this FFmpeg lists the main option (e.g. "readrate_catchup", FFmpeg 7.1 and later). Unknown → false.</summary>
        public static bool Supports(string ffmpegExe, string option)
        {
            string text = Help.GetOrAdd((ffmpegExe ?? "ffmpeg") + "|-h long", _ => Ask(ffmpegExe, "-hide_banner -h long"));
            return !string.IsNullOrEmpty(text) && text.IndexOf("-" + option + " ", StringComparison.Ordinal) >= 0;
        }

        /// <summary>How fast FFmpeg may read to make up a pause (1.05 = 5 % above real time).</summary>
        public const string CatchUp = "1.05";

        /// <summary>Adds -readrate_catchup after every -re: with -re alone, FFmpeg never makes up time lost to a pause
        /// (a slow frame, the disk, Windows), so the stream falls a little behind the channel (VK3IE's -186 ppm).</summary>
        public static string WithCatchUp(string args)
        {
            return System.Text.RegularExpressions.Regex.Replace(args ?? "", @"(?<=^|\s)-re(?=\s)", "-re -readrate_catchup " + CatchUp);
        }

        private static string Ask(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(string.IsNullOrEmpty(exe) ? "ffmpeg" : exe, args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    var err = p.StandardError.ReadToEndAsync();
                    string o = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return ""; }
                    return o + err.Result;
                }
            }
            catch { return ""; }
        }
    }
}
