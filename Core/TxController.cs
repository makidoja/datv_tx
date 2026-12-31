using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DatvTx.Core.Outputs;
using DatvTx.Core.Remote;
using DatvTx.Hardware;

namespace DatvTx.Core
{
    /// <summary>What the controller needs from a window (Windows Forms or Avalonia). All calls are made on the UI thread.</summary>
    public interface ITxHost
    {
        /// <summary>Runs <paramref name="a"/> on the UI thread (straight away if already on it).</summary>
        void Post(Action a);
        /// <summary>Adds a line to the log box.</summary>
        void ShowLog(string line);
        TxParams ReadParams();
        void ApplyParams(TxParams p);
        void ShowPlan(TxParams p, EncodePlan plan);
        double SliderGainDb();
        void SetGainSlider(double db);
        /// <summary>Running / PTT / connection changed: refresh the header and buttons.</summary>
        void StateChanged();
        /// <summary>A new transmitter was made: refresh roll-offs, labels and the power range.</summary>
        void TransmitterChanged();
        /// <summary>Transmission stopped: clear live figures, recalculate.</summary>
        void Stopped();
        Task Warn(string message);
        bool MonitorPlaying { get; }
        void OpenMonitor();
        void CloseMonitor();
        /// <summary>The relay is stopping: drop anything reading from it (the AV1 monitor bridge).</summary>
        void RelayStopping();
        void RadiosChanged();
        string VersionText { get; }
        /// <summary>True while the window is filling its controls (changes then are not user changes).</summary>
        bool Loading { get; }
    }

    /// <summary>
    /// Everything DATV-TX does apart from drawing the window: START / STOP / PTT, the encoder, the relay,
    /// amplifier outputs, the sub-stream, MQTT remote control, radios and memories, live power and frequency,
    /// logging and shutdown. Shared by the Windows and Linux windows so both behave the same.
    /// </summary>
    public sealed class TxController
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly ITxHost _h;
        private LogSink _logSink;
        private readonly RepeatFilter _ffRepeat = new RepeatFilter();
        private OutputController _outputs;
        private DateTime _whyNotLiveAt;
        private bool _saveFailTold;

        public TxController(AppSettings s, ITxHost host)
        {
            S = s;
            _h = host;
            Ffmpeg.Log += l => _h.Post(() =>
            {
                NoteFfmpegLine(l);
                foreach (var shown in _ffRepeat.Filter(l)) Log(shown);   // x265 VBV warnings etc. come in floods
                string hint = FfmpegHint(l);
                if (hint != null) Log(">> " + hint);
            });
            Ffmpeg.Stats += st => { LastStats = st; };
            Ffmpeg.AudioPeak += db =>
            {
                lock (_peakLock)
                {
                    // The meter holds the highest peak for half a second; reaching the limiter is remembered 2 s.
                    DateTime now = DateTime.UtcNow;
                    if (now - _peakAt > TimeSpan.FromMilliseconds(500) || db > _peak) { _peak = db; _peakAt = now; }
                    _heardAt = now;
                    if (db > -1.0) _limitAt = now;
                }
            };
            Ffmpeg.Exited += code => _h.Post(() => OnEncoderExited(code));
        }

        public AppSettings S { get; set; }
        public Transmitter Tx { get; private set; }
        /// <summary>Makes the transmitter for the settings (the self-test swaps in a pretend radio).</summary>
        public Func<AppSettings, Transmitter> TransmitterFactory { get; set; } = Transmitter.Create;
        public FfmpegRunner Ffmpeg { get; } = new FfmpegRunner();
        public StreamRelay Relay { get; private set; }
        public MqttRemote Remote { get; private set; }
        public SubStream Sub { get; private set; }
        public bool Running { get; private set; }
        public bool Ptt { get; private set; }
        public bool Busy { get; private set; }
        public TxParams Active { get; private set; }
        public EncoderStats LastStats { get; private set; }

        private readonly object _peakLock = new object();
        private double _peak = -120;
        private DateTime _peakAt = DateTime.MinValue, _heardAt = DateTime.MinValue, _limitAt = DateTime.MinValue;

        /// <summary>Audio peak (dBFS) for the level meter, or NaN when none is measured; limiting: the audio
        /// reached the limiter in the last 2 s (the input is too hot: lower it, or Settings → Audio level).</summary>
        public double AudioPeakDb(out bool limiting)
        {
            lock (_peakLock)
            {
                DateTime now = DateTime.UtcNow;
                limiting = now - _limitAt < TimeSpan.FromSeconds(2);
                return !Running || now - _heardAt > TimeSpan.FromSeconds(3) ? double.NaN : _peak;
            }
        }
        public ConcurrentDictionary<string, string> Telemetry { get; } = new ConcurrentDictionary<string, string>();
        public string RemoteMemory { get; set; }
        /// <summary>Set false for screenshots / demos: no log file.</summary>
        public bool WriteLogFiles { get; set; } = true;

        public OutputController Outputs
        {
            get { return _outputs ?? (_outputs = new OutputController(S, t => _h.Post(() => Log(t)))); }
        }

        // ================================================================== log

        public static string LogFolder { get { return Path.Combine(Path.GetDirectoryName(AppSettings.SettingsPath), "logs"); } }

        /// <summary>Logs a line: log box, log file (in the background) and MQTT. Safe from any thread.</summary>
        public void Log(string line)
        {
            _recent.Enqueue(DateTime.Now.ToString("HH:mm:ss", Inv) + "  " + line);
            string dropped; while (_recent.Count > 400 && _recent.TryDequeue(out dropped)) { }
            var r = Remote;
            if (r != null) r.PublishLog(line);
            WriteLogFile(line);
            _h.Post(() => _h.ShowLog(line));
        }

        public void WriteLogFile(string line)
        {
            if (!WriteLogFiles) return;
            if (_logSink == null)
                _logSink = new LogSink(LogFolder, "==== DATV-TX " + _h.VersionText + (Platform.IsWindows ? "" : " (Linux)") + " started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====");
            _logSink.Write(line);
        }

        private static string FfmpegHint(string l)
        {
            Func<string, bool> has = t => l.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0;
            if (has("required nvenc API version"))
                return "Your NVIDIA driver is older than this FFmpeg needs. Update the driver, or set Settings → FFmpeg folder to another FFmpeg build.";
            if (has("not supported") && (has("YUV") || has("pixel format")))
                return "The camera's picture format isn't accepted by this encoder - try a CPU codec (libx265/libx264).";
            if (Platform.IsWindows)
            {
                if (has("Cannot load nvcuda") || has("No capable devices found")) return "No usable NVIDIA GPU found - choose a CPU or other GPU codec.";
                if (has("Could not run graph"))
                    return "Windows could not open the camera. Usually another program has it (OBS, Teams, Zoom, the Camera app or a browser tab): close it, or in OBS use Start Virtual Camera and choose OBS Virtual Camera here. Unplugging and replugging the camera also helps.";
                if (has("amf") && has("Failed")) return "AMD encoder failed - check the AMD graphics driver is installed, or choose a CPU codec.";
            }
            else
            {
                if (has("Cannot load libcuda") || has("No capable devices found")) return "No usable NVIDIA GPU found - choose a CPU codec, or install the NVIDIA driver.";
                if (has("Device or resource busy")) return "The camera is in use by another program (OBS, a browser, a video call). Close it, or use OBS's Virtual Camera here.";
                if (has("Unknown input format") && has("pulse"))
                    return "This FFmpeg has no PulseAudio input. Install the distribution's FFmpeg (sudo apt install ffmpeg) and leave Settings → FFmpeg folder blank.";
            }
            return null;
        }

        /// <summary>Saves the settings; a failure is logged (once) rather than lost.</summary>
        public void SaveSettings()
        {
            try { S.Save(); _saveFailTold = false; }
            catch (Exception ex)
            {
                if (_saveFailTold) return;
                _saveFailTold = true;
                Log("Could not save settings: " + ex.Message);
            }
        }

        // ================================================================== transmitter

        public void CreateTransmitter()
        {
            if (Tx != null) { var old = Tx; Tx = null; Task.Run(async () => { try { await old.DisconnectAsync(); } catch { } old.Dispose(); }); }
            var tx = TransmitterFactory(S);
            tx.Log += m => _h.Post(() => Log(m));
            tx.ConnectionChanged += () => _h.Post(_h.StateChanged);
            tx.Telemetry += (k, v) => Telemetry[k] = v;
            tx.Fault += why => _h.Post(async () =>
            {
                if (!Running || Busy) return;
                Log(why);
                await StopAsync("Stopped: " + why);
            });
            Tx = tx;
            Telemetry.Clear();
            _h.TransmitterChanged();
            _h.StateChanged();
        }

        public async Task ToggleConnectionAsync()
        {
            if (Tx == null || !Tx.NeedsConnection || Busy) return;
            Busy = true; _h.StateChanged();
            try
            {
                if (Tx.IsConnected) await Tx.DisconnectAsync();
                else await Tx.ConnectAsync();
            }
            catch (Exception ex) { Log("Could not connect to " + S.PlutoIp + ": " + ex.Message); }
            finally { Busy = false; _h.StateChanged(); }
        }

