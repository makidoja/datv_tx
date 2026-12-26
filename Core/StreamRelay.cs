using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace DatvTx.Core
{
    /// <summary>
    /// Passes the encoder's UDP transport stream on to the radio unchanged, packet for packet, and
    /// while <see cref="Monitoring"/> is on also sends a copy to a local port for the MONITOR STREAM player.
    /// The encoder sends to 127.0.0.1:<see cref="ListenPort"/> instead of straight to the radio.
    /// </summary>
    public sealed class StreamRelay : IDisposable
    {
        private readonly IPEndPoint _target;
        private readonly IPEndPoint _monitor;
        private Socket _in, _out, _mon;
        private Thread _thread;
        private volatile bool _stop;
        private long _packets, _bytes, _errors;

        /// <summary>True while a monitor player is open: copies go to 127.0.0.1:<see cref="MonitorPort"/>.</summary>
        public volatile bool Monitoring;

        /// <summary>When not 0, a second copy goes to 127.0.0.1:CopyPort (the sub-stream encoder).</summary>
        public volatile int CopyPort;

        /// <summary>Puts the programme guide (EIT) and time into the stream on its way through, when set.</summary>
        public volatile EitInserter Eit;

        /// <summary>Measures the PCR as the stream passes (interval, accuracy, clock, stream rate against the channel).</summary>
        public volatile PcrMonitor Pcr;
        /// <summary>Lip sync: the sound's time stamps are moved by this much (ms, positive = later) on the way through.</summary>
        public volatile int AudioShiftMs;
        public int AudioPid = 257;

        /// <summary>A free local UDP port for <see cref="CopyPort"/>.</summary>
        public static int FreeUdpPort()
        {
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                return ((IPEndPoint)s.LocalEndPoint).Port;
            }
        }

        public int ListenPort { get; private set; }
        public int MonitorPort { get { return _monitor.Port; } }
        public long Packets { get { return Interlocked.Read(ref _packets); } }
        public long Bytes { get { return Interlocked.Read(ref _bytes); } }
        public string Target { get { return _target.ToString(); } }

        public StreamRelay(string host, int port, int monitorPort)
        {
            _target = new IPEndPoint(Resolve(host), port);
            _monitor = new IPEndPoint(IPAddress.Loopback, monitorPort);
        }

        private static IPAddress Resolve(string host)
        {
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip)) return ip;
            var all = Dns.GetHostAddresses(host);
            var v4 = all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (v4 == null && all.Length == 0) throw new InvalidOperationException("can't find the address of " + host);
            return v4 ?? all[0];
        }

        public void Start()
        {
            _in = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _in.ReceiveBufferSize = 4 * 1024 * 1024;
            _in.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            ListenPort = ((IPEndPoint)_in.LocalEndPoint).Port;
            _in.ReceiveTimeout = 500;

            _out = new Socket(_target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            _out.SendBufferSize = 4 * 1024 * 1024;
            _mon = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            IgnoreConnReset(_out);
            IgnoreConnReset(_mon);

            _thread = new Thread(Run) { IsBackground = true, Name = "StreamRelay", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        /// <summary>Windows reports an ICMP "port unreachable" as an error on the next call; turn that off.</summary>
        private static void IgnoreConnReset(Socket s)
        {
            if (!Platform.IsWindows) return;
            try { s.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null); } catch { }
        }

        private void Run()
        {
            var buf = new byte[65536];
            IPEndPoint copyTo = null;
            while (!_stop)
            {
                int n;
                try { n = _in.Receive(buf); }
                catch (SocketException ex)
                {
                    if (ex.SocketErrorCode == SocketError.TimedOut || ex.SocketErrorCode == SocketError.ConnectionReset) continue;
                    if (_stop) break;
                    Interlocked.Increment(ref _errors);
                    Thread.Sleep(1);
                    continue;
                }
                catch (ObjectDisposedException) { break; }
                if (n <= 0) continue;
                int shift = AudioShiftMs;
                if (shift != 0) AudioShifter.Process(buf, n, AudioPid, shift);
                var eit = Eit;
                if (eit != null) eit.Process(buf, n);
                var pcr = Pcr;
                if (pcr != null) pcr.Feed(buf, n);

                try { _out.SendTo(buf, 0, n, SocketFlags.None, _target); }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { Interlocked.Increment(ref _errors); }

                if (Monitoring)
                {
                    try { _mon.SendTo(buf, 0, n, SocketFlags.None, _monitor); }
                    catch (ObjectDisposedException) { break; }
                    catch (SocketException) { }
                }
                int cp = CopyPort;
                if (cp > 0)
                {
                    if (copyTo == null || copyTo.Port != cp) copyTo = new IPEndPoint(IPAddress.Loopback, cp);   // not one per packet
                    try { _mon.SendTo(buf, 0, n, SocketFlags.None, copyTo); }
                    catch (ObjectDisposedException) { break; }
                    catch (SocketException) { }
                }
                if (eit != null)
                {
                    var extra = eit.TakeOverdue();   // the encoder left no null packets for the guide
                    if (extra != null)
                    {
                        try { _out.SendTo(extra, 0, extra.Length, SocketFlags.None, _target); } catch (SocketException) { } catch (ObjectDisposedException) { break; }
                        if (Monitoring) try { _mon.SendTo(extra, 0, extra.Length, SocketFlags.None, _monitor); } catch (SocketException) { } catch (ObjectDisposedException) { break; }
                    }
                }
                Interlocked.Increment(ref _packets);
                Interlocked.Add(ref _bytes, n);
            }
        }

        public void Stop()
        {
            _stop = true;
            Monitoring = false;
            try { if (_thread != null) _thread.Join(1500); } catch { }
            foreach (var s in new[] { _in, _out, _mon }) { try { if (s != null) s.Close(); } catch { } }
            _in = _out = _mon = null;
        }

        public void Dispose() { Stop(); }

        /// <summary>
        /// For a udp:// address, the host and port; false for anything else (SRT, files, rtmp...).
        /// </summary>
        public static bool TryParseUdp(string url, out string host, out int port)
        {
            host = null; port = 0;
            if (url == null || !url.StartsWith("udp://", StringComparison.OrdinalIgnoreCase)) return false;
            string rest = url.Substring(6);
            int q = rest.IndexOf('?'); if (q >= 0) rest = rest.Substring(0, q);
            rest = rest.TrimStart('@');
            int colon = rest.LastIndexOf(':');
            if (colon <= 0) return false;
            host = rest.Substring(0, colon).Trim('[', ']');
            return int.TryParse(rest.Substring(colon + 1).TrimEnd('/'), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) && port > 0 && port < 65536;
        }

        /// <summary>The same URL (options kept) pointed at 127.0.0.1:<paramref name="port"/>.</summary>
        public static string Redirect(string url, int port)
        {
            int q = url.IndexOf('?');
            return "udp://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + (q >= 0 ? url.Substring(q) : "");
        }
    }
}
