using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DatvTx.Core
{
    /// <summary>
    /// Writes the day's log file (…/logs/datvtx-YYYY-MM-DD.log, kept 14 days) on a background thread, in batches,
    /// so a burst of FFmpeg messages never holds up the window.
    /// </summary>
    public sealed class LogSink : IDisposable
    {
        private readonly string _folder, _banner;
        private readonly BlockingCollection<string> _q = new BlockingCollection<string>(new ConcurrentQueue<string>(), 20000);
        private readonly Thread _thread;

        public LogSink(string folder, string banner)
        {
            _folder = folder;
            _banner = banner;
            _thread = new Thread(Run) { IsBackground = true, Name = "LogSink" };
            _thread.Start();
        }

        /// <summary>Queues a line (already timestamped by the caller or not); never blocks.</summary>
        public void Write(string line)
        {
            if (line == null || _q.IsAddingCompleted) return;
            try { _q.TryAdd(DateTime.Now.ToString("HH:mm:ss ") + line); } catch (InvalidOperationException) { }
        }

        private void Run()
        {
            try
            {
                Directory.CreateDirectory(_folder);
                foreach (var f in Directory.GetFiles(_folder, "datvtx-*.log"))
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) { try { File.Delete(f); } catch { } }
            }
            catch { }
            bool bannerDone = false;
            var sb = new StringBuilder();
            while (!_q.IsCompleted)
            {
                string first;
                try { if (!_q.TryTake(out first, 500)) continue; }
                catch (InvalidOperationException) { break; }
                sb.Clear();
                if (!bannerDone) { sb.Append(Environment.NewLine).Append(_banner).Append(Environment.NewLine); bannerDone = true; }
                sb.Append(first).Append(Environment.NewLine);
                string more;
                while (sb.Length < 256 * 1024 && _q.TryTake(out more)) sb.Append(more).Append(Environment.NewLine);
                try { File.AppendAllText(Path.Combine(_folder, "datvtx-" + DateTime.Now.ToString("yyyy-MM-dd") + ".log"), sb.ToString()); }
                catch { }
            }
        }

        /// <summary>Writes what is queued (up to 2 s) and stops.</summary>
        public void Dispose()
        {
            _q.CompleteAdding();
            try { _thread.Join(2000); } catch { }
        }
    }

    /// <summary>
    /// Collapses FFmpeg messages that repeat with only the numbers changing (e.g. x265 "VBV underflow"):
    /// the first is shown, the rest are counted and reported as one line when something else is logged,
    /// or every 30 s while they keep coming.
    /// </summary>
    public sealed class RepeatFilter
    {
        private static readonly Regex Digits = new Regex(@"-?\d+(\.\d+)?", RegexOptions.Compiled);
        private string _key;
        private int _count;
        private DateTime _since;

        /// <summary>Returns the lines to show for <paramref name="line"/> (0, 1 or 2).</summary>
        public IEnumerable<string> Filter(string line)
        {
            string key = Digits.Replace(line ?? "", "#");
            var now = DateTime.UtcNow;
            if (key == _key)
            {
                _count++;
                if ((now - _since).TotalSeconds >= 30) { var s = Summary(); _count = 0; _since = now; if (s != null) yield return s; }
                yield break;
            }
            var done = Summary();
            if (done != null) yield return done;
            _key = key; _count = 0; _since = now;
            yield return line;
        }

        /// <summary>Report anything still counted (e.g. when the encoder stops).</summary>
        public string Flush() { var s = Summary(); _count = 0; _key = null; return s; }

        private string Summary()
        {
            if (_count <= 0) return null;
            return "  (that message repeated " + _count + " more time" + (_count == 1 ? "" : "s") + ")";
        }
    }
}
