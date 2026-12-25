using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DatvTx.Core.Outputs
{
    /// <summary>
    /// Tasmota Wi-Fi relays / smart plugs as outputs, over their web API (http://IP/cm?cmnd=Power1%20On).
    /// Up to 4 devices, each "IP" or "IP:relay" (for multi-relay boards), listed on the OUTPUTS tab. A plug with
    /// energy monitoring also reports power and voltage (Status 8), shown beside the PA button. Idea from DG7NDV.
    /// </summary>
    public static class Tasmota
    {
        public const int Max = 4;
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public sealed class Device
        {
            public string Host; public int Relay = 1;
            public override string ToString() { return Host + (Relay != 1 ? " relay " + Relay : ""); }
        }

        /// <summary>Devices from "192.168.1.50, 192.168.1.51:2" (up to 4; blanks ignored).</summary>
        public static List<Device> Parse(string list)
        {
            var r = new List<Device>();
            foreach (var part0 in (list ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string part = part0.Trim();
                if (part.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) part = part.Substring(7);
                part = part.TrimEnd('/');
                if (part.Length == 0) continue;
                var d = new Device { Host = part };
                int colon = part.LastIndexOf(':');
                int relay;
                if (colon > 0 && int.TryParse(part.Substring(colon + 1), out relay) && relay >= 1 && relay <= 8) { d.Host = part.Substring(0, colon); d.Relay = relay; }
                r.Add(d);
                if (r.Count == Max) break;
            }
            return r;
        }

        /// <summary>Device n (1-4) from the settings, or null.</summary>
        public static Device Get(AppSettings s, int n)
        {
            var l = Parse(s.TasmotaDevices);
            return n >= 1 && n <= l.Count ? l[n - 1] : null;
        }

        private static string Url(AppSettings s, Device d, string cmnd)
        {
            string u = "http://" + d.Host + "/cm?";
            if (!string.IsNullOrWhiteSpace(s.TasmotaPassword))
                u += "user=" + Uri.EscapeDataString(string.IsNullOrWhiteSpace(s.TasmotaUser) ? "admin" : s.TasmotaUser.Trim()) + "&password=" + Uri.EscapeDataString(s.TasmotaPassword) + "&";
            return u + "cmnd=" + Uri.EscapeDataString(cmnd);
        }

        /// <summary>Switches the device; returns its new state as it reports it (null if it didn't answer clearly).</summary>
        public static async Task<bool?> SetAsync(AppSettings s, Device d, bool on)
        {
            string body = await Http.GetStringAsync(Url(s, d, "Power" + d.Relay + " " + (on ? "On" : "Off"))).ConfigureAwait(false);
            return State(body, d.Relay);
        }

        public static async Task<bool?> GetAsync(AppSettings s, Device d)
        {
            string body = await Http.GetStringAsync(Url(s, d, "Power" + d.Relay)).ConfigureAwait(false);
            return State(body, d.Relay);
        }

        /// <summary>{"POWER1":"ON"} or {"POWER":"ON"} -> true.</summary>
        public static bool? State(string json, int relay)
        {
            var m = Regex.Match(json ?? "", "\"POWER" + relay + "\"\\s*:\\s*\"(ON|OFF)\"", RegexOptions.IgnoreCase);
            if (!m.Success && relay == 1) m = Regex.Match(json ?? "", "\"POWER\"\\s*:\\s*\"(ON|OFF)\"", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            return m.Groups[1].Value.Equals("ON", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Power (W) and voltage (V) from an energy-monitoring plug, NaN when not reported.</summary>
        public static async Task<Tuple<double, double>> EnergyAsync(AppSettings s, Device d)
        {
            string body = await Http.GetStringAsync(Url(s, d, "Status 8")).ConfigureAwait(false);
            return Energy(body);
        }

        public static Tuple<double, double> Energy(string json)
        {
            Func<string, double> num = key =>
            {
                var m = Regex.Match(json ?? "", "\"" + key + "\"\\s*:\\s*\\[?\\s*(-?[0-9.]+)");
                double v;
                return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, Inv, out v) ? v : double.NaN;
            };
            return Tuple.Create(num("Power"), num("Voltage"));
        }
    }
}
