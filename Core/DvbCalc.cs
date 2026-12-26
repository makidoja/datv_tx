using System;
using System.Collections.Generic;
using System.Globalization;

namespace DatvTx.Core
{
    /// <summary>
    /// Bitrate maths ported from DATV-TX.bat (DATV-NotSoEasy 1.7, DL5OCD).
    /// All bitrates in kbit/s unless stated.
    /// </summary>
    public static class DvbCalc
    {
        public static readonly string[] Constellations = { "qpsk", "8psk", "16apsk", "32apsk" };

        public static readonly int[] SymbolRates = { 35, 66, 125, 250, 333, 500, 1000, 1500, 2000, 3000, 4000 };

        public static string[] FecsFor(string constellation, bool dvbS2)
        {
            if (!dvbS2) return new[] { "1/2", "2/3", "3/4", "5/6", "7/8" };
            switch (constellation)
            {
                case "8psk": return new[] { "3/5", "2/3", "3/4", "5/6", "8/9", "9/10" };
                case "16apsk": return new[] { "2/3", "3/4", "5/6", "8/9", "9/10" };
                case "32apsk": return new[] { "3/4", "5/6", "8/9", "9/10" };
                default: return new[] { "1/4", "1/3", "2/5", "1/2", "3/5", "2/3", "3/4", "4/5", "5/6", "8/9", "9/10" };
            }
        }

        /// <summary>Lowest FEC used as the start point in variable-FEC mode.</summary>
        public static string MinFec(string constellation)
        {
            switch (constellation)
            {
                case "8psk": return "3/5";
                case "16apsk": return "2/3";
                case "32apsk": return "3/4";
                default: return "1/4";
            }
        }

        public static int BitsPerSymbol(string constellation)
        {
            switch (constellation)
            {
                case "8psk": return 3;
                case "16apsk": return 4;
                case "32apsk": return 5;
                default: return 2;
            }
        }

        public static double FecValue(string fec)
        {
            var parts = fec.Split('/');
            return double.Parse(parts[0], CultureInfo.InvariantCulture) / double.Parse(parts[1], CultureInfo.InvariantCulture);
        }

        // Empirical per-FEC corrections from the script (x / 10000)
        private static readonly Dictionary<string, Dictionary<string, int>> TsCorrection = new Dictionary<string, Dictionary<string, int>>
        {
            { "qpsk", new Dictionary<string, int> { {"1/4",9895},{"1/3",9935},{"2/5",9970},{"1/2",9978},{"3/5",9994},{"2/3",10010},{"3/4",10009},{"4/5",10014},{"5/6",10021},{"8/9",10028},{"9/10",10030} } },
            { "8psk", new Dictionary<string, int> { {"3/5",9980},{"2/3",9988},{"3/4",9995},{"5/6",10005},{"8/9",10015},{"9/10",10016} } },
            { "16apsk", new Dictionary<string, int> { {"2/3",9980},{"3/4",9981},{"5/6",9992},{"8/9",10001},{"9/10",10002} } },
            { "32apsk", new Dictionary<string, int> { {"3/4",9967},{"5/6",9977},{"8/9",9987},{"9/10",9988} } },
        };

        // Video bitrate adjustment per constellation / FEC (percent)
        private static readonly Dictionary<string, Dictionary<string, int>> VideoAdjust = new Dictionary<string, Dictionary<string, int>>
        {
            { "qpsk", new Dictionary<string, int> { {"1/4",70},{"1/3",80},{"2/5",91},{"1/2",94},{"3/5",96},{"2/3",98} } },
            { "8psk", new Dictionary<string, int> { {"3/5",101},{"2/3",101},{"3/4",101},{"5/6",102},{"8/9",102},{"9/10",102} } },
            { "16apsk", new Dictionary<string, int> { {"2/3",103},{"3/4",103},{"5/6",103},{"8/9",103},{"9/10",103} } },
            { "32apsk", new Dictionary<string, int> { {"3/4",104},{"5/6",104},{"8/9",104},{"9/10",104} } },
        };