        /// <summary>
        /// Extra lines for the DVB summary on narrow signals (DG7NDV): what changes below 35 KS, the Es/N0 the mode needs
        /// against the MER at beacon level, and the F5OEO 19 KS limit. Null when there is nothing to say.
        /// </summary>
        public string PlanNote(TxParams p, EncodePlan plan)
        {
            if (p == null) return null;
            var l = new System.Collections.Generic.List<string>();
            if (S.Hardware == HardwareType.PlutoF5oeoMqtt && p.SymbolRateKs < F5oeoMinKs)
                l.Add("WARNING: the Pluto's F5OEO firmware sends " + F5oeoMinKs + " KS for anything lower.");
            if (DvbCalc.IsNarrow(p.SymbolRateKs))
                l.Add("Narrow signal: " + (DvbCalc.NoSound(p, plan != null ? plan.TsBitrateK : DvbCalc.TsBitrateK(p)) ? "no sound, " : "")
                    + "still test card, PCR every " + FfmpegBuilder.NarrowPcrMs + " ms, tables every 2-5 s (DG7NDV).");
            if (FfmpegBuilder.IsPassThrough(p) && plan != null)
                l.Add(string.Format(Inv, "Pass-through: the sender must keep its video under {0:0} kbit/s (OBS: {1:0} Kbps, keyframe every {2:0} frames, audio {3} Kbps). HELP → OBS.",
                    plan.VideoBitrateK, Math.Floor(plan.VideoBitrateK * 0.9), Math.Max(1, p.Fps) * 5, p.AudioBitrateK));
            if (p.SymbolRateKs <= 66)
            {
                double? need = DvbCalc.RequiredEsN0(p);
                if (need.HasValue)
                {
                    double margin = S.RxMerDb - need.Value;
                    l.Add(string.Format(Inv, "Needs {0:0.0} dB above the noise: margin {1:+0.0;-0.0} dB at your {2:0.0} dB MER at beacon level - {3}",
                        need.Value, margin, S.RxMerDb, margin >= 3 ? "OK" : margin >= 1.5 ? "tight" : "not enough"));
                }
            }
            return l.Count == 0 ? null : string.Join("\n", l);
        }

        /// <summary>
        /// Lip sync slider (DVB tab, MQTT / web "lipsync"): ms, positive = sound later. On air it takes effect at once
        /// through the relay; otherwise at the next START.
        /// </summary>
        public void SetLipSync(int ms)
        {
            ms = Math.Max(-AudioShifter.MaxMs, Math.Min(AudioShifter.MaxMs, ms));
            if (ms == S.LipSyncMs) return;
            S.LipSyncMs = ms;
            var r = Relay;
            if (r != null) r.AudioShiftMs = ms;
            else if (Running && !_lipSyncSaid) { _lipSyncSaid = true; Log("Lip sync: the stream isn't relayed this time, so the change applies at the next START."); }
        }
        private bool _lipSyncSaid;

        /// <summary>The lowest symbol rate the Pluto's F5OEO MQTT firmware really sends (DG7NDV).</summary>
        public const int F5oeoMinKs = 19;

        public string Validate(TxParams p)
        {
            if (string.IsNullOrWhiteSpace(S.Callsign)) return "Enter your callsign in Settings → Station first.";
            if (p.SymbolRateKs < 1 || p.SymbolRateKs > 4000) return "Symbol rate must be 1 to 4000 KS.";   // DG7NDV: narrow signals below 25 KS
            if (S.ExpertMode && p.Expert != null) { string expertError = p.Expert.Validate(); if (expertError != null) return expertError; }
            if (p.TxFrequencyMHz < 70 || p.TxFrequencyMHz > 6000) return "TX frequency must be 70 to 6000 MHz.";
            if (p.GainDb > S.PowerLimitDb) return "Gain is above the power limit (" + S.PowerLimitDb + " dB).";
            if (S.Mode == RunMode.Encode)
            {
                if (!File.Exists(S.FfmpegExe))
                    return Platform.IsWindows ? "ffmpeg.exe not found in " + S.EffectiveFfmpegFolder + ". Set the FFmpeg folder in Settings."
                                              : "FFmpeg not found. Install it (sudo apt install ffmpeg) or set the FFmpeg folder in Settings.";
                if (p.Input == InputType.Capture && string.IsNullOrWhiteSpace(p.VideoDevice)) return "Choose a video device.";
                if (p.Input == InputType.Capture && string.IsNullOrWhiteSpace(p.AudioDevice)) return "Choose an audio device (a virtual audio cable works if you have no microphone).";
                if (p.Input == InputType.File && !File.Exists(p.InputFile)) return "Video file not found.";
                if (p.Input == InputType.Pictures && !string.IsNullOrWhiteSpace(p.PictureAudioFile) && !File.Exists(p.PictureAudioFile.Trim().Trim('"'))) return "Pictures: sound file not found. Clear the Sound file box to use the test card tune.";
                if (p.Input == InputType.Pictures && PictureCard.Find(p.InputFile).Count == 0) return "No pictures (JPG, PNG or BMP) found. Choose a picture, or a folder of pictures, in the File box.";
                if (!System.Text.RegularExpressions.Regex.IsMatch(p.ImageSize, @"^\d+x\d+$")) return "Resolution must look like 1280x720.";
            }
            string hwErr = Tx != null ? Tx.Validate(p) : null;
            if (hwErr != null) return hwErr;
            if (S.Mode == RunMode.ControlOnly && !(Tx is PlutoMqttTransmitter || Tx is Pluto0303Transmitter || Tx is SdrHelperTransmitter))
                return "Control-only mode needs a Pluto with F5OEO MQTT or 0303 firmware, a LimeSDR or a HackRF.";
            return null;
        }

        // ================================================================== START / STOP / PTT

        public async Task StartStopAsync(bool remote = false)
        {
            if (Busy) return;
            if (Running) { await StopAsync("Stopped."); return; }

            var p = _h.ReadParams();
            string err = Validate(p);
            if (err != null)
            {
                Log(err);
                if (remote) { if (Remote != null) Remote.Reply("START refused: " + err); }
                else await _h.Warn(err);
                return;
            }

            Busy = true; _h.StateChanged();
            S.LastRun = p.Clone();
            SaveSettings();

            try
            {
                if (S.Mode == RunMode.Encode && p.Input == InputType.Capture)
                    await ObsLauncher.EnsureRunningAsync(S, p.VideoDevice, m => Log(m));

                if (Tx.NeedsConnection && !Tx.IsConnected)
                {
                    Log("Connecting to " + Tx.DisplayName + "...");
                    await Tx.ConnectAsync();
                }

                // DG7NDV: the F5OEO MQTT firmware does not go below 19 KS (it says yes and sends 19 KS): use that
                if (S.Hardware == HardwareType.PlutoF5oeoMqtt && p.SymbolRateKs < F5oeoMinKs)
                {
                    Log("WARNING: the Pluto's F5OEO firmware doesn't transmit below " + F5oeoMinKs + " KS - it sends " + F5oeoMinKs + " KS instead, so DATV-TX uses " + F5oeoMinKs + " KS.");
                    p = p.Clone(); p.SymbolRateKs = F5oeoMinKs;
                }
                double tsK = DvbCalc.TsBitrateK(p);
                bool fromDevice = false;
                var fetched = await Tx.FetchTsBitrateKAsync(p);
                if (fetched.HasValue) { tsK = fetched.Value; fromDevice = true; }
                // DG7NDV: below 25 kbit/s a full picture takes seconds to send: no more than 2 pictures a second
                if (tsK < 25 && DvbCalc.IsNarrow(p.SymbolRateKs) && p.Fps > 2) { p = p.Clone(); p.Fps = 2; Log("The channel carries only " + tsK.ToString("0", Inv) + " kbit/s: 2 pictures a second."); }
                if (DvbCalc.IsNarrow(p.SymbolRateKs))
                    Log("Narrow signal (" + p.SymbolRateKs + " KS): " + (DvbCalc.NoSound(p, tsK) ? "no sound, " : "") + "PCR every " + FfmpegBuilder.NarrowPcrMs + " ms, tables every 2-5 s, guide every 10 s. Settings from DG7NDV.");
                AppSettings es = ExpertParams.Effective(p, S);    // Expert Mode values (checked in Validate)
                var plan = EncodePlan.Build(p, es, tsK, fromDevice);
                RunTsK = plan.TsBitrateK; RunNarrow = DvbCalc.IsNarrow(p.SymbolRateKs); _overSince = null; _tsOverfillAt = DateTime.MinValue;
                Health.Reset(); _beaconOverSince = null;
                _h.ShowPlan(p, plan);

                await Tx.ConfigureAsync(ForRadio(p), false);
                if (S.FineTuneKHz != 0 || S.FreqCorrectionKHz != 0)
                    Log("Radio set to " + RadioMHz(p.TxFrequencyMHz).ToString("0.0000", Inv) + " MHz (" + p.TxFrequencyMHz.ToString("0.000", Inv) + " MHz"
                        + (S.FineTuneKHz != 0 ? " " + KHz(S.FineTuneKHz) + " fine tune" : "") + (S.FreqCorrectionKHz != 0 ? " " + KHz(S.FreqCorrectionKHz) + " correction" : "") + ").");
                Ptt = false;

                if (S.Mode == RunMode.Encode)
                {
                    string url = StartRelay(Tx.StreamUrl());
                    if (S.Hardware == HardwareType.LocalTest && S.PaceUdp)
                    {
                        url = FfmpegBuilder.Paced(url, plan.TsBitrateK);
                        Log("UDP output paced at " + plan.TsBitrateK.ToString("0", Inv) + " kbit/s. For a Portsdown (IPTS in, port 10000) set the DVB tab's mode, SR and FEC the same as the Portsdown; its Menu 2 → Info shows the TS bitrate it expects.");
                    }
                    // lip sync: moved on air in the relay; without the relay it can only be set now
                    plan.LipSyncS = Relay == null ? S.LipSyncMs / 1000.0 : 0;
                    if (S.LipSyncMs != 0) Log("Lip sync " + AudioShifter.Text(S.LipSyncMs) + (Relay == null ? " (set at START: the stream isn't relayed, so it can't change on air)" : " - adjustable on air."));
                    string args = FfmpegBuilder.BuildArgs(p, es, plan, url);
                    if (FfmpegBuilder.IsPassThrough(p))
                    {
                        Log("Pass-through: the stream from " + NetworkSource.Get(S, p.Input) + " goes out as it comes (no second encode). It must fit "
                            + plan.VideoBitrateK.ToString("0", Inv) + " kbit/s of video. For OBS:");
                        foreach (var line in FfmpegBuilder.ObsAdvice(p, S, plan).Split('\n')) Log("  " + line.Trim());
                    }
                    string exe = S.FfmpegExeFor(p.Codec);
                    Log((exe != S.FfmpegExe ? "ffmpeg (NVENC compatibility build) " : "ffmpeg ") + args);
                    Ffmpeg.Start(exe, args);
                    // Most ffmpeg problems (device busy, bad option) make it exit straight away.
                    await Task.Delay(2000);
                    if (!Ffmpeg.IsRunning)
                        throw new InvalidOperationException("the encoder stopped straight away - see the ffmpeg message above.");
                    Log("Encoder running -> " + url);
                    if ((S.Hardware == HardwareType.PlutoF5oeoMqtt || S.Hardware == HardwareType.PlutoTezuka) && string.IsNullOrWhiteSpace(S.CmdRoot) && S.StationCallsign != S.Callsign.Trim())
                        Log("Pluto addressed as " + S.StationCallsign + " (" + S.EffectiveCmdRoot + "); \"" + S.Callsign.Trim() + "\" is the service name receivers show.");
                }
                else
                {
                    Log("Control mode: start your external encoder (e.g. OBS) sending MPEG-TS to " + Tx.StreamUrl().Split('?')[0] + " at no more than " + plan.TsBitrateK.ToString("0", Inv) + " kbit/s.");
                }

                Active = p;
                Running = true; _lipSyncSaid = false;
                _refusedAt = _movedOntoAt = DateTime.MinValue;
                string wide = WideWarning();
                if (wide != null) Log("WARNING: " + wide + ".");
                if (!Tx.SupportsPtt && S.PttLockBusy && Guard.Check(OnAirMHz(p.TxFrequencyMHz) + ChannelGuard.UplinkOffsetMHz, p.SymbolRateKs, S.PttLockDb, DateTime.UtcNow).State == ChannelGuard.State.Busy)
                    Log("WARNING: the BATC spectrum shows a signal on this channel. This radio has no PTT in DATV-TX, so the PTT lock can't hold it off air.");
                _startedUtc = DateTime.UtcNow;
                Outputs.OnStart();
                if (S.SubStreamEnabled) StartSubStream();
                Log(Tx.SupportsPtt ? "Ready. Press PTT to go on air." : "Streaming. Transmit is controlled in the radio.");
            }
            catch (Exception ex)
            {
                Log("Start failed: " + ex.Message);
                try { await Ffmpeg.StopAsync(); } catch (Exception e2) { Log("Stopping the encoder: " + e2.Message); }
                StopRelay();
                try { await Tx.ShutdownAsync(); } catch (Exception e2) { Log("Stopping the radio: " + e2.Message); }
                Running = false;
            }
            finally
            {
                Busy = false;
                _h.StateChanged();
            }
        }

