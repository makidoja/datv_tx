using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DatvTx.Core.Outputs
{
    /// <summary>One switchable output (a relay or an Arduino pin) and when it is on.</summary>
    public class OutputRule
    {
        /// <summary>"relay1".."relay8" (USB HID relay board), "ard2".."ard5" (Arduino digital pin) or "tas1".."tas4" (Tasmota).</summary>
        public string Channel { get; set; } = "";
        /// <summary>On from START until STOP.</summary>
        public bool Start { get; set; }
        /// <summary>On from START + delay until STOP (e.g. the PA after the relays have changed over).</summary>
        public bool Delayed { get; set; }
        /// <summary>On while PTT is on.</summary>
        public bool Ptt { get; set; }

        public bool Any { get { return Start || Delayed || Ptt; } }
    }

    /// <summary>
    /// Switches relays / Arduino pins for amplifier and sequencer control, as DATV-Easy does: each output can be
    /// on at START, after a delay, and/or with PTT (on if any of its ticked conditions holds).
    /// Switching off: at STOP the PTT and DELAYED outputs go off at once and the START outputs a second later,
    /// so the PA is off before the relays change over. Everything goes off when DATV-TX closes.
    /// </summary>
    public sealed class OutputController : IDisposable
    {
        private readonly AppSettings _s;
        private readonly Action<string> _log;
        private HidRelayBoard _relay;
        private ArduinoOutputs _arduino;
        private readonly Dictionary<string, bool> _state = new Dictionary<string, bool>();
        private readonly object _lock = new object();
        private bool _started, _delayedOn, _ptt;
        private bool _pttTas;   // Tasmota PTT outputs switched (and confirmed) before the RF goes on
        private int _generation;
        private bool _toldNoRelay, _toldNoArduino;

        public OutputController(AppSettings s, Action<string> log)
        {
            _s = s;
            _log = log ?? (t => { });
        }

        private IEnumerable<OutputRule> Rules { get { return (_s.OutputRules ?? new List<OutputRule>()).Where(r => r != null && r.Any); } }

        public bool InUse { get { return Rules.Any(); } }

        /// <summary>Find the hardware the ticked outputs need (a relay board, the Arduino port).</summary>
        private void EnsureDevices()
        {
            var rules = Rules.ToList();
            if (rules.Any(r => r.Channel.StartsWith("relay", StringComparison.Ordinal)) && _relay == null)
            {
                try
                {
                    _relay = HidRelayBoard.Open();
                    if (_relay != null) { _log("Outputs: USB relay board " + _relay.Name + " (" + _relay.Count + " relays)."); _toldNoRelay = false; }
                    else if (!_toldNoRelay) { _log("Outputs: no USB HID relay board found (USBRelay, 16C0:05DF)" + (Platform.IsWindows ? "." : "; on Linux it needs a udev rule, see HELP.")); _toldNoRelay = true; }
                }
                catch (Exception ex) { if (!_toldNoRelay) _log("Outputs: relay board: " + ex.Message); _toldNoRelay = true; }
            }
            if (rules.Any(r => r.Channel.StartsWith("ard", StringComparison.Ordinal)) && _arduino == null)
            {
                string port = (_s.ArduinoPort ?? "").Trim();
                if (port.Length == 0)
                {
                    if (!_toldNoArduino) _log("Outputs: Arduino pins are ticked but no Arduino port is set (OUTPUTS tab).");
                    _toldNoArduino = true;
                }
                else
                {
                    try { _arduino = new ArduinoOutputs(port, _log); _arduino.Open(); _toldNoArduino = false; }
                    catch (Exception ex) { _arduino = null; if (!_toldNoArduino) _log("Outputs: Arduino on " + port + ": " + ex.Message); _toldNoArduino = true; }
                }
            }
        }

        public void OnStart()
        {
            if (!InUse) return;
            int gen;
            lock (_lock) { _started = true; _delayedOn = false; gen = ++_generation; }
            EnsureDevices();
            Apply("START");
            double delay = Math.Max(0, Math.Min(120, _s.OutputDelaySeconds));
            if (Rules.Any(r => r.Delayed))
            {
                Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay));
                    lock (_lock) { if (gen != _generation || !_started) return; _delayedOn = true; }
                    Apply("delay " + delay.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s");
                });
            }
        }

        public void OnPtt(bool on)
        {
            if (!InUse) return;
            lock (_lock) { _ptt = on; _pttTas = false; }
            if (on) EnsureDevices();
            Apply(on ? "PTT on" : "PTT off");
        }

        public void OnStop()
        {
            if (!InUse && _state.Count == 0) return;
            int gen;
            lock (_lock) { _ptt = false; _pttTas = false; _delayedOn = false; gen = ++_generation; }
            Apply("STOP");
            Task.Run(async () =>
            {
                await Task.Delay(1000);
                lock (_lock) { if (gen != _generation) return; _started = false; }
                Apply("STOP");
            });
        }

        /// <summary>Tasmota outputs ticked for PTT (they can be confirmed before transmitting).</summary>
        public List<string> TasmotaPttChannels()
        {
            return Rules.Where(r => r.Ptt && r.Channel.StartsWith("tas", StringComparison.Ordinal)).Select(r => r.Channel).Distinct().ToList();
        }

        /// <summary>
        /// PTT on, before the RF: switches the Tasmota outputs ticked for PTT on and waits for each to report ON
        /// (idea from DG7NDV: no confirmation = no transmit). Returns null when all confirmed, else what failed -
        /// the caller then calls OnPtt(false), which switches them off again.
        /// </summary>
        public async Task<string> PttTasmotaFirstAsync(int timeoutMs)
        {
            var chans = TasmotaPttChannels();
            if (chans.Count == 0) return null;
            lock (_lock) { _pttTas = true; foreach (var c in chans) _state[c] = true; }
            var jobs = chans.Select(async ch =>
            {
                var d = Tasmota.Get(_s, int.Parse(ch.Substring(3)));
                if (d == null) return Name(ch) + ": no Tasmota device " + ch.Substring(3) + " is set (OUTPUTS tab)";
                try
                {
                    var t = Tasmota.SetAsync(_s, d, true);
                    if (await Task.WhenAny(t, Task.Delay(timeoutMs)).ConfigureAwait(false) != t) return Name(ch) + " (" + d + ") didn't answer within " + (timeoutMs / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s";
                    bool? st = await t.ConfigureAwait(false);
                    if (st != true) st = await Tasmota.GetAsync(_s, d).ConfigureAwait(false);   // ask again once
                    if (st != true) return Name(ch) + " (" + d + ") reports " + (st == false ? "off" : "nothing clear");
                    _log("Outputs: " + Name(ch) + " (" + d + ") ON - confirmed (PTT on)");
                    return null;
                }
                catch (Exception ex) { return Name(ch) + " (" + d + "): " + ex.Message; }
            }).ToList();
            var res = await Task.WhenAll(jobs).ConfigureAwait(false);
            var bad = res.Where(x => x != null).ToList();
            return bad.Count == 0 ? null : string.Join("; ", bad);
        }

        /// <summary>Everything off now (closing, or a crash handler).</summary>
        public void AllOff()
        {
            lock (_lock) { _started = _delayedOn = _ptt = _pttTas = false; _generation++; }
            // If switching off fails the amplifier may still be on: say so loudly.
            try { if (_relay != null) _relay.AllOff(); } catch (Exception ex) { _log("WARNING: could not switch the relay board off (" + ex.Message + ") - check your amplifier is off."); }
            try { if (_arduino != null) _arduino.AllOff(); } catch (Exception ex) { _log("WARNING: could not switch the Arduino outputs off (" + ex.Message + ") - they go off by themselves after 5 s without DATV-TX."); }
            // Tasmota outputs that were switched on: off now, waiting up to 3 s each (closing must not leave a PA on)
            List<string> tasOn;
            lock (_lock) tasOn = _state.Where(k => k.Value && k.Key.StartsWith("tas", StringComparison.Ordinal)).Select(k => k.Key).ToList();
            foreach (var ch in tasOn)
            {
                var d = Tasmota.Get(_s, int.Parse(ch.Substring(3)));
                if (d == null) continue;
                try { Tasmota.SetAsync(_s, d, false).Wait(3500); }
                catch (Exception ex) { _log("WARNING: could not switch " + Name(ch) + " (" + d + ") off (" + ex.Message + ") - check your amplifier is off."); }
            }
            lock (_lock) foreach (var k in _state.Keys.ToList()) _state[k] = false;
        }

        private void Apply(string why)
        {
            List<KeyValuePair<string, bool>> changes = new List<KeyValuePair<string, bool>>();
            lock (_lock)
            {
                var channels = new HashSet<string>(Rules.Select(r => r.Channel));
                foreach (var k in _state.Keys) channels.Add(k);   // outputs unticked while on still go off
                foreach (var ch in channels)
                {
                    var r = Rules.FirstOrDefault(x => x.Channel == ch);
                    bool want = r != null && ((r.Start && _started) || (r.Delayed && _delayedOn) || (r.Ptt && (_ptt || (_pttTas && ch.StartsWith("tas", StringComparison.Ordinal)))));
                    bool was;
                    _state.TryGetValue(ch, out was);
                    if (want != was) { _state[ch] = want; changes.Add(new KeyValuePair<string, bool>(ch, want)); }
                }
            }
            foreach (var c in changes)
            {
                try
                {
                    if (c.Key.StartsWith("relay", StringComparison.Ordinal))
                    {
                        int n = int.Parse(c.Key.Substring(5));
                        if (_relay == null) continue;
                        if (n > _relay.Count) { _log("Outputs: relay " + n + " isn't on this " + _relay.Count + "-relay board."); continue; }
                        _relay.Set(n, c.Value);
                    }
                    else if (c.Key.StartsWith("ard", StringComparison.Ordinal))
                    {
                        if (_arduino == null) continue;
                        _arduino.Set(int.Parse(c.Key.Substring(3)), c.Value);
                    }
                    else if (c.Key.StartsWith("tas", StringComparison.Ordinal))
                    {
                        var d = Tasmota.Get(_s, int.Parse(c.Key.Substring(3)));
                        if (d == null) { _log("Outputs: " + Name(c.Key) + " is ticked but no Tasmota device " + c.Key.Substring(3) + " is set (OUTPUTS tab)."); continue; }
                        string nm = Name(c.Key); bool val = c.Value; string w = why;
                        // over the network: don't hold up START / PTT, report when it answers
                        Task.Run(async () =>
                        {
                            try
                            {
                                var st = await Tasmota.SetAsync(_s, d, val);
                                _log("Outputs: " + nm + " (" + d + ")" + (val ? " ON" : " off") + " (" + w + ")" + (st.HasValue && st.Value != val ? " - but it reports " + (st.Value ? "ON" : "off") : ""));
                            }
                            catch (Exception ex) { _log("Outputs: " + nm + " (" + d + ") didn't answer: " + ex.Message + (val ? "" : " - check your amplifier is off.")); }
                        });
                        continue;
                    }
                    _log("Outputs: " + Name(c.Key) + (c.Value ? " ON" : " off") + " (" + why + ")");
                }
                catch (Exception ex)
                {
                    _log("Outputs: " + Name(c.Key) + ": " + ex.Message);
                    if (c.Key.StartsWith("relay", StringComparison.Ordinal)) { try { if (_relay != null) _relay.Dispose(); } catch { } _relay = null; }
                }
            }
        }

        public static string Name(string channel)
        {
            if (channel.StartsWith("relay", StringComparison.Ordinal)) return "relay " + channel.Substring(5);
            if (channel.StartsWith("ard", StringComparison.Ordinal)) return "Arduino D" + channel.Substring(3);
            if (channel.StartsWith("tas", StringComparison.Ordinal)) return "Tasmota " + channel.Substring(3);
            return channel;
        }

        /// <summary>Settings changed (port, rules): reopen the hardware next time it's needed.</summary>
        public void Reset()
        {
            AllOff();
            try { if (_arduino != null) _arduino.Dispose(); } catch { }
            try { if (_relay != null) _relay.Dispose(); } catch { }
            _arduino = null; _relay = null;
            _toldNoArduino = _toldNoRelay = false;
            lock (_lock) _state.Clear();
        }

        /// <summary>What's connected, for the OUTPUTS tab.</summary>
        public static string DescribeHardware()
        {
            try
            {
                using (var r = HidRelayBoard.Open())
                    return r != null ? "USB relay board: " + r.Name + " (" + r.Count + " relays)" : "USB relay board: not found";
            }
            catch (Exception ex) { return "USB relay board: " + ex.Message; }
        }

        public void Dispose()
        {
            AllOff();
            try { if (_arduino != null) _arduino.Dispose(); } catch { }
            try { if (_relay != null) _relay.Dispose(); } catch { }
        }
    }
}
