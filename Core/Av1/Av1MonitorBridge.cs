using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace DatvTx.Core.Av1
{
    /// <summary>Logging for the converter copied from DH1RK's OpenTuner (it used Serilog there).</summary>
    internal static class Log
    {
        public static event Action<string> Message;
        public static void Information(string text) { var m = Message; if (m != null) m(text); }
        public static void Warning(string text) { var m = Message; if (m != null) m(text); }
        public static void Error(string text) { var m = Message; if (m != null) m(text); }
        public static void Debug(string text) { }
    }

    /// <summary>
    /// MONITOR STREAM for AV1: ffplay / MPV can't read AV1 in a transport stream, so the relay's monitor copy
    /// (UDP on 127.0.0.1:<see cref="UdpPort"/>) is converted to Matroska (DH1RK's converter) and served to the
    /// player on tcp://127.0.0.1:<see cref="TcpPort"/>. Each player connection gets a fresh Matroska stream,
    /// starting at the next keyframe.
    /// </summary>
    public sealed class Av1MonitorBridge : IDisposable
    {
        private Socket _udp;
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _stop;
        private volatile Socket _client;
        private Av1TsToMatroska _converter;
        private readonly object _lock = new object();

        public int UdpPort { get; private set; }
        public int TcpPort { get; private set; }
        public string PlayerUrl { get { return "tcp://127.0.0.1:" + TcpPort; } }

        public event Action<string> LogMessage;

        private readonly IPAddress _group;   // multicast group to join (Local test), or null for 127.0.0.1

        public Av1MonitorBridge(string host, int udpPort)
        {
            UdpPort = udpPort;
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip) && ip.AddressFamily == AddressFamily.InterNetwork && (ip.GetAddressBytes()[0] & 0xF0) == 0xE0)
                _group = ip;
        }

        public void Start()
        {
            _udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _udp.ReceiveBufferSize = 4 * 1024 * 1024;
            _udp.ReceiveTimeout = 500;
            if (_group != null)
            {
                _udp.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.Bind(new IPEndPoint(IPAddress.Any, UdpPort));
                _udp.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(_group, IPAddress.Loopback));
            }
            else
                _udp.Bind(new IPEndPoint(IPAddress.Loopback, UdpPort));

            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start(1);
            TcpPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _listener.BeginAcceptSocket(OnAccept, null);

            _thread = new Thread(Run) { IsBackground = true, Name = "Av1MonitorBridge" };
            _thread.Start();
        }

        private void OnAccept(IAsyncResult ar)
        {
            Socket s;
            try { s = _listener.EndAcceptSocket(ar); }
            catch { return; }   // stopped
            lock (_lock)
            {
                CloseClient();
                s.NoDelay = true;
                s.SendTimeout = 2000;
                _converter = new Av1TsToMatroska();
                _client = s;
            }
            Say("AV1 monitor: player connected, the picture starts at the next keyframe.");
            try { _listener.BeginAcceptSocket(OnAccept, null); } catch { }
        }

        private void Run()
        {
            var buf = new byte[65536];
            Action<string> fwd = t => Say(t);
            Log.Message += fwd;
            try
            {
                while (!_stop)
                {
                    int n;
                    try { n = _udp.Receive(buf); }
                    catch (SocketException) { continue; }
                    catch (ObjectDisposedException) { break; }
                    if (n <= 0) continue;
                    lock (_lock)
                    {
                        if (_client == null || _converter == null) continue;
                        try
                        {
                            _converter.Push(buf, 0, n);
                            byte[] chunk;
                            while (_converter.Output.TryDequeue(out chunk))
                                _client.Send(chunk);
                        }
                        catch (Exception ex)
                        {
                            // the player went away (closed window) or the data could not be converted
                            if (!(ex is SocketException || ex is ObjectDisposedException))
                                Say("AV1 monitor: " + ex.Message);
                            CloseClient();
                        }
                    }
                }
            }
            finally { Log.Message -= fwd; }
        }

        private void CloseClient()
        {
            var c = _client;
            _client = null;
            _converter = null;
            if (c != null) { try { c.Shutdown(SocketShutdown.Both); } catch { } try { c.Close(); } catch { } }
        }

        private void Say(string text) { var l = LogMessage; if (l != null) l(text); }

        public void Dispose()
        {
            _stop = true;
            try { if (_listener != null) _listener.Stop(); } catch { }
            try { if (_udp != null) _udp.Close(); } catch { }
            lock (_lock) CloseClient();
            try { if (_thread != null) _thread.Join(1000); } catch { }
        }
    }
}
