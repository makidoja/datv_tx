using System;
using System.Threading.Tasks;
using DatvTx.Core;

namespace DatvTx.Hardware
{
    /// <summary>
    /// Pluto, PlutoSDR+, LibreSDR and other Zynq/AD936x boards running F5OEO's Tezuka firmware
    /// (https://github.com/F5OEO/tezuka_fw). Its DVB-S/S2 modulator is the same pluto_stream as the F5OEO MQTT
    /// firmware (branch tezukadvb of F5OEO/pluto-ori-ps), so transmitting uses the same cmd/pluto/&lt;callsign&gt;/tx/...
    /// topics. Tezuka also publishes its own state/... status (firmware, board, temperature, TX underflows), shown
    /// on the STATUS tab, and has a web dashboard on port 8000 with its own spectrum and waterfall.
    /// </summary>
    public class PlutoTezukaTransmitter : PlutoMqttTransmitter
    {
        private bool _toldVersion;

        public PlutoTezukaTransmitter(AppSettings s) : base(s) { }

        public override string DisplayName { get { return "Pluto Tezuka " + Settings.PlutoIp; } }

        public override string HelpText
        {
            get { return "F5OEO Tezuka firmware  •  dashboard http://" + Settings.PlutoIp + ":8000/  •  " + base.HelpText.Replace("F5OEO MQTT firmware  •  ", ""); }
        }

        protected override string[] ExtraSubscriptions
        {
            get { return new[] { "state/main/#", "state/tx/#" }; }
        }

        protected override void OnStateMessage(string key, string payload)
        {
            if (key == "main/firmware_version" && !_toldVersion && !string.IsNullOrWhiteSpace(payload))
            {
                _toldVersion = true;
                RaiseLog("Tezuka firmware " + payload.Trim() + " on " + Settings.PlutoIp + ".");
            }
            // e.g. "tezuka/main/temp", "tezuka/tx/underflow" on the STATUS tab
            RaiseTelemetry("tezuka/" + key, payload);
        }

        public override async Task ConfigureAsync(TxParams p, bool pttOn)
        {
            await base.ConfigureAsync(p, pttOn);
            // The Tezuka dashboard can pause the modulator (DATV page); make sure it runs.
            await Cmd("tx/stream/run", "1");
        }

        public override async Task SendCallsignAsync()
        {
            await base.SendCallsignAsync();
            RaiseLog("Tezuka stores the callsign and restarts by itself; reconnect when it is back (about 30 s).");
        }
    }
}