        /// <summary>Calculated useful TS bitrate in kbit/s.</summary>
        public static double TsBitrateK(TxParams p)
        {
            double ts = BitsPerSymbol(p.Constellation) * p.SymbolRateKs * 188.0 / 204.0 * FecValue(p.Fec);
            if (p.DvbS2) ts = ts * 1075.0 / 1000.0;

            Dictionary<string, int> corr;
            int c;
            if (TsCorrection.TryGetValue(p.Constellation, out corr) && corr.TryGetValue(p.Fec, out c))
                ts = ts * c / 10000.0;

            if (p.ShortFrames) ts = ts * 9484.0 / 10000.0;
            if (p.Pilots) ts = ts * 9766.0 / 10000.0;
            return ts;
        }

        private static int VideoShare(int sr)
        {
            if (sr <= 35) return 50;
            if (sr <= 66) return 56;
            if (sr <= 125) return 66;
            if (sr <= 250) return 75;
            if (sr <= 333) return 81;
            if (sr <= 500) return 84;
            if (sr <= 1000) return 86;
            if (sr <= 1500) return 87;
            if (sr <= 3000) return 88;
            return 89;
        }

        /// <summary>DG7NDV: 35 KS and below is a "narrow" signal: still card, longer table / PCR intervals, less sound.</summary>
        public const int NarrowKs = 35;
        public static bool IsNarrow(int sr) { return sr >= 1 && sr <= NarrowKs; }

        /// <summary>DG7NDV: Es/N0 in dB that the receiver needs for error-free reception (EN 302 307 table 13, normal frames,
        /// AWGN). DVB-S: roughly from the usual Eb/N0 figures. null if the combination is not known.</summary>
        public static double? RequiredEsN0(TxParams p)
        {
            string fec = p.Fec ?? "";
            if (!p.DvbS2)
            {
                switch (fec) { case "1/2": return 4.1; case "2/3": return 5.9; case "3/4": return 6.9; case "5/6": return 7.9; case "7/8": return 8.5; }
                return null;
            }
            double? v = null;
            switch ((p.Constellation ?? "qpsk").ToLowerInvariant())
            {
                case "qpsk":
                    switch (fec)
                    {
                        case "1/4": v = -2.35; break; case "1/3": v = -1.24; break; case "2/5": v = -0.30; break; case "1/2": v = 1.00; break;
                        case "3/5": v = 2.23; break; case "2/3": v = 3.10; break; case "3/4": v = 4.03; break; case "4/5": v = 4.68; break;
                        case "5/6": v = 5.18; break; case "8/9": v = 6.20; break; case "9/10": v = 6.42; break;
                    }
                    break;
                case "8psk":
                    switch (fec) { case "3/5": v = 5.50; break; case "2/3": v = 6.62; break; case "3/4": v = 7.91; break; case "5/6": v = 9.35; break; case "8/9": v = 10.69; break; case "9/10": v = 10.98; break; }
                    break;
                case "16apsk":
                    switch (fec) { case "2/3": v = 8.97; break; case "3/4": v = 10.21; break; case "4/5": v = 11.03; break; case "5/6": v = 11.61; break; case "8/9": v = 12.89; break; case "9/10": v = 13.13; break; }
                    break;
                case "32apsk":
                    switch (fec) { case "3/4": v = 12.73; break; case "4/5": v = 13.64; break; case "5/6": v = 14.28; break; case "8/9": v = 15.69; break; case "9/10": v = 16.05; break; }
                    break;
            }
            if (v.HasValue && p.ShortFrames) v += 0.3;   // short frames: a little more (about)
            return v;
        }

        /// <summary>DG7NDV: no sound up to 25 KS, and up to 35 KS when the channel is below 25 kbit/s (e.g. 33 KS 1/3).</summary>
        public static bool NoSound(int sr, double tsK) { return sr <= 25 || (sr <= 35 && tsK < 25); }

