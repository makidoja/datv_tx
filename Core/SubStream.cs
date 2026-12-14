using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace DatvTx.Core
{
    /// <summary>
    /// A small, separate re-encode of the outgoing stream for remote viewing (Home Assistant, VLC, a phone):
    /// FFmpeg reads the copy of the transport stream DATV-TX already makes for the monitor, scales it down and
    /// publishes it over RTSP to the bundled MediaMTX server (rtsp://&lt;this PC&gt;:8554/datvtx) or to a server
    /// the user gives. It never touches what goes to the radio. FFmpeg is restarted if it stops while wanted.
    /// </summary>
    public sealed class SubStream : IDisposable
    {
        private readonly AppSettings _s;
        private readonly Action<string> _log;
        private Process _ff, _mtx;
        private Thread _watch;
        private volatile bool _want;
        private string _input;
        private Av1.Av1MonitorBridge _bridge;
        private readonly object _gate = new object();

        public SubStream(AppSettings s, Action<string> log) { _s = s; _log = log; }

        public bool Running { get { return _want; } }

        public static string MediaMtxExe
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mediamtx", Platform.Exe("mediamtx")); }
        }

        /// <summary>Where it is published (what FFmpeg sends to).</summary>
        public string PublishUrl
        {
            get
            {
                string u = (_s.SubStreamServer ?? "").Trim();
                if (u.Length > 0) return u;
                return "rtsp://127.0.0.1:" + _s.SubStreamRtspPort.ToString(CultureInfo.InvariantCulture) + "/" + PathName;
            }
        }

        private string PathName { get { string p = (_s.SubStreamPath ?? "").Trim().Trim('/'); return p.Length == 0 ? "datvtx" : p; } }

        /// <summary>The address to give Home Assistant / VLC.</summary>
        public string ViewUrl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_s.SubStreamServer)) return _s.SubStreamServer.Trim();
                return "rtsp://" + LocalAddress() + ":" + _s.SubStreamRtspPort.ToString(CultureInfo.InvariantCulture) + "/" + PathName;
            }
        }

        public static string LocalAddress()
        {
            try
            {
                using (var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    u.Connect("192.0.2.1", 9);   // no packet is sent; picks the LAN interface
                    return ((IPEndPoint)u.LocalEndPoint).Address.ToString();
                }
            }
            catch { return "127.0.0.1"; }
        }

        /// <summary>Starts reading <paramref name="tsUdpUrl"/> (the monitor copy). AV1 goes through DH1RK's converter first.</summary>
        public void Start(string tsUdpUrl, bool av1)
        {
            Stop();
            lock (_gate)
            {
                _want = true;
                _input = tsUdpUrl;
                if (av1)
                {
                    string host; int port;
                    if (StreamRelay.TryParseUdp(tsUdpUrl, out host, out port))
                    {
                        try
                        {
                            var b = new Av1.Av1MonitorBridge(host, port);
                            b.Start();
                            _bridge = b;
                            _input = b.PlayerUrl;
                        }
                        catch (Exception ex) { _log("Sub-stream: AV1 converter unavailable (" + ex.Message + ")."); }
                    }
                }
                if (string.IsNullOrWhiteSpace(_s.SubStreamServer)) StartMediaMtx();
            }
            _watch = new Thread(Watch) { IsBackground = true, Name = "SubStream" };
            _watch.Start();
            _log("Sub-stream on: " + ViewUrl + " (" + _s.SubStreamCodec + " " + _s.SubStreamWidth + "x" + _s.SubStreamHeight
                 + " " + _s.SubStreamFps.ToString(CultureInfo.InvariantCulture) + " fps " + _s.SubStreamBitrateK + " kb/s).");
        }

        private void StartMediaMtx()
        {
            if (_mtx != null) return;
            string exe = MediaMtxExe;
            if (!File.Exists(exe)) { _log("Sub-stream: MediaMTX is not installed with DATV-TX (" + exe + "); set Settings → Sub-stream → Server to your own RTSP server."); return; }
            string dir = Path.Combine(Path.GetTempPath(), "datvtx-mediamtx");
            Directory.CreateDirectory(dir);
            string yml = Path.Combine(dir, "mediamtx.yml");
            File.WriteAllText(yml, MediaMtxConfig(_s.SubStreamRtspPort), new UTF8Encoding(false));
            var psi = new ProcessStartInfo(exe, "\"" + yml + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir
            };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            DataReceivedEventHandler h = (o, e) => { if (!string.IsNullOrWhiteSpace(e.Data) && !e.Data.Contains("[MoQ]") && (e.Data.Contains("ERR") || e.Data.Contains("WAR"))) _log("MediaMTX: " + e.Data.Trim()); };
            p.OutputDataReceived += h; p.ErrorDataReceived += h;
            p.Start();
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            _mtx = p;
            Thread.Sleep(700);   // let it open the port before FFmpeg connects
        }

        /// <summary>RTSP only, over TCP (one port to open in a firewall); everything else in MediaMTX off.</summary>
        public static string MediaMtxConfig(int rtspPort)
        {
            return "logLevel: warn\n"
                 + "rtsp: yes\n"
                 + "rtspAddress: :" + rtspPort.ToString(CultureInfo.InvariantCulture) + "\n"
                 + "rtspTransports: [tcp]\n"
                 + "rtmp: no\nhls: no\nwebrtc: no\nsrt: no\napi: no\nmetrics: no\npprof: no\nplayback: no\n"
                 + "paths:\n  all_others:\n";
        }

        public string BuildArgs(string input)
        {
            var inv = CultureInfo.InvariantCulture;
            var a = new StringBuilder("-hide_banner -loglevel error -nostdin ");
            if (input.StartsWith("udp://", StringComparison.OrdinalIgnoreCase))
                input += (input.Contains("?") ? "&" : "?") + "fifo_size=5000000&overrun_nonfatal=1";
            a.Append("-fflags +genpts+discardcorrupt -i \"").Append(input).Append("\" ");
            a.Append("-map 0:v:0 ");
            if (_s.SubStreamAudio) a.Append("-map 0:a:0? ");
            double fps = Math.Max(1, Math.Min(60, _s.SubStreamFps));
            a.Append("-vf \"fps=").Append(fps.ToString("0.###", inv)).Append(",scale=")
             .Append(Math.Max(64, _s.SubStreamWidth)).Append(':').Append(Math.Max(64, _s.SubStreamHeight))
             .Append(":force_original_aspect_ratio=decrease,pad=ceil(iw/2)*2:ceil(ih/2)*2\" ");
            string codec = string.IsNullOrWhiteSpace(_s.SubStreamCodec) ? "libx264" : _s.SubStreamCodec.Trim();
            int k = Math.Max(50, _s.SubStreamBitrateK);
            int gop = (int)Math.Round(fps * 2);
            a.Append("-c:v ").Append(codec).Append(' ');
            switch (codec)
            {
                case "libx264": a.Append("-preset veryfast -tune zerolatency -profile:v main -pix_fmt yuv420p "); break;
                case "libx265": a.Append("-preset veryfast -tune zerolatency -pix_fmt yuv420p "); break;
                case "h264_nvenc": case "hevc_nvenc": a.Append("-preset p3 -tune ll -zerolatency 1 -bf 0 "); break;
                case "h264_qsv": case "hevc_qsv": a.Append("-preset veryfast "); break;
                case "h264_amf": case "hevc_amf": a.Append("-usage lowlatency "); break;
            }
            a.Append("-b:v ").Append(k).Append("k -maxrate ").Append(k).Append("k -bufsize ").Append(k).Append("k -g ").Append(gop).Append(' ');
            if (_s.SubStreamAudio) a.Append("-c:a aac -b:a 48k -ar 48000 -ac 1 ");
            string url = PublishUrl;
            if (url.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase)) a.Append("-f rtsp -rtsp_transport tcp ");
            else if (url.StartsWith("rtmp", StringComparison.OrdinalIgnoreCase)) a.Append("-f flv ");
            else if (url.StartsWith("rtp:", StringComparison.OrdinalIgnoreCase)) a.Append("-f rtp_mpegts ");
            else a.Append("-f mpegts ");
            a.Append('"').Append(url).Append('"');
            return a.ToString();
        }

        private void Watch()
        {
            int fails = 0;
            while (_want)
            {
                Process p;
                lock (_gate)
                {
                    if (!_want) break;
                    var psi = new ProcessStartInfo(_s.FfmpegExeFor(_s.SubStreamCodec), BuildArgs(_input))
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
                    };
                    p = new Process { StartInfo = psi };
                    string last = null;
                    p.ErrorDataReceived += (o, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) last = e.Data.Trim(); };
                    try { p.Start(); p.BeginErrorReadLine(); p.BeginOutputReadLine(); }
                    catch (Exception ex) { _log("Sub-stream: can't start FFmpeg (" + ex.Message + ")."); _want = false; break; }
                    _ff = p;
                    var started = DateTime.UtcNow;
                    Monitor.Exit(_gate);
                    try { p.WaitForExit(); } finally { Monitor.Enter(_gate); }
                    _ff = null;
                    if (!_want) break;
                    fails = (DateTime.UtcNow - started).TotalSeconds > 30 ? 1 : fails + 1;
                    if (fails <= 3 || fails % 20 == 0) _log("Sub-stream: FFmpeg stopped" + (last != null ? " (" + last + ")" : "") + "; restarting.");
                }
                for (int i = 0; i < 30 && _want; i++) Thread.Sleep(100);
            }
        }

        public void Stop()
        {
            bool was;
            lock (_gate)
            {
                was = _want;
                _want = false;
                Kill(_ff); _ff = null;
                Kill(_mtx); _mtx = null;
                if (_bridge != null) { try { _bridge.Dispose(); } catch { } _bridge = null; }
            }
            var w = _watch; _watch = null;
            if (w != null) { try { w.Join(2000); } catch { } }
            if (was) _log("Sub-stream off.");
        }

        private static void Kill(Process p)
        {
            if (p == null) return;
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(2000); } } catch { }
            try { p.Dispose(); } catch { }
        }

        public void Dispose() { Stop(); }
    }
}
