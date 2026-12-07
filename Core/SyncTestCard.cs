using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DatvTx.Core
{
    /// <summary>
    /// "Sync test card" input: an audio/video sync test generated live by ffmpeg (lavfi), with the
    /// station callsign on it. Once per sync period (1 s; 2 s when the frame rate is not a whole
    /// number, so a frame falls exactly on it) the bar fills, the block lands, the white square and
    /// the corner patch show for one frame, the red square flashes and fades, the cursor sits on 0
    /// and a one-frame beep plays (2 kHz at second 00 of each minute, 1 kHz otherwise).
    /// The viewer reads the offset off the scale where the cursor is when they hear the beep.
    ///
    /// Moving parts use overlay (re-evaluated every frame); drawbox positions are only evaluated
    /// once, so drawbox is used for static parts and for parts switched with enable=.
    /// </summary>
    public static class SyncTestCard
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Seconds between sync marks: the shortest of 1, 2, 4 s that holds a whole number of frames.</summary>
        public static int Period(double fps)
        {
            foreach (int t in new[] { 1, 2, 4 })
                if (Math.Abs(fps * t - Math.Round(fps * t)) < 1e-6) return t;
            return 1;
        }

        /// <summary>ffmpeg input arguments (video then audio) for the test card.</summary>
        public static string InputArgs(TxParams p, string callsign)
        {
            return "-re -f lavfi -i " + FfmpegBuilder.Q(VideoGraph(p, callsign))
                 + " -re -f lavfi -i " + FfmpegBuilder.Q(AudioGraph(p.Fps));
        }

        private static string N(double d) { return d.ToString("0.####", Inv); }

        public static string AudioGraph(double fps)
        {
            int T = Period(fps);
            string fr = N(1.0 / fps);
            string ph = "mod(t\\," + T + ")";
            // one frame long, 2 ms ramps at each end
            string beep = "lt(" + ph + "\\," + fr + ")*min(1\\,min(" + ph + "\\," + fr + "-" + ph + ")/0.002)"
                        + "*0.5*sin(2*PI*if(lt(mod(t\\,60)\\," + fr + ")\\,2000\\,1000)*t)";
            return "aevalsrc='" + beep + "|" + beep + "':s=48000:c=stereo";
        }

        public static string VideoGraph(TxParams p, string callsign)
        {
            int W = 1280, H = 720;
            var m = System.Text.RegularExpressions.Regex.Match(p.ImageSize ?? "", @"^(\d+)\s*[xX:]\s*(\d+)$");
            if (m.Success) { W = int.Parse(m.Groups[1].Value, Inv); H = int.Parse(m.Groups[2].Value, Inv); }
            W -= W % 2; H -= H % 2;
            double fps = p.Fps > 0 ? p.Fps : 25;
            int T = Period(fps);

            // layout is drawn on a 1280x720 grid, scaled and centred into the real frame
            double S = Math.Min(W / 1280.0, H / 720.0);
            double X0 = (W - 1280 * S) / 2, Y0 = (H - 720 * S) / 2;
            Func<double, int> X = x => (int)Math.Round(X0 + x * S);
            Func<double, int> Y = y => (int)Math.Round(Y0 + y * S);
            Func<double, int> L = v => Math.Max(1, (int)Math.Round(v * S));

            string R = N(fps);
            string PT = "mod(t+0.001\\," + T + ")";       // seconds since the last sync mark
            string P = "(" + PT + "/" + T + ")";           // 0..1 through the period
            string FR = N(1.0 / fps);
            string font = FontOption();
            string call = CleanText(string.IsNullOrWhiteSpace(callsign) ? "DATV" : callsign.Trim().ToUpperInvariant());

            var f = new List<string>();
            Action<string, string, int, int, string> text = (txt, x, y, size, col) =>
                f.Add("drawtext=" + font + ":text='" + txt + "':fontsize=" + L(size) + ":fontcolor=" + col + ":x=" + x + ":y=" + y);
            Action<object, object, int, int, string, string> box = (x, y, w, h, col, extra) =>
                f.Add("drawbox=x=" + x + ":y=" + y + ":w=" + w + ":h=" + h + ":color=" + col + ":t=fill" + extra);

            const string Orange = "0xFF961E", Yellow = "0xE6D228", Green = "0x289646", Grey = "0x8C8C8C";

            text(call, "(" + X(640) + "-tw/2)", Y(25), 54, Orange);
            text("A/V SYNC TEST", "(" + X(640) + "-tw/2)", Y(88), 24, Yellow);

            // white square: one frame at the sync mark; red square: flashes then fades
            box(X(160), Y(250), L(200), L(200), "white", ":enable='lt(" + PT + "\\," + FR + ")'");
            box(X(160), Y(250), L(200), L(200), Green, ":enable='gte(" + PT + "\\," + FR + ")'");
            var fade = new[] { "0xEB1414", "0xA00E0E", "0x5A0808", "0x2A0404" };
            for (int i = 0; i < fade.Length; i++)
                box(X(880), Y(250), L(200), L(200), fade[i],
                    ":enable='between(" + PT + "\\," + N(i * 0.12) + "\\," + N(i * 0.12 + 0.1195) + ")'");
            // photodiode patch, top left, one frame
            box(0, 0, L(90), L(90), "white", ":enable='lt(" + PT + "\\," + FR + ")'");
            // floor under the bouncing block
            box(X(560), Y(470), L(160), L(3), "0x5A5A5A", "");

            // offset scale -0.5 .. +0.5 s; small ticks one frame apart
            double sx0 = 90, sx1 = 1190, sy = 590;
            Func<double, double> sxp = v => sx0 + (v + 0.5) * (sx1 - sx0);
            box(X(sx0), Y(sy), L(sx1 - sx0), L(2), Yellow, "");
            int steps = (int)Math.Floor(fps / 2);
            for (int i = -steps; i <= steps; i++)
                box(X(sxp(i / fps)), Y(sy - 8), 1, L(8), Yellow, "");
            for (int i = -5; i <= 5; i++)
            {
                double v = i / 10.0;
                int h = i == 0 ? 26 : 18, w = i == 0 ? 4 : 2;
                string col = i == 0 ? "white" : Yellow;
                box(X(sxp(v) - w / 2.0), Y(sy - h), L(w), L(h), col, "");
                string lab = i == 0 ? "0" : v.ToString("+0.0;-0.0", Inv);
                text(lab, "(" + X(sxp(v)) + "-tw/2)", Y(sy + 10), 16, col);
            }
            text("<- audio EARLY", X(sx0).ToString(Inv), Y(sy + 40), 17, Grey);
            text("audio LATE ->", "(" + X(sx1) + "-tw)", Y(sy + 40), 17, Grey);
            text("cursor position when you HEAR the beep = offset (s)", "(" + X(640) + "-tw/2)", Y(sy + 40), 17, Grey);

            // counters: second, and frame within the sync period
            text("S %{eif\\:mod(floor(t+0.001)\\,60)\\:d\\:2}  F %{eif\\:floor(" + PT + "*" + R + ")\\:d\\:2}",
                 "(" + X(1260) + "-tw)", Y(672), 30, "white");

            int bw = L(1000), bh = L(36), bs = L(44), cw = L(16), ch = L(30);
            // cursor: time from the nearest sync mark, hidden beyond +-0.5 s (2 s / 4 s periods)
            string r = "(" + PT + "-" + T + "*gte(" + PT + "\\," + N(T / 2.0) + "))";
            string curX = "if(gt(abs(" + r + ")\\,0.5)\\,-200\\," + N(X0 + (sx0 - 8) * S) + "+" + N((sx1 - sx0) * S) + "*(" + r + "+0.5))";
            string ballY = N(Y0 + 470 * S - bs) + "-" + N(200 * S) + "*4*" + P + "*(1-" + P + ")";

            var g = new StringBuilder();
            g.Append("color=c=black:s=" + W + "x" + H + ":r=" + R + "," + string.Join(",", f) + "[b0];");
            g.Append("color=c=" + Green + ":s=" + bw + "x" + bh + ":r=" + R + "[g];");
            g.Append("color=c=white:s=" + bw + "x" + bh + ":r=" + R + "[w];");
            g.Append("[g][w]overlay=x='-" + bw + "+" + bw + "*" + P + "':y=0:eval=frame[bar];");
            g.Append("color=c=white:s=" + bs + "x" + bs + ":r=" + R + "[ball];");
            g.Append("color=c=white:s=" + cw + "x" + ch + ":r=" + R + "[cur];");
            g.Append("[b0][bar]overlay=x=" + X(140) + ":y=" + Y(170) + "[b1];");
            g.Append("[b1][ball]overlay=x=" + (X(640) - bs / 2) + ":y='" + ballY + "':eval=frame[b2];");
            g.Append("[b2][cur]overlay=x='" + curX + "':y=" + Y(sy - 36) + ":eval=frame[out0]");
            return g.ToString();
        }

        /// <summary>drawtext font option: a bold system font if one is found, else fontconfig's Sans.</summary>
        private static string FontOption()
        {
            var cands = new List<string>();
            if (Platform.IsWindows)
            {
                string fonts = Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows", "Fonts");
                cands.Add(Path.Combine(fonts, "arialbd.ttf"));
                cands.Add(Path.Combine(fonts, "segoeuib.ttf"));
                cands.Add(Path.Combine(fonts, "arial.ttf"));
            }
            else
            {
                cands.Add("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf");
                cands.Add("/usr/share/fonts/TTF/DejaVuSans-Bold.ttf");
                cands.Add("/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf");
                cands.Add("/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf");
                cands.Add("/usr/share/fonts/liberation-sans/LiberationSans-Bold.ttf");
                cands.Add("/usr/share/fonts/truetype/noto/NotoSans-Bold.ttf");
            }
            foreach (string c in cands)
            {
                try
                {
                    if (File.Exists(c))
                        return "fontfile='" + c.Replace('\\', '/').Replace(":", "\\:") + "'";
                }
                catch { }
            }
            return "font=Sans";
        }

        /// <summary>Callsign text safe for drawtext: letters, digits, space, / and -.</summary>
        private static string CleanText(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '/' || c == '-') sb.Append(c);
            return sb.Length > 0 ? sb.ToString() : "DATV";
        }
    }
}
