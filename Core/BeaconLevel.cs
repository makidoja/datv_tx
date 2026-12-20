using System;

namespace DatvTx.Core
{
    /// <summary>
    /// QO-100 signal level against the beacon (dBb), judged on the value as shown (one decimal place):
    /// -0.5 dBb or more is over power (red), -0.9 to -0.6 is a warning (amber), -1.0 or less is fine (green).
    /// </summary>
    public static class BeaconLevel
    {
        public enum State { Ok, Warn, Over }

        public static State Of(double dbb)
        {
            if (double.IsNaN(dbb)) return State.Ok;
            double r = Math.Round(dbb, 1, MidpointRounding.AwayFromZero);
            if (r >= -0.5) return State.Over;
            if (r >= -0.9) return State.Warn;
            return State.Ok;
        }

        public static bool IsOver(double dbb) { return !double.IsNaN(dbb) && Of(dbb) == State.Over; }
    }
}
