using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using DatvTx.Core;
using DatvTx.Hardware;

namespace DatvTx.UI
{
    public sealed class MainForm : Form, ITxHost
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public const string ProductTitle = "DATV-TX";

        private Process _player;
        private Panel _monitorHost;
        private Label _monitorHint;
        private IntPtr _playerWnd = IntPtr.Zero;
        private int _monitorTab = -1;
        private Size _playerSize = Size.Empty;          // tab size an embedded ffplay was started at (Empty = not embedded ffplay)
        private System.Windows.Forms.Timer _monitorResize;
        private TrackBar _trkMonVol;
        private Label _lblMonVol;
        private Button _btnMute;
        private TextBox _txtNetUrl;
        private CheckBox _chkPass;
        private Label _lblNetHint;
        private ListBox _lstRadio;
        private TextBox _txtRadioName;
        private bool _loading;
        private bool _closing;

        // ---- everything except the window lives in the shared controller (Core/TxController.cs)
        private TxController _c;
        private AppSettings _s { get { return _c.S; } set { _c.S = value; } }
        private Transmitter _tx { get { return _c.Tx; } }
        private FfmpegRunner _ffmpeg { get { return _c.Ffmpeg; } }
        private StreamRelay _relay { get { return _c.Relay; } }
        private DatvTx.Core.Remote.MqttRemote _remote { get { return _c.Remote; } }
        private SubStream _sub { get { return _c.Sub; } }
        private bool _running { get { return _c.Running; } }
        private bool _busy { get { return _c.Busy; } }
        private bool _ptt { get { return _c.Ptt; } }
        private TxParams _active { get { return _c.Active; } }
        private ConcurrentDictionary<string, string> _telemetry { get { return _c.Telemetry; } }
        private EncoderStats _lastStats { get { return _c.LastStats; } }
        private DatvTx.Core.Outputs.OutputController Outputs { get { return _c.Outputs; } }

        private void CreateTransmitter() { _c.CreateTransmitter(); }
        private Task ToggleConnectionAsync() { return _c.ToggleConnectionAsync(); }
        private Task StartStopAsync(bool remote = false) { return _c.StartStopAsync(remote); }
        private Task StopAsync(string reason) { return _c.StopAsync(reason); }
        private Task TogglePttAsync(bool? set = null) { return _c.TogglePttAsync(set); }
        private bool CanLive() { return _c.CanLive(); }
        private void WhyNotLive(string what) { _c.WhyNotLive(what); }
        private Task GainCommitted() { return _c.GainCommitted(); }
        private bool UseRadio(RadioProfile r, bool quiet = false) { return _c.UseRadio(r, quiet); }
        private void AfterRadioChange(TxParams current) { _c.AfterRadioChange(current); }
        private bool RecallMemoryEntry(TxMemory m) { return _c.RecallMemoryEntry(m); }
        private string RadioName(string id) { return _c.RadioName(id); }
        private string NewRadioName(string baseName) { return _c.NewRadioName(baseName); }
        private void SaveSettings() { _c.SaveSettings(); }
        private Task Live(Func<Task> action, string what) { return _c.Live(action, what); }
        private void WriteLogFile(string line) { _c.WriteLogFile(line); }
        private string Av1MonitorUrl(string udpUrl) { return _c.Av1MonitorUrl(udpUrl); }
        private void StopAv1Bridge() { _c.StopAv1Bridge(); }
        private LinkLabel _lnkUpdate;
        private Label _lblCredit;
        private readonly Timer _uiTimer = new Timer { Interval = 500 };
        // The audio meter, 10 times a second (it only redraws when the level changes).
        private readonly Timer _meterTimer = new Timer { Interval = 100 };
        private AudioMeter _audioMeter;
        private AudioMeter _txMeter;
        private Label _lblWarn;        // traffic-light warning, under the meter   // the same level, in the TRANSMIT column (visible in Compact mode)
        private readonly Timer _gainTimer = new Timer { Interval = 200 };

        // header
        private Label _lblHardware, _lblHelp;
        private Button _btnConnect, _btnSettings, _btnSpectrum, _btnHelp, _btnDonate, _btnGuide;

        // spectrum
        private QoSpectrum _spectrum;
        private Panel _spectrumCard;
        private TableLayoutPanel _root, _body;
        private Control _header, _tabsCard, _logCard, _txCard;
        private Button _btnCompact, _btnTop;
        private bool _compact;

        // tabs
        private readonly List<Button> _tabButtons = new List<Button>();
        private readonly List<Control> _tabPages = new List<Control>();

        // source & encoder
        private ComboBox _cmbInput, _cmbVideo, _cmbAudio, _cmbCodec, _cmbPreset, _cmbSize, _cmbFps, _cmbChannels, _cmbAbr;
        private TextBox _txtFile, _txtPicAudio;
        private Button _btnPicAudio;
        private Panel _picAudioRow;
        private Button _btnRefresh, _btnBrowse;
        private Panel _fileRow, _videoRow;

        // modulator
        private ComboBox _cmbStandard, _cmbConst, _cmbSr, _cmbFec, _cmbFrame, _cmbRollOff, _cmbFreq;
        private CheckBox _chkPilots;
        private CheckBox _chkSmooth;
        private NumericUpDown _numDGain, _numFine;
        private Button _btnLevel, _btnPa;
        private Label _lblPa;
        private Panel _paRow;
        private Button _btnTestEnc;
        private System.Threading.CancellationTokenSource _encTest;
        private System.Windows.Forms.Timer _fineTimer;
        private bool _fineLoading;
        private Label _lblTs, _lblVideo;

        // memories
        private ListBox _lstMem;
        private TextBox _txtMemName;

        // transmit column
        private double _dbb = double.NaN;
        private Label _lblDbb;
        private Label _lblDownlink, _lblSummary, _lblStats, _lblStatus, _lblPower, _lblHealth;
        private TrafficLight _light;
        private TrackBar _trkPower;
        private Button _btnStart, _btnPtt, _btnMonitor;

        // receive

        private TextBox _log;
        private readonly List<Control> _lockWhileRunning = new List<Control>();

        private static int S(int px) { return Theme.S(px); }

