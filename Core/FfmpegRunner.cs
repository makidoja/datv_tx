using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DatvTx.Core
{
    public class EncoderStats
    {
        public long Frame;
        public double Fps;
        public string Bitrate = "";
        /// <summary>Output bitrate over the last few seconds of stream time in kbit/s, NaN until known.</summary>
        public double BitrateK = double.NaN;
        public string Speed = "";
        public int Dropped;
        /// <summary>Current speed over the last few seconds (1.0 = real time); NaN until known.</summary>
        public double SpeedNow = double.NaN;
        /// <summary>Seconds since the first progress line.</summary>
        public double Elapsed;
    }

    /// <summary>Runs ffmpeg as a child process and reports progress.</summary>
    public class FfmpegRunner : IDisposable
    {
        private Process _proc;
        private static readonly Regex StatsRx = new Regex(@"frame=\s*(\d+)\s+fps=\s*([\d.]+).*?bitrate=\s*(\S+).*?speed=\s*(\S+)", RegexOptions.Compiled);
        private static readonly Regex DropRx = new Regex(@"drop=\s*(\d+)", RegexOptions.Compiled);
        private static readonly Regex SizeRx = new Regex(@"size=\s*(\d+)\s*(KiB|kB|MiB|MB|B)", RegexOptions.Compiled);
        private static readonly Regex TimeRx = new Regex(@"time=\s*(-?)(\d+):(\d+):([\d.]+)", RegexOptions.Compiled);

        // ffmpeg prints averages since the start, which read low for a long time after the slow
        // device start-up. Keep recent samples and report rates over the last ~3 seconds instead.
        private struct Sample { public double Wall, Media, Bytes; public long Frame; }
        private readonly Queue<Sample> _window = new Queue<Sample>();
        private readonly Stopwatch _clock = new Stopwatch();
        private const double WindowSeconds = 3.0;

        public event Action<string> Log;
        public event Action<EncoderStats> Stats;
        public event Action<int> Exited;
        /// <summary>The audio peak in dBFS (after the Audio level, before the limiter), several times a second.</summary>
        public event Action<double> AudioPeak;

        private static readonly Regex PeakRx = new Regex(@"lavfi\.astats\.Overall\.Peak_level=(-?inf|-?[\d.]+)", RegexOptions.Compiled);

        public bool IsRunning { get { return _proc != null && !_proc.HasExited; } }

        /// <summary>Self-test: end the encoder abruptly, as a crash would.</summary>
        public void KillForTest() { try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { } }

        public void Start(string exe, string args)
        {
            if (IsRunning) throw new InvalidOperationException("Encoder already running.");
            if (!File.Exists(exe)) throw new FileNotFoundException("ffmpeg not found. Set the FFmpeg folder in Settings.", exe);

            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                RedirectStandardInput = true,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
            _window.Clear();
            _clock.Reset();
            _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _proc.ErrorDataReceived += (s, e) => { if (e.Data != null) HandleLine(e.Data); };
            _proc.OutputDataReceived += (s, e) => { if (e.Data != null) RaiseLog(e.Data); };
            _proc.Exited += (s, e) =>
            {
                int code = 0;
                try { code = ((Process)s).ExitCode; } catch { }
                var h = Exited; if (h != null) h(code);
            };
            _proc.Start();
            _proc.BeginErrorReadLine();
            _proc.BeginOutputReadLine();
        }

        private void HandleLine(string line)
        {
            // The audio meter's lines (several a second): to the meter, not the log.
            if (line.IndexOf("Parsed_ametadata", StringComparison.Ordinal) >= 0)
            {
                var pk = PeakRx.Match(line);
                if (pk.Success)
                {
                    double db = pk.Groups[1].Value.EndsWith("inf", StringComparison.Ordinal) ? -120 :
                        double.Parse(pk.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    var h = AudioPeak; if (h != null) h(db);
                }
                return;
            }
            var m = StatsRx.Match(line);
            if (m.Success)
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                var st = new EncoderStats
                {
                    Frame = long.Parse(m.Groups[1].Value),
                    Fps = double.Parse(m.Groups[2].Value, inv),
                    Bitrate = m.Groups[3].Value,
                    Speed = m.Groups[4].Value
                };
                var d = DropRx.Match(line);
                if (d.Success) st.Dropped = int.Parse(d.Groups[1].Value);

                var tm = TimeRx.Match(line);
                var sz = SizeRx.Match(line);
                if (tm.Success && tm.Groups[1].Value != "-")
                {
                    if (!_clock.IsRunning) _clock.Start();
                    double media = int.Parse(tm.Groups[2].Value) * 3600 + int.Parse(tm.Groups[3].Value) * 60 + double.Parse(tm.Groups[4].Value, inv);
                    double bytes = double.NaN;
                    if (sz.Success)
                    {
                        double mult = sz.Groups[2].Value == "KiB" ? 1024 : sz.Groups[2].Value == "kB" ? 1000 : sz.Groups[2].Value == "MiB" ? 1048576 : sz.Groups[2].Value == "MB" ? 1e6 : 1;
                        bytes = double.Parse(sz.Groups[1].Value, inv) * mult;
                    }
                    var now = new Sample { Wall = _clock.Elapsed.TotalSeconds, Media = media, Bytes = bytes, Frame = st.Frame };
                    _window.Enqueue(now);
                    while (_window.Count > 2 && now.Wall - _window.Peek().Wall > WindowSeconds) _window.Dequeue();
                    st.Elapsed = now.Wall;
                    var first = _window.Peek();
                    double dw = now.Wall - first.Wall;
                    if (dw >= 1.0)
                    {
                        st.Fps = (now.Frame - first.Frame) / dw;
                        st.SpeedNow = (now.Media - first.Media) / dw;
                        st.Speed = st.SpeedNow.ToString("0.00", inv) + "x";
                        double dm = now.Media - first.Media;
                        if (!double.IsNaN(bytes) && !double.IsNaN(first.Bytes) && dm > 0.5)
                        {
                            st.BitrateK = (now.Bytes - first.Bytes) * 8 / dm / 1000;
                            st.Bitrate = st.BitrateK.ToString("0.0", inv) + "kbits/s";
                        }
                    }
                }
                var h = Stats; if (h != null) h(st);
                return;
            }
            RaiseLog(line);
        }

        private void RaiseLog(string line) { var h = Log; if (h != null) h(line); }

        /// <summary>Asks ffmpeg to quit cleanly ('q'), then kills it if it does not exit.</summary>
        public async Task StopAsync()
        {
            var p = _proc;
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    try { p.StandardInput.Write("q"); p.StandardInput.Flush(); } catch { }
                    await Task.Run(() => p.WaitForExit(3000));
                    if (!p.HasExited) p.Kill();
                }
            }
            catch { }
            _proc = null;
        }

        public void Dispose()
        {
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }
            _proc = null;
        }

        // ------------------------------------------------------------------
        // DirectShow device discovery: ffmpeg -list_devices true -f dshow -i dummy
        // ------------------------------------------------------------------
        public static Task<Tuple<List<string>, List<string>>> ListDirectShowDevicesAsync(string ffmpegExe)
        {
            if (!Platform.IsWindows)
                return Task.Run(() => Tuple.Create(Platform.LinuxVideoDevices(), Platform.LinuxAudioDevices()));
            return Task.Run(() =>
            {
                var video = new List<string>();
                var audio = new List<string>();
                if (!File.Exists(ffmpegExe)) return Tuple.Create(video, audio);

                var psi = new ProcessStartInfo(ffmpegExe, "-hide_banner -list_devices true -f dshow -i dummy")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                string text;
                using (var p = Process.Start(psi))
                {
                    text = p.StandardError.ReadToEnd();
                    p.WaitForExit(5000);
                }

                // Newer ffmpeg: [dshow @ ...] "Name" (video)
                // Older ffmpeg: section headers "DirectShow video devices" / "DirectShow audio devices"
                List<string> section = null;
                // A device that is both (a capture card, some virtual devices) shows as "(audio, video)".
                var nameRx = new Regex("\"([^\"]+)\"(\\s*\\(((?:video|audio|none)(?:\\s*,\\s*(?:video|audio))?)\\))?");
                foreach (var raw in text.Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.IndexOf("DirectShow video devices", StringComparison.OrdinalIgnoreCase) >= 0) { section = video; continue; }
                    if (line.IndexOf("DirectShow audio devices", StringComparison.OrdinalIgnoreCase) >= 0) { section = audio; continue; }
                    if (line.IndexOf("Alternative name", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var m = nameRx.Match(line);
                    if (!m.Success) continue;
                    string name = m.Groups[1].Value;
                    string kind = m.Groups[3].Value;
                    if (kind == "none") continue;
                    bool isVideo = kind.Contains("video"), isAudio = kind.Contains("audio");
                    if (isVideo && !video.Contains(name)) video.Add(name);
                    if (isAudio && !audio.Contains(name)) audio.Add(name);
                    if (!isVideo && !isAudio && section != null && !section.Contains(name)) section.Add(name);
                }
                return Tuple.Create(video, audio);
            });
        }
    }
}
