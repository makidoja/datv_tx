using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DatvTx.Core
{
    /// <summary>The PC's CPU load (all cores) for the guide's %CPU% variable: Windows GetSystemTimes, Linux /proc/stat.</summary>
    public static class SysInfo
    {
        [StructLayout(LayoutKind.Sequential)] private struct FILETIME { public uint Low, High; public ulong V { get { return ((ulong)High << 32) | Low; } } }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        private static ulong _lastIdle, _lastTotal;
        private static double _last = double.NaN;
        private static DateTime _lastAt = DateTime.MinValue;
        private static readonly object Lock = new object();

        /// <summary>CPU load in percent since the previous call (at most once a second), NaN until known.</summary>
        public static double CpuPercent()
        {
            lock (Lock)
            {
                if ((DateTime.UtcNow - _lastAt).TotalSeconds < 1) return _last;
                ulong idle, total;
                if (!Sample(out idle, out total)) return double.NaN;
                if (_lastTotal != 0 && total > _lastTotal)
                    _last = Math.Max(0, Math.Min(100, 100.0 * (1 - (double)(idle - _lastIdle) / (total - _lastTotal))));
                _lastIdle = idle; _lastTotal = total; _lastAt = DateTime.UtcNow;
                return _last;
            }
        }

        private static bool Sample(out ulong idle, out ulong total)
        {
            idle = total = 0;
            try
            {
                if (Platform.IsWindows)
                {
                    FILETIME i, k, u;
                    if (!GetSystemTimes(out i, out k, out u)) return false;
                    idle = i.V; total = k.V + u.V;   // kernel time includes idle
                    return true;
                }
                string line = File.ReadLines("/proc/stat").FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
                if (line == null) return false;
                var v = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(x => ulong.Parse(x)).ToArray();
                idle = v[3] + (v.Length > 4 ? v[4] : 0);
                foreach (var x in v.Take(8)) total += x;
                return true;
            }
            catch { return false; }
        }
    }
}