        public async Task StopAsync(string reason)
        {
            var pw = _pttWait; if (pw != null) try { pw.Cancel(); } catch { }
            if (LevelOn) SetLevel(false);
            Busy = true; _h.StateChanged();
            Outputs.OnStop();   // amplifier off first
            StopSubStream();
            var repeated = _ffRepeat.Flush(); if (repeated != null) Log(repeated);
            try
            {
                if (Ptt) NoteOffAir();
                if (Ptt && Tx.SupportsPtt) { try { await Tx.SetPttAsync(false); } catch (Exception e2) { Log("PTT OFF failed: " + e2.Message + " - check the radio is off air."); } }
                // PCR figures now: when FFmpeg stops it flushes its buffers in one burst, which would read as the stream running fast
                var rl = Relay; _pcrAtStop = rl != null && rl.Pcr != null ? rl.Pcr.Snapshot() : null;
                await Ffmpeg.StopAsync();
                _h.CloseMonitor();
                StopRelay();
                await Tx.ShutdownAsync();
            }
            catch (Exception ex) { Log("Stop: " + ex.Message); }
            finally
            {
                Ptt = false;
                Running = false;
                Active = null;
                Busy = false;
                LastStats = null;
                Log(reason);
                _h.Stopped();
                _h.StateChanged();
            }
        }

        private async void OnEncoderExited(int code)
        {
            if (!Running || Busy) return;
            Log("Encoder exited (code " + code + "). Muting the transmitter for safety.");
            await StopAsync("Stopped because the encoder exited. Check the log above for the ffmpeg error.");
        }

        // ------------------------------------------------------------------ PTT lock: channel in use (QO-100)

        /// <summary>The recent BATC spectrum; the window feeds it.</summary>
        public ChannelGuard Guard { get; } = new ChannelGuard();

        /// <summary>The second press counts from here (not a double-click) to here after the refusal.</summary>
        public const double OverrideFromSeconds = 0.7, OverrideToSeconds = 5;
        /// <summary>After PTT off the spectrum still shows our own signal: satellite, web feed and averaging.</summary>
        public const double OwnSignalSeconds = 8;

        private DateTime _refusedAt = DateTime.MinValue;
        private bool _refusedLocal;
        private string _refusedText;
        private DateTime _offAirAt = DateTime.MinValue;
        private double _offAirMHz;
        private int _offAirKs;
        private DateTime _movedOntoAt = DateTime.MinValue;

        /// <summary>PTT was just refused because the channel is in use: PTT again (web control: "force") transmits anyway.</summary>
        public bool PttRefused { get { return Running && !Ptt && (DateTime.UtcNow - _refusedAt).TotalSeconds < OverrideToSeconds; } }

        internal void ForgetOffAirForTest() { _offAirAt = DateTime.MinValue; }

        private void NoteOffAir()
        {
            var p = Active;
            if (p == null) return;
            _offAirAt = DateTime.UtcNow; _offAirMHz = OnAirMHz(p.TxFrequencyMHz); _offAirKs = p.SymbolRateKs;
        }

        private static bool Overlap(double mhz1, int ks1, double mhz2, int ks2) { return Math.Abs(mhz1 - mhz2) < (ks1 + ks2) / 2000.0; }

        /// <summary>Changing channel while on air isn't stopped, but moving onto another station is pointed out.</summary>
        private void WarnIfMovingOnto(double newMHz)
        {
            if (!Ptt || !S.PttLockBusy || Overlap(newMHz, Active.SymbolRateKs, Active.TxFrequencyMHz, Active.SymbolRateKs)) return;
            var now = DateTime.UtcNow;
            double down = OnAirMHz(newMHz) + ChannelGuard.UplinkOffsetMHz;
            if (Guard.Check(down, Active.SymbolRateKs, S.PttLockDb, now).State != ChannelGuard.State.Busy) return;
            _movedOntoAt = now;
            Log("WARNING: on air on " + down.ToString("0.00", Inv) + " MHz, which was already in use on the BATC spectrum.");
        }

        /// <summary>True when PTT may go on. Otherwise says why, and a second press may follow.</summary>
        private bool ChannelFree(bool remote, bool sayNoData)
        {
            var p = Active;
            if (!S.PttLockBusy || p == null) return true;
            var now = DateTime.UtcNow;
            double up = OnAirMHz(p.TxFrequencyMHz);
            if ((now - _offAirAt).TotalSeconds < OwnSignalSeconds && Overlap(up, p.SymbolRateKs, _offAirMHz, _offAirKs)) return true;
            var r = Guard.Check(up + ChannelGuard.UplinkOffsetMHz, p.SymbolRateKs, S.PttLockDb, now);
            if (r.State == ChannelGuard.State.NoData && sayNoData) Log("PTT lock: no BATC spectrum, so the channel can't be checked. Listen first.");
            if (r.State != ChannelGuard.State.Busy) return true;
            _refusedAt = now; _refusedLocal = !remote;
            string at = (up + ChannelGuard.UplinkOffsetMHz).ToString("0.00", Inv) + " MHz";
            _refusedText = "Channel in use - PTT again to transmit anyway";
            Log("PTT refused: " + at + " is in use (" + r.OverNoiseDb.ToString("0.0", Inv) + " dB over the noise on the BATC spectrum). "
                + (remote ? "Send \"force\" to transmit anyway." : "Press PTT again within " + OverrideToSeconds.ToString("0", Inv) + " s to transmit anyway."));
            return false;
        }

        private System.Threading.CancellationTokenSource _pttWait;
        private volatile string _pttWaitText;

        /// <summary>True while PTT is waiting for the radio to be ready (Tezuka frame queue).</summary>
        public bool PttWaiting { get { return _pttWait != null; } }

        private volatile bool _pttConfirming;

