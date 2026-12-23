using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DatvTx.Core
{
    /// <summary>
    /// One line on the TRANSMIT panel from what a Pluto (Tezuka or F5OEO MQTT firmware) reports while running:
    /// its frame queue, TX underflows (the modulator ran out of stream), TS continuity errors (stream packets lost on
    /// the way) and temperature. Rising underflows or CC errors usually mean the network or the PC can't keep up,
    /// so the line turns red while they are rising.
    /// </summary>
    public sealed class RadioHealth
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>How long a rise keeps the line red.</summary>
        public const double BadSeconds = 10;

        private readonly Dictionary<string, double> _last = new Dictionary<string, double>();
        private readonly Queue<DateTime> _ccEvents = new Queue<DateTime>();
        private DateTime _lastUnderflowRise = DateTime.MinValue, _lastCcRise = DateTime.MinValue;

        public string Text { get; private set; }
        public bool Bad { get; private set; }
        public string Problem { get; private set; }

        public void Reset()
        {
            _last.Clear(); _ccEvents.Clear();
            _lastUnderflowRise = _lastCcRise = DateTime.MinValue;
            Text = null; Bad = false; Problem = null;
        }

        private static bool Num(IDictionary<string, string> t, string key, out double v)
        {
            v = double.NaN;
            string s;
            if (!t.TryGetValue(key, out s) || s == null) return false;
            s = s.Trim();
            int i = 0;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == '-' || s[i] == '+' || s[i] == 'e' || s[i] == 'E')) i++;
            return i > 0 && double.TryParse(s.Substring(0, i), NumberStyles.Float, Inv, out v);
        }

        /// <summary>True when the counter under <paramref name="key"/> went up since the last call.</summary>
        private bool Rose(IDictionary<string, string> t, string key, out double v)
        {
            if (!Num(t, key, out v)) return false;
            double prev;
            bool rose = _last.TryGetValue(key, out prev) && v > prev;
            _last[key] = v;
            return rose;
        }

        /// <summary>Works out the line from the radio's telemetry (call every UI tick while running).</summary>
        public void Update(IDictionary<string, string> t, DateTime now)
        {
            var parts = new List<string>();
            double v;

            if (Num(t, "tx/dvbs2/queue", out v)) parts.Add("queue " + v.ToString("0", Inv));

            double uf = double.NaN;
            bool ufRose = false;
            foreach (var k in new[] { "tezuka/tx/underflow", "tx/underflow" })
                if (t.ContainsKey(k)) { ufRose |= Rose(t, k, out uf); break; }
            if (ufRose) _lastUnderflowRise = now;
            if (!double.IsNaN(uf)) parts.Add("underflows " + uf.ToString("0", Inv));

            bool ccKnown = false, ccRose = false;
            foreach (var k in new[] { "tx/dvbs2/ts/ccerror", "tx/dvbs/ts/ccerror" })
                if (t.ContainsKey(k)) { double c; ccRose |= Rose(t, k, out c); ccKnown = true; }
            if (ccRose) { _lastCcRise = now; _ccEvents.Enqueue(now); }
            while (_ccEvents.Count > 0 && (now - _ccEvents.Peek()).TotalSeconds > 60) _ccEvents.Dequeue();
            if (ccKnown) parts.Add("CC errors " + _ccEvents.Count + "/min");

            double temp;
            if (Num(t, "tezuka/main/temp", out temp) || Num(t, "system/temperature", out temp) || Num(t, "tezuka/main/fpga_temp", out temp))
            {
                if (temp > 1000) temp /= 1000;   // some boards report millidegrees
                parts.Add(temp.ToString("0", Inv) + "°C");
            }

            bool ufBad = (now - _lastUnderflowRise).TotalSeconds < BadSeconds;
            bool ccBad = (now - _lastCcRise).TotalSeconds < BadSeconds;
            Bad = ufBad || ccBad;
            Problem = ufBad ? "Radio underflows - stream not arriving fast enough (network / PC)"
                    : ccBad ? "Stream packets lost on the way to the radio (network)" : null;
            Text = parts.Count > 0 ? "Radio  " + string.Join("   ", parts) : null;
        }
    }
}