        /// <summary>DG7NDV: like NoSound(sr, tsK) but the user can force sound off (1) or on (2) (DVB tab, Sound).</summary>
        public static bool NoSound(TxParams p, double tsK)
        {
            if (p.AudioMode == 1) return true;
            if (p.AudioMode == 2) return false;
            return NoSound(p.SymbolRateKs, tsK);
        }

        /// <summary>Video bitrate (kbit/s) for a given TS bitrate, exactly as the script derives it.</summary>
        public static double VideoBitrateK(TxParams p, double tsK, double audioK = -1)
        {
            // DG7NDV: at 35 KS and below the script's formula leaves 2-6 kbit/s, the encoder then uses its coarsest
            // step and the picture is mush. The narrow mux settings leave much more (no sound up to 25 KS).
            if (IsNarrow(p.SymbolRateKs)) return Math.Max(tsK * (NoSound(p, tsK) ? 0.70 : 0.55), 1);

            // audioK: the audio bitrate really used (FFmpeg's AAC has a minimum), when known.
            double v = tsK * VideoShare(p.SymbolRateKs) / 100.0 - (audioK >= 0 ? audioK : p.AudioBitrateK);

            Dictionary<string, int> adj;
            int a;
            if (VideoAdjust.TryGetValue(p.Constellation, out adj) && adj.TryGetValue(p.Fec, out a))
                v = v * a / 100.0;

            // :CHECK section - extra headroom at very low rates
            double test = Math.Truncate(v);
            if (test > 1 && test < 61) v = v * 50 / 100.0;
            else if (test > 60 && test < 101) v = v * 70 / 100.0;

            return Math.Max(v, 1);
        }
    }

    /// <summary>All derived numbers needed to build an ffmpeg command.</summary>
    public class EncodePlan
    {
        public double TsBitrateK;
        /// <summary>Lip sync put into -itsoffset at START, when the stream isn't relayed (so can't be moved on air).</summary>
        public double LipSyncS;
        public double VideoBitrateK;
        public double BufSizeK;
        public long MaxBitrate;      // bit/s (VVC)
        public long TargetBitrate;   // bit/s (VVC)
        public int MaxDelayMs;
        public int MaxInterleaveS;
        public int Keyframe;
        public bool TsFromDevice;
        // Expert Mode: what was calculated (shown as a guide) and which values were set by hand
        public double CalcTsBitrateK;
        public double CalcVideoBitrateK;
        public bool TsSetByHand;
        public bool VideoSetByHand;