        /// <param name="remote">from MQTT or the web control: only <paramref name="force"/> overrides the channel-in-use lock</param>
        public async Task TogglePttAsync(bool? set = null, bool remote = false, bool force = false)
        {
            if (_pttWait != null)
            {
                // PTT again (or PTT off) while waiting: cancel
                if (set != true) { _pttWait.Cancel(); Log("PTT cancelled."); }
                return;
            }
            if (!Running || !Tx.SupportsPtt || Busy) return;
            if (_pttConfirming) { Log("PTT: still waiting for the Tasmota output to confirm."); return; }
            bool want = set ?? !Ptt;
            if (want == Ptt) return;
            if (want)
            {
                double since = (DateTime.UtcNow - _refusedAt).TotalSeconds;
                if (!remote && _refusedLocal && since < OverrideFromSeconds) return;   // a double-click is not a second press
                if (!remote && _refusedLocal && since <= OverrideToSeconds) force = true;
                _refusedAt = DateTime.MinValue;
                if (!force && !ChannelFree(remote, false)) { _h.StateChanged(); return; }
                if (force && S.PttLockBusy) Log("PTT lock overridden: transmitting without the channel check.");
            }
            try
            {
                if (want)
                {
                    var wait = _pttWait = new System.Threading.CancellationTokenSource();
                    bool go;
                    try
                    {
                        _h.StateChanged();
                        go = await Tx.WaitBeforePttOnAsync(wait.Token, t => { _pttWaitText = t; });
                    }
                    finally { _pttWait = null; _pttWaitText = null; wait.Dispose(); }
                    if (!go || !Running) { _h.StateChanged(); return; }
                    // Again: the wait for the radio's queue can take minutes
                    if (!force && !ChannelFree(remote, true)) { _h.StateChanged(); return; }
                }
                if (!want) Outputs.OnPtt(false);   // amplifier off before the RF stops
                if (want && S.PttConfirmTasmota && Outputs.TasmotaPttChannels().Count > 0)
                {
                    // DG7NDV: the relay / PA plug first, and only on air once it says it is on
                    string err;
                    _pttConfirming = true; _pttWaitText = "Waiting for the Tasmota PTT output…"; _h.StateChanged();
                    try { err = await Outputs.PttTasmotaFirstAsync(S.PttConfirmTimeoutMs); }
                    finally { _pttConfirming = false; _pttWaitText = null; }
                    if (err != null || !Running)
                    {
                        Outputs.OnPtt(false);
                        if (err != null) Log("PTT cancelled - not transmitting: " + err + ". (OUTPUTS tab: untick \"PTT waits for Tasmota\" to transmit without the check.)");
                        _h.StateChanged();
                        return;
                    }
                }
                try { await Tx.SetPttAsync(want); }
                catch { if (want) Outputs.OnPtt(false); throw; }   // relay back if the radio refused
                if (!want) NoteOffAir();
                Ptt = want;
                if (want) { _pttOnAt = DateTime.UtcNow; _totFiring = false; }
                if (want) Outputs.OnPtt(true);
                Log(want ? "PTT ON - transmitting." : "PTT OFF.");
            }
            catch (Exception ex) { Log("PTT failed: " + ex.Message); }
            _h.StateChanged();
        }

        // ================================================================== live changes

        public bool CanLive() { return !_h.Loading && Running && Tx != null && Tx.SupportsLiveControl && Tx.IsConnected; }

        /// <summary>Says once (per few seconds) why a change made while running isn't sent to the radio.</summary>
        public void WhyNotLive(string what)
        {
            if ((DateTime.UtcNow - _whyNotLiveAt).TotalSeconds < 5) return;
            _whyNotLiveAt = DateTime.UtcNow;
            string why = Tx == null ? "no radio" : !Tx.SupportsLiveControl ? Tx.DisplayName + " can't change it while running (it applies at the next START)"
                       : !Tx.IsConnected ? "the radio reports it is not connected" : "not ready";
            Log(what + " change not sent live: " + why + ".");
        }

        public async Task Live(Func<Task> action, string what)
        {
            try { await action(); Log(what); }
            catch (Exception ex) { Log(what + " failed: " + ex.Message); }
        }

        /// <summary>The power slider settled: send it to the radio if running.</summary>
        public async Task GainCommitted()
        {
            if (!CanLive()) return;
            double db = _h.SliderGainDb();
            if (Active != null) Active.GainDb = db;
            await Live(() => Tx.SetGainAsync(db), "Power " + db.ToString("0.00", Inv) + " dB");
        }

        /// <summary>The TX frequency changed: send it to the radio if running.</summary>
        public async Task FrequencyCommitted(double f)
        {
            if (CanLive() && Active != null && Math.Abs(Active.TxFrequencyMHz - f) > 0.0001)
            {
                WarnIfMovingOnto(f);
                _refusedAt = DateTime.MinValue;   // another channel: a new press is a first press there
                Active.TxFrequencyMHz = f;
                double rf = RadioMHz(f);
                await Live(() => Tx.SetFrequencyAsync(rf), "TX frequency " + f.ToString("0.000", Inv) + " MHz" + (rf != f ? " (radio " + rf.ToString("0.0000", Inv) + ")" : ""));
            }
        }

        /// <summary>The fine tune changed (kHz): saved, and sent to the radio if running.</summary>
        public async Task FineTuneCommitted(double khz)
        {
            khz = Math.Round(Math.Max(-MaxFineTuneKHz, Math.Min(MaxFineTuneKHz, khz)), 1);
            if (Math.Abs(S.FineTuneKHz - khz) < 0.05) return;
            S.FineTuneKHz = khz;
            SaveSettings();
            if (CanLive() && Active != null)
            {
                double rf = RadioMHz(Active.TxFrequencyMHz);
                await Live(() => Tx.SetFrequencyAsync(rf), "Fine tune " + KHz(khz) + " (radio " + rf.ToString("0.0000", Inv) + " MHz)");
            }
        }

        public const double MaxFineTuneKHz = 50;

        /// <summary>What the radio is actually set to for a nominal TX frequency: plus fine tune and the radio's correction.</summary>
        public double RadioMHz(double nominalMHz)
        {
            return Math.Round(nominalMHz + (S.FineTuneKHz + S.FreqCorrectionKHz) / 1000.0, 7);
        }

        /// <summary>The frequency on air (fine tune included, the radio's correction not): the spectrum marker.</summary>
        public double OnAirMHz(double nominalMHz) { return nominalMHz + S.FineTuneKHz / 1000.0; }

        private string WideWarning()
        {
            var p = Active;
            return p == null ? null : ChannelGuard.WideWarning(OnAirMHz(p.TxFrequencyMHz) + ChannelGuard.UplinkOffsetMHz, p.SymbolRateKs);
        }

        private TxParams ForRadio(TxParams p)
        {
            if (S.FineTuneKHz == 0 && S.FreqCorrectionKHz == 0) return p;
            var c = p.Clone();
            c.TxFrequencyMHz = RadioMHz(p.TxFrequencyMHz);
            return c;
        }

        private static string KHz(double k) { return (k >= 0 ? "+" : "") + k.ToString("0.0", Inv) + " kHz"; }

        // ================================================================== relay (MONITOR / sub-stream copy)

        private string StartRelay(string radioUrl)
        {
            StopRelay();
            string host; int port;
            bool eit = EitWanted;
            if ((!S.MonitorRelay && !eit && S.LipSyncMs == 0) || S.Hardware == HardwareType.LocalTest || !StreamRelay.TryParseUdp(radioUrl, out host, out port))
            {
                if (eit) Log("Programme guide (EIT) not sent: it needs a radio that takes the stream over UDP.");
                return radioUrl;
            }
            try
            {
                var r = new StreamRelay(host, port, S.MonitorPort);
                var ins = new EitInserter(S.ServiceId, S.StreamId, S.NetworkId);
                // narrow signals: the guide every 10 s and only in null packets (an extra packet would overfill the channel)
                if (RunNarrow) { ins.Every = TimeSpan.FromSeconds(10); ins.AllowExtra = false; }
                ins.SetText(EitTitleOrCall(), EitWanted ? GuideTextNow() : "");
                r.Eit = ins;
                r.Pcr = new PcrMonitor(FfmpegBuilder.MuxrateBps(RunTsK)) { MaxIntervalMs = FfmpegBuilder.PcrLimitMs(RunNarrow, RunTsK) };
                r.AudioPid = S.AudioPid; r.AudioShiftMs = S.LipSyncMs;
                r.Start();
                if (eit) Log("Programme guide (EIT) in the stream: \"" + EitTitleOrCall() + "\"" + (string.IsNullOrWhiteSpace(S.EitText) ? "" : " + text") + ".");
                Relay = r;
                Log("Stream relayed through DATV-TX to " + r.Target + " (MONITOR STREAM available).");
                return StreamRelay.Redirect(radioUrl, r.ListenPort);
            }
            catch (Exception ex)
            {
                Log("Stream relay unavailable (" + ex.Message + "): sending straight to the radio.");
                return radioUrl;
            }
        }

        private PcrMonitor.Result _pcrAtStop;

        private void StopRelay()
        {
            _h.RelayStopping();
            StopAv1Bridge();
            var r = Relay;
            Relay = null;
            if (r == null) return;
            r.Stop();
            if (r.Pcr != null) { var pr = _pcrAtStop ?? r.Pcr.Snapshot(); _pcrAtStop = null; if (pr.Count >= 10) Log(pr.Line() + (pr.Good ? "" : "  (outside the MPEG limits)")); }
            Log("Relay passed " + r.Packets.ToString("N0", Inv) + " packets (" + (r.Bytes / 1048576.0).ToString("0.0", Inv) + " MB) to the radio.");
        }

        // ================================================================== sub-stream

        public void StartSubStream()
        {
            StopSubStream();
            string url;
            if (Relay != null)
            {
                int port = StreamRelay.FreeUdpPort();
                Relay.CopyPort = port;
                url = "udp://127.0.0.1:" + port.ToString(Inv);
            }
            else if (S.Hardware == HardwareType.LocalTest && !string.IsNullOrWhiteSpace(S.LocalTestUrl))
            {
                url = S.LocalTestUrl;
                int q = url.IndexOf('?'); if (q > 0) url = url.Substring(0, q);
            }
            else
            {
                Log("Sub-stream needs Settings → Encoder → Relay stream for monitoring (on by default) with a UDP radio.");
                return;
            }
            var p = Active ?? _h.ReadParams();
            bool av1 = p.Codec != null && p.Codec.IndexOf("av1", StringComparison.OrdinalIgnoreCase) >= 0;
            var sub = new SubStream(S, t => _h.Post(() => Log(t)));
            try { sub.Start(url, av1); Sub = sub; }
            catch (Exception ex) { Log("Sub-stream failed: " + ex.Message); try { sub.Dispose(); } catch { } if (Relay != null) Relay.CopyPort = 0; }
        }

        public void StopSubStream()
        {
            if (Relay != null) Relay.CopyPort = 0;
            var s = Sub; Sub = null;
            if (s != null) { try { s.Dispose(); } catch { } }
        }

        // ================================================================== settings saved

        /// <summary>After the Settings window: follow the new settings object.</summary>
        /// <summary>A programme guide entry (EIT) is set up.</summary>
        public bool EitWanted { get { return S.EitEnabled && (!string.IsNullOrWhiteSpace(S.EitTitle) || !string.IsNullOrWhiteSpace(S.EitText)); } }

