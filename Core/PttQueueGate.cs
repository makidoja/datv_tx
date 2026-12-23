using System;

namespace DatvTx.Core
{
    /// <summary>
    /// Decides when to switch PTT on for a Pluto running F5OEO's modulator (Tezuka, and the MQTT firmware it shares
    /// its pluto_stream with). While the TX is muted the modulator keeps queueing DVB-S2 frames from the encoder until
    /// its queue is full (100 frames), throws them away and starts again; unmuting does not clear it. Whatever is
    /// queued at that moment then delays the picture (up to about 10 s at 333 kS, longer at low symbol rates) and only
    /// shrinks over minutes. So PTT goes on just after the queue has been emptied. The radio reports the queue level
    /// (dt/pluto/&lt;call&gt;/tx/dvbs2/queue) about once a second. Found by DH1RK (OpenTransmitter).
    /// Only a reported level opens the gate, never a guess: too early means a nearly full queue.
    /// </summary>
    public sealed class PttQueueGate
    {
        public enum Result { Wait, Empty, JustEmptied, NotFilling, NoReports, TimedOut }

        public const double NearlyEmptyFrames = 1;
        public const double MaxReportAgeSeconds = 3;
        public const double NotFillingSeconds = 5;
        public const double TimeoutSeconds = 180;
        private const double QueueFrames = 100;

        private readonly DateTime _start;
        private double _last = double.NaN;
        private DateTime _lastAt = DateTime.MinValue;
        private DateTime _changed;

        /// <summary>Estimated seconds until the queue next empties (for display), or null while unknown.</summary>
        public double? EtaSeconds { get; private set; }

        public PttQueueGate(DateTime nowUtc) { _start = _changed = nowUtc; }

        /// <param name="level">last reported queue level in frames (NaN = never reported)</param>
        /// <param name="levelAt">when it was reported (a new time = a new report)</param>
        public Result Check(double level, DateTime levelAt, DateTime nowUtc)
        {
            double waited = (nowUtc - _start).TotalSeconds;
            if (waited >= TimeoutSeconds) return Result.TimedOut;
            if (double.IsNaN(level) || (nowUtc - levelAt).TotalSeconds > MaxReportAgeSeconds)
                return waited >= MaxReportAgeSeconds ? Result.NoReports : Result.Wait;

            if (levelAt != _lastAt)
            {
                if (level <= NearlyEmptyFrames) return Result.Empty;
                // Muted, the modulator takes nothing out: a lower level means the queue was just thrown away.
                if (!double.IsNaN(_last) && level < _last) return Result.JustEmptied;
                if (level != _last)
                {
                    double dt = (levelAt - _lastAt).TotalSeconds;
                    if (!double.IsNaN(_last) && dt > 0 && level > _last)
                        EtaSeconds = (QueueFrames - level) / ((level - _last) / dt);
                    _changed = nowUtc;
                }
                _last = level;
                _lastAt = levelAt;
            }
            return (nowUtc - _changed).TotalSeconds >= NotFillingSeconds ? Result.NotFilling : Result.Wait;
        }
    }
}