        public static EncodePlan Build(TxParams p, AppSettings s, double tsK, bool fromDevice)
        {
            double audioK = DvbCalc.NoSound(p, tsK) ? 0 : FfmpegBuilder.ExpectedAudioK(p, s);
            double calcTsK = tsK;
            var expert = ExpertParams.Active(p, s);
            double handTs;
            bool tsByHand = expert != null && expert.TryTsBitrate(out handTs) && (tsK = handTs) > 0;
            var e = new EncodePlan
            {
                // to the bit per second, not the kbit/s: the TS muxer's PCR runs at exactly this rate, so rounding it
                // down made the PCR clock run fast on air (28 ppm at 4 MS, over 1000 ppm at narrow symbol rates)
                TsBitrateK = Math.Floor(tsK * 1000) / 1000, TsFromDevice = fromDevice && !tsByHand, TsSetByHand = tsByHand,
                CalcTsBitrateK = Math.Floor(calcTsK), CalcVideoBitrateK = Math.Floor(DvbCalc.VideoBitrateK(p, calcTsK, audioK))
            };
            e.VideoBitrateK = Math.Floor(DvbCalc.VideoBitrateK(p, tsK, audioK));
            e.MaxDelayMs = s.MaxDelayMs;
            e.MaxInterleaveS = s.MaxInterleaveS;

            e.MaxBitrate = (long)Math.Truncate(tsK * 910 - audioK * 1000);
            // DG7NDV: with no sound nothing must be taken off for it (it made the rate negative below about 20 KS and
            // the H.266 encoder refused to open). 58 % of the channel = his proven 20 KS value.
            if (DvbCalc.NoSound(p, tsK)) e.MaxBitrate = (long)Math.Truncate(tsK * 580);
            else if (DvbCalc.IsNarrow(p.SymbolRateKs)) e.MaxBitrate = Math.Max(e.MaxBitrate, (long)Math.Truncate(tsK * 400));
            if (tsK < 25 && DvbCalc.IsNarrow(p.SymbolRateKs)) e.MaxBitrate = (long)Math.Truncate(tsK * 390);   // more does not fit (measured at 9 kbit/s)
            e.TargetBitrate = (long)Math.Truncate(e.MaxBitrate / 1.65);
            if (p.Codec == "libvvenc")
            {
                e.VideoBitrateK = Math.Truncate(e.MaxBitrate / 1000.0);
                e.MaxDelayMs = e.MaxDelayMs * 10;
            }
            e.BufSizeK = Math.Truncate(e.VideoBitrateK * s.BufFactor);

            if (p.SymbolRateKs < 36)
            {
                e.MaxInterleaveS = 0;
                e.MaxDelayMs = tsK < 25 ? 10000 : 2000;   // DG7NDV: room to send a full picture ahead of time
            }

            e.Keyframe = (int)Math.Round(p.Fps * (DvbCalc.NoSound(p, tsK) ? 10 : 5));   // DG7NDV: full pictures are expensive on narrow signals
            // Expert Mode: video bitrate / keyframe interval set by hand.
            if (expert != null) expert.Plan(e, p.Fps, s.BufFactor);
            return e;
        }
    }

    public static class Codecs
    {
        /// <summary>Codecs offered on this platform: AMD AMF encoders are Windows-only in distribution FFmpeg builds.</summary>
        public static CodecChoice[] ForPlatform()
        {
            if (Platform.IsWindows) return All;
            return System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(All, c => !c.Value.EndsWith("_amf", System.StringComparison.Ordinal)));
        }

        public static bool IsAv1(string c) { return c == "av1_nvenc" || c == "av1_amf" || c == "libaom-av1" || c == "libsvtav1"; }

        public class CodecChoice
        {
            public string Name; public string Value;
            public override string ToString() { return Name; }
        }

        public static readonly CodecChoice[] All =
        {
            new CodecChoice { Name = "H.264  CPU (x264)", Value = "libx264" },
            new CodecChoice { Name = "H.265  CPU (x265)", Value = "libx265" },
            new CodecChoice { Name = "H.264  AMD GPU", Value = "h264_amf" },
            new CodecChoice { Name = "H.265  AMD GPU", Value = "hevc_amf" },
            new CodecChoice { Name = "AV1    AMD GPU (RX 7000+)", Value = "av1_amf" },
            new CodecChoice { Name = "H.264  NVIDIA GPU", Value = "h264_nvenc" },
            new CodecChoice { Name = "H.265  NVIDIA GPU", Value = "hevc_nvenc" },
            new CodecChoice { Name = "AV1    NVIDIA GPU (RTX 40+)", Value = "av1_nvenc" },
            new CodecChoice { Name = "H.264  Intel GPU (QSV)", Value = "h264_qsv" },
            new CodecChoice { Name = "H.265  Intel GPU (QSV)", Value = "hevc_qsv" },
            new CodecChoice { Name = "H.266  CPU (vvenc)", Value = "libvvenc" },
            new CodecChoice { Name = "AV1    CPU (SVT-AV1)", Value = "libsvtav1" },
            new CodecChoice { Name = "AV1    CPU (libaom)", Value = "libaom-av1" },
        };

        public static readonly string[] Presets = { "ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow" };

