using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace DatvTx.Core
{
    /// <summary>
    /// Watches the PCR (programme clock reference) in the stream on its way to the radio (in the relay):
    /// <list type="bullet">
    /// <item>interval: time between PCRs (DVB: at most 40 ms; DATV-TX asks for 20 ms);</item>
    /// <item>accuracy: how far each PCR is from where it should be for its place in the stream at the channel's
    /// bitrate, after a straight-line fit (MPEG allows ±500 ns);</item>
    /// <item>clock: the PCR clock against the channel bitrate (MPEG allows ±30 ppm; it is what a wrong muxrate breaks);</item>
    /// <item>stream vs channel: how fast the PC makes the stream against the channel rate, by arrival time. Plus means
    /// the radio's queue slowly fills, minus that it slowly empties (the radio then pads). It follows the PC's clock.</item>
    /// </list>
    /// </summary>
    public sealed class PcrMonitor
    {
        private const int Ts = 188;
        private const double StartSkipS = 5;
        private const int Window = 3000;              // PCRs kept for the fit (about 60 s at 20 ms)
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly double _bps;                 // channel (muxer) rate, bit/s
        private readonly object _lock = new object();
        private long _bytes;                          // stream bytes seen so far
        private int _pcrPid = -1;
        private long _lastPcr = -1;                   // last PCR in 27 MHz ticks (unwrapped)
        private long _wrap;
        private long _firstPcr = -1, _firstBytes;
        private double _lastPcrPosSec = double.NaN;
        private readonly double[] _x = new double[Window], _y = new double[Window], _wall = new double[Window];
        private int _n, _head;
        private double _intSum, _intMax; private int _intCount;
        private double _firstWall = double.NaN;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public PcrMonitor(double channelBps) { _bps = channelBps > 0 ? channelBps : 1; }

        /// <summary>The longest PCR interval counted as good (DVB 40 ms; narrow signals send one every 100 ms on purpose).</summary>
        public double MaxIntervalMs = 40;

        public sealed class Result
        {
            public int Count;
            public double IntervalMs, IntervalMaxMs, AccuracyNs, ClockPpm = double.NaN, StreamPpm = double.NaN;
            public double Seconds;
            public double MaxIntervalMs = 40;
            public bool Good { get { return IntervalMaxMs <= MaxIntervalMs && AccuracyNs <= 500 && (double.IsNaN(ClockPpm) || Math.Abs(ClockPpm) <= 30); } }
            public string Line()
            {
                if (Count < 10) return "PCR  waiting for the stream...";
                return "PCR  every " + IntervalMs.ToString("0", Inv) + " ms (max " + IntervalMaxMs.ToString("0", Inv) + ")"
                    + "   accuracy ±" + Fmt(AccuracyNs) + "   clock " + Ppm(ClockPpm)
                    + (double.IsNaN(StreamPpm) ? "" : "   stream vs channel " + Ppm(StreamPpm));
            }
            private static string Fmt(double ns) { return ns >= 10000 ? (ns / 1000).ToString("0", Inv) + " µs" : ns.ToString("0", Inv) + " ns"; }
            private static string Ppm(double p) { return double.IsNaN(p) ? "-" : (p >= 0 ? "+" : "") + p.ToString(Math.Abs(p) < 10 ? "0.0" : "0", Inv) + " ppm"; }
        }

        /// <summary>Feeds TS packets (whole 188-byte packets) as they pass.</summary>
        public void Feed(byte[] b, int length)
        {
            double wall = _clock.Elapsed.TotalSeconds;
            lock (_lock)
            {
                for (int i = 0; i + Ts <= length; i += Ts)
                {
                    if (b[i] != 0x47) { _bytes += Ts; continue; }
                    int afc = (b[i + 3] >> 4) & 3;
                    if ((afc & 2) != 0 && b[i + 4] >= 7 && (b[i + 5] & 0x10) != 0)
                    {
                        int pid = ((b[i + 1] & 0x1F) << 8) | b[i + 2];
                        if (_pcrPid < 0) _pcrPid = pid;
                        if (pid == _pcrPid)
                        {
                            long basev = ((long)b[i + 6] << 25) | ((long)b[i + 7] << 17) | ((long)b[i + 8] << 9) | ((long)b[i + 9] << 1) | ((long)b[i + 10] >> 7);
                            long ext = ((b[i + 10] & 1) << 8) | b[i + 11];
                            long pcr = basev * 300 + ext;
                            // the PCR is for the byte holding its last bit: the 11th byte of this packet
                            Add(pcr, _bytes + 11, wall);
                        }
                    }
                    _bytes += Ts;
                }
            }
        }

        private void Add(long pcrRaw, long bytePos, double wall)
        {
            const long Modulus = (1L << 33) * 300;
            long pcr = pcrRaw + _wrap;
            if (_lastPcr >= 0 && pcr < _lastPcr - Modulus / 2) { _wrap += Modulus; pcr += Modulus; }
            if (_lastPcr >= 0 && pcr < _lastPcr) { Reset(); pcr = pcrRaw; }   // jumped back: start again
            if (_firstPcr < 0) { _firstPcr = pcr; _firstBytes = bytePos; _firstWall = wall; }
            double y = (pcr - _firstPcr) / 27e6;                      // PCR time
            double x = (bytePos - _firstBytes) * 8.0 / _bps;          // time by position at the channel rate
            if (!double.IsNaN(_lastPcrPosSec))
            {
                double d = (y - (_lastPcr - _firstPcr) / 27e6) * 1000;
                _intSum += d; _intCount++; if (d > _intMax) _intMax = d;
            }
            _lastPcr = pcr; _lastPcrPosSec = x;
            _x[_head] = x; _y[_head] = y; _wall[_head] = wall - _firstWall;
            _head = (_head + 1) % Window; if (_n < Window) _n++;
        }

        private void Reset()
        {
            _n = 0; _head = 0; _firstPcr = -1; _wrap = 0; _lastPcr = -1; _lastPcrPosSec = double.NaN;
            _intSum = 0; _intMax = 0; _intCount = 0; _firstWall = double.NaN;
        }

        /// <summary>The figures now (interval figures are since the last call).</summary>
        public Result Snapshot()
        {
            lock (_lock)
            {
                var r = new Result { Count = _n, MaxIntervalMs = MaxIntervalMs };
                if (_intCount > 0) { r.IntervalMs = _intSum / _intCount; r.IntervalMaxMs = _intMax; }
                _intSum = 0; _intMax = 0; _intCount = 0;
                if (_n < 10) return r;
                // PCR time against position: slope -1 = clock error, residuals = accuracy
                double sx = 0, sy = 0, sxx = 0, sxy = 0;
                for (int i = 0; i < _n; i++) { sx += _x[i]; sy += _y[i]; sxx += _x[i] * _x[i]; sxy += _x[i] * _y[i]; }
                double den = _n * sxx - sx * sx;
                double slope = den != 0 ? (_n * sxy - sx * sy) / den : 1;
                double icpt = (sy - slope * sx) / _n;
                double maxRes = 0, xmin = double.MaxValue, xmax = double.MinValue;
                for (int i = 0; i < _n; i++)
                {
                    double res = Math.Abs(_y[i] - (icpt + slope * _x[i]));
                    if (res > maxRes) maxRes = res;
                    if (_x[i] < xmin) xmin = _x[i]; if (_x[i] > xmax) xmax = _x[i];
                }
                r.AccuracyNs = maxRes * 1e9;
                r.Seconds = xmax - xmin;
                if (r.Seconds >= 5) r.ClockPpm = (slope - 1) * 1e6;
                // stream rate against the channel: position time against arrival time (needs 30 s to settle)
                if (r.Seconds >= 30)
                {
                    // FFmpeg starts with a burst (it reads ahead about half a second): leave out the first 5 s
                    double wx = 0, wy = 0, wxx = 0, wxy = 0; int m = 0;
                    for (int i = 0; i < _n; i++)
                    {
                        if (_wall[i] < StartSkipS) continue;
                        m++; wx += _wall[i]; wy += _x[i]; wxx += _wall[i] * _wall[i]; wxy += _wall[i] * _x[i];
                    }
                    double wd = m * wxx - wx * wx;
                    if (m >= 10 && wd != 0) r.StreamPpm = ((m * wxy - wx * wy) / wd - 1) * 1e6;
                }
                return r;
            }
        }
    }
}
