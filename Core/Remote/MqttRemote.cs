using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MQTTnet;
using MQTTnet.Client;
using Newtonsoft.Json;

namespace DatvTx.Core.Remote
{
    /// <summary>What DATV-TX publishes as &lt;base&gt;/state (retained JSON).</summary>
    public sealed class RemoteState
    {
        public string Version;
        public string Hardware;
        public bool Connected;
        public bool Running;
        public bool Ptt;
        public bool Monitor;
        public bool SubStream;
        public string SubStreamUrl;
        public double FrequencyMHz;
        public string Mode;
        public string Constellation;
        public int SymbolRateKs;
        public string Fec;
        public string Codec;
        public double PowerDb;
        public string Memory;
        public string Radio;
        public bool RemoteTxAllowed;
    }

    /// <summary>
    /// Remote control and status over MQTT. DATV-TX connects to a broker (e.g. Mosquitto) and:
    /// <list type="bullet">
    /// <item>publishes &lt;base&gt;/status online/offline (retained, offline as the last will),
    /// &lt;base&gt;/state (retained JSON), &lt;base&gt;/memories (retained JSON list) and &lt;base&gt;/log lines;</item>
    /// <item>listens on &lt;base&gt;/cmd/start, stop, ptt (on/off/toggle), memory (name) and power (dB).</item>
    /// </list>
    /// Commands are raised to the UI; the UI decides what is allowed.
    /// </summary>
    public sealed class MqttRemote : IDisposable
    {
        private readonly AppSettings _s;
        private readonly Action<string> _log;
        private IMqttClient _client;
        private CancellationTokenSource _run;
        private string _lastState, _lastMemories;
        private volatile bool _publishingLog;

        /// <summary>(command, payload), e.g. ("ptt", "on"). Raised on a background thread.</summary>
        public event Action<string, string> Command;

        public MqttRemote(AppSettings s, Action<string> log) { _s = s; _log = log; }

        public string BaseTopic { get { return BaseTopicFor(_s); } }

        public static string BaseTopicFor(AppSettings s)
        {
            string t = (s.RemoteMqttTopic ?? "").Trim().Trim('/');
            if (t.Length > 0) return t;
            string call = AppSettings.CallsignOnly(s.Callsign ?? "");
            return string.IsNullOrEmpty(call) ? "datvtx" : "datvtx/" + call.ToUpperInvariant();
        }

        public bool IsConnected { get { var c = _client; return c != null && c.IsConnected; } }

        public string Describe()
        {
            if (!_s.RemoteMqttEnabled) return "off";
            return (IsConnected ? "connected to " : "not connected to ") + _s.RemoteMqttHost + ":" + _s.RemoteMqttPort + ", topic " + BaseTopic + "/…";
        }

        /// <summary>Starts (or restarts, after Settings change) the connection loop.</summary>
        public void Start()
        {
            Stop();
            if (!_s.RemoteMqttEnabled || string.IsNullOrWhiteSpace(_s.RemoteMqttHost)) return;
            var cts = _run = new CancellationTokenSource();
            Task.Run(() => RunAsync(cts.Token));
        }

