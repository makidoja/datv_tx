using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace DatvTx.Core
{
    [TypeConverter(typeof(EnumDescConverter))]
    public enum Pluto0303PowerMethod
    {
        [Description("Auto (direct, then MQTT, then save)")] Auto,
        [Description("Direct TX gain (web control)")] Direct,
        [Description("MQTT plutodvb/subvar/power")] Mqtt,
        [Description("Save and restart (2 s break)")] SaveRestart
    }

    [TypeConverter(typeof(EnumDescConverter))]
    public enum HardwareType
    {
        [Description("Pluto - F5OEO MQTT firmware")] PlutoF5oeoMqtt,
        [Description("Pluto / LibreSDR - F5OEO Tezuka firmware")] PlutoTezuka,
        [Description("Pluto - F5OEO 0303 firmware (web control)")] Pluto0303,
        [Description("Pluto - older F5OEO firmware (UDP only)")] PlutoLegacyUdp,
        [Description("Pluto - standard ADI firmware (PC modulator)")] PlutoStock,
        [Description("LimeSDR Mini (built-in modulator)")] LimeSdr,
        [Description("HackRF One (built-in modulator)")] HackRf,
        [Description("BATC Muntjac (70 cm / 13 cm, USB)")] Muntjac,
        [Description("ESP32-C3 DATV (SP8ESA firmware, 13 cm, USB)")] Esp32Datv,
        [Description("Local test - no radio")] LocalTest
    }

    [TypeConverter(typeof(EnumDescConverter))]
    public enum RunMode
    {
        [Description("Encode and transmit")] Encode,
        [Description("Control radio only (external encoder, e.g. OBS)")] ControlOnly
    }

    public enum InputType { Capture, NetworkUdp, NetworkRtmp, File, SyncTest, TestCard, NetworkSrt, NetworkUrl, Pictures }   // new types go on the end: memories store the number
    public enum EncoderType { Software, Nvidia }
    public enum StreamProtocol { Udp, Srt }
    public enum RxPlayer { Ffplay, Mpv }

    /// <summary>
    /// Persistent settings. Mirrors config-tx.ini / config-rx.ini from DATV-NotSoEasy (DL5OCD).
    /// Shown in the Settings dialog via a PropertyGrid.
    /// </summary>
    public class AppSettings
    {
        // ---------------- Station ----------------
        [Category("1 Station"), DisplayName("Time-out timer (minutes)"), Description("PTT goes off by itself after this many minutes on air, with a countdown under the traffic light in the last minute (press PTT again to carry on). A safety net if the station is left on air. 0 = off.")]
        public double TimeOutMinutes { get; set; } = 0;

        [Category("1 Station"), DisplayName("PTT lock: channel in use"), Description("On QO-100, PTT is refused when the BATC spectrum shows another signal on your channel. Press PTT again within 5 seconds to transmit anyway. Without the spectrum (no internet) PTT works as usual, with a note in the log. Keeps the spectrum feed running even while SPECTRUM is hidden.")]
        public bool PttLockBusy { get; set; } = true;

        [Category("1 Station"), DisplayName("PTT lock: signal level (dB)"), Description("How far over the noise something on your channel must be to count as a signal, 1 to 10 dB. Lower finds weaker stations but may refuse an empty channel.")]
        public double PttLockDb { get; set; } = 2.5;

        [Category("1 Station"), DisplayName("Level target (dBb)"), Description("Above the rates in Level targets by symbol rate (over 500 KS as standard): LEVEL in the TRANSMIT panel brings your signal to this level against the QO-100 beacon and holds it there. -1.0 is a safe start: at 500 kS the BATC wideband monitor can show over power from about -0.8 dBb.")]
        public double LevelTargetDbb { get; set; } = -1.0;

        [Category("1 Station"), DisplayName("Level targets by symbol rate"), Description("LEVEL's target for each symbol rate, as \"KS=dBb\" pairs: a signal uses the first rate at or above its own. Narrow signals need more against the beacon than wide ones. Above the highest rate listed, Level target is used.")]
        public string LevelTargets { get; set; } = DefaultLevelTargets;
        public const string DefaultLevelTargets = "66=+1.0; 125=+0.5; 250=0; 333=0; 500=-0.8";

        /// <summary>LEVEL's target for a symbol rate: the first rate in Level targets at or above it, else Level target.</summary>
        public double LevelTargetFor(int sr)
        {
            var pairs = new System.Collections.Generic.List<System.Tuple<int, double>>();
            foreach (string part in (LevelTargets ?? "").Split(';', ','))
            {
                var kv = part.Split('=');
                int k; double v;
                if (kv.Length == 2 && int.TryParse(kv[0].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out k)
                    && double.TryParse(kv[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && k > 0 && v > -30 && v < 10)
                    pairs.Add(System.Tuple.Create(k, v));
            }
            pairs.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            foreach (var t in pairs) if (sr > 0 && sr <= t.Item1) return t.Item2;
            return LevelTargetDbb;
        }

        [Category("1 Station"), DisplayName("Automatic power back-off"), Description("While on air on QO-100: if your signal stays at OVER POWER against the beacon (-0.5 dBb or more) for 5 s, the power is turned down 0.5 dB at a time (every 5 s) until it is back in the amber. Off by default.")]
        public bool AutoPowerBackOff { get; set; } = false;

        [Category("1 Station"), DisplayName("Callsign"), Description("Your callsign, optionally followed by a name, e.g. \"ON6AJ - Alex\". The whole text is the DVB service name receivers show; only the callsign itself (up to the first space) is used to address the Pluto.")]
        public string Callsign { get; set; } = "";

        /// <summary>
        /// Just the callsign from <see cref="Callsign"/>: the first run of letters, digits and '/' (e.g. "ON6AJ"
        /// from "ON6AJ - Alex", "G4ABC/P" from "G4ABC/P portable"). Used for the Pluto MQTT topics, which must
        /// match the callsign set in the Pluto.
        /// </summary>
        [Browsable(false), JsonIgnore]
        public string StationCallsign { get { return CallsignOnly(Callsign); } }

        public static string CallsignOnly(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var m = System.Text.RegularExpressions.Regex.Match(text.Trim(), "^[A-Za-z0-9/]+");
            return m.Success ? m.Value.TrimEnd('/') : text.Trim();
        }

        [Category("1 Station"), DisplayName("Locator"), Description("Your Maidenhead locator, e.g. IO92IQ or QF22LB. Shown on the test card and the picture slideshow.")]
        public string Locator { get; set; } = "";

        [Category("1 Station"), DisplayName("Banner message"), Description("Your own text in the scrolling banner of the test card and the Pictures slideshow, e.g. \"All the best - Xmas greets\". Blank = none.")]
        public string BannerMessage { get; set; } = "";

        [Category("1 Station"), DisplayName("Guide title (EIT)"), Description("Title of the programme guide entry sent in the stream (EIT, with the time). Receivers show it: DATV-OT in its PIDs tab, OpenTuner as TELE. Can be changed while on air. Blank title and text = no guide. Needs the stream relay (UDP radios: Pluto, Tezuka, Portsdown...).")]
        public string EitTitle { get; set; } = "";

        [Category("1 Station"), DisplayName("Guide text (EIT)"), Description("Longer text for the programme guide entry, e.g. what you're showing or a message to viewers. Up to 1500 characters. Can be changed while on air.")]
        public string EitText { get; set; } = "";

        [Category("1 Station"), DisplayName("Test card time"), Description("Clock on the test card and slideshow: UTC, Local (this PC's time zone, daylight saving included), or a fixed offset from UTC such as +10, +11 or -5.5.")]
        public string TestCardTime { get; set; } = "UTC";

        [Category("1 Station"), DisplayName("Service provider"), Description("DVB service provider name shown on receivers.")]
        public string ServiceProvider { get; set; } = "DATV-TX";

        // ---------------- Hardware ----------------
        [Category("2 Hardware"), DisplayName("Transmitter"), Description("Which radio / modulator to use.")]
        [JsonConverter(typeof(StringEnumConverter))]
        public HardwareType Hardware { get; set; } = HardwareType.PlutoF5oeoMqtt;

        [Category("2 Hardware"), DisplayName("Run mode"), Description("Encode: this app encodes and sends the stream. Control only: an external encoder (OBS etc.) sends the stream, this app only steers the radio.")]
        [JsonConverter(typeof(StringEnumConverter))]
        public RunMode Mode { get; set; } = RunMode.Encode;

        [Category("2 Hardware"), DisplayName("Pluto IP address")]
        public string PlutoIp { get; set; } = "192.168.2.1";

        [Category("2 Hardware"), DisplayName("Pluto stream port"), Description("UDP port the Pluto listens on for the transport stream (DATV-NotSoEasy default 8282).")]
        public int PlutoPort { get; set; } = 8282;

        [Category("2 Hardware"), DisplayName("Pluto MQTT port")]
        public int PlutoMqttPort { get; set; } = 1883;

        [Category("2 Hardware"), DisplayName("Pluto command root"), Description("MQTT command root. Leave blank to use cmd/pluto/<Callsign>.")]
        public string CmdRoot { get; set; } = "";

        [Category("2 Hardware"), DisplayName("Stream protocol"), Description("UDP (normal) or SRT.")]
        [JsonConverter(typeof(StringEnumConverter))]
        public StreamProtocol Protocol { get; set; } = StreamProtocol.Udp;

        [Category("2 Hardware"), DisplayName("Pace UDP output (Local test)"), Description("Send the stream at an even rate instead of in bursts. Needed for a Portsdown's IPTS input and other receivers with small buffers.")]
        public bool PaceUdp { get; set; } = true;

        [Category("2 Hardware"), DisplayName("Local test address"), Description("Where the stream goes in Local test mode.")]
        public string LocalTestUrl { get; set; } = "udp://230.0.0.10:10000";

        // ---------------- Pluto modulator (F5OEO MQTT) ----------------
        [Category("2 Hardware"), DisplayName("Power limit (dB)"), Description("Top of the power slider. 0 dB = full output. Set lower to protect a PA from overdrive.")]
        public double PowerLimitDb { get; set; } = 0;

        [Category("2 Hardware"), DisplayName("Power offset (dB)"), Description("Added to the power of every memory recalled on this radio (and taken off again when one is stored), so the same memories suit radios or amplifiers of different strength. E.g. -6 for a radio that needs 6 dB less drive. Memory files are not changed. 0 = none.")]
        public double PowerOffsetDb { get; set; } = 0;

        /// <summary>Live fine tune (TRANSMIT panel), kHz added to the TX frequency.</summary>
        [Browsable(false)] public double FineTuneKHz { get; set; } = 0;

        [Category("2 Hardware"), DisplayName("Frequency correction (kHz)"), Description("This radio's frequency error, corrected on everything sent to it: e.g. +2.5 if it transmits 2.5 kHz low. The DVB tab and spectrum keep showing the intended frequency.")]
        public double FreqCorrectionKHz { get; set; } = 0;

        [Category("2 Hardware"), DisplayName("Power slider bottom (dB)"), Description("Bottom of the power slider. Raise it (e.g. -40) so the slider only covers the range you use: dragging is then much finer. -90 = the radio's lowest.")]
        public double PowerSliderMinDb { get; set; } = -90;

        [Category("3 Pluto modulator"), DisplayName("PTT: wait for empty frame queue"), Description("Tezuka / F5OEO MQTT: while in standby the Pluto keeps filling its frame queue, and unmuting does not empty it, so the picture can start up to about 10 s late (longer at low symbol rates) and stay late for minutes. On: PTT goes on just after the Pluto has emptied the queue (a wait of up to one queue cycle). Off: PTT at once.")]
        public bool PttWaitForQueue { get; set; } = true;

        [Category("3 Pluto modulator"), DisplayName("0303: live power method"), Description("How a Pluto with 0303 firmware gets power changes while on air. Auto: straight to the Pluto's TX gain (checked by reading it back), else the Pluto's MQTT (plutodvb/subvar/power), else saved like Apply Settings (2 s restart). Choose one to force it.")]
        [JsonConverter(typeof(StringEnumConverter))]
        public Pluto0303PowerMethod Pluto0303Power { get; set; } = Pluto0303PowerMethod.Auto;

        [Category("3 Pluto modulator"), DisplayName("Fetch TS bitrate from Pluto"), Description("Ask the Pluto for the exact TS bitrate instead of calculating it (most accurate).")]
        public bool FetchTsBitrate { get; set; } = true;

        [Category("3 Pluto modulator"), DisplayName("TX stream mode"), Description("dvbs2-ts (normal) or dvbs.")]
        public string TxStreamMode { get; set; } = "dvbs2-ts";

        [Category("3 Pluto modulator"), DisplayName("Variable FEC"), Description("VBR modulator: FEC is adjusted to the input bitrate between the minimum FEC for the mode and the FEC range.")]
        public bool VariableFec { get; set; } = false;

        [Category("3 Pluto modulator"), DisplayName("FEC range (0-11)")]
        public int FecRange { get; set; } = 10;

        [Category("3 Pluto modulator"), DisplayName("Encoder VBR"), Description("Only with Variable FEC. Not recommended at low SR.")]
        public bool Vbr { get; set; } = false;

        [Category("3 Pluto modulator"), DisplayName("AGC gain"), Description("-100 = AGC off.")]
        public int AgcGain { get; set; } = -100;

        [Category("3 Pluto modulator"), DisplayName("Gain variable")]
        public bool GainVariable { get; set; } = false;

        [Category("3 Pluto modulator"), DisplayName("NCO / RIT (Hz)")]
        public int NcoHz { get; set; } = 0;

        [Category("3 Pluto modulator"), DisplayName("TS source mode"), Description("0 = UDP, 1 = file, 2 = internal pattern.")]
        public int TsSourceMode { get; set; } = 0;

        [Category("3 Pluto modulator"), DisplayName("TS source file")]
        public string TsSourceFile { get; set; } = "\\path\\to\\file";

        [Category("3 Pluto modulator"), DisplayName("Reboot Pluto on stop")]
        public bool RebootOnStop { get; set; } = false;

        // ---------------- LimeSDR / HackRF (built-in modulator) ----------------
        [Category("3b LimeSDR / HackRF"), DisplayName("SDR driver folder"), Description("Folder with LimeSuite.dll / hackrf.dll. Blank = this program's folder, then C:\\Program Files\\PothosSDR\\bin, then PATH.")]
        public string SdrDriverFolder { get; set; } = "";

        [Category("3b LimeSDR / HackRF"), DisplayName("Modulator UDP port"), Description("Local port the built-in modulator listens on for the transport stream.")]
        public int ModulatorPort { get; set; } = 10100;

        [Category("3b LimeSDR / HackRF"), DisplayName("Samples per symbol"), Description("0 = automatic (Lime: >= 1 MS/s, HackRF: >= 2 MS/s).")]
        public int Upsample { get; set; } = 0;

        [Category("3b LimeSDR / HackRF"), DisplayName("HackRF RF amplifier"), Description("Adds about 11 dB. Off unless you need it - check your PA drive level first.")]
        public bool HackRfAmp { get; set; } = false;

        [Category("3c BATC Muntjac"), DisplayName("Muntjac COM port"), Description("Blank = find the Muntjac automatically (USB 2E8A:000A). Or enter e.g. COM7.")]
        public string MuntjacPort { get; set; } = "";

        [Category("3d ESP32-C3 DATV"), DisplayName("ESP32 COM port"), Description("Blank = find the board automatically (Espressif USB 303A:1001). Or enter e.g. COM5 or /dev/ttyACM0.")]
        public string Esp32Port { get; set; } = "";

        [Category("3d ESP32-C3 DATV"), DisplayName("ESP32 level at 0 dB"), Description("Firmware output level (1-480) when the power slider is at 0 dB. Not calibrated power. Usable range is about 15-250: linear to about 100, compresses above about 250 (more distortion). Default 250.")]
        public int Esp32MaxLevel { get; set; } = 250;

        [Category("3d ESP32-C3 DATV"), DisplayName("ESP32 lowest level"), Description("Level at the bottom of the power slider (1-480); the slider's lowest dB is worked out from this. The signal is cleanest around level 100 (-8 dB); below about 15 the board's carrier leak shows as a spike. Use an attenuator for less power. Default 75 (-10.5 dB).")]
        public int Esp32MinLevel { get; set; } = 75;

        [Category("3d ESP32-C3 DATV"), DisplayName("ESP32 highest level"), Description("Level at the top of the power slider (1-480); the slider's highest dB is worked out from this. Above about 125 the output compresses and the signal gets dirtier. Default 125 (-6 dB).")]
        public int Esp32TopLevel { get; set; } = 125;

        [Category("3d ESP32-C3 DATV"), DisplayName("ESP32 DC trim I / Q (codes)"), Description("Carrier leak correction for your board, as \"I Q\" in DAC codes (-512..512), e.g. \"1.5 -0.75\". Blank or 0 0 = none.")]
        public string Esp32DcTrim { get; set; } = "0 0";

        [Category("3d ESP32-C3 DATV"), DisplayName("ESP32 IQ gain / phase"), Description("Image correction for your board, as \"gain phase\": Q gain 0.7..1.3 and Q phase -40..40 degrees. Default \"1.0 0\".")]
        public string Esp32IqTrim { get; set; } = "1.0 0";

        [Category("3b LimeSDR / HackRF"), DisplayName("Lime calibration at start"), Description("Run LimeSuite TX calibration (reduces carrier leak and image).")]
        public bool LimeCalibrate { get; set; } = true;

        [Category("5 Encoder"), DisplayName("Monitor player"), Description("Player used by MONITOR STREAM.")]
        [JsonConverter(typeof(StringEnumConverter))]
        public RxPlayer Player { get; set; } = RxPlayer.Ffplay;

        [Category("5 Encoder"), DisplayName("Relay stream for monitoring"), Description("The encoder sends to DATV-TX, which passes every packet on to the radio unchanged and, while MONITOR STREAM is open, a copy to the player. Turn off to send straight to the radio (MONITOR STREAM then works in Local test only). UDP only, not SRT.")]
        public bool MonitorRelay { get; set; } = true;

        // ---- OUTPUTS tab: relays / Arduino pins for amplifier and sequencer control (set on the tab, not here)
        [Browsable(false)] public List<DatvTx.Core.Outputs.OutputRule> OutputRules { get; set; } = new List<DatvTx.Core.Outputs.OutputRule>();
        [Browsable(false)] public double OutputDelaySeconds { get; set; } = 3;
        [Browsable(false)] public string ArduinoPort { get; set; } = "";
        /// <summary>Tasmota devices for outputs "tas1".."tas4": "IP" or "IP:relay", comma separated (OUTPUTS tab).</summary>
        [Browsable(false)] public string TasmotaDevices { get; set; } = "";
        /// <summary>Which Tasmota device (1-4) the PA button in the TRANSMIT panel switches and reads power from; 0 = none.</summary>
        [Browsable(false)] public int PaTasmota { get; set; } = 0;
        /// <summary>PTT waits for the Tasmota outputs ticked for PTT to report ON; no answer = no transmit (OUTPUTS tab). Idea from DG7NDV.</summary>
        [Browsable(false)] public bool PttConfirmTasmota { get; set; } = true;
        /// <summary>How long PTT waits for that confirmation (ms).</summary>
        [Browsable(false)] public int PttConfirmTimeoutMs { get; set; } = 3000;
        /// <summary>DG7NDV: "socket watts=transmit watts; ..." (1 to 3 pairs) for the guide variable %TXPOWER% (OUTPUTS tab).</summary>
        [Browsable(false)] public string PaPowerTable { get; set; } = "";

        [Category("8 Remote control (MQTT)"), DisplayName("Tasmota user"), Description("Tasmota web password protection: the user name (usually admin). Blank password = none.")]
        public string TasmotaUser { get; set; } = "admin";

        [Category("8 Remote control (MQTT)"), DisplayName("Tasmota password"), Description("Tasmota web password, if your devices have one set. Blank = none.")]
        public string TasmotaPassword { get; set; } = "";

        // ---- programme guide (EIT tab)
        [Browsable(false)] public bool EitEnabled { get; set; } = true;
        [Browsable(false)] public List<string> EitSaved { get; set; } = new List<string>();

        [Category("5 Encoder"), DisplayName("Monitor port"), Description("Local UDP port the MONITOR STREAM player listens on (on this PC).")]
        public int MonitorPort { get; set; } = 10101;

        /// <summary>Monitor player volume 0-100 and mute, set from the MONITOR tab.</summary>
        [Browsable(false)] public int MonitorVolume { get; set; } = 80;
        [Browsable(false)] public bool MonitorMute { get; set; }

        // ---------------- Encoder ----------------
        [Category("5 Encoder"), DisplayName("FFmpeg folder"), Description("Folder containing ffmpeg.exe and ffplay.exe. Blank = the ffmpeg folder next to this program.")]
        public string FfmpegFolder { get; set; } = "";

        [Category("5 Encoder"), DisplayName("mpv.exe path"), Description("Optional, for the mpv player.")]
        public string MpvPath { get; set; } = "";

        [Browsable(false)]
        [JsonConverter(typeof(StringEnumConverter))]
        public EncoderType Encoder { get; set; } = EncoderType.Software;

        [Category("5 Encoder"), DisplayName("Audio codec"), Description("aac, libfdk_aac or ac3.")]
        public string AudioCodec { get; set; } = "aac";

        [Category("5 Encoder"), DisplayName("Audio sample rate")]
        public int AudioSampleRate { get; set; } = 48000;

        [Category("5 Encoder"), DisplayName("Software preset (x264/x265)")]
        public string PresetSoft { get; set; } = "medium";

        [Category("5 Encoder"), DisplayName("VVC preset")]
        public string PresetVvc { get; set; } = "faster";

        [Category("5 Encoder"), DisplayName("NVIDIA preset"), Description("(follow Picture quality) = follow Picture quality on the DVB tab. Or p1 (fastest) to p7 (best). Anything else is ignored.")]
        [TypeConverter(typeof(NvencPresetConverter))]
        public string PresetHard { get; set; } = "";

        [Browsable(false)] // AV1 is now rate-controlled like the other codecs (TS bitrate), this is no longer used
        public int Av1Quality { get; set; } = 10;

        // ---------------- Input ----------------
        [Category("6 Input"), DisplayName("Start OBS automatically"), Description("When the video device is OBS's virtual camera and OBS isn't running, START opens OBS with its virtual camera on.")]
        public bool StartObs { get; set; } = true;

        [Category("6 Input"), DisplayName("OBS program"), Description("Blank = find OBS Studio automatically. Or the full path to obs64.exe (Linux: obs).")]
        public string ObsPath { get; set; } = "";

        [Category("6 Input"), DisplayName("OBS start-up wait (s)"), Description("How long to give OBS to load and start its virtual camera before encoding (3-60).")]
        public int ObsStartWaitSeconds { get; set; } = 8;

        [Category("6 Input"), DisplayName("UDP input"), Description("Used when input is Network UDP.")]
        public string InputUdp { get; set; } = "udp://230.0.0.11:20000";

        [Category("6 Input"), DisplayName("RTMP input"), Description("Used when input is Network RTMP (this app listens).")]
        public string InputRtmp { get; set; } = "rtmp://127.0.0.1:20000/live/aaaa";

        [Category("6 Input"), DisplayName("SRT input"), Description("Used when input is Network SRT. mode=listener: this app waits for OBS (Stream → Custom, server srt://<this PC's address>:9000). latency is in microseconds.")]
        public string InputSrt { get; set; } = "srt://0.0.0.0:9000?mode=listener&latency=200000";

        [Category("6 Input"), DisplayName("Network URL input"), Description("Used when input is Network URL: an IP camera or stream, e.g. rtsp://192.168.1.100:554/stream1, http://…, https://…, rtp://@239.0.0.1:5004.")]
        public string InputUrl { get; set; } = "rtsp://192.168.1.100:554/stream1";

        [Category("6 Input"), DisplayName("Pictures: seconds each"), Description("Input Pictures: how long each picture shows before the next (a folder of pictures plays in name order, then repeats).")]
        public double PictureSeconds { get; set; } = 10;

        [Category("6 Input"), DisplayName("Receive MER at beacon level (dB)"), Description("Narrow signals (DVB tab): the MER your receiver shows for your own signal at beacon level - DG7NDV measured about 7.3 dB at 19-20 KS on QO-100. The DVB tab compares it with the Es/N0 the chosen modulation and FEC need.")]
        public double RxMerDb { get; set; } = 7.3;

        [Category("6 Input"), DisplayName("Pictures: scrolling banner"), Description("Input Pictures: show the scrolling banner (callsign, locator, time, transmission details) along the bottom.")]
        public bool PictureBanner { get; set; } = true;

        [Category("6 Input"), DisplayName("RTMP: wait for the stream (listen)"), Description("On: DATV-TX is the RTMP server and OBS streams to it (rtmp://this PC:port/...). Off: DATV-TX plays an RTMP stream from another server.")]
        public bool RtmpListen { get; set; } = true;

        [Category("6 Input"), DisplayName("File loop"), Description("-1 = loop forever, 0 = play once.")]
        public int FileLoop { get; set; } = -1;

        // ---------------- Transport stream (advanced) ----------------
        // ---------------- Web control (idea and first version DG7NDV) ----------------
        [Category("8b Web control"), DisplayName("Enable web control"), Description("A small web page and JSON API to control DATV-TX from a browser, phone or script: START, STOP, PTT, power, PA, LEVEL, memories, guide. Off by default. See HELP → Web control.")]
        public bool WebApiEnabled { get; set; } = false;

        [Category("8b Web control"), DisplayName("Port"), Description("TCP port: open http://127.0.0.1:<port>/ on this PC.")]
        public int WebApiPort { get; set; } = 8450;

        [Category("8b Web control"), DisplayName("Allow other computers"), Description("Off = this PC only (127.0.0.1). On = phones and computers on your network can use it; a token is then required. Never open the port to the internet.")]
        public bool WebApiLan { get; set; } = false;

        [Category("8b Web control"), DisplayName("Token"), PasswordPropertyText(true), Description("Password for the web control (the page asks for it once). Required when other computers are allowed; blank on this-PC-only means no password.")]
        public string WebApiToken { get; set; } = "";

        [Category("8b Web control"), DisplayName("Allow transmit"), Description("Off: the web control can STOP, switch PTT OFF and show the status, but not START, PTT ON, change the power or switch the PA on.")]
        public bool WebApiAllowTx { get; set; } = true;

        [Category("8 Remote control (MQTT)"), DisplayName("Enable remote control"), Description("Connect to an MQTT broker (e.g. Mosquitto) to publish DATV-TX's status and accept commands. See HELP → Remote control.")]
        public bool RemoteMqttEnabled { get; set; } = false;

        [Category("8 Remote control (MQTT)"), DisplayName("Broker address"), Description("IP address or name of the MQTT broker (127.0.0.1 if it runs on this PC).")]
        public string RemoteMqttHost { get; set; } = "127.0.0.1";

        [Category("8 Remote control (MQTT)"), DisplayName("Broker port"), Description("Usually 1883.")]
        public int RemoteMqttPort { get; set; } = 1883;

        [Category("8 Remote control (MQTT)"), DisplayName("User name"), Description("Leave blank if the broker needs no login.")]
        public string RemoteMqttUser { get; set; } = "";

        [Category("8 Remote control (MQTT)"), DisplayName("Password"), PasswordPropertyText(true), Description("Broker password (stored in the settings file as plain text).")]
        public string RemoteMqttPassword { get; set; } = "";

        [Category("8 Remote control (MQTT)"), DisplayName("Base topic"), Description("Blank = datvtx/<your callsign>. Status goes to <base>/state, commands to <base>/cmd/….")]
        public string RemoteMqttTopic { get; set; } = "";

        [Category("8 Remote control (MQTT)"), DisplayName("Allow transmit commands"), Description("Accept START, PTT ON and power commands over MQTT. Off = status only, memory recall and STOP / PTT OFF. Only turn this on with a broker you control.")]
        public bool RemoteAllowTx { get; set; } = false;

        [Category("8b Sub-stream (remote viewing)"), DisplayName("Enable sub-stream"), Description("A small extra stream of what you transmit, for Home Assistant, VLC or a phone. Starts with START. Doesn't change what goes to the radio. See HELP → Sub-stream.")]
        public bool SubStreamEnabled { get; set; } = false;

        [Category("8b Sub-stream (remote viewing)"), DisplayName("Codec"), Description("libx264 (H.264) plays almost everywhere; h264_nvenc / h264_qsv / h264_amf use the graphics card; libx265 = H.265.")]
        [TypeConverter(typeof(SubStreamCodecConverter))]
        public string SubStreamCodec { get; set; } = "libx264";

        [Category("8b Sub-stream (remote viewing)"), DisplayName("Width"), Description("Largest width in pixels (the picture keeps its shape).")]
        public int SubStreamWidth { get; set; } = 640;

        [Category("8b Sub-stream (remote viewing)"), DisplayName("Height"), Description("Largest height in pixels.")]
        public int SubStreamHeight { get; set; } = 360;

        [Category("8b Sub-stream (remote viewing)"), DisplayName("Frame rate"), Description("Frames per second.")]
        public double SubStreamFps { get; set; } = 10;

        [Category("8b Sub-stream (remote viewing)"), DisplayName("Video bitrate (kb/s)"), Description("e.g. 300-1000.")]
        public int SubStreamBitrateK { get; set; } = 500;

        [Category("8b Sub-stream (remote viewing)"), DisplayName("Audio"), Description("Include the sound (AAC 48 kb/s).")]
        public bool SubStreamAudio { get; set; } = true;

        [Category("8b Sub-stream (remote viewing)"), DisplayName("RTSP port"), Description("Port of the built-in RTSP server (MediaMTX). Watch at rtsp://<this PC>:<port>/<path>.")]
        public int SubStreamRtspPort { get; set; } = 8554;

        [Category("8b Sub-stream (remote viewing)"), DisplayName("RTSP path"), Description("The name at the end of the address (default datvtx).")]
        public string SubStreamPath { get; set; } = "datvtx";

        [Category("8b Sub-stream (remote viewing)"), DisplayName("Own server (optional)"), Description("Blank = built-in RTSP server. Or publish to your own: rtsp://… (MediaMTX, go2rtc), rtmp://…, srt://…, udp://… or rtp://….")]
        public string SubStreamServer { get; set; } = "";

        [Category("9 Updates"), DisplayName("Check for updates"), Description("Look for a newer release on GitHub when the app starts.")]
        public bool CheckForUpdates { get; set; } = true;

        [Category("7 Transport stream"), DisplayName("Audio level (dB)"), Description("Turns the sound up or down before it is encoded, e.g. -6 if receivers hear it too loud or distorted. Mono is already brought down 3 dB to match stereo.")]
        public double AudioGainDb { get; set; } = 0;

        [Category("7 Transport stream"), DisplayName("Audio limiter"), Description("Hold loud peaks just below full scale (-1 dB). Off by default: on loud, bass-heavy music it can make the bass sound rough. Better to keep the source's peaks below about -3 dB on the audio meter.")]
        public bool AudioLimiter { get; set; } = false;

        [Category("7 Transport stream"), DisplayName("Audio sync offset (s)"), Description("Set at START (FFmpeg's -itsoffset). For adjusting while on air, use Lip sync on the DVB tab, which adds to this.")]
        public double AudioOffset { get; set; } = -0.20;
        /// <summary>Lip sync slider on the DVB tab (ms, positive = sound later), adjustable on air.</summary>
        [Browsable(false)] public int LipSyncMs { get; set; } = 0;
        /// <summary>EXPERT tab: the values saved with SAVE AS DEFAULT, and the ones they replaced (LOAD PREVIOUS DEFAULT).</summary>
        [Browsable(false)] public ExpertParams ExpertDefault { get; set; }
        [Browsable(false)] public ExpertParams ExpertDefaultPrevious { get; set; }
        [Category("7 Transport stream"), DisplayName("Video PID")] public int VideoPid { get; set; } = 256;
        [Category("7 Transport stream"), DisplayName("Audio PID")] public int AudioPid { get; set; } = 257;
        [Category("7 Transport stream"), DisplayName("PMT PID")] public int PmtPid { get; set; } = 4095;
        [Category("7 Transport stream"), DisplayName("Start PID (PCR)")] public int StartPid { get; set; } = 256;
        [Category("7 Transport stream"), DisplayName("Network ID")] public int NetworkId { get; set; } = 1;
        [Category("7 Transport stream"), DisplayName("Transport stream ID")] public int StreamId { get; set; } = 4095;
        [Category("7 Transport stream"), DisplayName("Service ID"), Description("Program / service number in the PAT, PMT and SDT (FFmpeg's default is 1).")] public int ServiceId { get; set; } = 1;
        [Category("7 Transport stream"), DisplayName("PAT period (s)")] public double PatPeriod { get; set; } = 0.4;
        [Category("7 Transport stream"), DisplayName("PCR period (ms)")] public int PcrPeriod { get; set; } = 20;
        [Category("7 Transport stream"), DisplayName("Realtime buffer (MB)")] public int RtBufMb { get; set; } = 300;
        [Category("7 Transport stream"), DisplayName("Max delay (ms)")] public int MaxDelayMs { get; set; } = 2000;
        [Category("7 Transport stream"), DisplayName("Max interleave (s)")] public int MaxInterleaveS { get; set; } = 4;
        [Category("7 Transport stream"), DisplayName("Buffer factor"), Description("Encoder buffer in seconds of video. Larger values can let bursts exceed the channel rate.")] public double BufFactor { get; set; } = 1;

        [Category("5 Encoder"), DisplayName("Constant video rate (old)"), Description("Force the encoder to a fixed rate (minrate = maxrate), as DATV-NotSoEasy does. Off = the encoder may spend fewer bits on still scenes and save them for motion; the transport stream stays at a constant rate either way. Off scored slightly better in VMAF tests.")]
        public bool StrictCbr { get; set; } = false;

        [Category("5 Encoder"), DisplayName("Expert Mode"), Description("Shows the EXPERT tab: override the video bitrate, keyframe interval, encoder preset / tune / profile, audio, PIDs, service names and add your own FFmpeg options. They are saved with each memory, so recalling a memory brings its whole setup back. Off = all expert values are ignored.")]
        public bool ExpertMode { get; set; } = false;
        [Browsable(false)] public int ThreadQueueK { get; set; } = 10;
        [Category("7 Transport stream"), DisplayName("UDP FIFO buffer (M)")] public int FifoBufMb { get; set; } = 50;

        // ---------------- Not shown in the grid ----------------
        [Browsable(false)] public TxParams LastRun { get; set; } = new TxParams();
        [Browsable(false)] public List<TxParams> Profiles { get; set; } = new List<TxParams>();
        [Browsable(false)] public List<TxMemory> Memories { get; set; } = new List<TxMemory>();

        /// <summary>Saved radios (RADIOS tab); the active one's values are also in the Hardware / Pluto / … properties above.</summary>
        [Browsable(false)] public List<RadioProfile> Radios { get; set; } = new List<RadioProfile>();
        [Browsable(false)] public string ActiveRadioId { get; set; } = "";
        [Browsable(false)] public bool ShowSpectrum { get; set; } = true;
        [Browsable(false)] public int SettingsVersion { get; set; } = 0;
        [Browsable(false)] public bool CompactMode { get; set; } = false;
        [Browsable(false)] public int NormalWidth { get; set; } = 1060;
        [Browsable(false)] public int NormalHeight { get; set; } = 900;
        [Browsable(false)] public int CompactWidth { get; set; } = 320;
        [Browsable(false)] public int CompactHeight { get; set; } = 660;

        [Browsable(false)] public bool AlwaysOnTop { get; set; } = false;

        /// <summary>No longer used: the ON TOP button controls always-on-top in both views. Kept so old settings files load.</summary>
        [Browsable(false)] public bool CompactOnTop { get; set; } = false;

        [Browsable(false), JsonIgnore]
        public string EffectiveCmdRoot
        {
            get { return string.IsNullOrWhiteSpace(CmdRoot) ? "cmd/pluto/" + StationCallsign : CmdRoot.Trim().TrimEnd('/'); }
        }

        [Browsable(false), JsonIgnore]
        public string FfmpegExe { get { return Path.Combine(EffectiveFfmpegFolder, Platform.Exe("ffmpeg")); } }

        /// <summary>
        /// NVIDIA codecs use the bundled FFmpeg 7.1 build (NVENC SDK 11.1, driver 470+) unless the user
        /// chose their own FFmpeg folder; everything else uses the main build.
        /// </summary>
        public string FfmpegExeFor(string codec)
        {
            if (string.IsNullOrWhiteSpace(FfmpegFolder) && codec != null && codec.EndsWith("_nvenc", StringComparison.Ordinal))
            {
                string compat = Path.Combine(EffectiveFfmpegFolder, "nvenc-compat", Platform.Exe("ffmpeg"));
                if (File.Exists(compat)) return compat;
            }
            return FfmpegExe;
        }

        [Browsable(false), JsonIgnore]
        public string FfplayExe { get { return Path.Combine(EffectiveFfmpegFolder, Platform.Exe("ffplay")); } }

        [Browsable(false), JsonIgnore]
        public string EffectiveFfmpegFolder
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(FfmpegFolder)) return FfmpegFolder;
                string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg");
                if (Platform.IsWindows || File.Exists(Path.Combine(bundled, "ffmpeg"))) return bundled;
                // Linux without a bundled build: the system FFmpeg (sudo apt install ffmpeg)
                string sys = Platform.FindOnPath("ffmpeg");
                return sys != null ? Path.GetDirectoryName(sys) : bundled;
            }
        }

        // ---------------- Load / save ----------------
        /// <summary>Self-test only: use another settings file.</summary>
        [Browsable(false), JsonIgnore] public static string SettingsPathOverride { get; set; }

        public static string SettingsPath
        {
            get
            {
                if (!string.IsNullOrEmpty(SettingsPathOverride)) return SettingsPathOverride;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DatvTx");
                return Path.Combine(dir, "settings.json");
            }
        }

        /// <summary>Set by <see cref="Load"/> when the settings file had to be recovered; the window logs it.</summary>
        [Browsable(false), JsonIgnore] public static string LoadNote { get; private set; }

        private static string BackupPath { get { return SettingsPath + ".bak"; } }

        private static AppSettings TryRead(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json)) return null;
                return JsonConvert.DeserializeObject<AppSettings>(json);
            }
            catch { return null; }
        }

        /// <summary>
        /// Loads the settings. If the file is damaged (e.g. power lost while saving) the backup from the save before is
        /// used, and the damaged file is kept aside, so radios and memories are never silently replaced by defaults.
        /// </summary>
        public static AppSettings Load()
        {
            LoadNote = null;
            var s = TryRead(SettingsPath);
            if (s == null && File.Exists(SettingsPath))
            {
                string aside = SettingsPath + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Copy(SettingsPath, aside, true); } catch { }
                s = TryRead(BackupPath);
                LoadNote = s != null
                    ? "The settings file was damaged; restored the copy from the previous save (damaged file kept as " + Path.GetFileName(aside) + ")."
                    : "The settings file was damaged and there was no good backup; starting with default settings (damaged file kept as " + Path.GetFileName(aside) + ").";
            }
            if (s == null) s = new AppSettings();
            s.Normalise();
            return s;
        }

        /// <summary>
        /// Saves safely: writes a new file, then swaps it in, keeping the previous file as settings .bak. A crash or
        /// power cut mid-save leaves either the old or the new settings, never a half-written file.
        /// </summary>
        public void Save()
        {
            var active = RadioProfiles.Find(this, ActiveRadioId);   // keep the selected radio's profile up to date
            if (active != null) RadioProfiles.Capture(this, active);
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            string tmp = SettingsPath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
            {
                w.Write(JsonConvert.SerializeObject(this, Formatting.Indented));
                w.Flush();
                fs.Flush(true);
            }
            if (File.Exists(SettingsPath))
            {
                try { File.Replace(tmp, SettingsPath, BackupPath, true); return; }
                catch (PlatformNotSupportedException) { }
                catch (IOException) { }
                // File.Replace unavailable on this file system: copy the old one aside, then move the new one in.
                File.Copy(SettingsPath, BackupPath, true);
                File.Delete(SettingsPath);
            }
            File.Move(tmp, SettingsPath);
        }

        public AppSettings Clone()
        {
            return JsonConvert.DeserializeObject<AppSettings>(JsonConvert.SerializeObject(this));
        }

        public void Normalise()
        {
            if (LastRun == null) LastRun = new TxParams();
            if (OutputRules == null) OutputRules = new List<DatvTx.Core.Outputs.OutputRule>();
            if (EitSaved == null) EitSaved = new List<string>();
            PresetHard = Codecs.ValidNvencPreset(PresetHard) ?? "";
            MonitorVolume = Math.Max(0, Math.Min(100, MonitorVolume));
            LipSyncMs = Math.Max(-AudioShifter.MaxMs, Math.Min(AudioShifter.MaxMs, LipSyncMs));
            if (WebApiPort < 1 || WebApiPort > 65535) WebApiPort = 8450;
            PttLockDb = double.IsNaN(PttLockDb) ? 2.5 : Math.Max(1, Math.Min(10, PttLockDb));
            PttConfirmTimeoutMs = Math.Max(500, Math.Min(10000, PttConfirmTimeoutMs));
            if (LastRun.AudioMode < 0 || LastRun.AudioMode > 2) LastRun.AudioMode = 0;
            if (Profiles == null) Profiles = new List<TxParams>();
            while (Profiles.Count < 3) Profiles.Add(null);
            if (SettingsVersion < 2)
            {
                // v0.1 used DATV-NotSoEasy's PWRLIM of -10 dB; the slider now goes to 0 dB by default.
                if (PowerLimitDb == -10) PowerLimitDb = 0;
                SettingsVersion = 2;
            }
            if (SettingsVersion < 3)
            {
                // v0.1.2 and earlier always ran NVENC at "slow" (DATV-NotSoEasy); now it follows the Speed preset.
                if (PresetHard == "slow") PresetHard = "";
                SettingsVersion = 3;
            }
            if (SettingsVersion < 4)
            {
                // v1.2.2 and earlier: ESP32 level at 0 dB defaulted to 100; the usable range is 15-250.
                if (Esp32MaxLevel == 100) Esp32MaxLevel = 250;
                SettingsVersion = 4;
            }
            if (SettingsVersion < 5)
            {
                // v1.2.4 and earlier let the ESP32 slider go from level 15 to 250; the usable clean range is 75-125.
                if (Esp32MinLevel == 15) Esp32MinLevel = 75;
                SettingsVersion = 5;
            }
            if (Memories == null) Memories = new List<TxMemory>();
            if (Memories.Count == 0)
                for (int i = 0; i < Profiles.Count; i++)
                    if (Profiles[i] != null) Memories.Add(new TxMemory { Name = "Profile " + (i + 1), Params = Profiles[i] });
            RadioProfiles.Ensure(this);
        }
    }

    /// <summary>A named stored set-up (frequency, mode and encoder settings).</summary>
    public class TxMemory
    {
        public string Name { get; set; } = "";
        public TxParams Params { get; set; } = new TxParams();
        /// <summary>The radio this memory uses (RADIOS tab); blank = whichever radio is selected.</summary>
        public string RadioId { get; set; } = "";
        public override string ToString() { return Name; }
    }

    /// <summary>
    /// The per-transmission parameters (what DATV-TX.bat asked for interactively, and stored in params.ini / favorite-x.ini).
    /// </summary>
    public class TxParams
    {
        // Source
        [JsonConverter(typeof(StringEnumConverter))]
        public InputType Input { get; set; } = InputType.Capture;
        /// <summary>Network inputs: send the stream as it comes, without decoding and encoding again (e.g. OBS's own
        /// encoder through its Custom Output (FFmpeg) to UDP). DATV-TX only re-packs it to the channel rate.</summary>
        public bool PassThrough { get; set; } = false;
        public string VideoDevice { get; set; } = "OBS Virtual Camera";
        public string AudioDevice { get; set; } = "";
        public string InputFile { get; set; } = "";
        /// <summary>Pictures input: sound file played on a loop (blank = the test card tune).</summary>
        public string PictureAudioFile { get; set; } = "";

        // Encoder
        public string Codec { get; set; } = "libx265";
        public string Preset { get; set; } = "veryfast";
        public string ImageSize { get; set; } = "1280x720";
        public double Fps { get; set; } = 25;
        public int AudioChannels { get; set; } = 2;
        public int AudioBitrateK { get; set; } = 32;
        /// <summary>DG7NDV: 0 = automatic (no sound on narrow signals), 1 = sound off, 2 = sound on.</summary>
        public int AudioMode { get; set; } = 0;

        // Modulator
        public bool DvbS2 { get; set; } = true;
        public string Constellation { get; set; } = "qpsk";
        public int SymbolRateKs { get; set; } = 333;
        public string Fec { get; set; } = "2/3";
        public bool ShortFrames { get; set; } = false;
        public bool Pilots { get; set; } = false;
        /// <summary>Blend the frames dropped when going down to a low frame rate, for natural motion blur.</summary>
        public bool SmoothMotion { get; set; } = true;
        public double RollOff { get; set; } = 0.20;

        /// <summary>Expert Mode overrides (all blank = as in Settings); saved with each memory.</summary>
        public ExpertParams Expert { get; set; } = new ExpertParams();
        public double TxFrequencyMHz { get; set; } = 2403.25;
        public double GainDb { get; set; } = -20;

        public TxParams Clone()
        {
            return JsonConvert.DeserializeObject<TxParams>(JsonConvert.SerializeObject(this));
        }

        public string Summary()
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0:0.###} MHz  {1} {2}KS {3}  {4} {5}",
                TxFrequencyMHz, Constellation.ToUpperInvariant(), SymbolRateKs, Fec, Codec, ImageSize);
        }
    }
}

