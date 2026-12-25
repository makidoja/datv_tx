using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DatvTx.Core
{
    /// <summary>
    /// "Test card" input generated live by ffmpeg (lavfi). Top half: the same colour bars, greyscale
    /// and callsign box as the sync test card. Bottom half: a UTC clock and date, a block sliding
    /// back and forth (motion for the encoder) and a scrolling banner with the callsign.
    /// Audio: the bundled tune (testcard-tune.mp3) on a loop; if that is missing, a generated 8-bit
    /// style loop (square-wave arpeggios, square bass, noise hi-hat, 120 bpm, I-vi-IV-V).
    /// </summary>
    public static class TestCard
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The tune played under the test card, installed next to the program.</summary>
        public static string TuneFile { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "testcard-tune.mp3"); } }

        /// <summary>ffmpeg input arguments (video then audio) for the test card. The audio is the bundled
        /// tune on a loop; if that file is missing, a generated 8-bit style loop instead.</summary>
        /// <summary>The test card with the station's locator and clock setting.</summary>
        public static string InputArgs(TxParams p, AppSettings s)
        {
            return VideoInput(p, s.Callsign, s.Locator, s.TestCardTime, s.BannerMessage) + " " + AudioInput();
        }

        public static string InputArgs(TxParams p, string callsign) { return InputArgs(p, callsign, "", "UTC"); }

        public static string InputArgs(TxParams p, string callsign, string locator, string time)
        {
            return VideoInput(p, callsign, locator, time, "") + " " + AudioInput();
        }

        private static string VideoInput(TxParams p, string callsign, string locator, string time, string message)
        {
            return "-re -f lavfi -i " + FfmpegBuilder.Q(VideoGraph(p, callsign, locator, time, message));
        }

        /// <summary>
        /// Your own banner message made safe for FFmpeg's drawtext and the command line: letters (any language),
        /// digits, spaces and common punctuation; an apostrophe becomes ’, a colon a dash; quotes, backslashes and %
        /// are dropped. Up to 200 characters.
        /// </summary>
        public static string CleanMessage(string msg)
        {
            var sb = new StringBuilder();
            foreach (char c0 in (msg ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " "))
            {
                char c = c0;
                if (c == '\'' || c == '`' || c == '\u2018') c = '\u2019';
                else if (c == ':') { sb.Append(" -"); continue; }
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '\u2019' || ".,!?-/+&()#@*~_<>[]{}|^$£€".IndexOf(c) >= 0 || char.IsSymbol(c) && c != '%' && c != '=')
                    sb.Append(c);
                if (sb.Length >= 200) break;
            }
            string r = sb.ToString().Trim();
            while (r.Contains("  ")) r = r.Replace("  ", " ");
            return r;
        }

        /// <summary>The tune on a loop (or a generated tune if the file is missing).</summary>
        public static string AudioInput()
        {
            try
            {
                return File.Exists(TuneFile)
                    ? "-re -stream_loop -1 -i " + FfmpegBuilder.Q(TuneFile)
                    : "-re -f lavfi -i " + FfmpegBuilder.Q(AudioGraph());
            }
            catch { return "-re -f lavfi -i " + FfmpegBuilder.Q(AudioGraph()); }
        }

        /// <summary>
        /// drawtext text for the clock in the chosen time: "UTC" (default), "Local" (the PC's zone, daylight saving
        /// included) or a fixed offset such as "+10" or "-5.5". <paramref name="fmt"/> is an already-escaped strftime format.
        /// </summary>
        public static string ClockText(string time, string fmt)
        {
            double off;
            switch (TimeMode(time, out off))
            {
                case 1: return "%{localtime\\:" + fmt + "}";
                case 2:
                    long epoch = (long)Math.Round((DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds + off * 3600);
                    return "%{pts\\:gmtime\\:" + epoch.ToString(Inv) + "\\:" + fmt + "}";
                default: return "%{gmtime\\:" + fmt + "}";
            }
        }

        /// <summary>"UTC", "LOCAL" or "UTC+10" for the clock label.</summary>
        public static string ClockLabel(string time)
        {
            double off;
            switch (TimeMode(time, out off))
            {
                case 1: return "LOCAL";
                case 2: return "UTC" + (off >= 0 ? "+" : "-") + SyncTestCard.N(Math.Abs(off));
                default: return "UTC";
            }
        }

        /// <summary>0 = UTC, 1 = local, 2 = fixed offset (hours in <paramref name="offset"/>).</summary>
        public static int TimeMode(string time, out double offset)
        {
            offset = 0;
            string t = (time ?? "").Trim();
            if (t.Length == 0 || t.Equals("UTC", StringComparison.OrdinalIgnoreCase) || t.Equals("GMT", StringComparison.OrdinalIgnoreCase)) return 0;
            if (t.StartsWith("local", StringComparison.OrdinalIgnoreCase)) return 1;
            t = t.Replace("UTC", "").Replace("utc", "").Replace("GMT", "").Replace(" ", "").Replace(",", ".");
            if (double.TryParse(t, NumberStyles.Float, Inv, out offset) && Math.Abs(offset) <= 14) return Math.Abs(offset) < 0.01 ? 0 : 2;
            offset = 0;
            return 0;
        }

        /// <summary>A locator as drawtext can show it (letters and digits only, upper case for the first pair).</summary>
        public static string CleanLocator(string loc)
        {
            var sb = new StringBuilder();
            foreach (char c in (loc ?? "").Trim()) if (char.IsLetterOrDigit(c) && sb.Length < 10) sb.Append(c);
            string r = sb.ToString();
            return r.Length >= 4 ? r.Substring(0, 2).ToUpperInvariant() + r.Substring(2, 2) + (r.Length > 4 ? r.Substring(4).ToLowerInvariant() : "") : r.ToUpperInvariant();
        }

        public static string AudioGraph()
        {
            string b4 = "mod(floor(t)\\,4)";                                       // bar within C Am F G
            string root = "(60-3*eq(" + b4 + "\\,1)-7*eq(" + b4 + "\\,2)-5*eq(" + b4 + "\\,3))";
            string third = "(4-eq(" + b4 + "\\,1))";                               // minor third on Am
            string i = "mod(floor(t*8)\\,8)";                                      // 16th note within the bar
            // arpeggio: root, third, fifth, octave, fifth, third, octave, octave+fifth
            string interval = "(eq(" + i + "\\,1)*" + third + "+eq(" + i + "\\,2)*7+eq(" + i + "\\,3)*12+eq(" + i + "\\,4)*7"
                            + "+eq(" + i + "\\,5)*" + third + "+eq(" + i + "\\,6)*12+eq(" + i + "\\,7)*19)";
            string note = "(" + root + "+" + interval + "+12*gte(mod(floor(t)\\,8)\\,4))";
            string f = "440*pow(2\\,(" + note + "-69)/12)";
            string lead = "(2*gt(sin(2*PI*" + f + "*t)\\,0)-1)*exp(-mod(t\\,0.125)*10)*0.16";
            string bnote = "(" + root + "-24+7*mod(floor(t*2)\\,2))";             // root / fifth on the beat
            string bf = "440*pow(2\\,(" + bnote + "-69)/12)";
            string bass = "(2*gt(sin(2*PI*" + bf + "*t)\\,0)-1)*(0.6+0.4*exp(-mod(t\\,0.5)*6))*0.12";
            string hat = "(2*random(0)-1)*gte(mod(t\\,0.25)\\,0.125)*exp(-(mod(t\\,0.25)-0.125)*60)*0.10";
            string e = lead + "+" + bass + "+" + hat;
            return "aevalsrc='" + e + "|" + e + "':s=48000:c=stereo";
        }

        /// <summary>
        /// The transmission details for the banner, e.g. "2406.25 MHz (QO-100 10495.75)   -   DVB-S2 QPSK 333 KS FEC 3/4
        ///   -   H.265 1280x720 15 fps". Only characters drawtext takes without escaping.
        /// </summary>
        public static string Details(TxParams p)
        {
            var parts = new List<string>();
            if (p.TxFrequencyMHz > 0)
            {
                string fr = p.TxFrequencyMHz.ToString("0.00", Inv) + " MHz";
                double down = p.TxFrequencyMHz + 8089.5;                       // QO-100 uplink -> downlink
                if (down > 10490 && down < 10500) fr += " (QO-100 " + down.ToString("0.00", Inv) + ")";
                parts.Add(fr);
            }
            parts.Add((p.DvbS2 ? "DVB-S2 " : "DVB-S ") + (p.DvbS2 ? (p.Constellation ?? "qpsk").ToUpperInvariant() : "QPSK")
                      + " " + p.SymbolRateKs.ToString(Inv) + " KS FEC " + p.Fec);
            parts.Add(CodecName(p.Codec) + " " + (p.ImageSize ?? "") + " " + (p.Fps > 0 ? N(p.Fps) : "25") + " fps");
            var sb = new StringBuilder();
            foreach (char c in string.Join("   -   ", parts))
                if (char.IsLetterOrDigit(c) || " ./-()".IndexOf(c) >= 0) sb.Append(c);
            return sb.ToString();
        }

        private static string N(double v) { return SyncTestCard.N(v); }

        /// <summary>H.264 / H.265 / AV1 / H.266 for an FFmpeg encoder name.</summary>
        public static string CodecName(string codec)
        {
            string c = codec ?? "";
            if (c.Contains("264")) return "H.264";
            if (c.Contains("265") || c.StartsWith("hevc", StringComparison.Ordinal)) return "H.265";
            if (c.Contains("av1")) return "AV1";
            if (c.Contains("vvenc") || c.Contains("266")) return "H.266";
            return c;
        }

        /// <summary>
        /// Banner scroll step in whole pixels per frame: about 60 px/s at 720p (scaled with the picture), so the
        /// text moves in small steps (1 px a frame at 50 fps, 2 at 25 fps).
        /// </summary>
        public static int ScrollStep(double scale, double fps)
        {
            if (fps <= 0) fps = 25;
            return Math.Max(1, (int)Math.Round(60 * scale / fps));
        }

        /// <summary>DG7NDV: still picture for very narrow signals: callsign as large as the width allows, locator,
        /// a few colour bars. Nothing moves, so the few bits go into sharp letters.</summary>
        private static string NarrowGraph(int w, int h, string rate, string font, string call, string locator)
        {
            int big = Math.Max(8, Math.Min(h * 45 / 100, w * 125 / 100 / Math.Max(call.Length, 1)));
            int small = Math.Max(6, h * 16 / 100);
            var f = new List<string>();
            string[] bars = { "0xBFBF00", "0x00BFBF", "0x00BF00", "0xBF00BF", "0xBF0000", "0x0000BF" };
            for (int i = 0; i < bars.Length; i++)
                f.Add("drawbox=x=" + (i * w / bars.Length) + ":y=0:w=" + (w / bars.Length + 1) + ":h=" + (h * 16 / 100) + ":color=" + bars[i] + ":t=fill");
            f.Add("drawtext=" + font + ":text='" + call + "':fontsize=" + big + ":fontcolor=white:x=(w-tw)/2:y=" + (h * 48 / 100) + "-th/2");
            f.Add("drawtext=" + font + ":text='" + (locator.Length > 0 ? locator + "  " : "") + "QO-100':fontsize=" + small + ":fontcolor=yellow:x=(w-tw)/2:y=" + (h * 82 / 100) + "-th/2");
            return "color=c=black:s=" + w + "x" + h + ":r=" + rate + "," + string.Join(",", f) + "[out0]";
        }

        public static string VideoGraph(TxParams p, string callsign) { return VideoGraph(p, callsign, "", "UTC"); }

        public static string VideoGraph(TxParams p, string callsign, string locator, string time) { return VideoGraph(p, callsign, locator, time, ""); }

        public static string VideoGraph(TxParams p, string callsign, string locator, string time, string message)
        {
            string msg = CleanMessage(message);
            int W = 1280, H = 720;
            var m = System.Text.RegularExpressions.Regex.Match(p.ImageSize ?? "", @"^(\d+)\s*[xX:]\s*(\d+)$");
            if (m.Success) { W = int.Parse(m.Groups[1].Value, Inv); H = int.Parse(m.Groups[2].Value, Inv); }
            W -= W % 2; H -= H % 2;
            double fps = p.Fps > 0 ? p.Fps : 25;

            double S = Math.Min(W / 1280.0, H / 720.0);
            double X0 = (W - 1280 * S) / 2, Y0 = (H - 720 * S) / 2;
            Func<double, int> X = x => (int)Math.Round(X0 + x * S);
            Func<double, int> Y = y => (int)Math.Round(Y0 + y * S);
            Func<double, int> L = v => Math.Max(1, (int)Math.Round(v * S));
            Func<double, string> N = SyncTestCard.N;

            string R = N(fps);
            string font = SyncTestCard.FontOption();
            string call = SyncTestCard.CleanText(string.IsNullOrWhiteSpace(callsign) ? "DATV" : callsign.Trim().ToUpperInvariant());

            // DG7NDV: at 35 KS and below only a still card with a huge callsign stays readable
            if (DvbCalc.IsNarrow(p.SymbolRateKs)) return NarrowGraph(W, H, R, font, call, CleanLocator(locator));

            var f = new List<string>();
            Action<string, string, string, int, string> text = (txt, x, y, size, col) =>
                f.Add("drawtext=" + font + ":text='" + txt + "':fontsize=" + L(size) + ":fontcolor=" + col + ":x=" + x + ":y=" + y);
            Action<object, object, int, int, string, string> box = (x, y, w, h, col, extra) =>
                f.Add("drawbox=x=" + x + ":y=" + y + ":w=" + w + ":h=" + h + ":color=" + col + ":t=fill" + extra);

            SyncTestCard.TopHalf(box, text, X, Y, L, call, "TEST TRANSMISSION");

            // clock: UTC time in a bordered box, date underneath
            box(X(420), Y(352), L(440), L(116), "white", "");
            box(X(425), Y(357), L(430), L(106), "black", "");
            string loc = CleanLocator(locator);
            text(ClockText(time, "%H\\\\\\:%M\\\\\\:%S"), "(" + X(640) + "-tw/2)", "(" + Y(410) + "-th/2)", 76, "white");
            text(ClockText(time, "%d %b %Y") + "  " + ClockLabel(time) + (loc.Length > 0 ? "   " + loc : ""), "(" + X(640) + "-tw/2)", "(" + Y(492) + "-th/2)", 24, "0x8C8C8C");

            // Moving parts step by a fixed, even number of pixels per frame (frame number n, not time):
            // 4:2:0 video can only place them on even pixels, so any other step comes out uneven and jerky.
            Func<double, int> Step = pxPerSec => Math.Max(2, 2 * (int)Math.Round(pxPerSec * S / fps / 2));

            // motion strip: a block sliding back and forth
            box(X(90), Y(530), L(1100), L(50), "0x202020", "");
            int bw = L(90), bh = L(50);
            int bstep = Step(200);
            int travel = bstep * Math.Max(1, (int)Math.Floor(1010 * S / bstep));
            string k = "mod(n*" + bstep + "\\," + (2 * travel) + ")";
            string bx = X(90) + "+if(lt(" + k + "\\," + travel + ")\\," + k + "\\," + (2 * travel) + "-" + k + ")";

            // scrolling banner
            box(X(0), Y(612), L(1280), L(64), "0x1A1A1A", "");
            f.Add("drawtext=" + font + ":text='" + call + (loc.Length > 0 ? "   -   " + loc : "") + "   -   " + (msg.Length > 0 ? msg + "   -   " : "") + "DATV TEST TRANSMISSION   -   " + Details(p) + "   -   " + call + "':fontsize=" + L(36)
                + ":fontcolor=white:x='w-mod(n*" + ScrollStep(S, fps) + "\\,w+tw)':y=(" + Y(644) + "-th/2)");

            var g = new StringBuilder();
            g.Append("color=c=black:s=" + W + "x" + H + ":r=" + R + "," + string.Join(",", f) + "[b0];");
            g.Append("color=c=0xFF961E:s=" + bw + "x" + bh + ":r=" + R + "[blk];");
            g.Append("[b0][blk]overlay=x='" + bx + "':y=" + Y(530) + ":eval=frame[out0]");
            return g.ToString();
        }
    }
}
