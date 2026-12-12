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
        public static string InputArgs(TxParams p, string callsign)
        {
            string audio;
            try
            {
                audio = File.Exists(TuneFile)
                    ? "-re -stream_loop -1 -i " + FfmpegBuilder.Q(TuneFile)
                    : "-re -f lavfi -i " + FfmpegBuilder.Q(AudioGraph());
            }
            catch { audio = "-re -f lavfi -i " + FfmpegBuilder.Q(AudioGraph()); }
            return "-re -f lavfi -i " + FfmpegBuilder.Q(VideoGraph(p, callsign)) + " " + audio;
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

        public static string VideoGraph(TxParams p, string callsign)
        {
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

            var f = new List<string>();
            Action<string, string, string, int, string> text = (txt, x, y, size, col) =>
                f.Add("drawtext=" + font + ":text='" + txt + "':fontsize=" + L(size) + ":fontcolor=" + col + ":x=" + x + ":y=" + y);
            Action<object, object, int, int, string, string> box = (x, y, w, h, col, extra) =>
                f.Add("drawbox=x=" + x + ":y=" + y + ":w=" + w + ":h=" + h + ":color=" + col + ":t=fill" + extra);

            SyncTestCard.TopHalf(box, text, X, Y, L, call, "TEST TRANSMISSION");

            // clock: UTC time in a bordered box, date underneath
            box(X(420), Y(352), L(440), L(116), "white", "");
            box(X(425), Y(357), L(430), L(106), "black", "");
            text("%{gmtime\\:%H\\\\\\:%M\\\\\\:%S}", "(" + X(640) + "-tw/2)", "(" + Y(410) + "-th/2)", 76, "white");
            text("%{gmtime\\:%d %b %Y}  UTC", "(" + X(640) + "-tw/2)", "(" + Y(492) + "-th/2)", 24, "0x8C8C8C");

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
            f.Add("drawtext=" + font + ":text='" + call + "   -   DATV TEST TRANSMISSION   -   " + Details(p) + "   -   " + call + "':fontsize=" + L(36)
                + ":fontcolor=white:x='w-mod(n*" + Step(120) + "\\,w+tw)':y=(" + Y(644) + "-th/2)");

            var g = new StringBuilder();
            g.Append("color=c=black:s=" + W + "x" + H + ":r=" + R + "," + string.Join(",", f) + "[b0];");
            g.Append("color=c=0xFF961E:s=" + bw + "x" + bh + ":r=" + R + "[blk];");
            g.Append("[b0][blk]overlay=x='" + bx + "':y=" + Y(530) + ":eval=frame[out0]");
            return g.ToString();
        }
    }
}