        public MainForm()
        {
            _c = new TxController(AppSettings.Load(), this);
            using (var g = CreateGraphics()) Theme.Scale = Math.Max(1f, g.DpiX / 96f);

            Text = ProductTitle + "  v" + UpdateChecker.DisplayVersion(Application.ProductVersion);
            Icon = Theme.AppIcon();
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9f);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(S(900), S(600));
            // never bigger than the screen it opens on (a laptop at 125-150 % scaling has far fewer pixels to give)
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(wa.Width, Math.Max(S(960), _s.NormalWidth)), Math.Min(wa.Height, Math.Max(S(760), _s.NormalHeight)));
            AutoScaleMode = AutoScaleMode.None;

            BuildUi();
            Theme.DarkScrollbars(this);
            Rounded.Apply(this);   // OpenTuner (M0CKE) rounded buttons, boxes and fields
            CreateTransmitter();
            ApplyParams(_s.LastRun ?? new TxParams());
            RefreshMemories();
            ShowSpectrum(_s.ShowSpectrum);
            if (_s.CompactMode) SetCompact(true);
            ApplyTopMost();


            _uiTimer.Tick += (s, e) => RefreshLive();
            _meterTimer.Tick += (s, e) =>
            {
                if (_audioMeter == null) return;
                bool limiting;
                double db = _c.AudioPeakDb(out limiting);
                _audioMeter.SetLevel(db, limiting);
                if (_txMeter != null) _txMeter.SetLevel(db, limiting);
            };
            _meterTimer.Start();
            _uiTimer.Start();
            _gainTimer.Tick += async (s, e) => { _gainTimer.Stop(); await GainCommitted(); };

            Load += async (s, e) => { Theme.DarkTitleBar(this); if (AppSettings.LoadNote != null) AppendLog(AppSettings.LoadNote); await RefreshDevicesAsync(); _c.StartRemote(); await CheckForUpdateAsync(); };
            FormClosing += OnClosing;
        }

        // ================================================================== layout

        private void BuildUi()
        {
            _root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(S(12)), BackColor = Theme.Bg };
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(70)));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(200)));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(120)));
            Controls.Add(_root);
            Resize += (s, e) => FitRows();

            _header = BuildHeader();
            _root.Controls.Add(_header, 0, 0);

            _spectrumCard = Theme.Card();
            _spectrumCard.Dock = DockStyle.Fill;
            _spectrumCard.Margin = new Padding(S(0), S(10), S(0), S(0));
            _spectrumCard.Padding = new Padding(S(6), S(4), S(6), S(4));
            _spectrum = new QoSpectrum { Dock = DockStyle.Fill };
            _spectrum.ChannelPicked += (down, sr) => BeginInvoke((Action)(async () => await ChannelPicked(down, sr)));
            _spectrum.LevelUpdated += v => UI(() => { _dbb = v; ShowDbb(); });
            _spectrum.FrameReceived += d => _c.Guard.Feed(d, DateTime.UtcNow);
            var specTitle = new Label { Text = "QO-100 WIDEBAND  •  BATC live spectrum  •  click a channel to set the TX frequency", Dock = DockStyle.Top, Height = S(20), ForeColor = Theme.Muted, Font = Theme.Semi(8.5f), Padding = new Padding(S(6), S(0), S(0), S(0)) };
            _spectrumCard.Controls.Add(_spectrum);
            _spectrumCard.Controls.Add(specTitle);
            _root.Controls.Add(_spectrumCard, 0, 1);

            _body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Bg, Margin = new Padding(S(0), S(10), S(0), S(10)) };
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(300)));
            _root.Controls.Add(_body, 0, 2);

            _tabsCard = BuildTabs();
            _tabsCard.Margin = new Padding(S(0), S(0), S(6), S(0));
            _body.Controls.Add(_tabsCard, 0, 0);
            _txCard = BuildTransmitColumn();
            _txCard.Margin = new Padding(S(6), S(0), S(0), S(0));
            _body.Controls.Add(_txCard, 1, 0);

            var logCard = Theme.Card();
            _logCard = logCard;
            logCard.Dock = DockStyle.Fill;
            logCard.Padding = new Padding(S(10), S(6), S(10), S(8));
            _log = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BackColor = Theme.LogBg,
                ForeColor = Theme.Muted,
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 8.75f),
                WordWrap = true
            };
            logCard.Controls.Add(_log);
            _root.Controls.Add(logCard, 0, 3);
        }

        private void ShowSpectrum(bool show)
        {
            _s.ShowSpectrum = show;
            _spectrumCard.Visible = show && !_compact;
            FitRows();
            _btnSpectrum.Text = show ? "HIDE SPECTRUM" : "SPECTRUM";
            // the PTT lock needs the feed even while the spectrum is hidden
            if (show || _s.PttLockBusy) _spectrum.Start(); else _spectrum.Stop();
        }

        /// <summary>
        /// Fits the window's rows to its height: on a short screen (a laptop) the log shrinks; the spectrum keeps its
        /// height and the tabs and the TRANSMIT panel scroll.
        /// </summary>
        private void FitRows()
        {
            if (_root == null || _root.RowStyles.Count < 4) return;
            bool spec = _s.ShowSpectrum && !_compact;
            if (_compact) { _root.RowStyles[1].Height = 0; return; }
            int h = ClientSize.Height;
            int logH = h < S(900) ? S(70) : S(120);
            _root.RowStyles[3].Height = logH;
            _root.RowStyles[1].Height = spec ? S(200) : 0;   // full height always: the tabs and TRANSMIT scroll instead
        }

        private void UpdateLevelButton()
        {
            if (_btnLevel == null) return;
            bool on = _c.LevelOn;
            Theme.Paint(_btnLevel, on ? Theme.Accent : Theme.Surface2, on ? Theme.Accent : Theme.Border);
        }

        /// <summary>Always on top: the ON TOP button, or the compact-window setting.</summary>
        private void ApplyTopMost()
        {
            bool top = _s.AlwaysOnTop; // the ON TOP button decides, in full and compact view
            TopMost = top;
            if (_btnTop != null)
                Theme.Paint(_btnTop, _s.AlwaysOnTop ? Theme.Accent : Theme.Surface2, _s.AlwaysOnTop ? Theme.Accent : Theme.Border);
        }

        /// <summary>Compact mode: only the transmit panel, in a small window.</summary>
        private void SetCompact(bool compact)
        {
            if (compact == _compact) return;
            SuspendLayout();
            if (compact)
            {
                if (WindowState == FormWindowState.Normal) { _s.NormalWidth = Width; _s.NormalHeight = Height; }
            }
            else if (WindowState == FormWindowState.Normal) { _s.CompactWidth = Width; _s.CompactHeight = Height; }

            _compact = compact;
            _s.CompactMode = compact;
            _header.Visible = !compact;
            _tabsCard.Visible = !compact;
            _logCard.Visible = !compact;
            _root.RowStyles[0].Height = compact ? 0 : S(70);
            _root.RowStyles[3].Height = compact ? 0 : S(120);   // FitRows (via ShowSpectrum below) sets the full-view height
            _root.Padding = compact ? new Padding(S(4)) : new Padding(S(12));
            _body.Margin = compact ? new Padding(S(0)) : new Padding(S(0), S(10), S(0), S(10));
            _body.ColumnStyles[0] = compact ? new ColumnStyle(SizeType.Absolute, S(0)) : new ColumnStyle(SizeType.Percent, 100);
            _body.ColumnStyles[1] = compact ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.Absolute, S(300));
            _txCard.Margin = compact ? new Padding(S(0)) : new Padding(S(6), S(0), S(0), S(0));
            ShowSpectrum(_s.ShowSpectrum); // hides the spectrum card but keeps the feed (dBb) running
            _btnCompact.Text = compact ? "FULL VIEW" : "COMPACT";
            // the MONITOR tab is hidden in Compact view: carry on in a window
            if (compact && MonitorPlaying && _playerEmbedded) { ClosePlayer(); OpenMonitor(false); UpdateMonitorButton(); }
            ApplyTopMost();

            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            MinimumSize = compact ? new Size(S(300), S(560)) : new Size(S(900), S(600));
            var wa = Screen.FromControl(this).WorkingArea;
            Size want = compact ? new Size(Math.Max(S(300), _s.CompactWidth), Math.Max(S(560), _s.CompactHeight))
                                : new Size(Math.Max(S(960), _s.NormalWidth), Math.Max(S(760), _s.NormalHeight));
            Size = new Size(Math.Min(wa.Width, want.Width), Math.Min(wa.Height, want.Height));
            ResumeLayout(true);
            SaveSettings();
        }

        private Panel BuildHeader()
        {
            var p = Theme.Card();
            p.Dock = DockStyle.Fill;
            p.Margin = new Padding(S(0));

            var title = new Label { Text = "◉  " + ProductTitle, AutoSize = true, Location = new Point(S(16), S(8)), ForeColor = Theme.Text, Font = Theme.Semi(14f) };
            var credit = _lblCredit = new Label { Text = "v" + UpdateChecker.DisplayVersion(Application.ProductVersion) + "  •  by M0CKE", AutoSize = true, Location = new Point(S(20), S(42)), ForeColor = Theme.Muted, Font = Theme.Ui(8.5f) };
            // Hardware name and note sit just right of the title block, and end before the buttons (… when too long).
            _lblHardware = new Label { AutoSize = false, AutoEllipsis = true, Location = new Point(S(260), S(12)), Size = new Size(S(400), S(22)), ForeColor = Theme.Text, Font = Theme.Semi(10f) };
            _lblHelp = new Label { AutoSize = false, AutoEllipsis = true, Location = new Point(S(260), S(34)), Size = new Size(S(400), S(32)), ForeColor = Theme.Muted, Font = Theme.Ui(8.5f) };

            _btnSettings = Theme.Button("SETTINGS");
            _btnSettings.Size = new Size(S(100), S(38));
            _btnSettings.Click += (s, e) => OpenSettings();

            _btnConnect = Theme.Button("CONNECT", true);
            _btnConnect.Size = new Size(S(130), S(38));
            _btnConnect.Click += async (s, e) => await ToggleConnectionAsync();

            _btnSpectrum = Theme.Button("SPECTRUM");
            _btnSpectrum.Size = new Size(S(124), S(38));
            _btnSpectrum.Click += (s, e) => ShowSpectrum(!_s.ShowSpectrum);

            // GUIDE: the programme guide (EIT), editable on air too (Settings is locked while transmitting).
            _btnGuide = Theme.Button("GUIDE");
            _btnGuide.Size = new Size(S(84), S(38));
            _btnGuide.Click += (s, e) => EditGuide();
            new ToolTip().SetToolTip(_btnGuide, "Programme guide (EIT): the title and text receivers show. Works on air.");

            _btnHelp = Theme.Button("HELP");
            _btnHelp.Size = new Size(S(70), S(38));
            _btnHelp.Click += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(Platform.HelpTarget) { UseShellExecute = true }); }
                catch (Exception ex) { AppendLog("Could not open the help: " + ex.Message); }
            };

            _btnDonate = Theme.Button("♥ DONATE");
            _btnDonate.Size = new Size(S(96), S(38));
            _btnDonate.Click += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(Platform.DonateUrl) { UseShellExecute = true }); } catch { }
            };

            _lnkUpdate = new LinkLabel
            {
                AutoSize = true, Visible = false, Font = Theme.Semi(8.5f),
                LinkColor = Theme.Amber, ActiveLinkColor = Theme.Text, VisitedLinkColor = Theme.Amber, LinkBehavior = LinkBehavior.HoverUnderline
            };
            _lnkUpdate.LinkClicked += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo((string)_lnkUpdate.Tag ?? UpdateChecker.ReleasesPage) { UseShellExecute = true }); } catch { }
            };
            Action layout = null;
            credit.SizeChanged += (s, e) => { _lnkUpdate.Location = new Point(credit.Right + S(6), credit.Top); if (layout != null) layout(); };
            _lnkUpdate.Location = new Point(credit.Right + S(6), credit.Top);
            _lnkUpdate.VisibleChanged += (s, e) => { if (layout != null) layout(); };
            _lnkUpdate.SizeChanged += (s, e) => { if (layout != null) layout(); };
            p.Controls.AddRange(new Control[] { title, credit, _lnkUpdate, _lblHardware, _lblHelp, _btnDonate, _btnHelp, _btnGuide, _btnSpectrum, _btnConnect, _btnSettings });
            layout = () =>
            {
                _btnSettings.Location = new Point(p.Width - _btnSettings.Width - S(14), S(15));
                _btnConnect.Location = new Point(_btnSettings.Left - _btnConnect.Width - S(8), S(15));
                _btnSpectrum.Location = new Point(_btnConnect.Left - _btnSpectrum.Width - S(8), S(15));
                _btnGuide.Location = new Point(_btnSpectrum.Left - _btnGuide.Width - S(8), S(15));
                _btnHelp.Location = new Point(_btnGuide.Left - _btnHelp.Width - S(8), S(15));
                _btnDonate.Location = new Point(_btnHelp.Left - _btnDonate.Width - S(8), S(15));
                int left = Math.Max(title.Right, _lnkUpdate.Visible ? _lnkUpdate.Right : credit.Right) + S(24);
                int width = Math.Max(S(60), _btnDonate.Left - left - S(12));
                _lblHardware.SetBounds(left, S(12), width, S(22));
                _lblHelp.SetBounds(left, S(34), width, S(32));
            };
            p.Resize += (s, e) => layout();
            return p;
        }

        /// <summary>GUIDE: edit the programme guide; it goes into the stream at once (on air) and is saved.</summary>
        private void EditGuide()
        {
            // full window: the EIT tab (variables, saved texts); compact view: the small dialog
            if (!_compact) { SelectTab(_eitTab); return; }
            using (var f = new GuideForm(_s.EitTitle, _s.EitText, (_s.Callsign ?? "").Trim().ToUpperInvariant()))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                _c.SetGuide(f.GuideTitle, f.GuideText);
                try { _c.SaveSettings(); } catch (Exception ex) { AppendLog("Could not save settings: " + ex.Message); }
                AppendLog(_c.EitWanted ? "Programme guide set: \"" + (f.GuideTitle.Length > 0 ? f.GuideTitle : _s.Callsign) + "\"" + (_running ? " (on air now)." : " (sent from the next START).") : "Programme guide off.");
                ShowGuideState();
                if (_txtEitTitle != null) { _txtEitTitle.Text = _s.EitTitle ?? ""; _txtEitText.Text = _s.EitText ?? ""; }
            }
        }

        /// <summary>GUIDE lights while a guide is set.</summary>
        private void ShowGuideState()
        {
            if (_btnGuide == null) return;
            bool on = _c.EitWanted;
            _btnGuide.BackColor = on ? Theme.GreenFill : Theme.Surface2;
            _btnGuide.FlatAppearance.BorderColor = on ? Theme.GreenBorder : Theme.Border;
        }

        // ------------------------------------------------------------------ tabs

        private Control BuildTabs()
        {
            var card = Theme.Card();
            card.Dock = DockStyle.Fill;
            card.Padding = new Padding(S(12), S(8), S(12), S(10));

            var strip = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface, WrapContents = false, Padding = new Padding(S(0), S(0), S(0), S(4)) };
            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(S(0), S(8), S(0), S(0)) };

            AddTab(strip, host, "RADIOS", BuildRadiosPage());
            AddTab(strip, host, "DVB", BuildDvbPage(), S(360));
            AddTab(strip, host, "SOURCE", BuildSourcePage(), S(300));
            AddTab(strip, host, "MEMORIES", BuildMemoriesPage());
            AddTab(strip, host, "STATUS", BuildStatusPage());
            _eitTab = _tabButtons.Count;
            AddTab(strip, host, "EIT", BuildEitPage(), S(520));
            _monitorTab = _tabButtons.Count;
            AddTab(strip, host, "MONITOR", BuildMonitorPage());
            AddTab(strip, host, "OUTPUTS", BuildOutputsPage());
            _expertTab = _tabButtons.Count;
            AddTab(strip, host, "EXPERT", BuildExpertPage());
            ShowExpertTab();

            card.Controls.Add(host);
            card.Controls.Add(strip);
            SelectTab(0);
            return card;
        }

        private void AddTab(FlowLayoutPanel strip, Panel host, string name, Control page, int minHeight = 0)
        {
            int index = _tabButtons.Count;
            var b = Theme.Button(name);
            // sized to the text so all the tabs fit without widening the window
            int w = TextRenderer.MeasureText(name, b.Font).Width + S(16);
            b.Size = new Size(Math.Max(S(52), w), S(32));
            b.Margin = new Padding(S(0), S(0), S(3), S(0));
            b.Click += (s, e) => SelectTab(index);
            strip.Controls.Add(b);
            _tabButtons.Add(b);

            page.Dock = DockStyle.Fill;
            if (minHeight > 0)
            {
                // scrolls on a short screen instead of cutting off the bottom rows
                var wrap = new StayPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface, AutoScrollMinSize = new Size(0, minHeight) };
                wrap.Controls.Add(page);
                page = wrap;
            }
            page.Visible = false;
            host.Controls.Add(page);
            _tabPages.Add(page);
        }

        // ---- Expert Mode: encoder / audio / TS overrides, saved with each memory
        private ExpertParams _expert = new ExpertParams();
        private PropertyGrid _expertGrid;
        private int _expertTab = -1;

        private Control BuildExpertPage()
        {
            var page = new Panel { BackColor = Theme.Surface, Padding = new Padding(S(10)) };
            var top = new Panel { Dock = DockStyle.Top, Height = S(92), BackColor = Theme.Surface };
            var note = new Label
            {
                Text = "Blank = as in Settings or calculated. Saved with each memory (SAVE on MEMORIES) and used while Expert Mode is on. FILL FROM CURRENT shows what DATV-TX uses now; the two bitrates stay blank so they keep following the symbol rate (the DVB tab shows them).",
                ForeColor = Theme.Muted, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface, WrapContents = false };
            Func<string, string, Action, Button> add = (t, tip, act) =>
            {
                var b = Theme.Button(t);
                b.AutoSize = true; b.Height = S(32); b.Margin = new Padding(0, 0, S(6), 0); b.Padding = new Padding(S(8), 0, S(8), 0);
                new ToolTip().SetToolTip(b, tip);
                b.Click += (s, e) => act();
                buttons.Controls.Add(b);
                return b;
            };
            add("FILL FROM CURRENT", "Fill every field with what DATV-TX uses now, to see and change it (not the two bitrates).", () => ExpertSet(ExpertParams.FromCurrent(ReadParams(), _s), "filled with the values in use now"));
            add("SAVE AS DEFAULT", "Keep these values as your default (the default they replace is kept: LOAD PREVIOUS).", ExpertSaveDefault);
            add("LOAD DEFAULT", "Load your saved default.", () => ExpertSet(_s.ExpertDefault, "your default loaded"));
            add("LOAD PREVIOUS", "Load the default you had before the last SAVE AS DEFAULT.", () => ExpertSet(_s.ExpertDefaultPrevious, "the previous default loaded"));
            add("CLEAR ALL", "Blank every field: DATV-TX's own settings and calculations.", () => ExpertSet(new ExpertParams(), "cleared: DATV-TX's own settings"));
            top.Controls.Add(note);
            top.Controls.Add(buttons);
            _expertGrid = new PropertyGrid
            {
                Dock = DockStyle.Fill,
                SelectedObject = _expert,
                PropertySort = PropertySort.Categorized,
                ToolbarVisible = false,
                HelpVisible = true,
                BackColor = Theme.Surface,
                ViewBackColor = Theme.Surface2,
                ViewForeColor = Theme.Text,
                LineColor = Theme.Surface,
                CategoryForeColor = Theme.Text,
                HelpBackColor = Theme.Surface,
                HelpForeColor = Theme.Muted,
                CommandsBackColor = Theme.Surface,
                CommandsForeColor = Theme.Text
            };
            _expertGrid.PropertyValueChanged += (s, e) => Recalc();
            page.Controls.Add(_expertGrid);
            Theme.DarkPropertyGrid(_expertGrid);
            page.Controls.Add(top);
            return page;
        }

        private void ExpertSet(ExpertParams x, string what)
        {
            if (x == null) { AppendLog("Expert: no default saved yet (SAVE AS DEFAULT)."); return; }
            _expert = x.Clone();
            _expertGrid.SelectedObject = _expert;
            Recalc();
            SaveSettings();
            AppendLog("Expert: " + what + ".");
        }

        private void ExpertSaveDefault()
        {
            string bad = _expert.Validate();
            if (bad != null) { AppendLog(bad + " Not saved."); return; }
            if (_s.ExpertDefault != null) _s.ExpertDefaultPrevious = _s.ExpertDefault;
            _s.ExpertDefault = _expert.Clone();
            SaveSettings();
            AppendLog("Expert: saved as your default" + (_s.ExpertDefaultPrevious != null ? " (the one before: LOAD PREVIOUS)." : "."));
        }

        /// <summary>The EXPERT tab shows only with Expert Mode on (Settings).</summary>
        private void ShowExpertTab()
        {
            if (_expertTab < 0 || _expertTab >= _tabButtons.Count) return;
            _tabButtons[_expertTab].Visible = _s.ExpertMode;
            if (!_s.ExpertMode && _tabPages[_expertTab].Visible) SelectTab(0);
        }

        private void SelectTab(int index)
        {
            for (int i = 0; i < _tabPages.Count; i++)
            {
                bool on = i == index;
                _tabPages[i].Visible = on;
                Theme.Paint(_tabButtons[i], on ? Theme.Accent : Theme.Surface2, on ? Theme.Accent : Theme.Border);
            }
            // opening the MONITOR tab while transmitting starts the monitor in it
            if (index == _monitorTab && _player == null && _btnMonitor != null && _btnMonitor.Enabled)
                OpenMonitor(true);
        }

        private static Label GroupTitle(string text)
        {
            return new Label { Text = text, Dock = DockStyle.Top, Height = S(24), ForeColor = Theme.Text, Font = Theme.Semi(9.5f), TextAlign = ContentAlignment.MiddleLeft };
        }

        private Control BuildDvbPage()
        {
            var page = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, BackColor = Theme.Surface };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, S(58)));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _lblTs = BitrateBox("Target TS bitrate");
            _lblVideo = BitrateBox("Video bitrate");
            page.Controls.Add(_lblTs.Parent, 0, 0);
            page.Controls.Add(_lblVideo.Parent, 1, 0);

            // ---- MODE
            var mode = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(S(0), S(0), S(10), S(0)) };
            var grid = Theme.FieldGrid(110);

            _cmbStandard = Theme.Combo();
            _cmbStandard.Items.AddRange(new object[] { "DVB-S2", "DVB-S" });
            _cmbStandard.SelectedIndexChanged += (s, e) => { if (!_loading) RefillFec(); };
            Theme.AddRow(grid, "Standard", _cmbStandard);

            _cmbConst = Theme.Combo();
            _cmbConst.Items.AddRange(new object[] { "QPSK", "8PSK", "16APSK", "32APSK" });
            _cmbConst.SelectedIndexChanged += (s, e) => { if (!_loading) RefillFec(); _numDGain.Enabled = Constellation() == "qpsk"; };
            Theme.AddRow(grid, "Constellation", _cmbConst);

            _cmbSr = Theme.Combo(true);
            foreach (int sr in DvbCalc.SymbolRates) _cmbSr.Items.Add(sr.ToString(Inv));
            Theme.AddRow(grid, "Symbol rate (KS)", _cmbSr);

            _cmbFec = Theme.Combo();
            Theme.AddRow(grid, "FEC", _cmbFec);

            _cmbFrame = Theme.Combo();
            _cmbFrame.Items.AddRange(new object[] { "Long (64800)", "Short (16200)" });
            Theme.AddRow(grid, "FEC frame", _cmbFrame);

            _cmbRollOff = Theme.Combo();
            _cmbRollOff.Items.AddRange(new object[] { "0.20", "0.15" });
            _cmbRollOff.SelectedIndexChanged += async (s, e) => { if (CanLive()) await Live(() => _tx.SetRollOffAsync(SelectedRollOff()), "Roll-off " + _cmbRollOff.Text); };
            Theme.AddRow(grid, "Roll-off", _cmbRollOff);

            _chkPilots = Theme.Check("Pilot symbols");
            Theme.AddRow(grid, "", _chkPilots);

            _numDGain = Theme.Number(-20, 3, 0.25m, 2);
            _numDGain.ValueChanged += async (s, e) => { if (CanLive()) await Live(() => _tx.SetDigitalGainAsync((double)_numDGain.Value), "Digital gain " + _numDGain.Value.ToString("0.00", Inv) + " dB"); };
            Theme.AddRow(grid, "Digital gain (dB)", _numDGain);

            mode.Controls.Add(grid);
            mode.Controls.Add(GroupTitle("MODE"));
            page.Controls.Add(mode, 0, 1);

            // ---- VIDEO / AUDIO
            var av = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(S(10), S(0), S(0), S(0)) };
            var g2 = Theme.FieldGrid(100);

            _cmbCodec = Theme.Combo();
            _cmbCodec.MaxDropDownItems = 14;
            _btnTestEnc = Theme.Button("TEST");
            _btnTestEnc.Width = S(58); _btnTestEnc.Dock = DockStyle.Right;
            new ToolTip().SetToolTip(_btnTestEnc, "Try every codec for a few seconds to see which work on this PC (graphics card encoders need the card and a recent driver).");
            _btnTestEnc.Click += async (s, e) => await TestEncoders();
            Theme.AddRow(g2, "Codec", Inline(_cmbCodec, _btnTestEnc));

            _cmbPreset = Theme.Combo();
            _cmbPreset.Items.AddRange(Codecs.QualityChoices().Cast<object>().ToArray());
            Theme.AddRow(g2, "Picture quality", _cmbPreset);
            new ToolTip().SetToolTip(_cmbPreset, "1 = best picture, but the encoder needs the most CPU. If the log shows fewer frames a second than set, choose a higher number.");

            _cmbSize = Theme.Combo(true);
            _cmbSize.Items.AddRange(new object[] { "320x180", "640x360", "960x540", "1280x720", "1920x1080", "2560x1440" });
            Theme.AddRow(g2, "Image size", _cmbSize);

            _cmbFps = Theme.Combo(true);
            _cmbFps.Items.AddRange(new object[] { "10", "12.5", "15", "20", "25", "30", "48", "50", "60" });
            Theme.AddRow(g2, "Frame rate", _cmbFps);
            _chkSmooth = Theme.Check("Smooth motion at 10 fps and below");
            Theme.AddRow(g2, "", _chkSmooth);

            _cmbChannels = Theme.Combo();
            _cmbChannels.Items.AddRange(new object[] { "Mono", "Stereo", "5.1", "No sound" }); // 7.1 AAC can't be carried in a DVB TS
            Theme.AddRow(g2, "Audio", _cmbChannels);

            _cmbAbr = Theme.Combo();
            _cmbAbr.Items.AddRange(new object[] { "8", "16", "32", "48", "64", "96", "128", "192", "256" });
            Theme.AddRow(g2, "Audio kbit/s", _cmbAbr);

            _audioMeter = new AudioMeter { Font = Theme.Ui(8.5f) };
            Theme.AddRow(g2, "Audio peak", _audioMeter, 26);
            Theme.AddRow(g2, "Lip sync", BuildLipSync(), 34);

            av.Controls.Add(g2);
            av.Controls.Add(GroupTitle("VIDEO / AUDIO"));
            page.Controls.Add(av, 1, 1);

            _cmbSr.SelectedIndexChanged += (o, e) => NarrowProfile();
            _cmbSr.Leave += (o, e) => NarrowProfile();
            _cmbChannels.SelectedIndexChanged += (o, e) => { if (_cmbChannels.SelectedIndex >= 0 && _cmbChannels.SelectedIndex < 3) _channelsBeforeNoSound = new[] { 1, 2, 6 }[_cmbChannels.SelectedIndex]; };
            foreach (Control c in new Control[] { _cmbStandard, _cmbConst, _cmbSr, _cmbFec, _cmbFrame, _chkPilots, _chkSmooth, _cmbCodec, _cmbPreset, _cmbSize, _cmbFps, _cmbChannels, _cmbAbr })
                HookRecalc(c);
            _lockWhileRunning.AddRange(new Control[] { _cmbStandard, _cmbConst, _cmbSr, _cmbFec, _cmbFrame, _chkPilots, _chkSmooth, _cmbCodec, _cmbPreset, _cmbSize, _cmbFps, _cmbChannels, _cmbAbr });
            return page;
        }

        /// <summary>A titled read-only value box (DATV-Easy style). Returns the value label; its Parent is the box.</summary>
        private static Label BitrateBox(string title)
        {
            var box = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(S(0), S(0), S(10), S(6)) };
            var t = new Label { Text = title, Dock = DockStyle.Top, Height = S(20), ForeColor = Theme.Muted, Font = Theme.Ui(8.5f) };
            var v = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text, BackColor = Theme.Surface2, Font = Theme.Semi(12f), TextAlign = ContentAlignment.MiddleCenter };
            box.Controls.Add(v);
            box.Controls.Add(t);
            v.Tag = t; // title label, for hints
            return v;
        }

        private Control BuildSourcePage()
        {
            var page = new Panel { BackColor = Theme.Surface };
            var grid = Theme.FieldGrid(120);

            _cmbInput = Theme.Combo();
            _cmbInput.Items.AddRange(new object[] { "Capture device (OBS Virtual Camera / camera)", "Network UDP", "Network RTMP", "Video file", "Sync test card (callsign, A/V timing)", "Test card (callsign, clock, tune)", "Network SRT", "Network URL (IP camera: RTSP / HTTP / HTTPS / RTP)", "Pictures (JPG / PNG / BMP slideshow with banner)" });
            _cmbInput.SelectedIndexChanged += (s, e) => UpdateInputVisibility();
            Theme.AddRow(grid, "Input", _cmbInput);

            _txtNetUrl = Theme.TextBox();
            _txtNetUrl.TextChanged += (s, e) =>
            {
                var t = (InputType)Math.Max(0, _cmbInput.SelectedIndex);
                if (!_loading && NetworkSource.IsNetwork(t)) NetworkSource.Set(_s, t, _txtNetUrl.Text);
            };
            _txtNetUrl.Leave += (s, e) => SaveSettings();
            Theme.AddRow(grid, "Network address", _txtNetUrl);
            _chkPass = Theme.Check("Pass-through: send as it comes, no second encode (OBS)");
            new ToolTip().SetToolTip(_chkPass, "Copies the picture and sound as the sender made them, with no second encode: better picture, less delay, much less CPU. DATV-TX only re-packs the stream to the channel rate. The sender must keep its bitrate inside the channel: the DVB summary and the log at START say what to set in OBS (HELP → OBS).");
            Theme.AddRow(grid, "", _chkPass);
            HookRecalc(_chkPass);

            _cmbVideo = Theme.Combo(true);
            _btnRefresh = Theme.Button("↻");
            _btnRefresh.Width = S(34); _btnRefresh.Dock = DockStyle.Right; _btnRefresh.Margin = new Padding(S(0));
            _btnRefresh.Click += async (s, e) => await RefreshDevicesAsync();
            _videoRow = Inline(_cmbVideo, _btnRefresh);
            Theme.AddRow(grid, "Video device", _videoRow);

            _cmbAudio = Theme.Combo(true);
            Theme.AddRow(grid, "Audio device", _cmbAudio);

            _txtFile = Theme.TextBox();
            _btnBrowse = Theme.Button("…");
            _btnBrowse.Width = S(34); _btnBrowse.Dock = DockStyle.Right;
            _btnBrowse.Click += (s, e) => BrowseFile();
            _fileRow = Inline(_txtFile, _btnBrowse);
            Theme.AddRow(grid, "File / pictures", _fileRow);

            _txtPicAudio = Theme.TextBox();
            _btnPicAudio = Theme.Button("…");
            _btnPicAudio.Width = S(34); _btnPicAudio.Dock = DockStyle.Right;
            _btnPicAudio.Click += (s, e) => BrowsePictureAudio();
            _picAudioRow = Inline(_txtPicAudio, _btnPicAudio);
            Theme.AddRow(grid, "Sound file (pictures)", _picAudioRow);

            var hint = new Label
            {
                Dock = DockStyle.Top,
                Height = S(70),
                ForeColor = Theme.Muted,
                Font = Theme.Ui(8.5f),
                Padding = new Padding(S(0), S(10), S(0), S(0)),
                Text = "OBS: Tools → Start Virtual Camera, and send audio to a virtual cable (e.g. VB-Audio) or the OBS audio device.\n" +
                       "Press ↻ after plugging in a device. The file loop and RTMP listen are in Settings → Input."
            };
            _lblNetHint = hint;

            page.Controls.Add(hint);
            page.Controls.Add(grid);
            page.Controls.Add(GroupTitle("INPUT"));
            _lockWhileRunning.AddRange(new Control[] { _cmbInput, _cmbVideo, _cmbAudio, _btnRefresh, _txtFile, _btnBrowse, _txtNetUrl, _chkPass, _txtPicAudio, _btnPicAudio });
            return page;
        }

        /// <summary>RADIOS: saved radios, each with its own hardware settings. Memories remember their radio.</summary>
        private Control BuildRadiosPage()
        {
            var page = new Panel { BackColor = Theme.Surface };
            _lstRadio = new ListBox
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.None,
                Font = Theme.Ui(9.5f), DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(40), IntegralHeight = false
            };
            _lstRadio.DrawItem += DrawRadio;
            _lstRadio.DoubleClick += (s, e) => EditRadio();
            _lstRadio.SelectedIndexChanged += (s, e) => { var r = _lstRadio.SelectedItem as RadioProfile; if (r != null) _txtRadioName.Text = r.Name; };

            var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), ColumnCount = 6, BackColor = Theme.Surface, Padding = new Padding(S(0), S(8), S(0), S(0)) };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(76)));
            _txtRadioName = Theme.TextBox();
            _txtRadioName.Margin = new Padding(S(0), S(4), S(8), S(4));
            Func<string, bool, Button> btn = (t, accent) => { var b = Theme.Button(t, accent); b.Dock = DockStyle.Fill; b.Margin = new Padding(S(0), S(2), S(6), S(2)); return b; };
            var use = btn("USE", true); var add = btn("NEW", false); var edit = btn("EDIT", false); var ren = btn("RENAME", false); var del = btn("DELETE", false);
            del.Margin = new Padding(S(0), S(2), S(0), S(2));
            use.Click += (s, e) => UseRadio(_lstRadio.SelectedItem as RadioProfile);
            add.Click += (s, e) => NewRadio();
            edit.Click += (s, e) => EditRadio();
            ren.Click += (s, e) => RenameRadio();
            del.Click += (s, e) => DeleteRadio();
            bar.Controls.Add(_txtRadioName, 0, 0);
            bar.Controls.Add(use, 1, 0); bar.Controls.Add(add, 2, 0); bar.Controls.Add(edit, 3, 0); bar.Controls.Add(ren, 4, 0); bar.Controls.Add(del, 5, 0);

            var hint = new Label { Text = "Each radio keeps its own hardware settings. USE (or recall a memory saved with it) to switch; double-click or EDIT to change its settings.", Dock = DockStyle.Top, Height = S(34), ForeColor = Theme.Muted, Font = Theme.Ui(8.5f) };
            page.Controls.Add(_lstRadio);
            page.Controls.Add(bar);
            page.Controls.Add(hint);
            page.Controls.Add(GroupTitle("RADIOS"));
            _lockWhileRunning.Add(use);
            _lockWhileRunning.Add(del);
            RefreshRadios();
            return page;
        }

        private void DrawRadio(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var r = (RadioProfile)_lstRadio.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool active = r.Id == _s.ActiveRadioId;
            using (var b = new SolidBrush(sel ? Theme.Accent : (e.Index % 2 == 0 ? Theme.Surface2 : Color.FromArgb(15, 33, 52))))
                e.Graphics.FillRectangle(b, e.Bounds);
            using (var f = Theme.Semi(10f))
                TextRenderer.DrawText(e.Graphics, (active ? "\u25CF  " : "") + r.Name + (active ? "   (in use)" : ""), f, new Point(e.Bounds.X + 8, e.Bounds.Y + 3), active && !sel ? Theme.Green : Theme.Text);
            using (var f = Theme.Ui(8.5f))
                TextRenderer.DrawText(e.Graphics, RadioProfiles.Describe(r), f, new Point(e.Bounds.X + 8, e.Bounds.Y + 21), sel ? Theme.Text : Theme.Muted);
        }

        private void RefreshRadios()
        {
            if (_lstRadio == null) return;
            RadioProfiles.Ensure(_s);
            var sel = _lstRadio.SelectedItem as RadioProfile;
            _lstRadio.Items.Clear();
            foreach (var r in _s.Radios) if (r != null) _lstRadio.Items.Add(r);
            var keep = sel == null ? null : _s.Radios.FirstOrDefault(x => x != null && x.Id == sel.Id);
            _lstRadio.SelectedItem = keep ?? RadioProfiles.Active(_s);
            _lstRadio.Invalidate();
        }

        /// <summary>NEW: a copy of the radio in use, opened for editing.</summary>
        private void NewRadio()
        {
            RadioProfiles.Ensure(_s);
            var r = new RadioProfile();
            RadioProfiles.Capture(_s, r);
            string name = (_txtRadioName.Text ?? "").Trim();
            r.Name = NewRadioName(name.Length > 0 && !_s.Radios.Any(x => x.Name == name) ? name : "New radio");
            _s.Radios.Add(r);
            SaveSettings();
            RefreshRadios();
            _lstRadio.SelectedItem = r;
            if (!EditRadio(r, true)) { _s.Radios.Remove(r); SaveSettings(); RefreshRadios(); }
        }

        private void EditRadio() { EditRadio(_lstRadio.SelectedItem as RadioProfile, false); }

        /// <summary>Opens the radio's own settings (only the hardware categories). True if saved.</summary>
        private bool EditRadio(RadioProfile r, bool isNew)
        {
            if (r == null) { AppendLog("Select a radio first."); return false; }
            bool active = r.Id == _s.ActiveRadioId;
            if (active && _running) { AppendLog("Stop transmitting before changing the radio in use."); return false; }
            var work = _s.Clone();
            RadioProfiles.Apply(r, work);
            var current = ReadParams();
            using (var f = new SettingsForm(work, active ? _tx : null, RadioProfiles.IsRadioCategory, "Radio: " + r.Name))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return false;
                RadioProfiles.Capture(f.Result, r);
            }
            if (isNew && r.Name.StartsWith("New radio", StringComparison.Ordinal)) r.Name = NewRadioName(RadioProfiles.Describe(r));
            if (active) RadioProfiles.Apply(r, _s);
            try { _s.Save(); } catch (Exception ex) { AppendLog("Could not save settings: " + ex.Message); }
            if (active) AfterRadioChange(current); else RefreshRadios();
            AppendLog("Radio \"" + r.Name + "\" saved (" + RadioProfiles.Describe(r) + ")." + (active ? "" : " Press USE to switch to it."));
            return true;
        }

        private void RenameRadio()
        {
            var r = _lstRadio.SelectedItem as RadioProfile;
            string name = (_txtRadioName.Text ?? "").Trim();
            if (r == null || name.Length == 0) { AppendLog("Select a radio and type its new name."); return; }
            r.Name = name;
            SaveSettings();
            RefreshRadios(); RefreshMemories(); Recalc();
        }

        private void DeleteRadio()
        {
            var r = _lstRadio.SelectedItem as RadioProfile;
            if (r == null) return;
            if (r.Id == _s.ActiveRadioId) { AppendLog("That radio is in use: USE another one first."); return; }
            if (MessageBox.Show(this, "Delete radio \"" + r.Name + "\"? Memories saved with it will use whichever radio is selected.", ProductTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _s.Radios.Remove(r);
            foreach (var m in _s.Memories) if (m != null && m.RadioId == r.Id) m.RadioId = "";
            SaveSettings();
            RefreshRadios(); RefreshMemories();
        }

        private Control BuildMemoriesPage()
        {
            var page = new Panel { BackColor = Theme.Surface };

            _lstMem = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.Surface2,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.None,
                Font = Theme.Ui(9.5f),
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = S(40),
                IntegralHeight = false
            };
            _lstMem.DrawItem += DrawMemory;
            _lstMem.DoubleClick += (s, e) => RecallMemory();

            var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), ColumnCount = 5, BackColor = Theme.Surface, Padding = new Padding(S(0), S(8), S(0), S(0)) };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(96)));
            _txtMemName = Theme.TextBox();
            _txtMemName.Margin = new Padding(S(0), S(4), S(8), S(4));
            var recall = Theme.Button("RECALL", true); recall.Dock = DockStyle.Fill; recall.Margin = new Padding(S(0), S(2), S(6), S(2));
            var store = Theme.Button("STORE NEW"); store.Dock = DockStyle.Fill; store.Margin = new Padding(S(0), S(2), S(6), S(2));
            var over = Theme.Button("OVERWRITE"); over.Dock = DockStyle.Fill; over.Margin = new Padding(S(0), S(2), S(6), S(2));
            var del = Theme.Button("DELETE"); del.Dock = DockStyle.Fill; del.Margin = new Padding(S(0), S(2), S(0), S(2));
            recall.Click += (s, e) => RecallMemory();
            store.Click += (s, e) => StoreMemory(false);
            over.Click += (s, e) => StoreMemory(true);
            del.Click += (s, e) => DeleteMemory();
            bar.Controls.Add(_txtMemName, 0, 0);
            bar.Controls.Add(recall, 1, 0);
            bar.Controls.Add(store, 2, 0);
            bar.Controls.Add(over, 3, 0);
            bar.Controls.Add(del, 4, 0);
            _lstMem.SelectedIndexChanged += (s, e) =>
            {
                var m = _lstMem.SelectedItem as TxMemory;
                if (m != null) _txtMemName.Text = m.Name;
            };

            var hint = new Label { Text = "Name a set-up and press STORE NEW. Double-click or RECALL to load it (frequency, mode, SR, FEC, codec, power).", Dock = DockStyle.Top, Height = S(22), ForeColor = Theme.Muted, Font = Theme.Ui(8.5f) };
            page.Controls.Add(_lstMem);
            page.Controls.Add(bar);
            page.Controls.Add(hint);
            page.Controls.Add(GroupTitle("MEMORIES"));
            _lockWhileRunning.Add(recall);
            return page;
        }

        // ================================================================== EIT tab (programme guide)

        private TextBox _txtEitTitle, _txtEitText, _txtEitVars;
        private CheckBox _chkEit;
        private ComboBox _cmbEitSaved;
        private Label _lblEitPreview, _lblEitSent;
        private System.Windows.Forms.Timer _eitTimer;
        private int _eitTab;

        /// <summary>EIT: the programme guide text sent in the stream, with %NAME% variables and saved texts (idea from DG7NDV).</summary>
        private Control BuildEitPage()
        {
            var page = new Panel { BackColor = Theme.Surface };
            var t = Theme.FieldGrid(110);
            t.Dock = DockStyle.Top;

            _chkEit = Theme.Check("Send the guide in the stream (title, text and the time)");
            _chkEit.Checked = _s.EitEnabled;
            _chkEit.CheckedChanged += (o, e) => { _s.EitEnabled = _chkEit.Checked; SaveSettings(); _c.SetGuide(_s.EitTitle, _s.EitText); UpdateEitPreview(); ShowGuideState(); };
            Theme.AddRow(t, "", _chkEit);

            _txtEitTitle = Theme.TextBox();
            _txtEitTitle.Text = _s.EitTitle ?? "";
            _txtEitTitle.TextChanged += (o, e) => UpdateEitPreview();
            Theme.AddRow(t, "Title", _txtEitTitle);

            _txtEitText = Theme.TextBox();
            _txtEitText.Multiline = true; _txtEitText.ScrollBars = ScrollBars.Vertical; _txtEitText.AcceptsReturn = true;
            _txtEitText.MaxLength = EitInserter.MaxText;
            _txtEitText.Text = _s.EitText ?? "";
            _txtEitText.TextChanged += (o, e) => UpdateEitPreview();
            Theme.AddRow(t, "Text", _txtEitText, 86);

            var send = Theme.Button("SEND / UPDATE", true); send.Width = S(130); send.Dock = DockStyle.Left;
            var clear = Theme.Button("CLEAR"); clear.Width = S(80); clear.Dock = DockStyle.Left;
            send.Click += (o, e) => SendEit();
            clear.Click += (o, e) => { _txtEitTitle.Text = ""; _txtEitText.Text = ""; SendEit(); };
            var btns = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(0, S(2), 0, S(2)) };
            btns.Controls.Add(clear); btns.Controls.Add(new Panel { Width = S(6), Dock = DockStyle.Left, BackColor = Theme.Surface }); btns.Controls.Add(send);
            Theme.AddRow(t, "", btns, 38);

            _lblEitPreview = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text, Font = Theme.Ui(9f), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            Theme.AddRow(t, "Goes out as", _lblEitPreview, 26);
            _lblEitSent = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Ui(8.5f), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            Theme.AddRow(t, "", _lblEitSent, 22);

            _cmbEitSaved = Theme.Combo(false);
            var save = Theme.Button("SAVE TEXT"); save.Width = S(96); save.Dock = DockStyle.Right;
            var remove = Theme.Button("REMOVE"); remove.Width = S(84); remove.Dock = DockStyle.Right;
            save.Click += (o, e) =>
            {
                string txt = _txtEitText.Text.Trim();
                if (txt.Length == 0) return;
                if (_s.EitSaved == null) _s.EitSaved = new List<string>();
                if (!_s.EitSaved.Contains(txt)) { _s.EitSaved.Add(txt); SaveSettings(); }
                FillEitSaved(txt);
            };
            remove.Click += (o, e) =>
            {
                var sel = _cmbEitSaved.SelectedItem as string;
                if (sel == null || _s.EitSaved == null) return;
                _s.EitSaved.Remove(sel); SaveSettings(); FillEitSaved(null);
            };
            _cmbEitSaved.SelectedIndexChanged += (o, e) => { var sel = _cmbEitSaved.SelectedItem as string; if (sel != null) _txtEitText.Text = sel; };
            var savedRow = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            _cmbEitSaved.Dock = DockStyle.Fill;
            savedRow.Controls.Add(_cmbEitSaved);
            savedRow.Controls.Add(new Panel { Width = S(6), Dock = DockStyle.Right, BackColor = Theme.Surface });
            savedRow.Controls.Add(save);
            savedRow.Controls.Add(new Panel { Width = S(6), Dock = DockStyle.Right, BackColor = Theme.Surface });
            savedRow.Controls.Add(remove);
            Theme.AddRow(t, "Saved texts", savedRow);
            FillEitSaved(null);

            _txtEitVars = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                BackColor = Theme.Surface2, ForeColor = Theme.Muted, Font = new Font("Consolas", 8.75f), WordWrap = false
            };
            var hint = new Label
            {
                Dock = DockStyle.Top, Height = S(40), ForeColor = Theme.Muted, Font = Theme.Ui(8.5f), Padding = new Padding(0, S(6), 0, 0),
                Text = "Variables (in % signs, refreshed every 10 s on air) - click one to put it in the text. The guide isn't in the picture: receivers show it (DATV-OT in its PIDs tab, OpenTuner as TELE, set-top boxes in their guide). It needs a radio fed over UDP (Pluto, Tezuka, Portsdown)."
            };
            _txtEitVars.Cursor = Cursors.Hand;
            _txtEitVars.MouseUp += (o, e) => InsertEitVariable(e.Location);   // DG7NDV: click a variable to insert it
            page.Controls.Add(_txtEitVars);
            page.Controls.Add(hint);
            page.Controls.Add(t);
            page.Controls.Add(GroupTitle("PROGRAMME GUIDE (EIT)"));

            _eitTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _eitTimer.Tick += (o, e) => { if (page.Visible && page.Parent != null && page.Parent.Visible) UpdateEitPreview(); };
            _eitTimer.Start();
            UpdateEitPreview();
            return page;
        }

        /// <summary>Puts the variable on the clicked line of the list into the guide text, where the cursor was.</summary>
        private void InsertEitVariable(Point at)
        {
            if (_txtEitVars.SelectionLength > 0) return;   // selecting text to copy
            int line = _txtEitVars.GetLineFromCharIndex(_txtEitVars.GetCharIndexFromPosition(at));
            if (line < 0 || line >= _txtEitVars.Lines.Length) return;
            var m = System.Text.RegularExpressions.Regex.Match(_txtEitVars.Lines[line], @"^%[A-Z]+%");
            if (!m.Success) return;
            if (_txtEitText.TextLength + m.Value.Length > _txtEitText.MaxLength) return;
            _txtEitText.SelectedText = m.Value;
            _txtEitText.Focus();
        }

        private void FillEitSaved(string select)
        {
            _cmbEitSaved.Items.Clear();
            foreach (var x in _s.EitSaved ?? new List<string>()) _cmbEitSaved.Items.Add(x);
            if (select != null) _cmbEitSaved.SelectedItem = select;
        }

        private void SendEit()
        {
            _c.SetGuide(_txtEitTitle.Text, _txtEitText.Text);
            SaveSettings();
            _lblEitSent.Text = (_c.EitWanted ? "Sent " + DateTime.Now.ToString("HH:mm:ss", Inv) + (_running ? "" : " (goes out with START)") : "Guide off") ;
            AppendLog(_c.EitWanted ? "Guide: " + _c.GuideTextNow() : "Guide off.");
            UpdateEitPreview();
            ShowGuideState();
        }

        private void UpdateEitPreview()
        {
            if (_lblEitPreview == null) return;
            var ctx = _c.GuideContext();
            string title = string.IsNullOrWhiteSpace(_txtEitTitle.Text) ? (_s.Callsign ?? "").Trim().ToUpperInvariant() : EitVariables.Expand(_txtEitTitle.Text.Trim(), ctx);
            string text = EitVariables.Expand(_txtEitText.Text, ctx).Replace("\r", "").Replace("\n", " / ");
            _lblEitPreview.Text = !_chkEit.Checked ? "(guide off)" : (title + (text.Length > 0 ? "  -  " + text : ""));
            var sb = new System.Text.StringBuilder();
            foreach (var v in EitVariables.All(ctx)) sb.AppendLine(string.Format(Inv, "{0,-10} {1,-24} {2}", "%" + v.Item1 + "%", v.Item3, v.Item2));
            string vars = sb.ToString();
            if (_txtEitVars.Text != vars) _txtEitVars.Text = vars;
        }

        private void DrawMemory(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var m = (TxMemory)_lstMem.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            using (var b = new SolidBrush(sel ? Theme.Accent : (e.Index % 2 == 0 ? Theme.Surface2 : Color.FromArgb(15, 33, 52))))
                e.Graphics.FillRectangle(b, e.Bounds);
            using (var f = Theme.Semi(10f))
                TextRenderer.DrawText(e.Graphics, m.Name, f, new Point(e.Bounds.X + 8, e.Bounds.Y + 3), Theme.Text);
            var p = m.Params;
            string detail = p == null ? "" : string.Format(Inv, "{0:0.00} MHz   {1} {2}  {3} KS  FEC {4}   {5}  {6}  {7:0.##} fps   {8:0.##} dB",
                p.TxFrequencyMHz, p.DvbS2 ? "DVB-S2" : "DVB-S", p.Constellation.ToUpperInvariant(), p.SymbolRateKs, p.Fec, p.Codec, p.ImageSize, p.Fps, p.GainDb);
            string radio = RadioName(m.RadioId);
            if (radio.Length > 0) detail = radio + "   " + detail;
            using (var f = Theme.Ui(8.5f))
                TextRenderer.DrawText(e.Graphics, detail, f, new Point(e.Bounds.X + 8, e.Bounds.Y + 21), sel ? Theme.Text : Theme.Muted);
        }


        private static readonly string[] OutputChannels = { "relay1", "relay2", "relay3", "relay4", "relay5", "relay6", "relay7", "relay8", "ard2", "ard3", "ard4", "ard5", "tas1", "tas2", "tas3", "tas4" };

        private DatvTx.Core.Outputs.OutputRule Rule(string channel)
        {
            if (_s.OutputRules == null) _s.OutputRules = new List<DatvTx.Core.Outputs.OutputRule>();
            var r = _s.OutputRules.Find(x => x != null && x.Channel == channel);
            if (r == null) { r = new DatvTx.Core.Outputs.OutputRule { Channel = channel }; _s.OutputRules.Add(r); }
            return r;
        }

        /// <summary>OUTPUTS: relays (USB HID relay board) and Arduino pins switched at START, after a delay, and/or with PTT.</summary>
        private Control BuildOutputsPage()
        {
            var page = new Panel { BackColor = Theme.Surface, AutoScroll = true };

            var top = Theme.FieldGrid(130);
            top.Dock = DockStyle.Top;
            var delay = Theme.Number(0, 120, 0.5m, 1);
            delay.Value = (decimal)Math.Max(0, Math.Min(120, _s.OutputDelaySeconds));
            delay.ValueChanged += (o, e) => { _s.OutputDelaySeconds = (double)delay.Value; SaveSettings(); };
            Theme.AddRow(top, "Delay (s)", delay);

            var port = Theme.Combo(true);
            port.Items.Add("");
            try { foreach (var n in System.IO.Ports.SerialPort.GetPortNames()) port.Items.Add(n); } catch { }
            port.Text = _s.ArduinoPort ?? "";
            EventHandler portChanged = (o, e) =>
            {
                if ((_s.ArduinoPort ?? "") == port.Text.Trim()) return;
                _s.ArduinoPort = port.Text.Trim();
                SaveSettings();
                if (!_running) Outputs.Reset();
            };
            port.SelectedIndexChanged += portChanged;
            port.Leave += portChanged;
            Theme.AddRow(top, "Arduino port", port);

            var tas = Theme.TextBox();
            tas.Text = _s.TasmotaDevices ?? "";
            new ToolTip().SetToolTip(tas, "Up to 4 Tasmota relays / smart plugs, comma separated: IP, or IP:relay for multi-relay boards. They are Tasmota 1-4 below.");
            EventHandler tasChanged = (o, e) =>
            {
                if ((_s.TasmotaDevices ?? "") == tas.Text.Trim()) return;
                _s.TasmotaDevices = tas.Text.Trim(); SaveSettings();
                if (!_running) Outputs.Reset();
            };
            tas.Leave += tasChanged;
            Theme.AddRow(top, "Tasmota devices", tas);

            var pa = Theme.Combo(false);
            pa.Items.AddRange(new object[] { "none", "Tasmota 1", "Tasmota 2", "Tasmota 3", "Tasmota 4" });
            pa.SelectedIndex = Math.Max(0, Math.Min(4, _s.PaTasmota));
            pa.SelectedIndexChanged += (o, e) => { _s.PaTasmota = pa.SelectedIndex; SaveSettings(); };
            new ToolTip().SetToolTip(pa, "Which Tasmota the PA button in the TRANSMIT panel switches; a plug with energy monitoring also shows power and voltage there.");
            Theme.AddRow(top, "PA button", pa);

            var table = Theme.TextBox();
            table.Text = _s.PaPowerTable ?? "";
            new ToolTip().SetToolTip(table, "For the guide variable %TXPOWER% (idea from DG7NDV): 1 to 3 pairs \"PA plug watts=transmit watts\", e.g. 20=1.5; 45=8; 70=20. Blank: %TXPOWER% shows the plug's watts.");
            table.Leave += (o, e) => { if ((_s.PaPowerTable ?? "") != table.Text.Trim()) { _s.PaPowerTable = table.Text.Trim(); SaveSettings(); } };
            Theme.AddRow(top, "PA power table", table);

            var confirm = Theme.Check("PTT waits for Tasmota outputs ticked for PTT to say ON (no answer = no transmit)");
            confirm.Checked = _s.PttConfirmTasmota;
            confirm.CheckedChanged += (o, e) => { _s.PttConfirmTasmota = confirm.Checked; SaveSettings(); };
            new ToolTip().SetToolTip(confirm, "Idea from DG7NDV: a Tasmota relay or PA plug ticked under PTT is switched first, and the radio only goes on air once it reports ON (up to 3 s).");
            Theme.AddRow(top, "", confirm);

            var hw = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Ui(9f), TextAlign = ContentAlignment.MiddleLeft,
                                 Text = "Press CHECK to look for a USB relay board." };
            var check = Theme.Button("CHECK");
            check.Width = S(80);
            check.Click += (o, e) => { hw.Text = DatvTx.Core.Outputs.OutputController.DescribeHardware(); };
            var hwRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.Surface, Margin = new Padding(0) };
            hwRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            hwRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(86)));
            hwRow.Controls.Add(hw, 0, 0);
            check.Dock = DockStyle.Fill;
            hwRow.Controls.Add(check, 1, 0);
            Theme.AddRow(top, "Hardware", hwRow);

            var grid = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 4, AutoSize = true, BackColor = Theme.Surface, Padding = new Padding(0, S(8), 0, 0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(130)));
            for (int c = 0; c < 3; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(96)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(24)));
            for (int i = 0; i < OutputChannels.Length; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(28)));
            grid.RowCount = OutputChannels.Length + 1;
            Func<string, Label> head = t => new Label { Text = t, AutoSize = false, Height = S(22), Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Semi(9f), TextAlign = ContentAlignment.MiddleLeft };
            grid.Controls.Add(head("OUTPUT"), 0, 0);
            grid.Controls.Add(head("START"), 1, 0);
            grid.Controls.Add(head("DELAYED"), 2, 0);
            grid.Controls.Add(head("PTT"), 3, 0);
            int row = 1;
            foreach (var ch0 in OutputChannels)
            {
                string ch = ch0;
                var rule = Rule(ch);
                grid.Controls.Add(new Label { Text = DatvTx.Core.Outputs.OutputController.Name(ch).Replace("relay", "Relay"), AutoSize = false, Height = S(26), Dock = DockStyle.Fill,
                                              ForeColor = Theme.Text, Font = Theme.Ui(9.5f), TextAlign = ContentAlignment.MiddleLeft }, 0, row);
                for (int c = 0; c < 3; c++)
                {
                    int which = c;
                    var cb = Theme.Check("");
                    cb.Checked = which == 0 ? rule.Start : which == 1 ? rule.Delayed : rule.Ptt;
                    cb.CheckedChanged += (o, e) =>
                    {
                        var rr = Rule(ch);   // _s is replaced when Settings is saved
                        if (which == 0) rr.Start = cb.Checked; else if (which == 1) rr.Delayed = cb.Checked; else rr.Ptt = cb.Checked;
                        SaveSettings();
                        if (!_running) Outputs.Reset();
                    };
                    grid.Controls.Add(cb, c + 1, row);
                }
                row++;
            }

            var note = new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = S(120), ForeColor = Theme.Muted, Font = Theme.Ui(8.5f), Padding = new Padding(0, S(8), 0, 0),
                Text = "Each output is on while any ticked condition holds: START (from START to STOP), DELAYED (from START + the delay, "
                     + "e.g. a PA after the relays have changed over) and PTT. At STOP the PTT and DELAYED outputs go off first, the START outputs "
                     + "a second later; all go off when DATV-TX closes.\n"
                     + "Relays: USB HID relay boards (USBRelay1/2/4/8, no driver needed). Arduino: load Arduino\\DATV-TX-Outputs\\DATV-TX-Outputs.ino "
                     + "from the program folder; D2-D5 go off by themselves if DATV-TX stops talking to it. A Pluto with F5OEO firmware switches "
                     + "its GPO0 pin with PTT on its own.\n"
                     + "Tasmota: Wi-Fi relays and smart plugs with Tasmota firmware, switched over the network (a password goes in Settings → Remote control)."
            };

            page.Controls.Add(note);
            page.Controls.Add(grid);
            page.Controls.Add(top);
            page.Controls.Add(GroupTitle("AMPLIFIER / RELAY OUTPUTS"));
            return page;
        }

        private Control BuildMonitorPage()
        {
            var page = new Panel { BackColor = Theme.Surface };
            _monitorHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
            _monitorHint = new Label
            {
                Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Ui(9.5f), TextAlign = ContentAlignment.MiddleCenter,
                Text = "The stream going on air shows here.\nPress START, then open this tab or press MONITOR STREAM."
            };
            _monitorHost.Controls.Add(_monitorHint);
            // ffplay draws at the size it was started with, so after a resize restart it at the new size
            _monitorResize = new System.Windows.Forms.Timer { Interval = 700 };
            _monitorResize.Tick += (o, e) =>
            {
                _monitorResize.Stop();
                if (_player != null && !_playerSize.IsEmpty && _monitorHost.Visible && _monitorHost.ClientSize != _playerSize
                    && _monitorHost.ClientSize.Width > 40 && _monitorHost.ClientSize.Height > 40)
                    OpenMonitor(true);
            };
            _monitorHost.Resize += (o, e) =>
            {
                PlayerEmbed.Fit(_playerWnd, _monitorHost);
                if (!_playerSize.IsEmpty) { _monitorResize.Stop(); _monitorResize.Start(); }
            };
            page.Controls.Add(_monitorHost);

            var bar = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Padding = new Padding(S(0), S(0), S(0), S(6)) };
            var pop = Theme.Button("POP OUT");
            pop.Dock = DockStyle.Right; pop.Width = S(104);
            pop.Click += (o, e) => OpenMonitor(false);
            bar.Controls.Add(pop);
            bar.Controls.Add(new Panel { Dock = DockStyle.Right, Width = S(12), BackColor = Theme.Surface });

            // monitor volume and mute (the player's own sound only, through the Windows mixer)
            _trkMonVol = new TrackBar
            {
                Orientation = Orientation.Horizontal, Minimum = 0, Maximum = 100, TickStyle = TickStyle.None,
                SmallChange = 5, LargeChange = 10, Value = _s.MonitorVolume, AutoSize = false,
                Dock = DockStyle.Right, Width = S(130), BackColor = Theme.Surface
            };
            _lblMonVol = new Label { Dock = DockStyle.Right, Width = S(46), ForeColor = Theme.Muted, Font = Theme.Semi(8.5f), TextAlign = ContentAlignment.MiddleRight };
            _btnMute = Theme.Button("MUTE");
            _btnMute.Dock = DockStyle.Right; _btnMute.Width = S(84);
            _trkMonVol.ValueChanged += (o, e) =>
            {
                _s.MonitorVolume = _trkMonVol.Value;
                if (_s.MonitorMute && _trkMonVol.Value > 0) _s.MonitorMute = false;   // moving the slider unmutes
                UpdateMonitorVolumeUi();
                ApplyMonitorVolume();
            };
            _trkMonVol.MouseUp += (o, e) => { SaveSettings(); };
            _trkMonVol.KeyUp += (o, e) => { SaveSettings(); };
            _btnMute.Click += (o, e) =>
            {
                _s.MonitorMute = !_s.MonitorMute;
                UpdateMonitorVolumeUi();
                ApplyMonitorVolume();
                SaveSettings();
            };
            bar.Controls.Add(_trkMonVol);
            bar.Controls.Add(_lblMonVol);
            bar.Controls.Add(new Panel { Dock = DockStyle.Right, Width = S(8), BackColor = Theme.Surface });
            bar.Controls.Add(_btnMute);
            UpdateMonitorVolumeUi();
            var title = GroupTitle("OUTGOING STREAM");
            title.Dock = DockStyle.Fill;
            bar.Controls.Add(title);
            page.Controls.Add(bar);
            // lip sync under the picture (2E0ILY): move it while watching, without the DVB tab
            var lip = new Panel { Dock = DockStyle.Bottom, Height = S(36), BackColor = Theme.Surface, Padding = new Padding(0, S(4), 0, 0) };
            lip.Controls.Add(BuildLipSync(true));
            page.Controls.Add(lip);
            return page;
        }

        private Control BuildStatusPage()
        {
            var page = new Panel { BackColor = Theme.Surface };
            _lblStatus = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = new Font("Consolas", 9f), TextAlign = ContentAlignment.TopLeft, Text = "No radio status yet." };
            page.Controls.Add(_lblStatus);
            var logBtn = Theme.Button("OPEN LOG FOLDER");
            logBtn.Dock = DockStyle.Bottom; logBtn.Height = S(28);
            logBtn.Click += (o, e) =>
            {
                try { Directory.CreateDirectory(LogFolder); Process.Start("explorer.exe", "\"" + LogFolder + "\""); } catch { }
            };
            page.Controls.Add(logBtn);
            page.Controls.Add(GroupTitle("RADIO / MODULATOR STATUS"));
            return page;
        }

        // ------------------------------------------------------------------ transmit column

        private Control BuildTransmitColumn()
        {
            var card = Theme.Card();
            card.Dock = DockStyle.Fill;
            card.Padding = new Padding(S(10), S(8), S(6), S(10));

            var cols = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Surface };
            cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            cols.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(62)));

            var stack = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Surface, Margin = new Padding(S(0)) };
            int r = 0;
            Action<Control, int> add = (c, h) =>
            {
                stack.RowStyles.Add(h > 0 ? new RowStyle(SizeType.Absolute, h) : new RowStyle(SizeType.Percent, 100));
                stack.Controls.Add(c, 0, r++);
            };

            add(new Label { Text = "FREQUENCY MHz", Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Semi(8.5f), TextAlign = ContentAlignment.BottomLeft }, 20);

            _cmbFreq = Theme.Combo(true);
            _cmbFreq.Font = Theme.Semi(15f);
            _cmbFreq.ItemHeight = S(26);
            for (int i = 0; i < 28; i++)
            {
                double up = 2403.25 + i * 0.25;
                _cmbFreq.Items.Add(up.ToString("0.00", Inv));
            }
            _cmbFreq.SelectionChangeCommitted += (s, e) => BeginInvoke((Action)(async () => await FrequencyCommitted()));
            _cmbFreq.KeyDown += async (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await FrequencyCommitted(); } };
            _cmbFreq.Leave += async (s, e) => await FrequencyCommitted();
            add(_cmbFreq, S(40));

            _lblDownlink = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Ui(9f), TextAlign = ContentAlignment.TopLeft };
            // Fine tune (kHz) beside the downlink: sent live, saved
            _numFine = Theme.Number(-(decimal)TxController.MaxFineTuneKHz, (decimal)TxController.MaxFineTuneKHz, 0.1m, 1);
            // not docked: a docked NumericUpDown is stretched taller than its text box and the number gets cut off
            _numFine.Dock = DockStyle.None; _numFine.Font = Theme.Ui(10f); _numFine.Margin = new Padding(0); _numFine.TextAlign = HorizontalAlignment.Right;
            _fineLoading = true; _numFine.Value = (decimal)Math.Max(-TxController.MaxFineTuneKHz, Math.Min(TxController.MaxFineTuneKHz, _s.FineTuneKHz)); _fineLoading = false;
            new ToolTip().SetToolTip(_numFine, "Fine tune in kHz, added to the TX frequency (live while transmitting). 0 = off.");
            _fineTimer = new System.Windows.Forms.Timer { Interval = 350 };
            _fineTimer.Tick += async (s, e) => { _fineTimer.Stop(); await _c.FineTuneCommitted((double)_numFine.Value); double ff = FirstNumber(_cmbFreq.Text, 0); if (ff >= 70) UpdateDownlink(ff); };
            _numFine.ValueChanged += (s, e) => { if (_fineLoading) return; _fineTimer.Stop(); _fineTimer.Start(); };
            add(_lblDownlink, S(22));
            var fineLbl = new Label { Text = "Fine tune (kHz)", Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Ui(8.5f), TextAlign = ContentAlignment.MiddleLeft };
            var fineRow = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0) };
            var fineBox = new Panel { Dock = DockStyle.Right, Width = S(90), BackColor = Theme.Surface, Margin = new Padding(0) };
            fineBox.Controls.Add(_numFine);
            EventHandler placeFine = (o, e) => { _numFine.Width = fineBox.ClientSize.Width; _numFine.Location = new Point(0, Math.Max(0, (fineBox.ClientSize.Height - _numFine.Height) / 2)); };
            fineBox.Resize += placeFine;
            _numFine.FontChanged += placeFine;
            fineRow.Controls.Add(fineLbl);
            fineRow.Controls.Add(fineBox);
            add(fineRow, S(32));

            _lblDbb = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Semi(10f), TextAlign = ContentAlignment.MiddleLeft, BackColor = Theme.Surface2, Padding = new Padding(S(6), S(0), S(0), S(0)), Margin = new Padding(S(0), S(2), S(0), S(2)) };
            _btnLevel = Theme.Button("LEVEL");
            _btnLevel.Width = S(66); _btnLevel.Dock = DockStyle.Right; _btnLevel.Margin = new Padding(0);
            new ToolTip().SetToolTip(_btnLevel, "Bring the signal to the level target against the beacon (Settings → Station → Level target) and hold it there while on air.");
            _btnLevel.Click += (s, e) => { _c.SetLevel(!_c.LevelOn); UpdateLevelButton(); };
            var dbbRow = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0, S(2), 0, S(2)) };
            _lblDbb.Margin = new Padding(0);
            dbbRow.Controls.Add(_lblDbb);
            dbbRow.Controls.Add(new Panel { Width = S(4), Dock = DockStyle.Right, BackColor = Theme.Surface });
            dbbRow.Controls.Add(_btnLevel);
            add(dbbRow, S(30));

            add(new Label { Text = "TRANSMISSION", Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Semi(8.5f), TextAlign = ContentAlignment.BottomLeft }, 22);
            _light = new TrafficLight { Dock = DockStyle.Fill };
            _light.ShowWarningText = false;   // the warning goes on its own line under the meter
            add(_light, S(50));
            // audio level between the traffic light and the encoder figures
            _txMeter = new AudioMeter { Compact = true, Dock = DockStyle.Fill, Font = Theme.Ui(8.5f), Margin = new Padding(S(0), S(5), S(0), S(5)) };
            add(_txMeter, S(32));
            _lblWarn = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Amber, Font = Theme.Ui(8.5f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            add(_lblWarn, S(18));

            _lblStats = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Ui(8.5f), TextAlign = ContentAlignment.MiddleLeft };
            add(_lblStats, S(24));
            _lblHealth = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Ui(8.5f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            add(_lblHealth, S(20));
            _btnPa = Theme.Button("PA");
            _btnPa.Width = S(90); _btnPa.Dock = DockStyle.Left;
            new ToolTip().SetToolTip(_btnPa, "Switch the PA's Tasmota plug / relay on or off by hand (OUTPUTS tab).");
            _btnPa.Click += async (s, e) => await _c.PaToggleAsync();
            _lblPa = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text, Font = Theme.Semi(9.5f), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(8), 0, 0, 0) };
            _paRow = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0, S(2), 0, S(2)), Visible = false };
            _paRow.Controls.Add(_lblPa);
            _paRow.Controls.Add(_btnPa);
            add(_paRow, S(34));

            _btnStart = Theme.Button("START", true);
            _btnStart.Dock = DockStyle.Fill; _btnStart.Font = Theme.Semi(13f); _btnStart.Margin = new Padding(S(0), S(4), S(0), S(4));
            _btnStart.Click += async (s, e) => await StartStopAsync();
            add(_btnStart, S(54));

            _btnPtt = Theme.Button("PTT");
            _btnPtt.Dock = DockStyle.Fill; _btnPtt.Font = Theme.Semi(13f); _btnPtt.Margin = new Padding(S(0), S(4), S(0), S(4));
            _btnPtt.Click += async (s, e) => await TogglePttAsync();
            add(_btnPtt, S(54));

            _btnMonitor = Theme.Button("MONITOR STREAM");
            _btnMonitor.Dock = DockStyle.Fill; _btnMonitor.Margin = new Padding(S(0), S(4), S(0), S(4));
            // MONITOR STREAM: green while the monitor plays; press again to stop it
            _btnMonitor.Click += (s, e) =>
            {
                if (MonitorPlaying) ClosePlayer();
                else if (_compact) OpenMonitor(false);   // Compact view has no MONITOR tab: use a window
                else { OpenMonitor(true); SelectTab(_monitorTab); }
                UpdateMonitorButton();
            };
            add(_btnMonitor, S(38));

            _lblSummary = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Ui(8.5f), TextAlign = ContentAlignment.TopLeft, Padding = new Padding(S(0), S(6), S(0), S(0)) };
            add(_lblSummary, S(0));
            stack.RowCount = r;

            // power slider (DATV-Easy style)
            var power = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Surface, Margin = new Padding(S(4), S(0), S(0), S(0)) };
            power.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            power.RowStyles.Add(new RowStyle(SizeType.Absolute, S(22)));
            power.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            power.RowStyles.Add(new RowStyle(SizeType.Absolute, S(40)));
            power.Controls.Add(new Label { Text = "POWER", Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Semi(7.5f), TextAlign = ContentAlignment.BottomCenter }, 0, 0);
            _trkPower = new TrackBar
            {
                Orientation = Orientation.Vertical,
                Dock = DockStyle.Fill,
                Minimum = -200,
                Maximum = 0,
                TickFrequency = 20,
                SmallChange = 1,
                LargeChange = 4,
                TickStyle = TickStyle.Both,
                BackColor = Theme.Surface,
                AutoSize = false   // fill the column so the slider is centred over the dB box
            };
            // One 0.25 dB step per wheel notch (Shift: 1 dB). Windows' own handling moves 3 steps a notch, too coarse
            // for a high-gain dish.
            _trkPower.MouseWheel += (s, e) =>
            {
                var hme = e as HandledMouseEventArgs;
                if (hme != null) hme.Handled = true;
                int notches = Math.Sign(e.Delta) * Math.Max(1, Math.Abs(e.Delta) / 120);
                int step = (ModifierKeys & Keys.Shift) != 0 ? 4 : 1;
                _trkPower.Value = Math.Max(_trkPower.Minimum, Math.Min(_trkPower.Maximum, _trkPower.Value + notches * step));
            };
            _trkPower.ValueChanged += (s, e) =>
            {
                _lblPower.Text = SliderGainDb().ToString("0.00", Inv) + "\ndB";
                if (CanLive()) { _gainTimer.Stop(); _gainTimer.Start(); }
                else if (_running && !_loading) WhyNotLive("Power");
            };
            power.Controls.Add(_trkPower, 0, 1);
            _lblPower = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text, Font = Theme.Semi(8f), TextAlign = ContentAlignment.MiddleCenter, BackColor = Theme.Surface2 };
            power.Controls.Add(_lblPower, 0, 2);

            // On a short screen the column scrolls rather than cutting off START / PTT
            int stackMin = S(40);
            foreach (RowStyle rs in stack.RowStyles) if (rs.SizeType == SizeType.Absolute) stackMin += (int)rs.Height;
            var stackScroll = new StayPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface, Margin = new Padding(0), AutoScrollMinSize = new Size(0, stackMin) };
            stack.Dock = DockStyle.Fill;
            stackScroll.Controls.Add(stack);
            cols.Controls.Add(stackScroll, 0, 0);
            cols.Controls.Add(power, 1, 0);
            card.Controls.Add(cols);
            var titleRow = new Panel { Dock = DockStyle.Top, Height = S(32), BackColor = Theme.Surface };
            var title = Theme.CardTitle("TRANSMIT");
            title.Dock = DockStyle.Fill;
            _btnCompact = Theme.Button("COMPACT");
            _btnCompact.Dock = DockStyle.Right;
            _btnCompact.Width = S(84);
            _btnCompact.Font = Theme.Semi(8f);
            _btnCompact.Margin = new Padding(S(0));
            _btnCompact.Click += (s, e) => SetCompact(!_compact);
            _btnTop = Theme.Button("ON TOP");
            _btnTop.Dock = DockStyle.Right;
            _btnTop.Width = S(66);
            _btnTop.Font = Theme.Semi(8f);
            _btnTop.Click += (s, e) =>
            {
                _s.AlwaysOnTop = !_s.AlwaysOnTop;
                ApplyTopMost();
                SaveSettings();
            };
            var gap = new Panel { Dock = DockStyle.Right, Width = S(6), BackColor = Theme.Surface };
            titleRow.Controls.Add(title);
            titleRow.Controls.Add(_btnTop);
            titleRow.Controls.Add(gap);
            titleRow.Controls.Add(_btnCompact);
            card.Controls.Add(titleRow);
            return card;
        }

        private double SliderGainDb() { return _trkPower.Value / 4.0; }

        /// <summary>Slider range for the selected hardware: its lowest power (ESP32-C3: -10.5 to -6 dB) up to the power limit.</summary>
        private void ApplyPowerRange()
        {
            int min = (int)Math.Round(Math.Max(_tx != null ? _tx.MinGainDb : -50, Math.Min(_s.PowerSliderMinDb, (_tx != null ? _tx.MaxGainDb : 0) - 1)) * 4);
            int max = Math.Max(min + 4, (int)Math.Round(Math.Min(_tx != null ? _tx.MaxGainDb : 0, _s.PowerLimitDb) * 4));
            int v = Math.Max(min, Math.Min(max, _trkPower.Value));
            _trkPower.Minimum = Math.Min(_trkPower.Minimum, min); // widen first so Value is never out of range
            _trkPower.Maximum = Math.Max(_trkPower.Maximum, max);
            _trkPower.Value = v;
            _trkPower.Minimum = min;
            _trkPower.Maximum = max;
            _trkPower.TickFrequency = max - min > 80 ? 20 : 4;
            _lblPower.Text = SliderGainDb().ToString("0.00", Inv) + "\ndB";
        }

        private void SetGainSlider(double db)
        {
            int v = (int)Math.Round(db * 4);
            _trkPower.Value = Math.Max(_trkPower.Minimum, Math.Min(_trkPower.Maximum, v));
            _lblPower.Text = SliderGainDb().ToString("0.00", Inv) + "\ndB";
        }


        private async Task ChannelPicked(double downlinkMHz, int srKs)
        {
            double up = downlinkMHz - QoSpectrum.UplinkOffsetMHz;
            if (srKs > 0)
            {
                if (_running && _active != null && _active.SymbolRateKs != srKs)
                    AppendLog("That channel is for " + srKs + " KS. Stop and START again to change the symbol rate.");
                else if (!_running)
                    SelectOrText(_cmbSr, srKs.ToString(Inv));
            }
            _cmbFreq.Text = up.ToString("0.00", Inv);
            AppendLog(string.Format(Inv, "QO-100 channel {0:0.00} MHz ↓ → TX {1:0.00} MHz{2}", downlinkMHz, up, srKs > 0 ? ", " + srKs + " KS" : ""));
            await FrequencyCommitted();
        }

        private static void AddSpan(TableLayoutPanel t, Control c, int row, int height, bool fill = false)
        {
            t.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
            t.Controls.Add(c, 0, row);
            t.SetColumnSpan(c, 2);
        }

        private static Panel Inline(Control main, Control side)
        {
            var p = new Panel { Dock = DockStyle.Fill, Margin = new Padding(S(0), S(3), S(0), S(3)), BackColor = Theme.Surface };
            main.Dock = DockStyle.Fill;
            main.Margin = new Padding(S(0));
            var gap = new Panel { Dock = DockStyle.Right, Width = S(4), BackColor = Theme.Surface };
            p.Controls.Add(main);
            p.Controls.Add(gap);
            p.Controls.Add(side);
            return p;
        }

        // ---- lip sync (2E0ILY): moves the sound against the picture, on air, in 1 ms steps
        // the same control is on the DVB tab and the MONITOR tab (2E0ILY), so it can be moved while watching the picture
        private readonly List<TrackBar> _trkLips = new List<TrackBar>();
        private readonly List<Label> _lblLips = new List<Label>();
        private bool _lipFromCode;

        private Control BuildLipSync(bool compact = false)
        {
            var row = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0, S(2), 0, S(2)) };
            var lbl = new Label { Dock = DockStyle.Right, Width = S(compact ? 140 : 150), ForeColor = Theme.Text, Font = Theme.Semi(9f), TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand };
            new ToolTip().SetToolTip(lbl, "Double-click: back to 0");
            lbl.DoubleClick += (o, e) => LipSyncTo(0, true);
            Func<string, int, Button> nudge = (t, d) =>
            {
                var bt = Theme.Button(t);
                bt.Dock = d > 0 ? DockStyle.Right : DockStyle.Left; bt.Width = S(30);
                bt.Click += (o, e) => LipSyncTo(_s.LipSyncMs + d, true);
                new ToolTip().SetToolTip(bt, "Sound " + Math.Abs(d) + " ms " + (d > 0 ? "later" : "earlier"));
                return bt;
            };
            var trk = new TrackBar
            {
                Orientation = Orientation.Horizontal, Minimum = -AudioShifter.MaxMs, Maximum = AudioShifter.MaxMs, TickStyle = TickStyle.None,
                SmallChange = 1, LargeChange = 10, Value = _s.LipSyncMs, AutoSize = false, Dock = DockStyle.Fill, BackColor = Theme.Surface
            };
            new ToolTip().SetToolTip(trk, "Lip sync: right = sound later, left = sound earlier. Arrow keys move 1 ms. Changes on air at once.");
            trk.ValueChanged += (o, e) => { if (!_lipFromCode) LipSyncTo(trk.Value, false); };
            trk.MouseUp += (o, e) => SaveSettings();
            trk.KeyUp += (o, e) => SaveSettings();
            row.Controls.Add(trk);
            row.Controls.Add(nudge("+", 1));
            row.Controls.Add(lbl);
            row.Controls.Add(nudge("−", -1));
            if (compact)
            {
                var name = new Label { Dock = DockStyle.Left, Width = S(70), Text = "LIP SYNC", ForeColor = Theme.Muted, Font = Theme.Semi(8.5f), TextAlign = ContentAlignment.MiddleLeft };
                row.Controls.Add(name);
            }
            _trkLips.Add(trk); _lblLips.Add(lbl);
            ShowLipSync();
            return row;
        }

        private void LipSyncTo(int ms, bool save)
        {
            if (_c != null) _c.SetLipSync(ms); else _s.LipSyncMs = Math.Max(-AudioShifter.MaxMs, Math.Min(AudioShifter.MaxMs, ms));
            ShowLipSync();
            if (save) SaveSettings();
        }

        private void ShowLipSync()
        {
            _lipFromCode = true;
            try { foreach (var t in _trkLips) if (t.Value != _s.LipSyncMs) t.Value = _s.LipSyncMs; }
            finally { _lipFromCode = false; }
            foreach (var l in _lblLips) l.Text = "  " + AudioShifter.Text(_s.LipSyncMs);
        }

        private int _channelsBeforeNoSound = 2;
        private string[] _beforeNarrow;   // picture / sound settings to put back above 35 KS

        /// <summary>DG7NDV: 35 KS and below carry only some 10-45 kbit/s, so the picture and sound are set for that
        /// (320x180, 10 or 5 fps, mono 8 kbit/s); the former settings come back above 35 KS.</summary>
        private void NarrowProfile()
        {
            if (_loading) return;
            int sr = (int)FirstNumber(_cmbSr.Text, 0);
            if (DvbCalc.IsNarrow(sr))
            {
                if (_beforeNarrow == null)
                    _beforeNarrow = new[] { _cmbSize.Text, _cmbFps.Text, _cmbAbr.Text, _cmbChannels.SelectedIndex.ToString(Inv) };
                string fps = sr <= 25 ? "5" : "10";
                if (_cmbSize.Text == "320x180" && _cmbFps.Text == fps) return;
                SelectOrText(_cmbSize, "320x180"); SelectOrText(_cmbFps, fps); SelectOrText(_cmbAbr, "8");
                if (_cmbChannels.SelectedIndex != 3) _cmbChannels.SelectedIndex = 0;
                AppendLog("Narrow signal " + sr + " KS: 320x180, " + fps + " fps" + (sr <= 25 ? ", no sound" : ", mono 8 kbit/s") + " (DG7NDV). The former settings come back above 35 KS.");
            }
            else if (sr > DvbCalc.NarrowKs && _beforeNarrow != null)
            {
                var b = _beforeNarrow; _beforeNarrow = null;
                SelectOrText(_cmbSize, b[0]); SelectOrText(_cmbFps, b[1]); SelectOrText(_cmbAbr, b[2]);
                _cmbChannels.SelectedIndex = int.Parse(b[3], Inv);
            }
        }

        private void HookRecalc(Control c)
        {
            var cb = c as ComboBox;
            if (cb != null) { cb.SelectedIndexChanged += (s, e) => Recalc(); cb.TextChanged += (s, e) => Recalc(); return; }
            var ch = c as CheckBox;
            if (ch != null) ch.CheckedChanged += (s, e) => Recalc();
        }

        // ================================================================== memories

        // ================================================================== MQTT remote control







        // ================================================================== RADIOS (saved radio profiles)






        private void RefreshMemories()
        {
            object sel = _lstMem.SelectedItem;
            _lstMem.Items.Clear();
            foreach (var m in _s.Memories) _lstMem.Items.Add(m);
            if (sel != null && _lstMem.Items.Contains(sel)) _lstMem.SelectedItem = sel;
        }

        private void RecallMemory()
        {
            if (_running) { AppendLog("Stop transmitting before recalling a memory."); return; }
            var m = _lstMem.SelectedItem as TxMemory;
            if (m == null || m.Params == null) { AppendLog("Select a memory first."); return; }
            RecallMemoryEntry(m);
        }

        private void StoreMemory(bool overwrite)
        {
            _c.StoreMemory(_txtMemName.Text, ReadParams(), _lstMem.SelectedItem as TxMemory, overwrite);
            RefreshMemories();
        }

        private void DeleteMemory()
        {
            var m = _lstMem.SelectedItem as TxMemory;
            if (m == null) return;
            if (MessageBox.Show(this, "Delete memory \"" + m.Name + "\"?", ProductTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _s.Memories.Remove(m);
            SaveSettings();
            RefreshMemories();
        }

        // ================================================================== parameters <-> UI

        private string Constellation()
        {
            return (_cmbConst.SelectedItem ?? "QPSK").ToString().ToLowerInvariant();
        }

        private bool DvbS2() { return _cmbStandard.SelectedIndex != 1; }

        private void RefillFec()
        {
            string keep = _cmbFec.SelectedItem as string;
            _cmbFec.Items.Clear();
            if (!DvbS2() && Constellation() != "qpsk") { _loading = true; _cmbConst.SelectedIndex = 0; _loading = false; }
            foreach (var f in DvbCalc.FecsFor(Constellation(), DvbS2())) _cmbFec.Items.Add(f);
            int idx = keep != null ? _cmbFec.Items.IndexOf(keep) : -1;
            _cmbFec.SelectedIndex = idx >= 0 ? idx : Math.Min(_cmbFec.Items.Count - 1, Math.Max(0, _cmbFec.Items.Count / 2));
            Recalc();
        }

        private void RefillCodecs(string keep)
        {
            _cmbCodec.Items.Clear();
            foreach (var c in Codecs.All) _cmbCodec.Items.Add(c);
            int sel = 0;
            for (int i = 0; i < _cmbCodec.Items.Count; i++)
                if (((Codecs.CodecChoice)_cmbCodec.Items[i]).Value == keep) sel = i;
            if (_cmbCodec.Items.Count > 0) _cmbCodec.SelectedIndex = sel;
        }

        private static double FirstNumber(string text, double fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            string tok = text.Trim().Split(' ', '\t')[0].Replace(',', '.');
            double d;
            return double.TryParse(tok, NumberStyles.Float, Inv, out d) ? d : fallback;
        }

        private static void SelectOrText(ComboBox cb, string value)
        {
            for (int i = 0; i < cb.Items.Count; i++)
            {
                string it = cb.GetItemText(cb.Items[i]);
                if (it == value || it.StartsWith(value + " ", StringComparison.Ordinal)) { cb.SelectedIndex = i; return; }
            }
            if (cb.DropDownStyle == ComboBoxStyle.DropDown) cb.Text = value;
            else if (cb.Items.Count > 0 && cb.SelectedIndex < 0) cb.SelectedIndex = 0;
        }

        private TxParams ReadParams()
        {
            var p = new TxParams
            {
                Input = (InputType)Math.Max(0, _cmbInput.SelectedIndex),
                PassThrough = _chkPass != null && _chkPass.Checked,
                VideoDevice = _cmbVideo.Text.Trim(),
                AudioDevice = _cmbAudio.Text.Trim(),
                InputFile = _txtFile.Text.Trim(),
                PictureAudioFile = _txtPicAudio.Text.Trim(),
                Codec = _cmbCodec.SelectedItem is Codecs.CodecChoice ? ((Codecs.CodecChoice)_cmbCodec.SelectedItem).Value : "libx265",
                Preset = Codecs.PresetFromLabel(_cmbPreset.SelectedItem as string),
                ImageSize = _cmbSize.Text.Trim(),
                Fps = FirstNumber(_cmbFps.Text, 25),
                AudioChannels = _cmbChannels.SelectedIndex == 3 ? _channelsBeforeNoSound : new[] { 1, 2, 6 }[Math.Min(2, Math.Max(0, _cmbChannels.SelectedIndex))],
                AudioMode = _cmbChannels.SelectedIndex == 3 ? 1 : 0,
                AudioBitrateK = (int)FirstNumber(_cmbAbr.Text, 32),
                DvbS2 = DvbS2(),
                Constellation = Constellation(),
                SymbolRateKs = (int)FirstNumber(_cmbSr.Text, 333),
                Fec = (_cmbFec.SelectedItem as string) ?? "1/2",
                ShortFrames = _cmbFrame.SelectedIndex == 1,
                Pilots = _chkPilots.Checked,
                SmoothMotion = _chkSmooth.Checked,
                RollOff = SelectedRollOff(),
                TxFrequencyMHz = FirstNumber(_cmbFreq.Text, 2403.25),
                GainDb = SliderGainDb(),
                Expert = _expert.Clone()
            };
            return p;
        }

        private void ApplyParams(TxParams p)
        {
            _loading = true;
            try
            {
                _cmbInput.SelectedIndex = (int)p.Input;
                if (_chkPass != null) _chkPass.Checked = p.PassThrough;
                _cmbVideo.Text = p.VideoDevice ?? "";
                _cmbAudio.Text = p.AudioDevice ?? "";
                _txtFile.Text = p.InputFile ?? "";
                _txtPicAudio.Text = p.PictureAudioFile ?? "";
                RefillCodecs(p.Codec);
                SelectOrText(_cmbPreset, Codecs.PresetLabel(string.IsNullOrEmpty(p.Preset) ? "veryfast" : p.Preset));
                SelectOrText(_cmbSize, p.ImageSize);
                SelectOrText(_cmbFps, p.Fps.ToString("0.##", Inv));
                int chIdx = Array.IndexOf(new[] { 1, 2, 6 }, p.AudioChannels);
                _channelsBeforeNoSound = chIdx >= 0 ? p.AudioChannels : 2;
                _cmbChannels.SelectedIndex = p.AudioMode == 1 ? 3 : chIdx >= 0 ? chIdx : 1; // anything else (old 7.1) -> stereo
                SelectOrText(_cmbAbr, p.AudioBitrateK.ToString(Inv));
                _cmbStandard.SelectedIndex = p.DvbS2 ? 0 : 1;
                _cmbConst.SelectedIndex = Math.Max(0, Array.IndexOf(DvbCalc.Constellations, p.Constellation));
                SelectOrText(_cmbSr, p.SymbolRateKs.ToString(Inv));
                _cmbFec.Items.Clear();
                foreach (var f in DvbCalc.FecsFor(p.Constellation, p.DvbS2)) _cmbFec.Items.Add(f);
                int fi = _cmbFec.Items.IndexOf(p.Fec);
                _cmbFec.SelectedIndex = fi >= 0 ? fi : 0;
                _cmbFrame.SelectedIndex = p.ShortFrames ? 1 : 0;
                _chkPilots.Checked = p.Pilots;
                _chkSmooth.Checked = p.SmoothMotion;
                SelectRollOff(p.RollOff);
                SelectOrText(_cmbFreq, p.TxFrequencyMHz.ToString("0.00", Inv));
                ApplyPowerRange();
                SetGainSlider(p.GainDb);
                _numDGain.Value = 0;
                _numDGain.Enabled = p.Constellation == "qpsk";
                _expert = p.Expert != null ? p.Expert.Clone() : new ExpertParams();
                if (_expertGrid != null) _expertGrid.SelectedObject = _expert;
            }
            finally { _loading = false; }
            UpdateInputVisibility();
            Recalc();
        }

        private double SelectedRollOff() { return FirstNumber(_cmbRollOff.Text, 0.20); }

        private void SelectRollOff(double value)
        {
            int best = 0;
            double diff = double.MaxValue;
            for (int i = 0; i < _cmbRollOff.Items.Count; i++)
            {
                double d = Math.Abs(FirstNumber(_cmbRollOff.Items[i].ToString(), 0.20) - value);
                if (d < diff) { diff = d; best = i; }
            }
            if (_cmbRollOff.Items.Count > 0) _cmbRollOff.SelectedIndex = best;
        }

        private static decimal Clamp(decimal v, decimal min, decimal max) { return v < min ? min : v > max ? max : v; }

        private void UpdateInputVisibility()
        {
            var t = (InputType)Math.Max(0, _cmbInput.SelectedIndex);
            _videoRow.Enabled = t == InputType.Capture;
            _cmbAudio.Enabled = t == InputType.Capture && !_running;
            _fileRow.Enabled = (t == InputType.File || t == InputType.Pictures) && !_running;
            _picAudioRow.Enabled = t == InputType.Pictures && !_running;
            if (_txtNetUrl == null) return;
            bool net = NetworkSource.IsNetwork(t);
            _txtNetUrl.Enabled = net && !_running;
            _chkPass.Enabled = net && !_running;
            bool was = _loading; _loading = true;
            _txtNetUrl.Text = net ? NetworkSource.Get(_s, t) : "";
            _loading = was;
            _lblNetHint.Text = net ? NetworkSource.Hint(t, _s.RtmpListen)
                : "OBS: Tools → Start Virtual Camera, and send audio to a virtual cable (e.g. VB-Audio) or the OBS audio device.\nPress ↻ after plugging in a device. The file loop and RTMP listen are in Settings → Input.";
        }

        private void Recalc()
        {
            if (_loading || _cmbFec == null || _cmbFec.SelectedItem == null) return;
            if (_running) return;
            try
            {
                var p = ReadParams();
                UpdateDownlink(p.TxFrequencyMHz);
                var plan = _c.PlanFor(p);
                ShowPlan(p, plan, false);
            }
            catch { }
        }

        private void ShowPlan(TxParams p, EncodePlan plan, bool live)
        {
            _lblTs.Text = plan.TsBitrateK.ToString("0", Inv) + " kb/s" + (plan.TsFromDevice ? "  ✓" : "");
            _lblVideo.Text = plan.VideoBitrateK.ToString("0", Inv) + " kb/s";
            var tsTitle = _lblTs.Tag as Label;
            if (tsTitle != null)
                SetLabel(tsTitle, plan.TsSetByHand ? "Target TS bitrate  •  expert (calculated " + plan.CalcTsBitrateK.ToString("0", Inv) + ")" : "Target TS bitrate",
                    plan.TsSetByHand ? Theme.Accent : Theme.Muted);
            var videoTitle = _lblVideo.Tag as Label;
            if (videoTitle != null)
            {
                string advice = Codecs.LowRateAdvice(p.Codec, p.ImageSize, p.Fps, plan.VideoBitrateK);
                string calc = plan.VideoSetByHand || plan.TsSetByHand ? "  •  expert (calculated " + plan.CalcVideoBitrateK.ToString("0", Inv) + ")" : "";
                SetLabel(videoTitle, "Video bitrate" + calc + (advice == null ? "" : "  •  " + advice),
                    advice != null ? Theme.Amber : calc.Length > 0 ? Theme.Accent : Theme.Muted);
            }
            // the radio in use first, so it shows beside the DVB settings (also in Compact mode)
            string radio = RadioName(_s.ActiveRadioId);
            _lblSummary.Text = (radio.Length > 0 ? "Radio: " + radio + "\n" : "") + string.Format(Inv, "{0} {1}  {2} KS  FEC {3}  {4}{5}\n{6} {10}  {7} @ {8:0.##} fps, audio {9} k",
                p.DvbS2 ? "DVB-S2" : "DVB-S", p.Constellation.ToUpperInvariant(), p.SymbolRateKs, p.Fec,
                p.ShortFrames ? "short" : "long", p.Pilots ? ", pilots" : "",
                p.Codec, p.ImageSize, p.Fps, p.AudioBitrateK, p.Preset);
            string note = _c != null ? _c.PlanNote(p, plan) : null;
            if (note != null) _lblSummary.Text += "\n" + note;
        }

        // ================================================================== transmitter


        private void UpdateHeader()
        {
            if (_tx == null) return;
            if (!_tx.NeedsConnection)
            {
                _btnConnect.Text = "READY";
                _btnConnect.Enabled = false;
                Theme.Paint(_btnConnect, Theme.GreenFill, Theme.GreenBorder);
            }
            else if (_busy && !_tx.IsConnected)
            {
                _btnConnect.Text = "WAITING";
                _btnConnect.Enabled = false;
                Theme.Paint(_btnConnect, Theme.Grey, Theme.GreyBorder);
            }
            else if (_tx.IsConnected)
            {
                _btnConnect.Text = "CONNECTED";
                _btnConnect.Enabled = !_running;
                Theme.Paint(_btnConnect, Theme.GreenFill, Theme.GreenBorder);
            }
            else
            {
                _btnConnect.Text = "CONNECT";
                _btnConnect.Enabled = true;
                Theme.Paint(_btnConnect, Theme.Accent, Theme.Accent);
            }
            UpdateButtons();
        }


        private void UpdateButtons()
        {
            if (_btnStart == null || _tx == null) return;
            _btnStart.Enabled = !_busy;
            if (_running)
            {
                _btnStart.Text = "STOP";
                Theme.Paint(_btnStart, Theme.Surface2, Theme.RedBorder);
            }
            else
            {
                _btnStart.Text = _s.Mode == RunMode.Encode ? "START" : "START CONTROL";
                Theme.Paint(_btnStart, Theme.Accent, Theme.Accent);
            }

            _btnPtt.Enabled = _running && _tx.SupportsPtt && !_busy;
            if (!_tx.SupportsPtt) { _btnPtt.Text = "PTT N/A"; Theme.Paint(_btnPtt, Theme.Surface2, Theme.Border); }
            else if (_ptt) { _btnPtt.Text = "ON AIR"; Theme.Paint(_btnPtt, Theme.Red, Theme.RedBorder); }
            else { _btnPtt.Text = "PTT"; Theme.Paint(_btnPtt, Theme.Surface2, Theme.Border); }

            foreach (var c in _lockWhileRunning) c.Enabled = !_running && !_busy;
            _btnSettings.Enabled = !_running && !_busy;
            ShowGuideState();
            _btnMonitor.Enabled = _s.Hardware == HardwareType.LocalTest || (_running && _relay != null);
            UpdateMonitorButton();
            UpdateInputVisibility();
        }





        private async Task FrequencyCommitted()
        {
            double f = FirstNumber(_cmbFreq.Text, 0);
            if (f < 70 || f > 6000) return;
            UpdateDownlink(f);
            await _c.FrequencyCommitted(f);
        }

        // ================================================================== start / stop






        // ================================================================== players

        /// <param name="embed">true: play in the MONITOR tab; false: in a window of its own.</param>
        private void OpenMonitor(bool embed)
        {
            string url;
            if (_s.Hardware == HardwareType.LocalTest)
            {
                url = _s.LocalTestUrl;
                int q = url.IndexOf('?'); if (q > 0) url = url.Substring(0, q);
            }
            else if (_relay != null)
            {
                url = "udp://127.0.0.1:" + _relay.MonitorPort.ToString(Inv);
            }
            else
            {
                AppendLog("MONITOR STREAM works while transmitting when Settings → Encoder → Relay stream for monitoring is on (UDP).");
                return;
            }
            if (_active != null && Codecs.IsAv1(_active.Codec))
            {
                url = Av1MonitorUrl(url);
                if (url == null) return;
            }
            StartPlayer(url, "Monitor", embed);
            // the player is listening: start sending it copies (StartPlayer closes any old player first)
            if (_player != null && _relay != null) _relay.Monitoring = true;
        }

        private bool _playerEmbedded;

        private void StartPlayer(string url, string title, bool embed)
        {
            _playerEmbedded = embed;
            try
            {
                ClosePlayer();
                ProcessStartInfo psi;
                bool mpv = _s.Player == RxPlayer.Mpv && File.Exists(_s.MpvPath);
                if (mpv)
                    psi = new ProcessStartInfo(_s.MpvPath, "--profile=low-latency --title=" + FfmpegBuilder.Q(title)
                        + (embed ? " --force-window=yes --wid=" + _monitorHost.Handle.ToInt64().ToString(Inv) : "") + " " + FfmpegBuilder.Q(url));
                else
                {
                    if (!File.Exists(_s.FfplayExe)) { AppendLog("ffplay.exe not found in " + _s.EffectiveFfmpegFolder); return; }
                    // embedded: open off-screen and borderless, then move into the MONITOR tab
                    // embedded: open off-screen, borderless and at the tab's size (ffplay scales the picture to its
                    // starting size), then move into the MONITOR tab
                    Size sz = _monitorHost.ClientSize;
                    psi = new ProcessStartInfo(_s.FfplayExe, "-hide_banner -fflags nobuffer -window_title " + FfmpegBuilder.Q(title)
                        + (embed ? " -noborder -left -32000 -top -32000 -x " + Math.Max(64, sz.Width).ToString(Inv) + " -y " + Math.Max(36, sz.Height).ToString(Inv) : "")
                        + " " + FfmpegBuilder.Q(url));
                }
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                var p = Process.Start(psi);
                _player = p;
                _playerSize = embed && !mpv ? _monitorHost.ClientSize : Size.Empty;
                p.EnableRaisingEvents = true;
                p.Exited += (o, e) =>
                {
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (_player != p && _player != null) return;     // already replaced by another player
                            bool closedByUser = _player == p;                 // ClosePlayer() clears _player before it kills
                            _player = null; _playerWnd = IntPtr.Zero; _playerSize = Size.Empty;
                            _monitorHint.Visible = true;
                            if (_relay != null) _relay.Monitoring = false;
                            UpdateMonitorButton();
                            // pop-out window closed while still transmitting: bring the monitor back into the tab
                            if (closedByUser && !embed && _btnMonitor.Enabled)
                            {
                                OpenMonitor(true);
                                SelectTab(_monitorTab);
                            }
                        }));
                    }
                    catch { }
                };
                if (!embed)
                    Theme.StyleExternalWindow(p, "DATV-TX - " + title);
                else if (mpv)
                    _monitorHint.Visible = false;
                else
                    PlayerEmbed.WhenWindowReady(p, this, h =>
                    {
                        if (_player != p || p.HasExited) return;
                        _playerWnd = h;
                        _monitorHint.Visible = false;
                        PlayerEmbed.Embed(h, _monitorHost);
                    });
                ApplyMonitorVolumeWhenReady(p);
                UpdateMonitorButton();
                AppendLog(title + " player opened " + (embed ? "in the MONITOR tab" : "in its own window") + " on " + url);
            }
            catch (Exception ex) { AppendLog("Could not start player: " + ex.Message); }
        }

        private void ClosePlayer()
        {
            if (_relay != null) _relay.Monitoring = false;
            try { if (_player != null && !_player.HasExited) _player.Kill(); } catch { }
            _player = null;
            _playerWnd = IntPtr.Zero;
            _playerSize = Size.Empty;
            if (_monitorHint != null) _monitorHint.Visible = true;
            UpdateMonitorButton();
        }

        private bool MonitorPlaying
        {
            get { try { return _player != null && !_player.HasExited; } catch { return false; } }
        }

        private void UpdateMonitorButton()
        {
            if (_btnMonitor == null) return;
            if (MonitorPlaying) { _btnMonitor.Text = "MONITORING"; Theme.Paint(_btnMonitor, Theme.GreenFill, Theme.GreenBorder); }
            else { _btnMonitor.Text = "MONITOR STREAM"; Theme.Paint(_btnMonitor, Theme.Surface2, Theme.Border); }
        }

        private void UpdateMonitorVolumeUi()
        {
            if (_btnMute == null) return;
            _lblMonVol.Text = _s.MonitorMute ? "muted" : _s.MonitorVolume.ToString(Inv) + "%";
            if (_s.MonitorMute) { _btnMute.Text = "MUTED"; Theme.Paint(_btnMute, Theme.Red, Theme.RedBorder); }
            else { _btnMute.Text = "MUTE"; Theme.Paint(_btnMute, Theme.Surface2, Theme.Border); }
        }

        /// <summary>Set the monitor player's volume and mute now (when the slider or MUTE changes).</summary>
        private void ApplyMonitorVolume()
        {
            var p = _player;
            if (p == null) return;
            int pid; try { pid = p.Id; } catch { return; }
            float vol = _s.MonitorVolume / 100f; bool mute = _s.MonitorMute;
            System.Threading.Tasks.Task.Run(() => AudioSessionVolume.Apply(pid, vol, mute));
        }

        /// <summary>A new player has no sound session until its audio starts: keep trying for 30 s.</summary>
        private void ApplyMonitorVolumeWhenReady(Process p)
        {
            int pid; try { pid = p.Id; } catch { return; }
            System.Threading.Tasks.Task.Run(() =>
            {
                for (int i = 0; i < 100; i++)
                {
                    try { if (p.HasExited) return; } catch { return; }
                    if (AudioSessionVolume.Apply(pid, _s.MonitorVolume / 100f, _s.MonitorMute)) return;
                    System.Threading.Thread.Sleep(300);
                }
            });
        }





        // ================================================================== devices, files, profiles, settings

        private async Task RefreshDevicesAsync()
        {
            if (!File.Exists(_s.FfmpegExe))
            {
                AppendLog("ffmpeg.exe not found in " + _s.EffectiveFfmpegFolder + " - set the FFmpeg folder in Settings.");
                return;
            }
            string v = _cmbVideo.Text, a = _cmbAudio.Text;
            var lists = await FfmpegRunner.ListDirectShowDevicesAsync(_s.FfmpegExe);
            _cmbVideo.Items.Clear(); _cmbVideo.Items.AddRange(lists.Item1.Cast<object>().ToArray());
            _cmbAudio.Items.Clear(); _cmbAudio.Items.AddRange(lists.Item2.Cast<object>().ToArray());
            _cmbVideo.Text = v; _cmbAudio.Text = a;
            if (string.IsNullOrEmpty(_cmbVideo.Text) && _cmbVideo.Items.Count > 0) _cmbVideo.SelectedIndex = 0;
            if (string.IsNullOrEmpty(_cmbAudio.Text) && _cmbAudio.Items.Count > 0) _cmbAudio.SelectedIndex = 0;
            AppendLog("Found " + lists.Item1.Count + " video and " + lists.Item2.Count + " audio capture devices.");
        }

        private void BrowseFile()
        {
            bool pics = (InputType)Math.Max(0, _cmbInput.SelectedIndex) == InputType.Pictures;
            using (var d = new OpenFileDialog
            {
                Filter = pics ? "Pictures|*.jpg;*.jpeg;*.png;*.bmp|All files|*.*" : "Video files|*.ts;*.mp4;*.mkv;*.mov;*.avi;*.mpg|All files|*.*",
                Multiselect = pics,
                Title = pics ? "Choose a picture (choose several to show every picture in that folder)" : "Choose a video file"
            })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _txtFile.Text = pics && d.FileNames.Length > 1 ? Path.GetDirectoryName(d.FileNames[0]) : d.FileName;
            }
        }

        private void BrowsePictureAudio()
        {
            using (var d = new OpenFileDialog { Filter = "Sound files|*.mp3;*.wav;*.m4a;*.aac;*.ogg;*.opus;*.flac;*.wma|All files|*.*", Title = "Choose a sound file for the pictures (blank = test card tune)" })
                if (d.ShowDialog(this) == DialogResult.OK) _txtPicAudio.Text = d.FileName;
        }

        private void OpenSettings()
        {
            if (_running) return;
            var current = ReadParams();
            using (var f = new SettingsForm(_s.Clone(), _tx, c => !RadioProfiles.IsRadioCategory(c)))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                f.Result.LastRun = current;
                f.Result.Profiles = _s.Profiles;
                f.Result.Memories = _s.Memories;
                f.Result.ShowSpectrum = _s.ShowSpectrum;
                _s = f.Result;
                try { _s.Save(); } catch (Exception ex) { AppendLog("Could not save settings: " + ex.Message); }
                ShowExpertTab();
            }
            CreateTransmitter();
            ShowSpectrum(_s.ShowSpectrum);   // the PTT lock setting decides whether a hidden spectrum keeps its feed
            _c.SettingsChanged();   // outputs, MQTT and sub-stream follow the new settings
            ApplyParams(current);
            AppendLog("Settings saved. Transmitter: " + _tx.DisplayName);
        }

        // ================================================================== misc

        private async Task CheckForUpdateAsync()
        {
            if (!_s.CheckForUpdates) return;
            try
            {
                var r = await UpdateChecker.CheckAsync(Application.ProductVersion);
                if (r == null || IsDisposed) return;
                _lblCredit.Text = "v" + UpdateChecker.DisplayVersion(Application.ProductVersion) + "  •";
                _lnkUpdate.Text = r.Tag + " available - click to download";
                Text = ProductTitle + "  v" + UpdateChecker.DisplayVersion(Application.ProductVersion) + "   (" + r.Tag + " available)";
                _lnkUpdate.Tag = r.Url;
                _lnkUpdate.Visible = true;
                AppendLog("New version " + r.Tag + " available: " + r.Url);
            }
            catch { } // offline or GitHub unavailable: say nothing
        }

        private static void SetLabel(Label l, string text, Color colour)
        {
            if (l.Text != text) l.Text = text;
            if (l.ForeColor != colour) l.ForeColor = colour;
        }

        private void ShowDbb()
        {
            if (_lblDbb == null) return;
            bool onAir = _running && _ptt;
            if (!_spectrum.Started) { SetLabel(_lblDbb, "QO-100 level: spectrum hidden", Theme.Muted); return; }
            if (double.IsNaN(_dbb))
            {
                SetLabel(_lblDbb, onAir ? "QO-100 level: not seen yet" : "QO-100 level vs beacon: -", Theme.Muted);
                return;
            }
            string v = (_dbb >= 0 ? "+" : "") + _dbb.ToString("0.0", Inv) + " dBb";
            SetLabel(_lblDbb, (onAir ? "Your signal  " : "Channel  ") + v + (BeaconLevel.IsOver(_dbb) ? "   OVER POWER" : ""),
                onAir ? QoSpectrum.DbbColour(_dbb) : Theme.Muted);
        }

        private void UpdateDownlink(double uplinkMHz)
        {
            double down = _c.OnAirMHz(uplinkMHz) + QoSpectrum.UplinkOffsetMHz;
            _lblDownlink.Text = down > 10490 && down < 10500
                ? "QO-100 downlink " + down.ToString(_s.FineTuneKHz != 0 ? "0.0000" : "0.00", Inv) + " MHz"
                : "";
        }

        private void RefreshLive()
        {
            var shown = _running ? null : new TxParams { TxFrequencyMHz = FirstNumber(_cmbFreq.Text, 0), SymbolRateKs = (int)FirstNumber(_cmbSr.Text, 0) };
            var r = _c.GetLiveStatus(_dbb, shown);
            ShowLipSync();   // MQTT / web control can change it
            _light.State = (TxLight)(int)r.Light;
            _light.SetWarning(r.Warning != null, r.Warning);
            if (_lblWarn != null && _lblWarn.Text != (r.Warning ?? "")) _lblWarn.Text = r.Warning ?? "";
            ShowDbb();
            _light.Tick();
            if (_spectrum != null && _spectrum.Started) _spectrum.SetTransmit(r.MarkerMHz, r.MarkerKs, r.MarkerOnAir);
            if (r.StatsText != null)
            {
                _lblStats.Text = r.StatsText;
                _lblStats.ForeColor = r.OverRate ? Color.FromArgb(255, 80, 80) : r.Slow ? Theme.Amber : Theme.Muted;
            }
            if (_paRow.Visible != r.PaShown) _paRow.Visible = r.PaShown;
            if (r.PaShown)
            {
                string pt = "PA " + (r.PaOn == true ? "ON" : r.PaOn == false ? "off" : "?");
                if (_btnPa.Text != pt) _btnPa.Text = pt;
                Theme.Paint(_btnPa, r.PaOn == true ? Theme.GreenFill : Theme.Surface2, r.PaOn == true ? Theme.GreenBorder : Theme.Border);
                string pv = r.PaText ?? "";
                if (_lblPa.Text != pv) _lblPa.Text = pv;
            }
            UpdateLevelButton();
            string ht = r.HealthText ?? "";
            if (_lblHealth.Text != ht) _lblHealth.Text = ht;
            _lblHealth.ForeColor = r.HealthBad ? Color.FromArgb(255, 80, 80) : Theme.Muted;
            _lblStatus.Text = r.StatusText;
        }

        // ================================================================== ITxHost (what the shared controller asks of this window)

        void ITxHost.Post(Action a) { UI(a); }
        TxParams ITxHost.ReadParams() { return ReadParams(); }
        void ITxHost.ApplyParams(TxParams p) { ApplyParams(p); }
        double ITxHost.SliderGainDb() { return SliderGainDb(); }
        void ITxHost.SetGainSlider(double db) { SetGainSlider(db); }
        void ITxHost.StateChanged() { UpdateHeader(); UpdateButtons(); }
        void ITxHost.TransmitterChanged()
        {
            double keepRollOff = SelectedRollOff();
            _loading = true;
            _cmbRollOff.Items.Clear();
            foreach (double ro in _tx.RollOffs) _cmbRollOff.Items.Add(ro.ToString("0.00", Inv));
            SelectRollOff(keepRollOff);
            _loading = false;
            _lblHardware.Text = _tx.DisplayName;
            _lblHelp.Text = _tx.HelpText;
            ApplyPowerRange();
        }
        void ITxHost.Stopped() { _lblStats.Text = ""; _lblHealth.Text = ""; Recalc(); }
        void ITxHost.RelayStopping() { }
        void ITxHost.RadiosChanged() { RefreshRadios(); RefreshMemories(); Recalc(); }
        bool ITxHost.Loading { get { return _loading; } }
        void ITxHost.ShowPlan(TxParams p, EncodePlan plan) { ShowPlan(p, plan, true); }
        Task ITxHost.Warn(string message) { MessageBox.Show(this, message, ProductTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning); return Task.FromResult(0); }
        bool ITxHost.MonitorPlaying { get { return MonitorPlaying; } }
        void ITxHost.OpenMonitor() { if (_compact) OpenMonitor(false); else { OpenMonitor(true); SelectTab(_monitorTab); } UpdateMonitorButton(); }
        void ITxHost.CloseMonitor() { ClosePlayer(); UpdateMonitorButton(); }
        string ITxHost.VersionText { get { return UpdateChecker.DisplayVersion(Application.ProductVersion); } }

        private void AppendLog(string line) { _c.Log(line); }

        /// <summary>TEST beside the codec: try every codec briefly and report which work here.</summary>
        private async Task TestEncoders()
        {
            if (_encTest != null) { _encTest.Cancel(); return; }
            if (_running) { MessageBox.Show(this, "Stop transmitting first: the test uses the encoders.", ProductTitle, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            _encTest = new System.Threading.CancellationTokenSource();
            string was = _btnTestEnc.Text;
            _btnTestEnc.Text = "STOP";
            AppendLog("Testing encoders (4 s of 1280x720 test card each, through the FFmpeg each one uses)...");
            try
            {
                var results = await EncoderTest.RunAsync(_s, r => BeginInvoke((Action)(() => AppendLog("  " + EncoderTest.Line(r)))), _encTest.Token);
                if (_encTest.IsCancellationRequested) { AppendLog("Encoder test stopped."); return; }
                var ok = results.Where(r => r.Ok).Select(r => "  ✓ " + r.Name).ToList();
                var bad = results.Where(r => !r.Ok).Select(r => "  ✗ " + r.Name + " - " + r.Problem).ToList();
                MessageBox.Show(this, "Work on this PC:\n" + (ok.Count > 0 ? string.Join("\n", ok) : "  (none)") + (bad.Count > 0 ? "\n\nDon't work:\n" + string.Join("\n", bad) : "")
                    + "\n\nSpeeds are in the log: below about 1.1x real time a codec is too slow for 1280x720 at 25 fps.", ProductTitle + " - encoder test", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally { _encTest = null; _btnTestEnc.Text = was; }
        }

        void ITxHost.ShowLog(string line)
        {
            if (_log == null) return;
            if (_log.TextLength > 60000) _log.Text = _log.Text.Substring(_log.TextLength - 30000);
            _log.AppendText(DateTime.Now.ToString("HH:mm:ss ") + line + Environment.NewLine);
        }

        /// <summary>Folder with one log file per day (%AppData%\DatvTx\logs), kept for 14 days.</summary>
        public static string LogFolder
        {
            get { return Path.Combine(Path.GetDirectoryName(AppSettings.SettingsPath), "logs"); }
        }




        private void UI(Action a)
        {
            if (IsDisposed) return;
            Action safe = () => { try { a(); } catch (Exception ex) { WriteLogFile("Internal error: " + ex); } };
            try { if (InvokeRequired) BeginInvoke(safe); else safe(); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
        }

        private async void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (_running)
            {
                e.Cancel = true;
                await StopAsync("Stopped on exit.");
                Close();
                return;
            }
            if (WindowState == FormWindowState.Normal)
            {
                if (_compact) { _s.CompactWidth = Width; _s.CompactHeight = Height; }
                else { _s.NormalWidth = Width; _s.NormalHeight = Height; }
            }
            try { _s.LastRun = ReadParams(); _s.Save(); } catch { }
            _uiTimer.Stop();
            _meterTimer.Stop();
            _spectrum.Stop();
            ClosePlayer();
            _c.Shutdown();   // amplifier outputs off first, then the rest side by side, 3 s at most
        }
    }
}