        private DateTime? _startedUtc;
        private DateTime _guideRefreshAt = DateTime.MinValue;
        private double _lastDbb = double.NaN;

        /// <summary>What the %NAME% variables are filled from now.</summary>
        public EitVariables.Context GuideContext()
        {
            TxParams p = Active;
            if (p == null) { try { p = _h.ReadParams(); } catch { p = null; } }
            double g = double.NaN;
            try { g = _h.SliderGainDb(); } catch { }
            return new EitVariables.Context
            {
                S = S, P = p, GainDb = g, Dbb = _lastDbb, Telemetry = Telemetry, PaWatt = S.PaTasmota > 0 ? _paWatt : double.NaN,
                StartedUtc = Running ? _startedUtc : null, PttOnUtc = Running && Ptt ? (DateTime?)_pttOnAt : null, Now = DateTime.Now
            };
        }

        /// <summary>The guide text as it goes out (variables filled in).</summary>
        public string GuideTextNow() { return EitVariables.Expand(S.EitText, GuideContext()); }

        /// <summary>The guide title, or the callsign when only a text was given; blank when no guide.</summary>
        private string EitTitleOrCall()
        {
            if (!EitWanted) return "";
            return string.IsNullOrWhiteSpace(S.EitTitle) ? (S.Callsign ?? "").Trim().ToUpperInvariant() : EitVariables.Expand(S.EitTitle.Trim(), GuideContext());
        }

        /// <summary>Sets the programme guide (EIT) title and text, live if transmitting.</summary>
        public void SetGuide(string title, string text)
        {
            S.EitTitle = title ?? ""; S.EitText = text ?? "";
            ApplyGuide();
        }

        private void ApplyGuide()
        {
            var r = Relay;
            if (r != null && r.Eit != null) r.Eit.SetText(EitTitleOrCall(), EitWanted ? GuideTextNow() : "");
            else if (Running && EitWanted) Log("Programme guide (EIT): starts with the next START.");
        }

        public void SettingsChanged()
        {
            ApplyGuide();
            if (_outputs != null) { try { _outputs.Dispose(); } catch { } _outputs = null; }
            StartRemote();
            if (Running) { StopSubStream(); if (S.SubStreamEnabled) StartSubStream(); }
        }

        // ================================================================== radios and memories

        public string RadioName(string id) { var r = RadioProfiles.Find(S, id); return r == null ? "" : r.Name; }

