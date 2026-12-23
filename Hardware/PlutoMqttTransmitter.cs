using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using DatvTx.Core;
using MQTTnet;
using MQTTnet.Client;

namespace DatvTx.Hardware
{
    /// <summary>
    /// ADALM-Pluto with F5OEO MQTT firmware. Uses the same topics and order as DATV-TX.bat / CONTROL.bat,
    /// but over one persistent MQTT connection instead of starting mosquitto_pub.exe for every command.
    /// </summary>
    public class PlutoMqttTransmitter : Transmitter
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private IMqttClient _client;
        private readonly ConcurrentDictionary<string, string> _latest = new ConcurrentDictionary<string, string>();
        // Modulator frame queue (dt/.../tx/dvbs2/queue) and mute state as the radio reports them
        private double _queueFrames = double.NaN;
        private DateTime _queueAt = DateTime.MinValue;
        private bool? _mutedReported;
        private TaskCompletionSource<string> _bitrateWaiter;
        private string _bitrateTopic; // "/tx/dvbs2/ts/bitrate" or "/tx/dvbs/ts/bitrate" for the mode being set
        private bool _wasConnected;

        public PlutoMqttTransmitter(AppSettings s) : base(s) { }

        public override string DisplayName { get { return "Pluto F5OEO " + Settings.PlutoIp; } }
        public override bool SupportsPtt { get { return true; } }
        public override bool SupportsLiveControl { get { return true; } }
        public override bool NeedsConnection { get { return true; } }
        public override bool IsConnected { get { return _client != null && _client.IsConnected; } }