        /// <summary>
        /// What the DVB tab shows for each encoder preset. The encoder's own names ("veryfast", "slow") read as if fast
        /// were better, when a slower preset gives the better picture; these say what you get, best first.
        /// </summary>
        public static readonly string[] PresetLabels =
        {
            "7  Lowest quality (least CPU)", "6  Low quality", "5  Fair quality (standard)", "4  Good quality",
            "3  Better quality", "2  Very good quality (more CPU)", "1  Best quality (most CPU)"
        };

        /// <summary>The DVB tab's quality choices, best picture first.</summary>
        public static string[] QualityChoices() { var a = (string[])PresetLabels.Clone(); Array.Reverse(a); return a; }

        public static string PresetLabel(string preset)
        {
            int i = Array.IndexOf(Presets, (preset ?? "").Trim().ToLowerInvariant());
            return i >= 0 ? PresetLabels[i] : PresetLabels[2];
        }

        /// <summary>The encoder preset for a label (an encoder name typed in is kept as it is).</summary>
        public static string PresetFromLabel(string label)
        {
            int i = Array.IndexOf(PresetLabels, label ?? "");
            if (i >= 0) return Presets[i];
            return Array.IndexOf(Presets, (label ?? "").Trim().ToLowerInvariant()) >= 0 ? label.Trim().ToLowerInvariant() : "veryfast";
        }

        /// <summary>
        /// Advice when the video bit rate is too low for the picture size and frame rate (bits per pixel
        /// per frame below about 0.03 for H.265/AV1/VVC, 0.045 for H.264), or null. VMAF tests showed
        /// a lower frame rate is the most effective fix for blocking on motion.
        /// </summary>
        public static string LowRateAdvice(string codec, string imageSize, double fps, double videoK)
        {
            var m = System.Text.RegularExpressions.Regex.Match(imageSize ?? "", @"^(\d+)x(\d+)$");
            if (!m.Success || fps <= 0 || videoK <= 0) return null;
            double w = double.Parse(m.Groups[1].Value), h = double.Parse(m.Groups[2].Value);
            double bpp = videoK * 1000 / (w * h * fps);
            bool h264 = codec != null && codec.StartsWith("h264", System.StringComparison.Ordinal) || codec == "libx264";
            if (bpp >= (h264 ? 0.045 : 0.03)) return null;
            if (fps > 10) return "low for " + imageSize + " @ " + fps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " fps: try 10 fps for less blocking on motion";
            if (w > 960) return "low for " + imageSize + ": try 960x540 or a higher symbol rate / FEC";
            return "low for this picture: try a higher symbol rate or FEC";
        }

        /// <summary>NVENC presets p1 (fastest) to p7 (best) for the x264-style speed presets.</summary>
        public static string NvencPreset(string preset)
        {
            int i = System.Array.IndexOf(Presets, preset);
            if (i < 0) i = 2;
            return new[] { "p1", "p2", "p3", "p4", "p4", "p5", "p6" }[i];
        }

        private static readonly string[] NvencNames = { "p1", "p2", "p3", "p4", "p5", "p6", "p7", "default", "slow", "medium", "fast", "hp", "hq", "bd", "ll", "llhq", "llhp", "lossless", "losslesshp" };

        /// <summary>The NVIDIA preset if it is one NVENC knows (p1-p7 or the old names), else null.</summary>
        public static string ValidNvencPreset(string p)
        {
            p = (p ?? "").Trim().ToLowerInvariant();
            return System.Array.IndexOf(NvencNames, p) >= 0 ? p : null;
        }

        /// <summary>The preset to give NVENC: the NVIDIA preset setting if valid, else from the Speed preset.</summary>
        public static string NvencPresetFor(string hard, string speedPreset)
        {
            return ValidNvencPreset(hard) ?? NvencPreset(speedPreset);
        }

        /// <summary>AMD AMF has three quality levels instead of x264-style presets.</summary>
        public static string AmfQuality(string preset)
        {
            int i = System.Array.IndexOf(Presets, preset);
            if (i < 0) i = 2;
            return i <= 2 ? "speed" : i <= 5 ? "balanced" : "quality";
        }
    }
}