        public string NewRadioName(string baseName)
        {
            string n = baseName; int i = 2;
            while (S.Radios.Any(x => x != null && string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))) n = baseName + " (" + i++ + ")";
            return n;
        }

        /// <summary>Switches to another saved radio (not while transmitting).</summary>
        public bool UseRadio(RadioProfile r, bool quiet = false)
        {
            if (r == null) return false;
            if (r.Id == S.ActiveRadioId) return true;
            if (Running) { Log("Stop transmitting before changing radio."); return false; }
            var current = _h.ReadParams();
            RadioProfiles.Use(S, r);
            SaveSettings();
            AfterRadioChange(current);
            if (!quiet) Log("Radio: " + r.Name + " (" + RadioProfiles.Describe(S) + ").");
            return true;
        }

        public void AfterRadioChange(TxParams current)
        {
            CreateTransmitter();
            _h.ApplyParams(current);
            _h.RadiosChanged();
        }

        /// <summary>Recalls a memory, switching to its radio first if it has one.</summary>
        public bool RecallMemoryEntry(TxMemory m)
        {
            if (m == null || m.Params == null) return false;
            var r = RadioProfiles.Find(S, m.RadioId);
            if (r != null && r.Id != S.ActiveRadioId && !UseRadio(r)) return false;
            var p = WithPowerOffset(m.Params, +1);
            _h.ApplyParams(p);
            Log("Recalled \"" + m.Name + "\": " + p.Summary() + (r != null ? " on " + r.Name : "")
                + (S.PowerOffsetDb != 0 ? "  (power " + m.Params.GainDb.ToString("0.##", Inv) + " " + (S.PowerOffsetDb > 0 ? "+" : "") + S.PowerOffsetDb.ToString("0.##", Inv) + " dB radio offset)" : ""));
            return true;
        }

        /// <summary>
        /// A copy of <paramref name="p"/> with the radio's power offset added (<paramref name="sign"/> +1, recalling a
        /// memory) or taken off (-1, storing one), kept within the radio's power range on recall.
        /// </summary>
        public TxParams WithPowerOffset(TxParams p, int sign)
        {
            if (p == null || S.PowerOffsetDb == 0) return p;
            var c = p.Clone();
            c.GainDb = Math.Round((p.GainDb + sign * S.PowerOffsetDb) * 4) / 4;
            if (sign > 0)
            {
                double hi = Math.Min(S.PowerLimitDb, Tx != null ? Tx.MaxGainDb : 0);
                double lo = Math.Max(S.PowerSliderMinDb, Tx != null ? Tx.MinGainDb : -90);
                if (c.GainDb > hi) c.GainDb = hi;
                if (c.GainDb < lo) c.GainDb = lo;
            }
            return c;
        }

        // ================================================================== MQTT remote control

        public void StartRemote()
        {
            StartWeb();
            if (Remote != null) { try { Remote.Dispose(); } catch { } Remote = null; }
            if (!S.RemoteMqttEnabled) return;
            var r = new MqttRemote(S, t => _h.Post(() => Log(t)));
            r.Command += (c, p) => _h.Post(async () => await RemoteCommandAsync(c, p));
            r.PublishMemories(S.Memories.Where(m => m != null).Select(m => m.Name));
            Remote = r;
            r.Start();
        }

        /// <summary>Publishes the state if it changed (call from the window's timer).</summary>
        public void PublishRemoteState()
        {
            var r = Remote;
            if (r == null) return;
            try
            {
                var p = Active ?? _h.ReadParams();
                r.PublishState(new RemoteState
                {
                    Version = _h.VersionText,
                    Hardware = Tx != null ? Tx.DisplayName : "",
                    Connected = Tx != null && (!Tx.NeedsConnection || Tx.IsConnected),
                    Running = Running,
                    Ptt = Ptt,
                    SubStream = Sub != null && Sub.Running,
                    SubStreamUrl = Sub != null && Sub.Running ? Sub.ViewUrl : null,
                    Monitor = _h.MonitorPlaying,
                    FrequencyMHz = p.TxFrequencyMHz,
                    Mode = p.DvbS2 ? "DVB-S2" : "DVB-S",
                    Constellation = p.Constellation,
                    SymbolRateKs = p.SymbolRateKs,
                    Fec = p.Fec,
                    Codec = p.Codec,
                    PowerDb = _h.SliderGainDb(),
                    Memory = RemoteMemory,
                    Radio = RadioName(S.ActiveRadioId),
                    RemoteTxAllowed = S.RemoteAllowTx
                });
                r.PublishMemories(S.Memories.Where(m => m != null).Select(m => m.Name));
                r.PublishRadios(S.Radios.Where(x => x != null).Select(x => x.Name));
            }
            catch (Exception ex) { WriteLogFile("Remote state: " + ex.Message); }
        }

        public async Task RemoteCommandAsync(string cmd, string payload)
        {
            var r = Remote;
            if (r == null) return;
            await RunCommandAsync(cmd, payload, t => { Log("Remote: " + t); r.Reply(t); }, S.RemoteAllowTx, "Settings → Remote control");
        }

        /// <summary>Commands shared by MQTT remote control and the web control. <paramref name="allowTx"/>: START, PTT ON,
        /// power, LEVEL and PA ON are allowed; <paramref name="where"/> names the setting that allows them.</summary>
        public async Task RunCommandAsync(string cmd, string payload, Action<string> say, bool allowTx, string where)
        {
            string off = " - transmit commands are off (" + where + ").";
            string p = (payload ?? "").Trim().ToLowerInvariant();
            Func<bool, bool> wanted = on => p == "toggle" ? !on : (p == "on" || p == "1" || p == "true");
            switch (cmd)
            {
                case "start":
                    if (!allowTx) { say("START ignored" + off); return; }
                    if (Running) { say("already started."); return; }
                    say("START");
                    await StartStopAsync(true);
                    return;
                case "stop":
                    if (!Running) { say("already stopped."); return; }
                    say("STOP");
                    await StopAsync("Stopped by remote control.");
                    return;
                case "ptt":
                {
                    if (!Running) { say("PTT ignored - not started."); return; }
                    bool force = p == "force";   // on, even when the channel is in use
                    bool want = force || wanted(Ptt);
                    if (want && !allowTx) { say("PTT ON ignored" + off); return; }
                    say("PTT " + (want ? "ON" : "OFF"));
                    await TogglePttAsync(want, true, force);
                    if (want && PttRefused) say("- refused: the channel is in use. Send \"force\" to transmit anyway.");
                    return;
                }
                case "memory":
                {
                    if (Running) { say("memory ignored - stop transmitting first."); return; }
                    var m = S.Memories.FirstOrDefault(x => x != null && string.Equals((x.Name ?? "").Trim(), (payload ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
                    if (m == null || m.Params == null) { say("no memory called \"" + payload + "\"."); return; }
                    if (!RecallMemoryEntry(m)) { say("couldn't recall \"" + m.Name + "\"."); return; }
                    RemoteMemory = m.Name;
                    say("recalled \"" + m.Name + "\": " + m.Params.Summary() + (string.IsNullOrEmpty(RadioName(m.RadioId)) ? "" : " on " + RadioName(m.RadioId)));
                    return;
                }
                case "power":
                {
                    if (!allowTx) { say("power ignored" + off); return; }
                    double db;
                    if (!double.TryParse((payload ?? "").Replace(" dB", "").Replace("dB", "").Trim(), NumberStyles.Float, Inv, out db)) { say("power needs a number in dB, e.g. -20"); return; }
                    _h.SetGainSlider(db);
                    await GainCommitted();
                    say("power " + _h.SliderGainDb().ToString("0.00", Inv) + " dB");
                    return;
                }
                case "monitor":
                {
                    bool on = _h.MonitorPlaying;
                    bool want = wanted(on);
                    if (want == on) { say("monitor already " + (on ? "on." : "off.")); return; }
                    if (want && !Running) { say("monitor ignored - not started."); return; }
                    say("monitor " + (want ? "ON" : "OFF"));
                    if (want) _h.OpenMonitor(); else _h.CloseMonitor();
                    return;
                }
                case "radio":
                {
                    if (Running) { say("radio ignored - stop transmitting first."); return; }
                    var rp = S.Radios.FirstOrDefault(x => x != null && string.Equals((x.Name ?? "").Trim(), (payload ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
                    if (rp == null) { say("no radio called \"" + payload + "\"."); return; }
                    if (UseRadio(rp)) say("radio " + rp.Name);
                    return;
                }
                case "level":
                {
                    bool want = wanted(LevelOn);
                    if (want && !allowTx) { say("level ignored" + off); return; }
                    SetLevel(want);
                    say("level " + (want ? "ON (" + LevelTargetDbb.ToString("0.0", Inv) + " dBb)" : "OFF"));
                    return;
                }
                case "guide":
                {
                    // payload: the guide text, or "title|text"
                    string pl = payload ?? "";
                    int bar = pl.IndexOf('|');
                    if (bar >= 0) SetGuide(pl.Substring(0, bar), pl.Substring(bar + 1)); else SetGuide(S.EitTitle, pl);
                    SaveSettings();
                    say(EitWanted ? "guide \"" + EitTitleOrCall() + "\"" + (string.IsNullOrWhiteSpace(S.EitText) ? "" : ": " + S.EitText) : "guide off");
                    return;
                }
                case "substream":
                {
                    bool on = Sub != null && Sub.Running;
                    bool want = wanted(on);
                    if (want == on) { say("sub-stream already " + (on ? "on." : "off.")); return; }
                    if (want && !Running) { say("sub-stream will start with START: set Settings → Sub-stream → Enable to have it start every time."); return; }
                    if (want) StartSubStream(); else StopSubStream();
                    say("sub-stream " + (want ? "ON: " + (Sub != null ? Sub.ViewUrl : "failed") : "OFF"));
                    return;
                }
                case "lipsync":
                {
                    double v;
                    if (!double.TryParse(p, System.Globalization.NumberStyles.Float, Inv, out v)) { say("lipsync needs a number of ms, e.g. 40 or -25."); return; }
                    SetLipSync((int)Math.Round(v));
                    _h.Post(() => _h.StateChanged());
                    say("lip sync " + AudioShifter.Text(S.LipSyncMs));
                    return;
                }
                case "pa":
                {
                    if (S.PaTasmota <= 0) { say("pa ignored - no PA button is set (OUTPUTS tab)."); return; }
                    bool on = _paOn ?? false;
                    bool want = wanted(on);
                    if (want && !allowTx) { say("PA ON ignored" + off); return; }
                    if (want == on && _paOn.HasValue) { say("PA already " + (on ? "on." : "off.")); return; }
                    await PaSetAsync(want);
                    say("PA " + (_paOn == true ? "ON" : _paOn == false ? "off" : "didn't answer"));
                    return;
                }
                default:
                    say("unknown command \"" + cmd + "\" (start, stop, ptt, memory, radio, power, monitor, substream, guide, level, pa, lipsync).");
                    return;
            }
        }

        /// <summary>For screenshots only: show the window as if transmitting.</summary>
        public void DemoState(TxParams active, EncoderStats stats) { Running = true; Ptt = true; Active = active; LastStats = stats; }

        // ================================================================== status shown in the window

        /// <summary>The transmit window's traffic light.</summary>
        public enum Light { Off, Ready, Standby, OnAir }

        /// <summary>What the window shows each tick, worked out once for both platforms.</summary>
        public sealed class LiveStatus
        {
            public Light Light;
            /// <summary>Warning under the traffic light, or null.</summary>
            public string Warning;
            /// <summary>Encoder figures line, or null to leave it as it is.</summary>
            public string StatsText;
            /// <summary>The encoder is behind real time (show the figures in amber).</summary>
            public bool Slow;
            /// <summary>The encoder sends more than the channel carries (show the figures in red).</summary>
            public bool OverRate;
            /// <summary>The radio's health line, or null; red while underflows / CC errors are rising.</summary>
            public string HealthText; public bool HealthBad;
            /// <summary>PCR measurement line (relay), and whether it is inside the MPEG limits.</summary>
            public string PcrText; public bool PcrGood = true;
            /// <summary>PA button (Tasmota): shown, on / off / unknown, power and voltage.</summary>
            public bool PaShown; public bool? PaOn; public string PaText;
            /// <summary>Bring-to-level is on.</summary>
            public bool LevelOn;
            /// <summary>The STATUS tab's radio readings.</summary>
            public string StatusText;
            /// <summary>Spectrum marker: frequency, symbol rate, on air.</summary>
            public double MarkerMHz; public int MarkerKs; public bool MarkerOnAir;
        }

        private DateTime? _slowSince;
        private DateTime? _overSince;
        private DateTime _pcrNext = DateTime.MinValue;
        private PcrMonitor.Result _pcrLast;
        private DateTime _pttOnAt;
        private bool _totFiring;
        private DateTime? _beaconOverSince;
        private DateTime _lastBackOff = DateTime.MinValue;

        /// <summary>The radio's health line (Pluto frame queue, underflows, CC errors, temperature).</summary>
        public RadioHealth Health { get; } = new RadioHealth();

        /// <summary>Seconds left before the time-out timer takes PTT off, or null when it isn't running.</summary>
        public double? TimeOutLeftSeconds
        {
            get
            {
                if (!Running || !Ptt || S.TimeOutMinutes <= 0) return null;
                return S.TimeOutMinutes * 60 - (DateTime.UtcNow - _pttOnAt).TotalSeconds;
            }
        }

        // ------------------------------------------------------------------ bring to level (beacon)

        /// <summary>
        /// LEVEL in the TRANSMIT panel: while on air, the power is moved towards Settings → Station → Level target
        /// (dBb against the QO-100 beacon, e.g. -1.0), a step every 4 s (the BATC spectrum needs a moment to show the
        /// change), never above the radio's power limit, then held there. Idea from DG7NDV.
        /// </summary>
        public bool LevelOn { get; private set; }
        private DateTime _levelNext = DateTime.MinValue;
        private bool _levelReachedSaid;

        public const double LevelWindowDb = 0.2, LevelEverySeconds = 4;

        public void SetLevel(bool on)
        {
            if (on == LevelOn) return;
            LevelOn = on; _levelNext = DateTime.MinValue; _levelReachedSaid = false;
            Log(on ? "Level: bringing the signal to " + LevelTargetDbb.ToString("0.0", Inv) + " dBb against the beacon for " + (Active != null ? Active.SymbolRateKs + " KS " : "") + "(Settings → Station → Level targets)." : "Level: off.");
        }

        /// <summary>The next power step towards the target (0 = hold), in 0.25 dB steps, at most 1 dB at a time.</summary>
        public static double LevelStepDb(double dbb, double target)
        {
            if (double.IsNaN(dbb)) return 0;
            double diff = target - dbb;
            if (Math.Abs(diff) <= LevelWindowDb) return 0;
            double step = Math.Round(Math.Max(-1, Math.Min(1, diff)) * 4) / 4;
            if (step == 0) step = diff > 0 ? 0.25 : -0.25;
            return step;
        }

        private void LevelStep(double dbb)
        {
            if (!LevelOn || !Running || !Ptt || double.IsNaN(dbb) || !CanLive()) return;
            var now = DateTime.UtcNow;
            if (now < _levelNext) return;
            _levelNext = now.AddSeconds(LevelEverySeconds);
            double step = LevelStepDb(dbb, LevelTargetDbb);
            if (step == 0)
            {
                if (!_levelReachedSaid) { Log("Level: " + dbb.ToString("0.0", Inv) + " dBb at " + _h.SliderGainDb().ToString("0.00", Inv) + " dB - holding."); _levelReachedSaid = true; }
                return;
            }
            double before = _h.SliderGainDb();
            _h.SetGainSlider(before + step);
            double after = _h.SliderGainDb();
            if (Math.Abs(after - before) < 0.01)
            {
                if (step > 0 && !_levelReachedSaid) { Log("Level: power limit reached (" + after.ToString("0.00", Inv) + " dB, " + dbb.ToString("0.0", Inv) + " dBb)."); _levelReachedSaid = true; }
                return;
            }
            _levelReachedSaid = false;
            var ignore = GainCommitted();
        }

        // ------------------------------------------------------------------ PA button (Tasmota)

        private volatile bool _paBusy;
        private bool? _paOn;
        private string _paText;
        private double _paWatt = double.NaN;   // the PA plug's power reading, W (guide %PAWATT%)
        private DateTime _paNext = DateTime.MinValue;

        private void PaPoll()
        {
            if (S.PaTasmota <= 0 || _paBusy || DateTime.UtcNow < _paNext) return;
            var d = Tasmota.Get(S, S.PaTasmota);
            if (d == null) return;
            _paNext = DateTime.UtcNow.AddSeconds(3);
            _paBusy = true;
            var s = S;
            Task.Run(async () =>
            {
                try
                {
                    var st = await Tasmota.GetAsync(s, d);
                    var e = await Tasmota.EnergyAsync(s, d);
                    _paOn = st; _paWatt = e.Item1;
                    _paText = double.IsNaN(e.Item1) ? (st.HasValue ? "" : "?") : e.Item1.ToString("0", Inv) + " W" + (double.IsNaN(e.Item2) ? "" : " · " + e.Item2.ToString("0", Inv) + " V");
                }
                catch { _paOn = null; _paText = "no answer"; _paWatt = double.NaN; }
                finally { _paBusy = false; }
            });
        }

        /// <summary>The PA button: switches the PA Tasmota on or off by hand.</summary>
        public Task PaToggleAsync() { return PaSetAsync(!(_paOn ?? false)); }

        /// <summary>Switches the PA Tasmota on or off by hand (PA button, MQTT, web control).</summary>
        public async Task PaSetAsync(bool want)
        {
            var d = Tasmota.Get(S, S.PaTasmota);
            if (d == null) { Log("PA: no Tasmota device chosen for the PA button (OUTPUTS tab)."); return; }
            try
            {
                var st = await Tasmota.SetAsync(S, d, want);
                _paOn = st ?? want;
                Log("PA (" + d + ") " + ((_paOn ?? want) ? "ON" : "off") + " by hand.");
            }
            catch (Exception ex) { Log("PA (" + d + ") didn't answer: " + ex.Message); }
            _paNext = DateTime.MinValue;
            _h.StateChanged();
        }

        /// <summary>Back-off step and timing for the automatic power back-off.</summary>
        public const double BackOffStepDb = 0.5, BackOffAfterSeconds = 5;
        private DateTime _tsOverfillAt = DateTime.MinValue;

        /// <summary>The channel's TS bitrate (kbit/s) of the current run, 0 when not running.</summary>
        public double RunTsK { get; private set; }

        /// <summary>LEVEL's target for what is on air (or set up), from the symbol rate (Settings → Station → Level targets).</summary>
        public double LevelTargetDbb
        {
            get
            {
                var p = Active;
                if (p == null) { try { p = _h.ReadParams(); } catch { } }
                return S.LevelTargetFor(p != null ? p.SymbolRateKs : 0);
            }
        }
        /// <summary>The transmission running is a narrow signal (35 KS or less).</summary>
        public bool RunNarrow { get; private set; }

        /// <summary>How far over the channel's TS rate the encoder may go before it is flagged (5 %).</summary>
        public const double OverRateFactor = 1.05;

        /// <summary>FFmpeg said the TS was overfilled ("dts &lt; pcr, TS is invalid").</summary>
        public void NoteFfmpegLine(string line)
        {
            if (line != null && line.IndexOf("dts < pcr", StringComparison.Ordinal) >= 0) _tsOverfillAt = DateTime.UtcNow;
        }

        /// <summary>True when <paramref name="bitrateK"/> is more than 5 % above <paramref name="tsK"/>.</summary>
        public static bool IsOverRate(double bitrateK, double tsK)
        {
            return tsK > 0 && !double.IsNaN(bitrateK) && bitrateK > tsK * OverRateFactor;
        }
        private long _lastUnderruns = -1;

        /// <summary>
        /// Works out the window's live status (call every UI tick). <paramref name="dbb"/> is the QO-100 level against
        /// the beacon (NaN = unknown); <paramref name="shown"/> is what the form shows when not transmitting.
        /// </summary>
        public LiveStatus GetLiveStatus(double dbb, TxParams shown)
        {
            PublishRemoteState();
            var r = new LiveStatus();
            bool ready = Tx != null && (!Tx.NeedsConnection || Tx.IsConnected);
            r.Light = Running ? (Ptt ? Light.OnAir : Light.Standby) : ready ? Light.Ready : Light.Off;

            var stw = LastStats;
            // Only warn when the encoder has been genuinely behind real time for several seconds:
            // live sources wobble a little, and the first seconds include the device start-up.
            if (Running && stw != null && stw.Elapsed > 6 && !double.IsNaN(stw.SpeedNow))
            {
                if (stw.SpeedNow < 0.93) _slowSince = _slowSince ?? DateTime.Now; else _slowSince = null;
            }
            else _slowSince = null;
            if (_slowSince.HasValue && (DateTime.Now - _slowSince.Value).TotalSeconds >= 5)
                r.Warning = "Encoder too slow (" + stw.Speed + ") - choose a higher Picture quality number (DVB tab) or a GPU codec";
            string ur; long underruns;
            if (Running && Telemetry.TryGetValue("mod/underruns", out ur) && long.TryParse(ur, out underruns))
            {
                if (_lastUnderruns >= 0 && underruns > _lastUnderruns) r.Warning = "Radio buffer underrun - check USB / CPU";
                _lastUnderruns = underruns;
            }
            else _lastUnderruns = -1;
            // Encoder sending more than the channel carries: for 3 s by its bitrate, or FFmpeg's own overfill message
            bool overNow = Running && S.Mode == RunMode.Encode && stw != null && stw.Elapsed > 4 && IsOverRate(stw.BitrateK, RunTsK);
            if (overNow) _overSince = _overSince ?? DateTime.UtcNow; else _overSince = null;
            bool overfill = Running && (DateTime.UtcNow - _tsOverfillAt).TotalSeconds < 5;
            r.OverRate = (_overSince.HasValue && (DateTime.UtcNow - _overSince.Value).TotalSeconds >= 3) || overfill;
            if (r.OverRate)
                r.Warning = "Encoder over the channel rate" + (stw != null && !double.IsNaN(stw.BitrateK) ? " (" + stw.BitrateK.ToString("0", Inv) + " of " + RunTsK.ToString("0", Inv) + " kbit/s)" : "") + " - lower video bitrate";

            // Radio health (Pluto frame queue, underflows, CC errors, temperature)
            if (Running) { Health.Update(Telemetry, DateTime.UtcNow); r.HealthText = Health.Text; r.HealthBad = Health.Bad; if (Health.Bad && r.Warning == null) r.Warning = Health.Problem; }

            if (Running && r.Warning == null) r.Warning = WideWarning();
            if (Running && Ptt && (DateTime.UtcNow - _movedOntoAt).TotalSeconds < 10) r.Warning = "This channel was already in use - check the spectrum";
            if (PttRefused) r.Warning = _refusedText;

            string pw = _pttWaitText;
            if (Running && _pttWait != null) r.Warning = pw ?? "PTT waiting for the radio...";
            if (!double.IsNaN(dbb)) _lastDbb = dbb;

            // Guide variables (%TIME%, %CPU%...): refreshed every 10 s while it goes out
            if (Running && EitWanted && (EitVariables.HasVariables(S.EitText) || EitVariables.HasVariables(S.EitTitle)) && DateTime.UtcNow >= _guideRefreshAt)
            {
                _guideRefreshAt = DateTime.UtcNow.AddSeconds(10);
                ApplyGuide();
            }

            LevelStep(dbb);
            PaPoll();
            r.PaShown = S.PaTasmota > 0 && Tasmota.Get(S, S.PaTasmota) != null;
            r.PaOn = _paOn; r.PaText = _paText;
            r.LevelOn = LevelOn;

            // Time-out timer
            double? left = TimeOutLeftSeconds;
            if (left.HasValue)
            {
                if (left.Value <= 0 && !_totFiring)
                {
                    _totFiring = true;
                    Log("Time-out timer: " + S.TimeOutMinutes.ToString("0.#", Inv) + " min on air - PTT OFF.");
                    var ignore = TogglePttAsync(false);
                }
                else if (left.Value <= 60)
                    r.Warning = "Time-out: PTT off in " + Math.Max(0, Math.Ceiling(left.Value)).ToString("0", Inv) + " s (PTT off and on to carry on)";
            }

            // Automatic power back-off while over the beacon
            if (Running && Ptt && S.AutoPowerBackOff && BeaconLevel.IsOver(dbb))
            {
                var now = DateTime.UtcNow;
                _beaconOverSince = _beaconOverSince ?? now;
                if ((now - _beaconOverSince.Value).TotalSeconds >= BackOffAfterSeconds && (now - _lastBackOff).TotalSeconds >= BackOffAfterSeconds && CanLive())
                {
                    _lastBackOff = now;
                    double before = _h.SliderGainDb();
                    _h.SetGainSlider(before - BackOffStepDb);
                    double after = _h.SliderGainDb();
                    if (after < before - 0.01)
                    {
                        Log("Automatic power back-off: " + after.ToString("0.00", Inv) + " dB (signal " + (dbb >= 0 ? "+" : "") + dbb.ToString("0.0", Inv) + " dBb).");
                        var ignore = GainCommitted();
                    }
                }
            }
            else _beaconOverSince = null;

            if (Running && Ptt && BeaconLevel.IsOver(dbb))
                r.Warning = "Over power (" + (dbb >= 0 ? "+" : "") + dbb.ToString("0.0", Inv) + " dBb) - reduce power";

            var src = Active ?? shown;
            r.MarkerMHz = src != null ? OnAirMHz(src.TxFrequencyMHz) : 0;
            r.MarkerKs = src != null ? src.SymbolRateKs : 0;
            r.MarkerOnAir = Running && Ptt;

            var st = LastStats;
            r.Slow = _slowSince.HasValue;
            if (Running && st != null)
                r.StatsText = string.Format(Inv, "Encoder  {0:0.#} fps  {1}  {2}{3}", st.Fps, st.Bitrate, st.Speed, st.Dropped > 0 ? "   dropped " + st.Dropped : "");
            else if (Running && S.Mode != RunMode.Encode) r.StatsText = "Control mode running";

            if (Telemetry.Count > 0)
            {
                var lines = Telemetry.OrderBy(k => k.Key).Take(30).Select(k => (k.Key.Length > 26 ? k.Key.Substring(k.Key.Length - 26) : k.Key).PadRight(27) + k.Value);
                r.StatusText = string.Join("\n", lines);
            }
            else r.StatusText = "No radio status yet.";
            // PCR figures (stream relay), refreshed every 2 s
            var rl = Relay;
            if (Running && rl != null && rl.Pcr != null)
            {
                if (DateTime.UtcNow >= _pcrNext) { _pcrNext = DateTime.UtcNow.AddSeconds(2); _pcrLast = rl.Pcr.Snapshot(); }
                if (_pcrLast != null) { r.PcrText = _pcrLast.Line(); r.PcrGood = _pcrLast.Count < 10 || _pcrLast.Good; r.StatusText = r.PcrText + "\n\n" + r.StatusText; }
            }
            else _pcrLast = null;
            LastLive = r; _lastLiveDbb = dbb;
            return r;
        }

        /// <summary>What the window showed on its last tick (the web control reads it).</summary>
        public LiveStatus LastLive { get; private set; }
        private double _lastLiveDbb = double.NaN;

        /// <summary>The state for the web control, as JSON. Call on the UI thread.</summary>
        public Newtonsoft.Json.Linq.JObject WebStatus()
        {
            var o = new Newtonsoft.Json.Linq.JObject();
            TxParams p = Active;
            if (p == null) { try { p = _h.ReadParams(); } catch { p = new TxParams(); } }
            var lv = LastLive;
            Func<double, Newtonsoft.Json.Linq.JToken> num = d => double.IsNaN(d) || double.IsInfinity(d) ? (Newtonsoft.Json.Linq.JToken)null : Math.Round(d, 2);
            o["version"] = _h.VersionText;
            o["callsign"] = S.Callsign ?? "";
            o["hardware"] = Tx != null ? Tx.DisplayName : "";
            o["connected"] = Tx != null && (!Tx.NeedsConnection || Tx.IsConnected);
            o["running"] = Running; o["ptt"] = Ptt; o["busy"] = Busy || _pttConfirming || _pttWait != null;
            o["supports_ptt"] = Tx != null && Tx.SupportsPtt;
            o["state"] = lv == null ? "" : lv.Light.ToString();
            o["allow_tx"] = S.WebApiAllowTx;
            o["freq_mhz"] = p.TxFrequencyMHz; o["downlink_mhz"] = Math.Round(p.TxFrequencyMHz + 8089.5, 3);
            o["mode"] = p.DvbS2 ? "DVB-S2" : "DVB-S"; o["constellation"] = (p.Constellation ?? "").ToUpperInvariant();
            o["symbol_rate_ks"] = p.SymbolRateKs; o["fec"] = p.Fec; o["codec"] = p.Codec; o["size"] = p.ImageSize; o["fps"] = p.Fps;
            o["ts_kbps"] = Running && RunTsK > 0 ? (Newtonsoft.Json.Linq.JToken)Math.Round(RunTsK, 1) : null;
            double g = double.NaN; try { g = _h.SliderGainDb(); } catch { }
            o["power_db"] = num(g);
            double hi = Math.Min(S.PowerLimitDb, Tx != null ? Tx.MaxGainDb : 0), lo = Math.Max(S.PowerSliderMinDb, Tx != null ? Tx.MinGainDb : -90);
            o["power_min"] = lo; o["power_max"] = hi;
            o["dbb"] = num(_lastLiveDbb);
            o["level_on"] = LevelOn; o["level_target"] = LevelTargetDbb;
            o["lipsync_ms"] = S.LipSyncMs; o["lipsync_live"] = Relay != null || !Running;
            o["pa_shown"] = S.PaTasmota > 0; o["pa_on"] = _paOn.HasValue ? (Newtonsoft.Json.Linq.JToken)_paOn.Value : null; o["pa_text"] = _paText ?? "";
            o["warning"] = lv != null ? lv.Warning : null;
            o["stats"] = lv != null ? lv.StatsText : null;
            o["health"] = lv != null ? lv.HealthText : null;
            o["pcr"] = lv != null ? lv.PcrText : null;
            o["ptt_wait"] = _pttWaitText; o["ptt_refused"] = PttRefused;
            o["guide_title"] = EitTitleOrCall(); o["guide_text"] = EitWanted ? GuideTextNow() : ""; o["guide_raw"] = S.EitText ?? "";
            o["memory"] = RemoteMemory;
            o["memories"] = new Newtonsoft.Json.Linq.JArray(S.Memories.Where(m => m != null && !string.IsNullOrWhiteSpace(m.Name)).Select(m => m.Name));
            o["radios"] = new Newtonsoft.Json.Linq.JArray(S.Radios.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Name)).Select(x => x.Name));
            o["radio"] = RadioName(S.ActiveRadioId);
            return o;
        }

        // ------------------------------------------------------------------ web control

        public WebControl Web { get; private set; }
        private string _webKey;

        /// <summary>Starts (or restarts, after Settings) the web control when it is enabled.</summary>
        public void StartWeb()
        {
            string key = S.WebApiEnabled + "|" + S.WebApiPort + "|" + S.WebApiLan + "|" + S.WebApiToken + "|" + S.WebApiAllowTx;
            if (key == _webKey && (Web != null || !S.WebApiEnabled)) return;   // unchanged
            _webKey = key;
            if (Web != null) { try { Web.Dispose(); } catch { } Web = null; Log("Web control stopped."); }
            if (!S.WebApiEnabled) return;
            var w = new WebControl(S,
                () => OnUi(() => WebStatus()),
                (cmd, payload) => OnUiAsync(async () =>
                {
                    var said = new System.Collections.Generic.List<string>();
                    await RunCommandAsync(cmd, payload, t => { said.Add(t); Log("Web: " + t); }, S.WebApiAllowTx, "Settings → Web control → Allow transmit");
                    return string.Join(" ", said);
                }),
                n => string.Join("\n", RecentLog(n)),
                t => Log(t));
            if (w.Start()) Web = w; else w.Dispose();
        }

        private Task<T> OnUi<T>(Func<T> f)
        {
            var tcs = new TaskCompletionSource<T>();
            _h.Post(() => { try { tcs.TrySetResult(f()); } catch (Exception ex) { tcs.TrySetException(ex); } });
            return tcs.Task;
        }

        private Task<T> OnUiAsync<T>(Func<Task<T>> f)
        {
            var tcs = new TaskCompletionSource<T>();
            _h.Post(async () => { try { tcs.TrySetResult(await f()); } catch (Exception ex) { tcs.TrySetException(ex); } });
            return tcs.Task;
        }

        private readonly ConcurrentQueue<string> _recent = new ConcurrentQueue<string>();

        /// <summary>The last <paramref name="n"/> log lines (web control).</summary>
        public string[] RecentLog(int n)
        {
            var a = _recent.ToArray();
            return a.Skip(Math.Max(0, a.Length - n)).ToArray();
        }

        /// <summary>The encoding plan for what the form shows now (for the figures under the DVB settings).</summary>
        public EncodePlan PlanFor(TxParams p)
        {
            double ts = DvbCalc.TsBitrateK(p);
            AppSettings es;
            try { es = ExpertParams.Effective(p, S); } catch (FormatException) { es = S; }   // checked when STARTed
            return EncodePlan.Build(p, es, ts, false);
        }

        // ================================================================== memories

        /// <summary>
        /// Stores the form's settings as a memory with the radio in use: a new one, or over <paramref name="overwrite"/>.
        /// A blank name becomes e.g. "2403.25 333KS".
        /// </summary>
        public void StoreMemory(string name, TxParams p, TxMemory overwrite, bool replace)
        {
            name = (name ?? "").Trim();
            p = WithPowerOffset(p, -1);
            if (replace)
            {
                if (overwrite == null) { Log("Select the memory to overwrite."); return; }
                if (name.Length > 0) overwrite.Name = name;
                overwrite.Params = p;
                overwrite.RadioId = S.ActiveRadioId;
                name = overwrite.Name;
            }
            else
            {
                if (name.Length == 0) name = p.TxFrequencyMHz.ToString("0.00", Inv) + " " + p.SymbolRateKs + "KS";
                S.Memories.Add(new TxMemory { Name = name, Params = p, RadioId = S.ActiveRadioId });
            }
            SaveSettings();
            Log("Stored \"" + name + "\".");
        }

        // ================================================================== AV1 monitor

        private Av1.Av1MonitorBridge _av1Bridge;

        /// <summary>The player address for an AV1 stream: DH1RK's converter turns the TS into Matroska the players can show.</summary>
        public string Av1MonitorUrl(string udpUrl)
        {
            string host; int port;
            if (!StreamRelay.TryParseUdp(udpUrl, out host, out port)) { Log("AV1 monitor: can't use " + udpUrl); return null; }
            if (_av1Bridge != null && _av1Bridge.UdpPort == port) return _av1Bridge.PlayerUrl;
            StopAv1Bridge();
            try
            {
                var b = new Av1.Av1MonitorBridge(host, port);
                b.LogMessage += t => _h.Post(() => Log(t));
                b.Start();
                _av1Bridge = b;
                Log("AV1 monitor: converting to Matroska for the player (" + b.PlayerUrl + ").");
                return b.PlayerUrl;
            }
            catch (Exception ex) { Log("AV1 monitor unavailable: " + ex.Message); return null; }
        }

        public void StopAv1Bridge()
        {
            var b = _av1Bridge;
            _av1Bridge = null;
            if (b != null) { try { b.Dispose(); } catch { } }
        }

        // ================================================================== exit

        /// <summary>Final clean-up when the window closes (not running): outputs off first, the rest side by side, 3 s at most.</summary>
        public void Shutdown()
        {
            if (_outputs != null) { try { _outputs.Dispose(); } catch { } }
            var tx = Tx; var remote = Remote; var sub = Sub; Sub = null;
            if (Web != null) { try { Web.Dispose(); } catch { } Web = null; }
            if (Relay != null) Relay.CopyPort = 0;
            DatvTx.Core.Shutdown.RunAll(TimeSpan.FromSeconds(3),
                () => { if (remote != null) remote.Dispose(); },
                () => { if (sub != null) sub.Dispose(); },
                () => Ffmpeg.Dispose(),
                () => { if (tx != null) { try { tx.DisconnectAsync().Wait(2500); } catch { } tx.Dispose(); } });
            var flushed = _ffRepeat.Flush(); if (flushed != null) WriteLogFile(flushed);
            if (_logSink != null) _logSink.Dispose();
        }
    }
}
