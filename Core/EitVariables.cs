using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace DatvTx.Core
{
    /// <summary>
    /// %NAME% variables in the programme guide (EIT) text, filled in when it is sent and refreshed while on air:
    /// clock, callsign, locator, transmission details, power, beacon level, radio and PC figures. Idea from DG7NDV.
    /// </summary>
    public static class EitVariables
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public sealed class Context
        {
            public AppSettings S;
            public TxParams P;
            public double GainDb = double.NaN, Dbb = double.NaN;
            /// <summary>The PA plug's power reading in W (Tasmota PA button), NaN if none.</summary>
            public double PaWatt = double.NaN;
            public IDictionary<string, string> Telemetry;
            public DateTime? StartedUtc, PttOnUtc;
            public DateTime Now = DateTime.Now;
        }

        /// <summary>Name, what it is, its value now.</summary>
        public static List<Tuple<string, string, string>> All(Context c)
        {
            var p = c.P ?? new TxParams();
            var s = c.S ?? new AppSettings();
            var now = c.Now;
            Func<DateTime?, string> since = t => t.HasValue ? Hm(DateTime.UtcNow - t.Value) : "-";
            string temp = "-";
            if (c.Telemetry != null)
            {
                foreach (var k in new[] { "tezuka/main/temp", "system/temperature", "tezuka/main/fpga_temp" })
                {
                    string v; double d;
                    if (c.Telemetry.TryGetValue(k, out v) && double.TryParse((v ?? "").Trim().Split(' ')[0], NumberStyles.Float, Inv, out d))
                    { if (d > 1000) d /= 1000; temp = d.ToString("0", Inv) + "°C"; break; }
                }
            }
            double cpu = SysInfo.CpuPercent();
            string mod = (p.Constellation ?? "").ToUpperInvariant();
            var list = new List<Tuple<string, string, string>>
            {
                T("TIME", "local time hh:mm", now.ToString("HH:mm", Inv)),
                T("TIMES", "local time hh:mm:ss", now.ToString("HH:mm:ss", Inv)),
                T("UTC", "UTC hh:mm", now.ToUniversalTime().ToString("HH:mm", Inv) + " UTC"),
                T("DATE", "date", now.ToString("yyyy-MM-dd", Inv)),
                T("CALL", "callsign", (s.Callsign ?? "").Trim().ToUpperInvariant()),
                T("LOC", "locator", TestCard.CleanLocator(s.Locator)),
                T("FREQ", "TX frequency, MHz", p.TxFrequencyMHz.ToString("0.000", Inv)),
                T("DOWN", "QO-100 downlink, MHz", (p.TxFrequencyMHz + 8089.5).ToString("0.000", Inv)),
                T("STD", "DVB-S / DVB-S2", p.DvbS2 ? "DVB-S2" : "DVB-S"),
                T("MOD", "modulation", mod),
                T("SR", "symbol rate, kS", p.SymbolRateKs.ToString("0.##", Inv)),
                T("FEC", "FEC", p.Fec ?? ""),
                T("PROFILE", "symbol rate, modulation and FEC", p.SymbolRateKs.ToString("0.##", Inv) + "KS " + mod + " " + p.Fec),
                T("CODEC", "video codec", CodecName(p.Codec)),
                T("SIZE", "picture size", p.ImageSize ?? ""),
                T("FPS", "frame rate", p.Fps.ToString("0.##", Inv)),
                T("GAIN", "power (slider), dB", double.IsNaN(c.GainDb) ? "-" : c.GainDb.ToString("0.00", Inv) + " dB"),
                T("DBB", "signal against the beacon", double.IsNaN(c.Dbb) ? "-" : (c.Dbb >= 0 ? "+" : "") + c.Dbb.ToString("0.0", Inv) + " dBb"),
                T("TEMP", "radio temperature (if reported)", temp),
                T("CPU", "PC CPU load", double.IsNaN(cpu) ? "-" : cpu.ToString("0", Inv) + "%"),
                T("ONAIR", "time on air (since PTT), hh:mm", since(c.PttOnUtc)),
                T("UPTIME", "time since START, hh:mm", since(c.StartedUtc)),
                T("PAWATT", "PA plug power, W (Tasmota PA button)", double.IsNaN(c.PaWatt) ? "-" : Watt(c.PaWatt)),
                T("TXPOWER", "transmit power from the PA power table (OUTPUTS tab); without a table the PA plug watts", TxPowerText(s, c.PaWatt)),
            };
            return list;
        }

        // DG7NDV: %PAWATT% and %TXPOWER%
        private static string Watt(double w) { return (w < 10 ? w.ToString("0.0", Inv) : w.ToString("0", Inv)) + "W"; }
        private static string TxPowerText(AppSettings s, double paW)
        {
            if (double.IsNaN(paW)) return "-";
            double? o = PowerFromTable(s != null ? s.PaPowerTable : null, paW);
            return Watt(o ?? paW);   // no (valid) table: only the PA watts
        }

        /// <summary>Table "socketWatt=outputWatt; ..." (1 to 3 pairs, e.g. "20=1.5; 45=8; 70=20"): linear in between,
        /// along the nearest two points outside, proportional with one pair. Null if the table is empty or invalid.</summary>
        public static double? PowerFromTable(string table, double w)
        {
            if (string.IsNullOrWhiteSpace(table)) return null;
            var pts = new List<KeyValuePair<double, double>>();
            foreach (var part in table.Split(new[] { ';', ',', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=');
                double a, b;
                if (kv.Length != 2 || !double.TryParse(kv[0].Trim().Replace(',', '.'), NumberStyles.Float, Inv, out a)
                    || !double.TryParse(kv[1].Trim().Replace(',', '.'), NumberStyles.Float, Inv, out b) || a <= 0) continue;
                pts.Add(new KeyValuePair<double, double>(a, b));
            }
            if (pts.Count == 0) return null;
            pts.Sort((x, y) => x.Key.CompareTo(y.Key));
            if (pts.Count == 1) return Math.Max(0, w / pts[0].Key * pts[0].Value);
            int i = 0;
            while (i < pts.Count - 2 && w > pts[i + 1].Key) i++;
            var p0 = pts[i]; var p1 = pts[i + 1];
            if (p1.Key == p0.Key) return p0.Value;
            return Math.Max(0, p0.Value + (w - p0.Key) * (p1.Value - p0.Value) / (p1.Key - p0.Key));
        }

        private static Tuple<string, string, string> T(string n, string what, string v) { return Tuple.Create(n, what, v ?? ""); }

        private static string Hm(TimeSpan t) { return ((int)t.TotalHours).ToString("00", Inv) + ":" + t.Minutes.ToString("00", Inv); }

        private static string CodecName(string c)
        {
            switch (c ?? "")
            {
                case "libx264": case "h264_nvenc": case "h264_amf": case "h264_qsv": return "H.264";
                case "libx265": case "hevc_nvenc": case "hevc_amf": case "hevc_qsv": return "H.265";
                case "libvvenc": return "H.266";
                case "av1_nvenc": case "av1_amf": case "libaom-av1": case "libsvtav1": return "AV1";
                default: return c ?? "";
            }
        }

        /// <summary>The text with %NAME% replaced by its value (unknown names are left as they are).</summary>
        public static string Expand(string text, Context c)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('%') < 0) return text ?? "";
            var map = All(c).ToDictionary(t => t.Item1, t => t.Item3, StringComparer.OrdinalIgnoreCase);
            return Regex.Replace(text, @"%([A-Za-z]+)%", m => { string v; return map.TryGetValue(m.Groups[1].Value, out v) ? v : m.Value; });
        }

        public static bool HasVariables(string text) { return !string.IsNullOrEmpty(text) && Regex.IsMatch(text, @"%[A-Za-z]+%"); }
    }
}
