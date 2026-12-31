using System;
using System.Collections.Generic;

namespace DatvTx.Core
{
    /// <summary>
    /// Is a QO-100 wideband channel already in use? Judged on the last few seconds of the BATC spectrum (918 points over
    /// 10490.5 - 10499.5 MHz, 3276.8 units per dB), averaged so a single noisy frame can't decide it. The windows feed it
    /// (on the feed's thread); the controller asks it just before PTT goes on. Idea from DH1RK's OpenTransmitter.
    /// </summary>
    public sealed class ChannelGuard
    {
        public enum State { NotQo100, NoData, Clear, Busy }

        public struct Result
        {
            public State State;
            /// <summary>Highest level found on the channel over the noise, dB (NaN = not measured).</summary>
            public double OverNoiseDb;
        }

        public const double StartMHz = 10490.5, SpanMHz = 9.0, UnitsPerDb = 3276.8, UplinkOffsetMHz = 8089.5;
        /// <summary>Frames this old still count; with none this new the spectrum is "not available".</summary>
        public const double AverageSeconds = 3, StaleSeconds = 5;
        /// <summary>
        /// The part of the signal looked at, as a share of its symbol rate. Less than all of it: 500 KS channels are
        /// 500 kHz apart, so a neighbour in its own channel slopes into the outer edge.
        /// </summary>
        private const double WindowShare = 0.84;
        /// <summary>A signal running in from the side counts once it covers this share of the window.</summary>
        private const double EdgeShare = 0.15;

        private struct Frame { public DateTime At; public ushort[] D; }
        private readonly List<Frame> _frames = new List<Frame>();
        private readonly object _lock = new object();

        /// <param name="d">one spectrum frame (kept, so not to be changed afterwards)</param>
        public void Feed(ushort[] d, DateTime nowUtc)
        {
            if (d == null || d.Length < 256) return;
            lock (_lock)
            {
                if (_frames.Count > 0 && _frames[0].D.Length != d.Length) _frames.Clear();
                _frames.Add(new Frame { At = nowUtc, D = d });
                _frames.RemoveAll(f => (nowUtc - f.At).TotalSeconds > StaleSeconds);
            }
        }

        /// <summary>Where DATV stations transmit: the wideband transponder without the beacon.</summary>
        public static bool InBand(double downlinkMHz) { return downlinkMHz >= 10492.4 && downlinkMHz <= 10499.6; }

        /// <param name="thresholdDb">this far over the noise is a signal</param>
        public Result Check(double downlinkMHz, int srKs, double thresholdDb, DateTime nowUtc)
        {
            var r = new Result { State = State.NotQo100, OverNoiseDb = double.NaN };
            if (srKs <= 0 || !InBand(downlinkMHz)) return r;

            double[] avg = null;
            lock (_lock)
            {
                // the newest frame, and those up to 3 s before it
                DateTime newest = _frames.Count > 0 ? _frames[_frames.Count - 1].At : DateTime.MinValue;
                if (_frames.Count == 0 || (nowUtc - newest).TotalSeconds > StaleSeconds) { r.State = State.NoData; return r; }
                int n = 0;
                foreach (var f in _frames)
                {
                    if ((newest - f.At).TotalSeconds > AverageSeconds) continue;
                    if (avg == null) avg = new double[f.D.Length];
                    for (int i = 0; i < avg.Length; i++) avg[i] += f.D[i];
                    n++;
                }
                for (int i = 0; i < avg.Length; i++) avg[i] /= n;
            }

            int last = avg.Length - 1;
            Func<double, int> bin = mhz => Math.Max(0, Math.Min(last, (int)Math.Round((mhz - StartMHz) / SpanMHz * last)));

            // Noise: the quiet tenth of the band without the beacon and the outer edges (low even on a busy evening).
            int lo = bin(10492.5), hi = bin(10499.4);
            var sorted = new double[hi - lo + 1];
            Array.Copy(avg, lo, sorted, 0, sorted.Length);
            Array.Sort(sorted);
            double noise = sorted[sorted.Length / 10];
            // No signal in the feed at all (the ground station's receiver is off): nothing can be said.
            if (noise <= 0) { r.State = State.NoData; return r; }
            double limit = noise + thresholdDb * UnitsPerDb;

            double half = Math.Max(srKs / 1000.0 * WindowShare / 2, SpanMHz / last);   // at least 3 points
            int a = bin(downlinkMHz - half), b = bin(downlinkMHz + half);
            int edgeRun = Math.Max(2, (int)Math.Ceiling((b - a + 1) * EdgeShare));
            double top = double.MinValue;
            for (int i = a; i <= b; i++) top = Math.Max(top, avg[i]);
            r.OverNoiseDb = (top - noise) / UnitsPerDb;

            r.State = State.Clear;
            for (int i = a; i <= b; i++)
            {
                if (avg[i] < limit) continue;
                int j = i;
                while (j < b && avg[j + 1] >= limit) j++;
                bool atEdge = i == a || j == b;
                // Two points together: a narrow signal (25 KS is about three wide), not one stray point.
                if (j - i + 1 >= (atEdge ? edgeRun : 2)) { r.State = State.Busy; return r; }
                i = j;
            }
            return r;
        }

        /// <summary>
        /// Text for a signal too wide for the band plan's narrow section (over 333 KS reaching above 10497 MHz), or null.
        /// </summary>
        public static string WideWarning(double downlinkMHz, int srKs)
        {
            if (srKs <= QoBandPlan.NarrowMaxKs || !InBand(downlinkMHz)) return null;
            if (downlinkMHz + srKs / 2000.0 <= QoBandPlan.NarrowStartMHz + 0.01) return null;   // 500 KS on 10496.75 is a band plan channel
            return srKs + " KS is too wide here: above 10497 MHz the QO-100 band plan is for " + QoBandPlan.NarrowMaxKs + " KS and below";
        }
    }
}