        /// <summary>
        /// Command topic root. F5OEO firmware listens on cmd/pluto/&lt;the callsign set in the Pluto&gt;; once the Pluto
        /// has announced itself (dt/pluto/&lt;callsign&gt;/...) that callsign is used, whatever is typed in Settings.
        /// A "Command topic root" set in Settings still wins.
        /// </summary>
        private string Root
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Settings.CmdRoot) && !string.IsNullOrEmpty(_plutoCall)) return "cmd/pluto/" + _plutoCall;
                return Settings.EffectiveCmdRoot;
            }
        }

        private volatile string _plutoCall;          // callsign the Pluto announces itself with
        private TaskCompletionSource<bool> _heard = new TaskCompletionSource<bool>();
        private bool _toldCall;

        /// <summary>Wait briefly for the Pluto's first status message, so commands go to the topic it listens on.</summary>
        private async Task WaitForPlutoCallAsync()
        {
            if (!string.IsNullOrWhiteSpace(Settings.CmdRoot) || _plutoCall != null) { TellCall(); return; }
            await Task.WhenAny(_heard.Task, Task.Delay(4000));
            TellCall();
        }

        private void TellCall()
        {
            if (_toldCall || !string.IsNullOrWhiteSpace(Settings.CmdRoot)) return;
            _toldCall = true;
            string mine = Settings.StationCallsign;
            if (_plutoCall == null)
                RaiseLog("The Pluto sent no status over MQTT, so its callsign is unknown; sending commands to " + Settings.EffectiveCmdRoot
                    + ". If it doesn't transmit, check the callsign set in the Pluto matches \"" + mine + "\".");
            else if (_plutoCall != mine)
                RaiseLog("This Pluto is set to callsign \"" + _plutoCall + "\" (Settings says \"" + mine + "\"); sending commands to "
                    + Root + ". To change the Pluto's callsign, use Settings → Send callsign, then reboot the Pluto.");
        }

        public override string StreamUrl()
        {
            return FfmpegBuilder.StreamUrl(Settings.PlutoIp, Settings.PlutoPort, Settings.Protocol, Settings.FifoBufMb);
        }

        public override string HelpText
        {
            get { return "F5OEO MQTT firmware  •  " + Root; }
        }

        // ------------------------------------------------------------------ connection

        public override async Task ConnectAsync()
        {
            if (IsConnected) return;
            _plutoCall = null; _toldCall = false;
            _heard = new TaskCompletionSource<bool>();
            if (_client != null) { try { _client.Dispose(); } catch { } _client = null; }
            var factory = new MqttFactory();
            _client = factory.CreateMqttClient();
            _client.ApplicationMessageReceivedAsync += OnMessage;
            _client.DisconnectedAsync += e =>
            {
                if (!_wasConnected) return Task.FromResult(0);
                _wasConnected = false;
                RaiseLog("Pluto MQTT disconnected.");
                RaiseConnectionChanged();
                return Task.FromResult(0);
            };

            var options = new MqttClientOptionsBuilder()
                .WithTcpServer(Settings.PlutoIp, Settings.PlutoMqttPort)
                .WithClientId("DatvTx-" + Guid.NewGuid().ToString("N").Substring(0, 8))
                .WithCleanSession()
                .WithTimeout(TimeSpan.FromSeconds(10))
                .Build();

            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    await _client.ConnectAsync(options, cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("the Pluto did not answer within 10 s. Is it powered up (it takes about 30 s to boot) and is the IP address right?");
            }
            _wasConnected = true;
            await _client.SubscribeAsync("dt/#");
            foreach (var t in ExtraSubscriptions) await _client.SubscribeAsync(t);
            RaiseLog("Connected to Pluto MQTT at " + Settings.PlutoIp + ".");
            RaiseConnectionChanged();
        }

        /// <summary>More topics to listen to (Tezuka: its own state/... status).</summary>
        protected virtual string[] ExtraSubscriptions { get { return new string[0]; } }

        /// <summary>A state/... message (Tezuka firmware), without the "state/".</summary>
        protected virtual void OnStateMessage(string key, string payload) { }

        public override async Task DisconnectAsync()
        {
            var c = _client;
            _client = null;
            if (c != null)
            {
                try { if (c.IsConnected) await c.DisconnectAsync(); } catch { }
                c.Dispose();
            }
            RaiseConnectionChanged();
        }

        private Task OnMessage(MqttApplicationMessageReceivedEventArgs e)
        {
            string topic = e.ApplicationMessage.Topic;
            string payload = e.ApplicationMessage.ConvertPayloadToString() ?? "";
            if (topic.StartsWith("state/", StringComparison.Ordinal)) { OnStateMessage(topic.Substring(6), payload); return Task.FromResult(0); }
            _latest[topic] = payload;
            if (topic.EndsWith("/tx/dvbs2/queue", StringComparison.Ordinal))
            {
                double q;
                if (double.TryParse(payload.Trim(), NumberStyles.Float, Inv, out q)) { _queueFrames = q; _queueAt = DateTime.UtcNow; }
            }
            else if (topic.EndsWith("/tx/mute", StringComparison.Ordinal) && topic.StartsWith("dt/", StringComparison.Ordinal))
                _mutedReported = payload.Trim() == "1" ? true : payload.Trim() == "0" ? (bool?)false : null;

            // dt/pluto/<callsign>/... : the callsign this Pluto answers to
            if (topic.StartsWith("dt/pluto/", StringComparison.Ordinal))
            {
                int end = topic.IndexOf('/', 9);
                string call = end > 9 ? topic.Substring(9, end - 9) : null;
                if (!string.IsNullOrEmpty(call) && call != _plutoCall)
                {
                    _plutoCall = call;
                    _heard.TrySetResult(true);
                    RaiseConnectionChanged();   // header shows the topic in use
                }
            }

            var want = _bitrateTopic;
            if (want != null && topic.EndsWith(want, StringComparison.Ordinal))
            {
                var w = _bitrateWaiter;
                if (w != null) w.TrySetResult(payload);
            }

            // Pass a short key such as "tx/gain" or "system/temperature" to the UI.
            string key = topic;
            int idx = topic.IndexOf("/tx/", StringComparison.Ordinal);
            if (idx < 0) idx = topic.IndexOf("/system/", StringComparison.Ordinal);
            if (idx >= 0) key = topic.Substring(idx + 1);
            RaiseTelemetry(key, payload);
            return Task.FromResult(0);
        }

        private async Task Pub(string topic, string value)
        {
            if (!IsConnected) throw new InvalidOperationException("Not connected to the Pluto.");
            var msg = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(value)
                .WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce)
                .Build();
            await _client.PublishAsync(msg);
        }

        protected Task Cmd(string sub, string value) { return Pub(Root + "/" + sub, value); }

        private string StreamMode(TxParams p) { return p.DvbS2 ? Settings.TxStreamMode : "dvbs"; }

        private static string F(double d) { return d.ToString("0.###", Inv); }
        private static string Hz(double mhz) { return mhz.ToString("0.######", Inv) + "e6"; }

        // ------------------------------------------------------------------ modulator

        public override async Task<double?> FetchTsBitrateKAsync(TxParams p)
        {
            if (!Settings.FetchTsBitrate || !IsConnected) return null;

            _bitrateWaiter = new TaskCompletionSource<string>();
            await Cmd("tx/dvbs2/sr", (p.SymbolRateKs * 1000).ToString(Inv));
            await Cmd("tx/stream/mode", StreamMode(p));
            await Cmd("tx/dvbs2/fec", p.Fec);
            await Cmd("tx/dvbs2/constel", p.Constellation);
            await Cmd("tx/dvbs2/pilots", p.Pilots ? "1" : "0");
            await Cmd("tx/dvbs2/frame", p.ShortFrames ? "short" : "long");

            // Only accept the figure for the mode being set (the Pluto keeps publishing the old mode's
            // figure for a while), and only once it agrees with the calculated rate. Wait for updates;
            // if none agree, use the calculation.
            _bitrateTopic = p.DvbS2 ? "/tx/dvbs2/ts/bitrate" : "/tx/dvbs/ts/bitrate";
            double expected = DvbCalc.TsBitrateK(p);
            await Task.Delay(1000);
            string last = null;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            try
            {
                while (DateTime.UtcNow < deadline)
                {
                    _bitrateWaiter = new TaskCompletionSource<string>();
                    var remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero) break;
                    var done = await Task.WhenAny(_bitrateWaiter.Task, Task.Delay(remaining));
                    if (done != _bitrateWaiter.Task) break;
                    last = _bitrateWaiter.Task.Result;
                    double bps;
                    if (double.TryParse((last ?? "").Trim(), NumberStyles.Float, Inv, out bps) && bps > 0
                        && Math.Abs(bps / 1000.0 - expected) <= expected * 0.03)
                    {
                        RaiseLog("TS bitrate from Pluto: " + F(bps / 1000) + " kbit/s");
                        return bps / 1000.0;
                    }
                }
            }
            finally
            {
                _bitrateWaiter = null;
                _bitrateTopic = null;
            }

            if (last != null)
                RaiseLog("Pluto reported " + last.Trim() + " bit/s, but " + (p.DvbS2 ? "DVB-S2 " : "DVB-S ") + p.Constellation.ToUpperInvariant() + " " + p.Fec
                    + " at " + p.SymbolRateKs + " KS carries " + F(expected) + " kbit/s; using the calculated value.");
            else
                RaiseLog("Pluto did not report a TS bitrate; using the calculated value (" + F(expected) + " kbit/s).");
            return null;
        }

        public override async Task ConfigureAsync(TxParams p, bool pttOn)
        {
            await WaitForPlutoCallAsync();
            bool variable = Settings.VariableFec;
            string fec = variable ? DvbCalc.MinFec(p.Constellation) : p.Fec;

            await Cmd("tx/dvbs2/tssourceaddress", Settings.PlutoIp + ":" + Settings.PlutoPort);
            await Cmd("tx/gain", F(Math.Min(p.GainDb, Settings.PowerLimitDb)));
            await Cmd("tx/mute", pttOn ? "0" : "1");
            await Cmd("tx/frequency", Hz(p.TxFrequencyMHz));
            await Cmd("tx/dvbs2/sr", (p.SymbolRateKs * 1000).ToString(Inv));
            await Cmd("tx/nco", Settings.NcoHz.ToString(Inv));
            await Cmd("tx/stream/mode", StreamMode(p));
            await Cmd("tx/dvbs2/fec", fec);
            await Cmd("tx/dvbs2/constel", p.Constellation);
            await Cmd("tx/dvbs2/pilots", p.Pilots ? "1" : "0");
            await Cmd("tx/dvbs2/frame", p.ShortFrames ? "short" : "long");
            await Cmd("tx/dvbs2/fecmode", variable ? "variable" : "fixed");
            await Cmd("tx/dvbs2/agcgain", Settings.AgcGain.ToString(Inv));
            await Cmd("tx/dvbs2/gainvariable", Settings.GainVariable ? "1" : "0");
            await Cmd("tx/dvbs2/digitalgain", "0");
            await Cmd("tx/dvbs2/fecrange", Settings.FecRange.ToString(Inv));
            await Cmd("tx/dvbs2/tssourcemode", Settings.TsSourceMode.ToString(Inv));
            await Cmd("tx/dvbs2/tssourcefile", Settings.TsSourceFile ?? "");
            await Cmd("tx/dvbs2/firfilter", FirFilter(p.RollOff));
            RaiseLog("Pluto configured: " + p.Summary() + (variable ? " (variable FEC from " + fec + ")" : ""));
        }

        public override async Task ShutdownAsync()
        {
            if (!IsConnected) return;
            try
            {
                await Cmd("tx/mute", "1");
                if (Settings.RebootOnStop) await Cmd("system/reboot", "1");
                RaiseLog("Pluto muted" + (Settings.RebootOnStop ? " and rebooting." : "."));
            }
            catch (Exception ex) { RaiseLog("Shutdown: " + ex.Message); }
        }

        public override Task SetPttAsync(bool on) { return Cmd("tx/mute", on ? "0" : "1"); }

        /// <summary>Waits for the modulator's frame queue to empty before PTT goes on (see <see cref="PttQueueGate"/>).</summary>
        public override async Task<bool> WaitBeforePttOnAsync(CancellationToken cancel, Action<string> status)
        {
            if (!Settings.PttWaitForQueue || !IsConnected || _mutedReported == false) return true;
            var started = DateTime.UtcNow;
            var gate = new PttQueueGate(started);
            PttQueueGate.Result r;
            DateTime lastStatus = DateTime.MinValue;
            while (true)
            {
                if (cancel.IsCancellationRequested) return false;
                r = gate.Check(_queueFrames, _queueAt, DateTime.UtcNow);
                if (r != PttQueueGate.Result.Wait) break;
                if ((DateTime.UtcNow - lastStatus).TotalMilliseconds >= 500)
                {
                    lastStatus = DateTime.UtcNow;
                    double? eta = gate.EtaSeconds;
                    status("PTT waiting for the Pluto to empty its frame queue" + (eta.HasValue ? " (about " + Math.Max(1, Math.Ceiling(eta.Value - (DateTime.UtcNow - started).TotalSeconds + 0.5)).ToString("0", Inv) + " s)" : "") + " - PTT again cancels");
                }
                try { await Task.Delay(50, cancel); } catch (TaskCanceledException) { return false; }
            }
            double waited = (DateTime.UtcNow - started).TotalSeconds;
            if (r == PttQueueGate.Result.TimedOut)
            {
                RaiseLog("PTT not switched on: the Pluto did not empty its frame queue within " + waited.ToString("0", Inv) + " s (last " + _queueFrames.ToString("0", Inv) + " frames).");
                return false;
            }
            if (r != PttQueueGate.Result.NoReports || waited > 1)
                RaiseLog("PTT after " + waited.ToString("0.0", Inv) + " s: " + (r == PttQueueGate.Result.NoReports ? "the Pluto does not report its frame queue" : r == PttQueueGate.Result.NotFilling ? "frame queue not filling (" + _queueFrames.ToString("0", Inv) + ")" : "frame queue empty") + ", so the picture starts without a delay.");
            return true;
        }

        public override Task SetGainAsync(double db)
        {
            if (db > Settings.PowerLimitDb) db = Settings.PowerLimitDb;
            return Cmd("tx/gain", F(db));
        }

        public override Task SetDigitalGainAsync(double db)
        {
            db = Math.Max(-20, Math.Min(3, db));
            return Cmd("tx/dvbs2/digitalgain", db.ToString("0.##", Inv));
        }

        public override Task SetFrequencyAsync(double mhz) { return Cmd("tx/frequency", Hz(mhz)); }

        public override Task SetRollOffAsync(double rollOff) { return Cmd("tx/dvbs2/firfilter", FirFilter(rollOff)); }

        /// <summary>F5OEO firmware output filter: 0 = 0.20 roll-off, 1 = 0.15.</summary>
        public override double[] RollOffs { get { return new[] { 0.20, 0.15 }; } }

        private static string FirFilter(double rollOff) { return rollOff < 0.175 ? "1" : "0"; }

        public override async Task SendCallsignAsync()
        {
            await Pub("cmd/pluto/call", Settings.StationCallsign);
            RaiseLog("Callsign " + Settings.StationCallsign + " sent. Reboot the Pluto for it to take effect.");
        }

        public override void Dispose()
        {
            try { if (_client != null) _client.Dispose(); } catch { }
            _client = null;
        }
    }
}