        private async Task RunAsync(CancellationToken ct)
        {
            bool told = false;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_client == null || !_client.IsConnected)
                    {
                        await ConnectAsync(ct);
                        told = false;
                        _log("Remote control: connected to MQTT broker " + _s.RemoteMqttHost + ":" + _s.RemoteMqttPort
                             + ", topics " + BaseTopic + "/…" + (_s.RemoteAllowTx ? "" : " (transmit commands are off in Settings)"));
                    }
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) break;
                    if (!told) { _log("Remote control: can't reach MQTT broker " + _s.RemoteMqttHost + ":" + _s.RemoteMqttPort + " (" + ex.Message + "); retrying every 10 s."); told = true; }
                }
                try { await Task.Delay(10000, ct); } catch { break; }
            }
        }

        private async Task ConnectAsync(CancellationToken ct)
        {
            if (_client != null) { try { _client.Dispose(); } catch { } _client = null; }
            var c = new MqttFactory().CreateMqttClient();
            c.ApplicationMessageReceivedAsync += OnMessage;
            var b = new MqttClientOptionsBuilder()
                .WithTcpServer(_s.RemoteMqttHost.Trim(), _s.RemoteMqttPort)
                .WithClientId("DATV-TX-" + Guid.NewGuid().ToString("N").Substring(0, 8))
                .WithCleanSession()
                .WithTimeout(TimeSpan.FromSeconds(10))
                .WithWillTopic(BaseTopic + "/status")
                .WithWillPayload("offline")
                .WithWillRetain(true);
            if (!string.IsNullOrWhiteSpace(_s.RemoteMqttUser)) b = b.WithCredentials(_s.RemoteMqttUser.Trim(), _s.RemoteMqttPassword ?? "");
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                t.CancelAfter(TimeSpan.FromSeconds(10));
                await c.ConnectAsync(b.Build(), t.Token);
            }
            _client = c;
            await c.SubscribeAsync(BaseTopic + "/cmd/#");
            await Pub("status", "online", true);
            // send everything again to the new connection
            string st = _lastState, mem = _lastMemories;
            if (st != null) await Pub("state", st, true);
            if (mem != null) await Pub("memories", mem, true);
            if (_lastRadios != null) await Pub("radios", _lastRadios, true);
        }

        private Task OnMessage(MqttApplicationMessageReceivedEventArgs e)
        {
            string topic = e.ApplicationMessage.Topic ?? "";
            string prefix = BaseTopic + "/cmd/";
            if (!topic.StartsWith(prefix, StringComparison.Ordinal)) return Task.FromResult(0);
            string cmd = topic.Substring(prefix.Length).Trim().ToLowerInvariant();
            string payload = (e.ApplicationMessage.ConvertPayloadToString() ?? "").Trim();
            if (e.ApplicationMessage.Retain) return Task.FromResult(0);   // never act on a stale retained command
            var h = Command;
            if (h != null) { try { h(cmd, payload); } catch { } }
            return Task.FromResult(0);
        }

        private async Task Pub(string sub, string payload, bool retain)
        {
            var c = _client;
            if (c == null || !c.IsConnected) return;
            var m = new MqttApplicationMessageBuilder()
                .WithTopic(BaseTopic + "/" + sub)
                .WithPayload(Encoding.UTF8.GetBytes(payload ?? ""))
                .WithRetainFlag(retain)
                .Build();
            try { await c.PublishAsync(m); } catch { }
        }

        /// <summary>Publishes the state if it changed (cheap to call every UI tick).</summary>
        public void PublishState(RemoteState st)
        {
            if (!_s.RemoteMqttEnabled) return;
            string json = JsonConvert.SerializeObject(st);
            if (json == _lastState) return;
            _lastState = json;
            var _ = Pub("state", json, true);
        }

        public void PublishMemories(IEnumerable<string> names)
        {
            if (!_s.RemoteMqttEnabled) return;
            string json = JsonConvert.SerializeObject(new List<string>(names));
            if (json == _lastMemories) return;
            _lastMemories = json;
            var _ = Pub("memories", json, true);
        }

        private string _lastRadios;
        public void PublishRadios(IEnumerable<string> names)
        {
            if (!_s.RemoteMqttEnabled) return;
            string json = JsonConvert.SerializeObject(new List<string>(names));
            if (json == _lastRadios) return;
            _lastRadios = json;
            var _ = Pub("radios", json, true);
        }

        public void PublishLog(string line)
        {
            if (!_s.RemoteMqttEnabled || _publishingLog) return;
            _publishingLog = true;
            try { var _ = Pub("log", line, false); } finally { _publishingLog = false; }
        }

        /// <summary>Replies to a command on &lt;base&gt;/reply, e.g. "ignored: transmit commands are off".</summary>
        public void Reply(string text) { var _ = Pub("reply", text, false); }

        public void Stop()
        {
            if (_run != null) { _run.Cancel(); _run = null; }
            var c = _client;
            _client = null;
            if (c != null)
            {
                try
                {
                    if (c.IsConnected)
                    {
                        var m = new MqttApplicationMessageBuilder().WithTopic(BaseTopic + "/status").WithPayload("offline").WithRetainFlag(true).Build();
                        c.PublishAsync(m).Wait(1000);
                        c.DisconnectAsync().Wait(1000);
                    }
                }
                catch { }
                try { c.Dispose(); } catch { }
            }
        }

        public void Dispose() { Stop(); }
    }
}