namespace DatvTx.Core
{
    /// <summary>Drop-down list (still editable) for the sub-stream codec.</summary>
    public sealed class SubStreamCodecConverter : System.ComponentModel.StringConverter
    {
        public override bool GetStandardValuesSupported(System.ComponentModel.ITypeDescriptorContext c) { return true; }
        public override bool GetStandardValuesExclusive(System.ComponentModel.ITypeDescriptorContext c) { return false; }
        public override StandardValuesCollection GetStandardValues(System.ComponentModel.ITypeDescriptorContext c)
        {
            return new StandardValuesCollection(new[] { "libx264", "h264_nvenc", "h264_qsv", "h264_amf", "libx265" });
        }
    }

    /// <summary>NVIDIA preset: a list (blank = follow the Speed preset, p1-p7), so a stray value can't be typed in.</summary>
    public sealed class NvencPresetConverter : System.ComponentModel.StringConverter
    {
        public const string Follow = "(follow Picture quality)";
        public override bool GetStandardValuesSupported(System.ComponentModel.ITypeDescriptorContext c) { return true; }
        public override bool GetStandardValuesExclusive(System.ComponentModel.ITypeDescriptorContext c) { return true; }
        public override StandardValuesCollection GetStandardValues(System.ComponentModel.ITypeDescriptorContext c)
        {
            return new StandardValuesCollection(new[] { "", "p1", "p2", "p3", "p4", "p5", "p6", "p7" });
        }
        public override object ConvertTo(System.ComponentModel.ITypeDescriptorContext c, System.Globalization.CultureInfo culture, object value, Type destinationType)
        {
            if (destinationType == typeof(string) && string.IsNullOrEmpty(value as string)) return Follow;
            return base.ConvertTo(c, culture, value, destinationType);
        }
        public override object ConvertFrom(System.ComponentModel.ITypeDescriptorContext c, System.Globalization.CultureInfo culture, object value)
        {
            var s = value as string;
            if (s != null && (s == Follow || s == "(follow Speed preset)" || s.Trim().Length == 0)) return "";
            return Codecs.ValidNvencPreset(s) ?? "";
        }
    }
}
