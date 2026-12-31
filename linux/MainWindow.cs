using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DatvTx.Core;
using DatvTx.Hardware;

namespace DatvTx.LinuxUi
{
    /// <summary>
    /// The Linux main window: same layout and behaviour as the Windows MainForm (header, QO-100
    /// spectrum, DVB / SOURCE / MEMORIES / STATUS tabs, transmit column with traffic light, PTT and
    /// power slider, compact mode and ON TOP), on the shared Core / Hardware code.
    /// </summary>
    public sealed class MainWindow : Window, ITxHost
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public const string ProductTitle = "DATV-TX";

        private Process _player;
        private bool _loading;
        private bool _closing;

        // ---- everything except the window lives in the shared controller (Core/TxController.cs)
        private TxController _c;
        private static Action<string> _internalError;              // UI() is static: where its errors go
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
        private readonly DispatcherTimer _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        // The audio meter, 10 times a second (it only redraws when the level changes).
        private readonly DispatcherTimer _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        private AudioMeterView _audioMeter;
        private AudioMeterView _txMeter;
        private TextBlock _lblWarn;    // traffic-light warning, under the meter   // the same level, in the TRANSMIT column (visible in Compact mode)
        private readonly DispatcherTimer _gainTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private readonly bool _demo;

        // header
        private TextBlock _lblHardware, _lblHelp, _lblCredit;
        private Button _btnConnect, _btnSettings, _btnSpectrum, _btnHelp, _btnDonate, _lnkUpdate, _btnGuide;
        private string _updateUrl;

        // layout
        private Grid _root, _body;
        private Control _header, _tabsCard, _logCard, _txCard, _spectrumCard;
        private SpectrumView _spectrum;
        private Button _btnCompact, _btnTop;
        private bool _compact;

        // tabs
        private readonly List<Button> _tabButtons = new List<Button>();
        private readonly List<Control> _tabPages = new List<Control>();

        // source & encoder
        private ComboBox _cmbInput, _cmbCodec, _cmbPreset, _cmbChannels, _cmbAbr;
        private EditCombo _cmbVideo, _cmbAudio, _cmbSize, _cmbFps;
        private TextBox _txtFile, _txtPicAudio;
        private Button _btnPicAudio;
        private Button _btnRefresh, _btnBrowse;

        // modulator
        private ComboBox _cmbStandard, _cmbConst, _cmbFec, _cmbFrame, _cmbRollOff;
        private EditCombo _cmbSr, _cmbFreq;
        private CheckBox _chkPilots, _chkSmooth;
        private NumericUpDown _numDGain, _numFine;
        private Button _btnLevel, _btnPa;
        private TextBlock _lblPa;
        private StackPanel _paRow;
        private Button _btnTestEnc;
        private System.Threading.CancellationTokenSource _encTest;
        private DispatcherTimer _fineTimer;
        private bool _fineLoading;
        private TextBlock _lblTs, _lblVideo, _lblVideoTitle, _lblTsTitle;

        // memories
        private ListBox _lstMem;
        private TextBox _txtNetUrl;
        private CheckBox _chkPass;
        private TextBlock _lblNetHint;
        private string _defaultSourceHint;
        private ListBox _lstRadio;
        private TextBox _txtRadioName;
        private TextBox _txtMemName;

        // transmit column
        private double _dbb = double.NaN;
        private TextBlock _lblDbb, _lblDownlink, _lblSummary, _lblStats, _lblStatus, _lblPower, _lblHealth;
        private Border _dbbBox;
        private TrafficLightView _light;
        private Slider _trkPower;
        private Button _btnStart, _btnPtt, _btnMonitor;

        private TextBox _log;
        private readonly List<Control> _lockWhileRunning = new List<Control>();

        public MainWindow() : this(false) { }

        public MainWindow(bool demo)
        {
            _demo = demo;
            _c = new TxController(demo ? new AppSettings() : AppSettings.Load(), this) { WriteLogFiles = !demo };
            _internalError = l => _c.WriteLogFile(l);
            if (demo) _s.Normalise();

            Title = ProductTitle + "  v" + Program.Version;
            Icon = LTheme.AppIcon();
            Background = LTheme.B(LTheme.Bg);
            Foreground = LTheme.B(LTheme.Text);
            MinWidth = 900; MinHeight = 600;
            Width = Math.Max(960, _s.NormalWidth); Height = Math.Max(760, _s.NormalHeight);
            SizeChanged += (s, e) => FitRows();
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            BuildUi();
            CreateTransmitter();
            ApplyParams(_s.LastRun ?? new TxParams());
            RefreshMemories();
            ShowSpectrum(_s.ShowSpectrum);
            if (_s.CompactMode && !demo) SetCompact(true);
            ApplyTopMost();


            _uiTimer.Tick += (s, e) => RefreshLive();
            _uiTimer.Start();
            _meterTimer.Tick += (s, e) =>
            {
                if (_audioMeter == null) return;
                bool limiting;
                double db = _c.AudioPeakDb(out limiting);
                _audioMeter.SetLevel(db, limiting);
                if (_txMeter != null) _txMeter.SetLevel(db, limiting);
            };
            _meterTimer.Start();
            _gainTimer.Tick += async (s, e) => { _gainTimer.Stop(); await GainCommitted(); };

            Opened += async (s, e) =>
            {
                ClampToScreen(); FitRows();
                if (_demo) return;
                await RefreshDevicesAsync();
                if (AppSettings.LoadNote != null) AppendLog(AppSettings.LoadNote);
                _c.StartRemote();
                await CheckForUpdateAsync();
            };
            Closing += OnClosing;
        }

        // ================================================================== layout

        private void BuildUi()
        {
            _root = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("70,200,*,120") };

            _header = BuildHeader();
            Grid.SetRow(_header, 0);
            _root.Children.Add(_header);

            _spectrum = new SpectrumView();
            _spectrum.ChannelPicked += (down, sr) => UI(async () => await ChannelPicked(down, sr));
            _spectrum.LevelUpdated += v => UI(() => { _dbb = v; ShowDbb(); });
            _spectrum.FrameReceived += d => _c.Guard.Feed(d, DateTime.UtcNow);
            var specTitle = LTheme.Label("QO-100 WIDEBAND  •  BATC live spectrum  •  click a channel to set the TX frequency", 11.5, true);
            specTitle.Margin = new Thickness(6, 0, 0, 2);
            var specDock = new DockPanel();
            DockPanel.SetDock(specTitle, Dock.Top);
            specDock.Children.Add(specTitle);
            specDock.Children.Add(_spectrum);
            _spectrumCard = LTheme.Card(specDock, new Thickness(6, 4));
            _spectrumCard.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(_spectrumCard, 1);
            _root.Children.Add(_spectrumCard);

            _body = new Grid { Margin = new Thickness(0, 10), ColumnDefinitions = new ColumnDefinitions("*,300") };
            Grid.SetRow(_body, 2);
            _root.Children.Add(_body);

            _tabsCard = BuildTabs();
            _tabsCard.Margin = new Thickness(0, 0, 6, 0);
            _body.Children.Add(_tabsCard);
            _txCard = BuildTransmitColumn();
            _txCard.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(_txCard, 1);
            _body.Children.Add(_txCard);

            _log = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Background = LTheme.B(LTheme.LogBg),
                Foreground = LTheme.B(LTheme.Muted),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(LTheme.Radius),
                FontFamily = LTheme.Mono,
                FontSize = 11.5
            };
            ScrollViewer.SetVerticalScrollBarVisibility(_log, ScrollBarVisibility.Auto);
            _logCard = LTheme.Card(_log, new Thickness(10, 6, 10, 8));
            Grid.SetRow(_logCard, 3);
            _root.Children.Add(_logCard);

            Content = _root;
        }

        private Control BuildHeader()
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            left.Children.Add(LTheme.Label("◉  " + ProductTitle, 19, true, LTheme.Text));
            var creditRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(4, 2, 0, 0) };
            _lblCredit = LTheme.Label("v" + Program.Version + "  •  by M0CKE", 11.5);
            _lnkUpdate = new Button
            {
                IsVisible = false, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                Foreground = LTheme.B(LTheme.Amber), FontWeight = FontWeight.SemiBold, FontSize = 11.5, Cursor = new Cursor(StandardCursorType.Hand)
            };
            _lnkUpdate.Click += (s, e) => OpenUrl(_updateUrl ?? UpdateChecker.ReleasesPage);
            creditRow.Children.Add(_lblCredit);
            creditRow.Children.Add(_lnkUpdate);
            left.Children.Add(creditRow);
            g.Children.Add(left);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 12, 0) };
            _lblHardware = LTheme.Label("", 13.5, true, LTheme.Text);
            _lblHelp = LTheme.Label("", 11.5);
            _lblHelp.MaxHeight = 34;
            _lblHardware.TextTrimming = TextTrimming.CharacterEllipsis;
            _lblHelp.TextTrimming = TextTrimming.CharacterEllipsis;
            mid.Children.Add(_lblHardware);
            mid.Children.Add(_lblHelp);
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);

            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            _btnDonate = LTheme.Button("♥ DONATE"); _btnDonate.Width = 104; _btnDonate.Height = 38;
            _btnDonate.Content = new TextBlock { Inlines = new Avalonia.Controls.Documents.InlineCollection {
                new Avalonia.Controls.Documents.Run("♥  ") { Foreground = LTheme.B(Color.FromRgb(255, 94, 91)) },
                new Avalonia.Controls.Documents.Run("DONATE") } };
            _btnDonate.Click += (s, e) => OpenUrl(Platform.DonateUrl);
            _btnHelp = LTheme.Button("HELP"); _btnHelp.Width = 70; _btnHelp.Height = 38;
            _btnHelp.Click += (s, e) => OpenUrl(Platform.HelpTarget);
            _btnSpectrum = LTheme.Button("SPECTRUM"); _btnSpectrum.Width = 124; _btnSpectrum.Height = 38;
            _btnSpectrum.Click += (s, e) => ShowSpectrum(!_s.ShowSpectrum);
            _btnConnect = LTheme.Button("CONNECT", true); _btnConnect.Width = 130; _btnConnect.Height = 38;
            _btnConnect.Click += async (s, e) => await ToggleConnectionAsync();
            _btnSettings = LTheme.Button("SETTINGS"); _btnSettings.Width = 100; _btnSettings.Height = 38;
            _btnSettings.Click += async (s, e) => await OpenSettings();
            // GUIDE: the programme guide (EIT), editable on air too (Settings is locked while transmitting).
            _btnGuide = LTheme.Button("GUIDE"); _btnGuide.Width = 84; _btnGuide.Height = 38;
            ToolTip.SetTip(_btnGuide, "Programme guide (EIT): the title and text receivers show. Works on air.");
            _btnGuide.Click += async (s, e) => await EditGuide();
            right.Children.Add(_btnDonate); right.Children.Add(_btnHelp); right.Children.Add(_btnGuide); right.Children.Add(_btnSpectrum); right.Children.Add(_btnConnect); right.Children.Add(_btnSettings);
            Grid.SetColumn(right, 2);
            g.Children.Add(right);

            return LTheme.Card(g, new Thickness(12, 6));
        }

        /// <summary>
        /// Fits the rows to the window's height: on a short screen (a laptop) the log and spectrum shrink so the tabs
        /// and the TRANSMIT panel keep their room; what still doesn't fit scrolls.
        /// </summary>
        private void FitRows()
        {
            if (_root == null || _root.RowDefinitions.Count < 4) return;
            if (_compact) { _root.RowDefinitions[1].Height = new GridLength(0); return; }
            double h = Bounds.Height > 0 ? Bounds.Height : Height;
            double logH = h < 900 ? 70 : 120;
            _root.RowDefinitions[3].Height = new GridLength(logH);
            _root.RowDefinitions[1].Height = new GridLength(_s.ShowSpectrum ? 200 : 0);   // full height: tabs and TRANSMIT scroll
        }

        /// <summary>Keeps the window within the screen's working area (a laptop has less room).</summary>
        private void ClampToScreen()
        {
            try
            {
                var sc = Screens.ScreenFromWindow(this) ?? Screens.Primary;
                if (sc == null) return;
                double scale = sc.Scaling > 0 ? sc.Scaling : 1;
                double maxW = sc.WorkingArea.Width / scale, maxH = sc.WorkingArea.Height / scale;
                if (Width > maxW) Width = maxW;
                if (Height > maxH) Height = maxH;
            }
            catch { }
        }

        private void ShowSpectrum(bool show)
        {
            _s.ShowSpectrum = show;
            bool visible = show && !_compact;
            _spectrumCard.IsVisible = visible;
            FitRows();
            _btnSpectrum.Content = show ? "HIDE SPECTRUM" : "SPECTRUM";
            if (_demo) { _spectrum.ShowDemo(); return; }
            // the PTT lock needs the feed even while the spectrum is hidden
            if (show || _s.PttLockBusy) _spectrum.Start(); else _spectrum.Stop();
        }

        private void ApplyTopMost()
        {
            Topmost = _s.AlwaysOnTop; // the ON TOP button decides, in full and compact view
            if (_btnTop != null)
                LTheme.Paint(_btnTop, _s.AlwaysOnTop ? LTheme.Accent : LTheme.Surface2, _s.AlwaysOnTop ? LTheme.Accent : LTheme.Border);
        }

        private void SetCompact(bool compact)
        {
            if (compact == _compact) return;
            if (WindowState == WindowState.Normal)
            {
                if (compact) { _s.NormalWidth = (int)Width; _s.NormalHeight = (int)Height; }
                else { _s.CompactWidth = (int)Width; _s.CompactHeight = (int)Height; }
            }
            _compact = compact;
            _s.CompactMode = compact;
            _header.IsVisible = !compact;
            _tabsCard.IsVisible = !compact;
            _logCard.IsVisible = !compact;
            _root.RowDefinitions[0].Height = compact ? new GridLength(0) : new GridLength(70);
            _root.RowDefinitions[3].Height = compact ? new GridLength(0) : new GridLength(120);   // FitRows sets the full-view height
            _root.Margin = compact ? new Thickness(4) : new Thickness(12);
            _body.Margin = compact ? new Thickness(0) : new Thickness(0, 10);
            _body.ColumnDefinitions[0].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            _body.ColumnDefinitions[1].Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(300);
            _txCard.Margin = compact ? new Thickness(0) : new Thickness(6, 0, 0, 0);
            ShowSpectrum(_s.ShowSpectrum);
            _btnCompact.Content = compact ? "FULL VIEW" : "COMPACT";
            ApplyTopMost();

            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            MinWidth = compact ? 300 : 960;
            MinHeight = compact ? 560 : 600;
            Width = compact ? Math.Max(300, _s.CompactWidth) : Math.Max(960, _s.NormalWidth);
            Height = compact ? Math.Max(560, _s.CompactHeight) : Math.Max(760, _s.NormalHeight);
            ClampToScreen();
            SaveSettings();
        }

        // ------------------------------------------------------------------ tabs

        private Control BuildTabs()
        {
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 0, 12) };
            var host = new Panel();
            AddTab(strip, host, "RADIOS", BuildRadiosPage());
            AddTab(strip, host, "DVB", BuildDvbPage());
            AddTab(strip, host, "SOURCE", BuildSourcePage());
            AddTab(strip, host, "MEMORIES", BuildMemoriesPage());
            AddTab(strip, host, "STATUS", BuildStatusPage());
            _eitTab = _tabButtons.Count;
            AddTab(strip, host, "EIT", BuildEitPage());
            _monitorTab = _tabButtons.Count;
            AddTab(strip, host, "MONITOR", BuildMonitorPage());
            AddTab(strip, host, "OUTPUTS", BuildOutputsPage());
            _expertTab = _tabButtons.Count;
            AddTab(strip, host, "EXPERT", BuildExpertPage());
            ShowExpertTab();
            var dock = new DockPanel();
            DockPanel.SetDock(strip, Dock.Top);
            dock.Children.Add(strip);
            dock.Children.Add(host);
            SelectTab(0);
            return LTheme.Card(dock, new Thickness(12, 8, 12, 10));
        }

        private void AddTab(StackPanel strip, Panel host, string name, Control page)
        {
            int index = _tabButtons.Count;
            var b = LTheme.Button(name);
            // sized to the text so all the tabs fit without widening the window
            b.MinWidth = 48; b.Height = 32; b.Padding = new Thickness(8, 0);
            b.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            b.Click += (s, e) => SelectTab(index);
            strip.Children.Add(b);
            _tabButtons.Add(b);
            page.IsVisible = false;
            host.Children.Add(page);
            _tabPages.Add(page);
        }

        private void SelectTab(int index)
        {
            for (int i = 0; i < _tabPages.Count; i++)
            {
                bool on = i == index;
                _tabPages[i].IsVisible = on;
                LTheme.Paint(_tabButtons[i], on ? LTheme.Accent : LTheme.Surface2, on ? LTheme.Accent : LTheme.Border);
            }
            if (_monitorTab < 0) return;
            if (index == _monitorTab)
            {
                // the native window is made once the tab shows: give it a moment, then play into it
                Dispatcher.UIThread.Post(async () =>
                {
                    await Task.Delay(300);
                    if (_tabPages[_monitorTab].IsVisible && CanMonitor() && (_player == null || _player.HasExited)) OpenMonitor(true);
                    UpdateMonitorHint();
                });
            }
            else if (_monEmbedded) ClosePlayer();   // the picture lives in this tab only; POP OUT for its own window
        }

        // ---- MONITOR tab (Linux): mpv draws into the tab through an X11 child window (from DG7NDV's fork)
        private int _monitorTab = -1;
        private MonitorHost _monHost;
        private TextBlock _monHint, _lblMonVol;
        private Slider _sldMonVol;
        private Button _btnMute;
        private bool _monEmbedded, _monAutoTried;
        private string _monSock;

        private Control BuildMonitorPage()
        {
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
            var pop = LTheme.Button("POP OUT"); pop.Width = 100; pop.Height = 30;
            pop.Click += (o, e) => { if (CanMonitor()) OpenMonitor(false); };
            _btnMute = LTheme.Button("MUTE"); _btnMute.Width = 92; _btnMute.Height = 30; _btnMute.Margin = new Thickness(0, 0, 12, 0);
            _btnMute.Click += (o, e) => { _s.MonitorMute = !_s.MonitorMute; SaveSettings(); MonitorVolumeChanged(); };
            _lblMonVol = LTheme.Label("", 11.5); _lblMonVol.Width = 52; _lblMonVol.TextAlignment = TextAlignment.Right;
            _lblMonVol.VerticalAlignment = VerticalAlignment.Center; _lblMonVol.Margin = new Thickness(0, 0, 8, 0);
            _sldMonVol = new Slider { Minimum = 0, Maximum = 100, SmallChange = 5, LargeChange = 10, Width = 140, VerticalAlignment = VerticalAlignment.Center, Value = _s.MonitorVolume };
            _sldMonVol.ValueChanged += (o, e) =>
            {
                int v = (int)Math.Round(_sldMonVol.Value);
                if (v == _s.MonitorVolume) return;
                _s.MonitorVolume = v;
                if (_s.MonitorMute && v > 0) _s.MonitorMute = false;   // moving the slider unmutes
                MonitorVolumeChanged();
            };
            _sldMonVol.AddHandler(InputElement.PointerReleasedEvent, (o, e) => SaveSettings(), Avalonia.Interactivity.RoutingStrategies.Bubble, true);
            foreach (var c in new Control[] { pop, _sldMonVol, _lblMonVol, _btnMute }) { DockPanel.SetDock(c, Dock.Right); bar.Children.Add(c); }
            var title = LTheme.Label("OUTGOING STREAM", 12, true, LTheme.Text); title.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(title);

            _monHint = new TextBlock
            {
                FontSize = 13, Foreground = LTheme.B(LTheme.Muted), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20)
            };
            // the native window is never hidden (that can drop its XID): it is shrunk to 1 px while there is no picture
            _monHost = new MonitorHost { Width = 1, Height = 1, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            var area = new Grid { Background = Brushes.Black, MinHeight = 240 };
            area.Children.Add(_monHint);
            area.Children.Add(_monHost);

            var dock = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            dock.Children.Add(bar);
            // lip sync under the picture (2E0ILY): move it while watching, without the DVB tab
            var lip = BuildLipSync(true); lip.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(lip, Dock.Bottom);
            dock.Children.Add(lip);
            dock.Children.Add(area);
            ShowMonitorVolume();
            UpdateMonitorHint();
            return dock;
        }

        private bool CanMonitor() { return _s.Hardware == HardwareType.LocalTest ? _running : (_running && _relay != null); }

        private string MpvExe()
        {
            if (!string.IsNullOrWhiteSpace(_s.MpvPath) && File.Exists(_s.MpvPath)) return _s.MpvPath;
            foreach (var f in new[] { "/usr/bin/mpv", "/usr/local/bin/mpv", "/snap/bin/mpv" }) if (File.Exists(f)) return f;
            return null;
        }

        private void UpdateMonitorHint()
        {
            if (_monHost == null) return;
            bool playing = _player != null && !_player.HasExited;
            bool picture = playing && _monEmbedded;
            _monHost.Width = picture ? double.NaN : 1; _monHost.Height = picture ? double.NaN : 1;
            _monHost.HorizontalAlignment = picture ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Left;
            _monHost.VerticalAlignment = picture ? VerticalAlignment.Stretch : VerticalAlignment.Top;
            _monHint.IsVisible = !picture;
            _monHint.Text = playing ? "The monitor is playing in its own window."
                : !CanMonitor() ? "The stream going on air shows here.\nPress START, then open this tab (or press MONITOR STREAM for its own window)."
                : MpvExe() == null ? "Showing the picture in this tab needs mpv (sudo apt install mpv).\nPOP OUT plays it in its own window."
                : _monHost.Xid == IntPtr.Zero ? "This desktop doesn't let the picture into the tab (no X11).\nPOP OUT plays it in its own window."
                : "Starting the monitor…";
        }

        private void ShowMonitorVolume()
        {
            if (_lblMonVol == null) return;
            bool muted = _s.MonitorMute || _s.MonitorVolume <= 0;
            _lblMonVol.Text = muted ? "muted" : _s.MonitorVolume + " %";
            _btnMute.Content = _s.MonitorMute ? "UNMUTE" : "MUTE";
            if (Math.Abs(_sldMonVol.Value - _s.MonitorVolume) > 0.5) _sldMonVol.Value = _s.MonitorVolume;
        }

        private void MonitorVolumeChanged()
        {
            ShowMonitorVolume();
            string sock = _monSock;
            if (sock == null || _player == null || _player.HasExited) return;
            int vol = _s.MonitorVolume; bool mute = _s.MonitorMute || vol <= 0;
            Task.Run(() =>
            {
                try
                {
                    using (var so = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
                    {
                        so.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(sock));
                        so.Send(System.Text.Encoding.UTF8.GetBytes("{\"command\":[\"set_property\",\"volume\"," + vol.ToString(Inv) + "]}\n{\"command\":[\"set_property\",\"mute\"," + (mute ? "true" : "false") + "]}\n"));
                    }
                }
                catch { }
            });
        }

        public void SelectTabForScreenshot(int i) { SelectTab(i); }

        // ---- Expert Mode: encoder / audio / TS overrides, saved with each memory
        private ExpertParams _expert = new ExpertParams();
        private readonly Dictionary<System.Reflection.PropertyInfo, TextBox> _expertBoxes = new Dictionary<System.Reflection.PropertyInfo, TextBox>();
        private int _expertTab = -1;
        private bool _expertFilling;

        private Control BuildExpertPage()
        {
            var list = new StackPanel { Spacing = 2, Margin = new Thickness(4, 0, 4, 6) };
            var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            Func<string, string, Action, Button> add = (t, tip, act) =>
            {
                var b = LTheme.Button(t); b.Height = 30; b.Padding = new Thickness(10, 0); b.Margin = new Thickness(0, 0, 6, 4);
                ToolTip.SetTip(b, tip);
                b.Click += (s, e) => act();
                buttons.Children.Add(b);
                return b;
            };
            add("FILL FROM CURRENT", "Fill every field with what DATV-TX uses now, to see and change it (not the two bitrates).", () => ExpertSet(ExpertParams.FromCurrent(ReadParams(), _s), "filled with the values in use now"));
            add("SAVE AS DEFAULT", "Keep these values as your default (the default they replace is kept: LOAD PREVIOUS).", ExpertSaveDefault);
            add("LOAD DEFAULT", "Load your saved default.", () => ExpertSet(_s.ExpertDefault, "your default loaded"));
            add("LOAD PREVIOUS", "Load the default you had before the last SAVE AS DEFAULT.", () => ExpertSet(_s.ExpertDefaultPrevious, "the previous default loaded"));
            add("CLEAR ALL", "Blank every field: DATV-TX's own settings and calculations.", () => ExpertSet(new ExpertParams(), "cleared: DATV-TX's own settings"));
            list.Children.Add(buttons);
            var note = LTheme.Label("Blank = as in Settings or calculated. Saved with each memory (SAVE on MEMORIES) and used while Expert Mode is on. FILL FROM CURRENT shows what DATV-TX uses now; the two bitrates stay blank so they keep following the symbol rate (the DVB tab shows them).", 11.5);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 0, 0, 6);
            list.Children.Add(note);

            string lastCat = null;
            foreach (var p in typeof(ExpertParams).GetProperties())
            {
                if (p.PropertyType != typeof(string) || !p.CanWrite) continue;
                var cat = p.GetCustomAttributes(typeof(System.ComponentModel.CategoryAttribute), false).FirstOrDefault() as System.ComponentModel.CategoryAttribute;
                string catName = cat == null ? "" : cat.Category.Substring(cat.Category.IndexOf(' ') + 1);
                if (catName != lastCat)
                {
                    lastCat = catName;
                    var head = LTheme.Label(catName.ToUpperInvariant(), 12, true, LTheme.Text);
                    head.Margin = new Thickness(0, 10, 0, 2);
                    list.Children.Add(head);
                }
                var dn = p.GetCustomAttributes(typeof(System.ComponentModel.DisplayNameAttribute), false).FirstOrDefault() as System.ComponentModel.DisplayNameAttribute;
                var desc = p.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).FirstOrDefault() as System.ComponentModel.DescriptionAttribute;
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*"), MinHeight = 30 };
                var label = LTheme.Label(dn != null ? dn.DisplayName : p.Name, 12.5);
                label.VerticalAlignment = VerticalAlignment.Center;
                var box = LTheme.TextBox();
                box.Watermark = "as in Settings";
                if (desc != null) { ToolTip.SetTip(label, desc.Description); ToolTip.SetTip(box, desc.Description); }
                Grid.SetColumn(box, 1);
                row.Children.Add(label); row.Children.Add(box);
                list.Children.Add(row);
                var prop = p;
                box.TextChanged += (s, e) => { if (_expertFilling) return; prop.SetValue(_expert, box.Text ?? ""); Recalc(); };
                _expertBoxes[p] = box;
            }
            return new ScrollViewer { Content = list };
        }

        private void ExpertSet(ExpertParams x, string what)
        {
            if (x == null) { AppendLog("Expert: no default saved yet (SAVE AS DEFAULT)."); return; }
            _expert = x.Clone();
            FillExpert();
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

        private void FillExpert()
        {
            _expertFilling = true;
            try { foreach (var kv in _expertBoxes) kv.Value.Text = (string)kv.Key.GetValue(_expert) ?? ""; }
            finally { _expertFilling = false; }
        }

        /// <summary>The EXPERT tab shows only with Expert Mode on (Settings).</summary>
        private void ShowExpertTab()
        {
            if (_expertTab < 0 || _expertTab >= _tabButtons.Count) return;
            _tabButtons[_expertTab].IsVisible = _s.ExpertMode;
            if (!_s.ExpertMode && _tabPages[_expertTab].IsVisible) SelectTab(0);
        }

        private static TextBlock GroupTitle(string text)
        {
            var t = LTheme.Label(text, 13, true, LTheme.Text);
            t.Margin = new Thickness(0, 6, 0, 6);
            return t;
        }

        private Control BuildDvbPage()
        {
            var page = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("62,*") };

            var tsBox = BitrateBox("Target TS bitrate", out _lblTs, out _lblTsTitle);
            var vBox = BitrateBox("Video bitrate", out _lblVideo, out _lblVideoTitle);
            tsBox.Margin = new Thickness(0, 0, 10, 6);
            vBox.Margin = new Thickness(10, 0, 0, 6);
            Grid.SetColumn(vBox, 1);
            page.Children.Add(tsBox);
            page.Children.Add(vBox);

            // ---- MODE
            var grid = new LTheme.FieldGrid(120);
            _cmbStandard = LTheme.Combo();
            foreach (var x in new[] { "DVB-S2", "DVB-S" }) _cmbStandard.Items.Add(x);
            _cmbStandard.SelectionChanged += (s, e) => { if (!_loading) RefillFec(); };
            grid.Add("Standard", _cmbStandard);

            _cmbConst = LTheme.Combo();
            foreach (var x in new[] { "QPSK", "8PSK", "16APSK", "32APSK" }) _cmbConst.Items.Add(x);
            _cmbConst.SelectionChanged += (s, e) => { if (!_loading) RefillFec(); if (_numDGain != null) _numDGain.IsEnabled = Constellation() == "qpsk"; };
            grid.Add("Constellation", _cmbConst);

            _cmbSr = LTheme.Edit();
            foreach (int sr in DvbCalc.SymbolRates) _cmbSr.Items.Add(sr.ToString(Inv));
            grid.Add("Symbol rate (KS)", _cmbSr);

            _cmbFec = LTheme.Combo();
            grid.Add("FEC", _cmbFec);

            _cmbFrame = LTheme.Combo();
            foreach (var x in new[] { "Long (64800)", "Short (16200)" }) _cmbFrame.Items.Add(x);
            grid.Add("FEC frame", _cmbFrame);

            _cmbRollOff = LTheme.Combo();
            _cmbRollOff.SelectionChanged += async (s, e) => { if (CanLive()) await Live(() => _tx.SetRollOffAsync(SelectedRollOff()), "Roll-off " + CText(_cmbRollOff)); };
            grid.Add("Roll-off", _cmbRollOff);

            _chkPilots = LTheme.Check("Pilot symbols");
            grid.Add("", _chkPilots);

            _numDGain = new NumericUpDown { Minimum = -20, Maximum = 3, Increment = 0.25m, FormatString = "0.00", Value = 0, Background = LTheme.B(LTheme.Surface2), Foreground = LTheme.B(LTheme.Text), BorderBrush = LTheme.B(LTheme.SoftBorder), CornerRadius = new CornerRadius(LTheme.Radius) };
            _numDGain.ValueChanged += async (s, e) => { if (CanLive()) await Live(() => _tx.SetDigitalGainAsync((double)(_numDGain.Value ?? 0)), "Digital gain " + (_numDGain.Value ?? 0).ToString("0.00", Inv) + " dB"); };
            grid.Add("Digital gain (dB)", _numDGain);

            var mode = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            mode.Children.Add(GroupTitle("MODE"));
            mode.Children.Add(grid.Grid);
            Grid.SetRow(mode, 1);
            page.Children.Add(mode);

            // ---- VIDEO / AUDIO
            var g2 = new LTheme.FieldGrid(110);
            _cmbCodec = LTheme.Combo();
            _btnTestEnc = LTheme.Button("TEST"); _btnTestEnc.Width = 64;
            ToolTip.SetTip(_btnTestEnc, "Try every codec for a few seconds to see which work on this PC (graphics card encoders need the card and a recent driver).");
            _btnTestEnc.Click += async (s, e) => await TestEncoders();
            g2.Add("Codec", Inline(_cmbCodec, _btnTestEnc));
            _cmbPreset = LTheme.Combo();
            foreach (var x in Codecs.QualityChoices()) _cmbPreset.Items.Add(x);
            g2.Add("Picture quality", _cmbPreset);
            ToolTip.SetTip(_cmbPreset, "1 = best picture, but the encoder needs the most CPU. If the log shows fewer frames a second than set, choose a higher number.");
            _cmbSize = LTheme.Edit();
            foreach (var x in new[] { "320x180", "640x360", "960x540", "1280x720", "1920x1080", "2560x1440" }) _cmbSize.Items.Add(x);
            g2.Add("Image size", _cmbSize);
            _cmbFps = LTheme.Edit();
            foreach (var x in new[] { "10", "12.5", "15", "20", "25", "30", "48", "50", "60" }) _cmbFps.Items.Add(x);
            g2.Add("Frame rate", _cmbFps);
            _chkSmooth = LTheme.Check("Smooth motion at 10 fps and below");
            g2.Add("", _chkSmooth);
            _cmbChannels = LTheme.Combo();
            foreach (var x in new[] { "Mono", "Stereo", "5.1", "No sound" }) _cmbChannels.Items.Add(x); // 7.1 AAC can't be carried in a DVB TS
            g2.Add("Audio", _cmbChannels);
            _cmbAbr = LTheme.Combo();
            foreach (var x in new[] { "8", "16", "32", "48", "64", "96", "128", "192", "256" }) _cmbAbr.Items.Add(x);
            g2.Add("Audio kbit/s", _cmbAbr);
            _audioMeter = new AudioMeterView();
            g2.Add("Audio peak", _audioMeter, 28);
            g2.Add("Lip sync", BuildLipSync());

            var av = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            av.Children.Add(GroupTitle("VIDEO / AUDIO"));
            av.Children.Add(g2.Grid);
            Grid.SetRow(av, 1); Grid.SetColumn(av, 1);
            page.Children.Add(av);

            _cmbSr.SelectionChanged += (o, e) => NarrowProfile();
            _cmbSr.Box.LostFocus += (o, e) => NarrowProfile();
            _cmbChannels.SelectionChanged += (o, e) => { if (_cmbChannels.SelectedIndex >= 0 && _cmbChannels.SelectedIndex < 3) _channelsBeforeNoSound = new[] { 1, 2, 6 }[_cmbChannels.SelectedIndex]; };
            foreach (var c in new Control[] { _cmbStandard, _cmbConst, _cmbSr, _cmbFec, _cmbFrame, _chkPilots, _chkSmooth, _cmbCodec, _cmbPreset, _cmbSize, _cmbFps, _cmbChannels, _cmbAbr })
                HookRecalc(c);
            _lockWhileRunning.AddRange(new Control[] { _cmbStandard, _cmbConst, _cmbSr, _cmbFec, _cmbFrame, _chkPilots, _chkSmooth, _cmbCodec, _cmbPreset, _cmbSize, _cmbFps, _cmbChannels, _cmbAbr });
            return new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }

        private static Control BitrateBox(string title, out TextBlock value, out TextBlock titleLabel)
        {
            titleLabel = LTheme.Label(title, 11.5);
            titleLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            titleLabel.TextWrapping = TextWrapping.NoWrap;
            value = LTheme.Label("", 16, true, LTheme.Text);
            value.HorizontalAlignment = HorizontalAlignment.Center;
            var box = new Border { Background = LTheme.B(LTheme.Surface2), CornerRadius = new CornerRadius(LTheme.Radius), BorderBrush = LTheme.B(LTheme.SoftBorder), BorderThickness = new Thickness(1), Child = value, Height = 36, Margin = new Thickness(0, 4, 0, 0) };
            var sp = new StackPanel();
            sp.Children.Add(titleLabel);
            sp.Children.Add(box);
            return sp;
        }

        private Control BuildSourcePage()
        {
            var grid = new LTheme.FieldGrid(130);
            _cmbInput = LTheme.Combo();
            foreach (var x in new[] { "Capture device (OBS Virtual Camera / camera)", "Network UDP", "Network RTMP", "Video file", "Sync test card (callsign, A/V timing)", "Test card (callsign, clock, tune)", "Network SRT", "Network URL (IP camera: RTSP / HTTP / HTTPS / RTP)", "Pictures (JPG / PNG / BMP slideshow with banner)" }) _cmbInput.Items.Add(x);
            _cmbInput.SelectionChanged += (s, e) => UpdateInputVisibility();
            grid.Add("Input", _cmbInput);

            _txtNetUrl = LTheme.TextBox();
            _txtNetUrl.TextChanged += (s, e) =>
            {
                var t = (InputType)Math.Max(0, _cmbInput.SelectedIndex);
                if (!_loading && NetworkSource.IsNetwork(t)) NetworkSource.Set(_s, t, _txtNetUrl.Text);
            };
            _txtNetUrl.LostFocus += (s, e) => SaveSettings();
            grid.Add("Network address", _txtNetUrl);
            _chkPass = LTheme.Check("Pass-through: send as it comes, no second encode (OBS)");
            ToolTip.SetTip(_chkPass, "Copies the picture and sound as the sender made them, with no second encode: better picture, less delay, much less CPU. DATV-TX only re-packs the stream to the channel rate. The sender must keep its bitrate inside the channel: the DVB summary and the log at START say what to set in OBS (HELP → OBS).");
            grid.Add("", _chkPass);
            HookRecalc(_chkPass);

            _cmbVideo = LTheme.Edit();
            _btnRefresh = LTheme.Button("↻"); _btnRefresh.Width = 34;
            _btnRefresh.Click += async (s, e) => await RefreshDevicesAsync();
            grid.Add("Video device", Inline(_cmbVideo, _btnRefresh));

            _cmbAudio = LTheme.Edit();
            grid.Add("Audio device", _cmbAudio);

            _txtFile = LTheme.TextBox();
            _btnBrowse = LTheme.Button("…"); _btnBrowse.Width = 34;
            _btnBrowse.Click += async (s, e) => await BrowseFile();
            grid.Add("File / pictures", Inline(_txtFile, _btnBrowse));

            _txtPicAudio = LTheme.TextBox();
            _btnPicAudio = LTheme.Button("…"); _btnPicAudio.Width = 34;
            _btnPicAudio.Click += async (s, e) => await BrowsePictureAudio();
            grid.Add("Sound file (pictures)", Inline(_txtPicAudio, _btnPicAudio));

            var hint = LTheme.Label(
                "OBS: install v4l2loopback (sudo apt install v4l2loopback-dkms), then Tools → Start Virtual Camera and choose \"OBS Virtual Camera\" here.\n" +
                "Audio: pick a microphone, or a \"Monitor of …\" source to send what the PC is playing (OBS monitoring, a browser).\n" +
                "Press ↻ after plugging in a device. The file loop and RTMP listen are in Settings → Input.", 11.5);
            hint.Margin = new Thickness(0, 12, 0, 0);
            hint.TextWrapping = TextWrapping.Wrap;
            _lblNetHint = hint;
            _defaultSourceHint = hint.Text;

            var page = new StackPanel();
            page.Children.Add(GroupTitle("INPUT"));
            page.Children.Add(grid.Grid);
            page.Children.Add(hint);
            _lockWhileRunning.AddRange(new Control[] { _cmbInput, _cmbVideo, _cmbAudio, _btnRefresh, _txtFile, _btnBrowse, _txtNetUrl, _chkPass, _txtPicAudio, _btnPicAudio });
            return page;
        }

        private static Control Inline(Control main, Control side)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,Auto") };
            Grid.SetColumn(side, 2);
            g.Children.Add(main);
            g.Children.Add(side);
            return g;
        }

        /// <summary>RADIOS: saved radios, each with its own hardware settings. Memories remember their radio.</summary>
        private Control BuildRadiosPage()
        {
            _lstRadio = new ListBox { Background = LTheme.B(LTheme.Surface2), Foreground = LTheme.B(LTheme.Text), CornerRadius = new CornerRadius(LTheme.Radius) };
            _lstRadio.ItemTemplate = new FuncDataTemplate<RadioProfile>((r, ns) =>
            {
                var sp = new StackPanel { Margin = new Thickness(2, 1) };
                if (r == null) return sp;
                bool active = r.Id == _s.ActiveRadioId;
                sp.Children.Add(LTheme.Label((active ? "\u25CF  " : "") + r.Name + (active ? "   (in use)" : ""), 13.5, true, active ? LTheme.Green : LTheme.Text));
                sp.Children.Add(LTheme.Label(RadioProfiles.Describe(r), 11.5));
                return sp;
            });
            _lstRadio.DoubleTapped += async (s, e) => await EditRadio();
            _lstRadio.SelectionChanged += (s, e) => { var r = _lstRadio.SelectedItem as RadioProfile; if (r != null) _txtRadioName.Text = r.Name; };

            _txtRadioName = LTheme.TextBox();
            var use = LTheme.Button("USE", true);
            var add = LTheme.Button("NEW");
            var edit = LTheme.Button("EDIT");
            var ren = LTheme.Button("RENAME");
            var del = LTheme.Button("DELETE");
            use.Click += (s, e) => UseRadio(_lstRadio.SelectedItem as RadioProfile);
            add.Click += async (s, e) => await NewRadio();
            edit.Click += async (s, e) => await EditRadio();
            ren.Click += (s, e) => RenameRadio();
            del.Click += async (s, e) => await DeleteRadio();
            var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,76,76,76,76,76"), Height = 38, Margin = new Thickness(0, 8, 0, 0) };
            int col = 0;
            foreach (Control c in new Control[] { _txtRadioName, use, add, edit, ren, del })
            {
                c.Margin = new Thickness(0, 2, col == 5 ? 0 : 6, 2);
                Grid.SetColumn(c, col++);
                bar.Children.Add(c);
            }

            var hint = LTheme.Label("Each radio keeps its own hardware settings. USE (or recall a memory saved with it) to switch; double-click or EDIT to change its settings.", 11.5);
            hint.TextWrapping = TextWrapping.Wrap;
            var top = new StackPanel();
            top.Children.Add(GroupTitle("RADIOS"));
            top.Children.Add(hint);
            var dock = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bar, Dock.Bottom);
            dock.Children.Add(top);
            dock.Children.Add(bar);
            dock.Children.Add(_lstRadio);
            _lstRadio.Margin = new Thickness(0, 8, 0, 0);
            _lockWhileRunning.Add(use);
            _lockWhileRunning.Add(del);
            RefreshRadios();
            return dock;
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
        }

        /// <summary>NEW: a copy of the radio in use, opened for editing.</summary>
        private async Task NewRadio()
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
            if (!await EditRadio(r, true)) { _s.Radios.Remove(r); SaveSettings(); RefreshRadios(); }
        }

        private Task<bool> EditRadio() { return EditRadio(_lstRadio.SelectedItem as RadioProfile, false); }

        /// <summary>Opens the radio's own settings (only the hardware categories). True if saved.</summary>
        private async Task<bool> EditRadio(RadioProfile r, bool isNew)
        {
            if (r == null) { AppendLog("Select a radio first."); return false; }
            bool active = r.Id == _s.ActiveRadioId;
            if (active && _running) { AppendLog("Stop transmitting before changing the radio in use."); return false; }
            var work = _s.Clone();
            RadioProfiles.Apply(r, work);
            var current = ReadParams();
            var w = new SettingsWindow(work, active ? _tx : null, RadioProfiles.IsRadioCategory, "Radio: " + r.Name);
            if (!await w.ShowDialog<bool>(this)) return false;
            RadioProfiles.Capture(w.Result, r);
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

        private async Task DeleteRadio()
        {
            var r = _lstRadio.SelectedItem as RadioProfile;
            if (r == null) return;
            if (r.Id == _s.ActiveRadioId) { AppendLog("That radio is in use: USE another one first."); return; }
            if (!await Dialogs.Show(this, "Delete radio \"" + r.Name + "\"? Memories saved with it will use whichever radio is selected.", true)) return;
            _s.Radios.Remove(r);
            foreach (var m in _s.Memories) if (m != null && m.RadioId == r.Id) m.RadioId = "";
            SaveSettings();
            RefreshRadios(); RefreshMemories();
        }

        private Control BuildMemoriesPage()
        {
            _lstMem = new ListBox { Background = LTheme.B(LTheme.Surface2), Foreground = LTheme.B(LTheme.Text), CornerRadius = new CornerRadius(LTheme.Radius) };
            _lstMem.ItemTemplate = new FuncDataTemplate<TxMemory>((m, ns) =>
            {
                var sp = new StackPanel { Margin = new Thickness(2, 1) };
                if (m == null) return sp;
                sp.Children.Add(LTheme.Label(m.Name, 13.5, true, LTheme.Text));
                var p = m.Params;
                string detail = p == null ? "" : string.Format(Inv, "{0:0.00} MHz   {1} {2}  {3} KS  FEC {4}   {5}  {6}  {7:0.##} fps   {8:0.##} dB",
                    p.TxFrequencyMHz, p.DvbS2 ? "DVB-S2" : "DVB-S", p.Constellation.ToUpperInvariant(), p.SymbolRateKs, p.Fec, p.Codec, p.ImageSize, p.Fps, p.GainDb);
                string radio = RadioName(m.RadioId);
                if (radio.Length > 0) detail = radio + "   " + detail;
                sp.Children.Add(LTheme.Label(detail, 11.5));
                return sp;
            });
            _lstMem.DoubleTapped += (s, e) => RecallMemory();
            _lstMem.SelectionChanged += (s, e) => { var m = _lstMem.SelectedItem as TxMemory; if (m != null) _txtMemName.Text = m.Name; };

            _txtMemName = LTheme.TextBox();
            var recall = LTheme.Button("RECALL", true);
            var store = LTheme.Button("STORE NEW");
            var over = LTheme.Button("OVERWRITE");
            var del = LTheme.Button("DELETE");
            recall.Click += (s, e) => RecallMemory();
            store.Click += (s, e) => StoreMemory(false);
            over.Click += (s, e) => StoreMemory(true);
            del.Click += async (s, e) => await DeleteMemory();
            var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,96,96,96,96"), Height = 38, Margin = new Thickness(0, 8, 0, 0) };
            int col = 0;
            foreach (Control c in new Control[] { _txtMemName, recall, store, over, del })
            {
                c.Margin = new Thickness(0, 2, col == 4 ? 0 : 6, 2);
                Grid.SetColumn(c, col++);
                bar.Children.Add(c);
            }

            var hint = LTheme.Label("Name a set-up and press STORE NEW. Double-click or RECALL to load it (frequency, mode, SR, FEC, codec, power).", 11.5);
            var top = new StackPanel();
            top.Children.Add(GroupTitle("MEMORIES"));
            top.Children.Add(hint);
            var dock = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bar, Dock.Bottom);
            dock.Children.Add(top);
            dock.Children.Add(bar);
            dock.Children.Add(_lstMem);
            _lstMem.Margin = new Thickness(0, 8, 0, 0);
            _lockWhileRunning.Add(recall);
            return dock;
        }


        private static readonly string[] OutputChannels = { "relay1", "relay2", "relay3", "relay4", "relay5", "relay6", "relay7", "relay8", "ard2", "ard3", "ard4", "ard5", "tas1", "tas2", "tas3", "tas4" };

        // ================================================================== EIT tab (programme guide)

        private TextBox _txtEitTitle, _txtEitText, _txtEitVars;
        private CheckBox _chkEit;
        private ComboBox _cmbEitSaved;
        private TextBlock _lblEitPreview, _lblEitSent;
        private DispatcherTimer _eitTimer;
        private int _eitTab;
        private Control _eitPage;

        /// <summary>EIT: the programme guide text sent in the stream, with %NAME% variables and saved texts (idea from DG7NDV).</summary>
        private Control BuildEitPage()
        {
            var top = new LTheme.FieldGrid(110);
            _chkEit = LTheme.Check("Send the guide in the stream (title, text and the time)");
            _chkEit.IsChecked = _s.EitEnabled;
            _chkEit.IsCheckedChanged += (o, e) => { _s.EitEnabled = _chkEit.IsChecked == true; SaveSettings(); _c.SetGuide(_s.EitTitle, _s.EitText); UpdateEitPreview(); ShowGuideState(); };
            top.Add("", _chkEit);

            _txtEitTitle = LTheme.TextBox();
            _txtEitTitle.Text = _s.EitTitle ?? "";
            _txtEitTitle.TextChanged += (o, e) => UpdateEitPreview();
            top.Add("Title", _txtEitTitle);

            _txtEitText = LTheme.TextBox();
            _txtEitText.AcceptsReturn = true; _txtEitText.TextWrapping = TextWrapping.Wrap; _txtEitText.MaxLength = EitInserter.MaxText;
            _txtEitText.Height = 84; _txtEitText.VerticalContentAlignment = VerticalAlignment.Top;
            _txtEitText.Text = _s.EitText ?? "";
            _txtEitText.TextChanged += (o, e) => UpdateEitPreview();
            _txtEitText.LostFocus += (o, e) => _eitCaret = _txtEitText.CaretIndex;
            top.Add("Text", _txtEitText, 92);

            var send = LTheme.Button("SEND / UPDATE", true); send.Width = 140;
            var clear = LTheme.Button("CLEAR"); clear.Width = 90; clear.Margin = new Thickness(6, 0, 0, 0);
            send.Click += (o, e) => SendEit();
            clear.Click += (o, e) => { _txtEitTitle.Text = ""; _txtEitText.Text = ""; SendEit(); };
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            btns.Children.Add(send); btns.Children.Add(clear);
            top.Add("", btns, 40);

            _lblEitPreview = LTheme.Label("", 12);
            _lblEitPreview.TextTrimming = TextTrimming.CharacterEllipsis; _lblEitPreview.VerticalAlignment = VerticalAlignment.Center;
            top.Add("Goes out as", _lblEitPreview, 28);
            _lblEitSent = LTheme.Label("", 11.5, false, LTheme.Muted);
            _lblEitSent.VerticalAlignment = VerticalAlignment.Center;
            top.Add("", _lblEitSent, 24);

            _cmbEitSaved = LTheme.Combo();
            var save = LTheme.Button("SAVE TEXT"); save.Width = 100; save.Margin = new Thickness(6, 0, 0, 0);
            var remove = LTheme.Button("REMOVE"); remove.Width = 90; remove.Margin = new Thickness(6, 0, 0, 0);
            save.Click += (o, e) =>
            {
                string txt = (_txtEitText.Text ?? "").Trim();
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
            _cmbEitSaved.SelectionChanged += (o, e) => { var sel = _cmbEitSaved.SelectedItem as string; if (sel != null) _txtEitText.Text = sel; };
            var savedRow = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(remove, Dock.Right); DockPanel.SetDock(save, Dock.Right);
            savedRow.Children.Add(remove); savedRow.Children.Add(save); savedRow.Children.Add(_cmbEitSaved);
            _cmbEitSaved.HorizontalAlignment = HorizontalAlignment.Stretch;
            top.Add("Saved texts", savedRow);
            FillEitSaved(null);

            var hint = LTheme.Label("Variables (in % signs, refreshed every 10 s on air) - click one to put it in the text. The guide isn't in the picture: receivers show it (DATV-OT in its PIDs tab, OpenTuner as TELE, set-top boxes in their guide). It needs a radio fed over UDP (Pluto, Tezuka, Portsdown).", 11, false, LTheme.Muted);
            hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(0, 8, 0, 4);
            _txtEitVars = new TextBox { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("monospace"), FontSize = 11.5,
                                        Background = LTheme.B(LTheme.Surface2), Foreground = LTheme.B(LTheme.Muted), BorderThickness = new Thickness(0), MinHeight = 200 };

            _txtEitVars.Cursor = new Cursor(StandardCursorType.Hand);
            // DG7NDV: click a variable to put it in the text (the read-only box handles the click itself, so listen to handled events too)
            _txtEitVars.AddHandler(InputElement.PointerReleasedEvent, (o, e) => Dispatcher.UIThread.Post(InsertEitVariable),
                Avalonia.Interactivity.RoutingStrategies.Bubble, true);

            var page = new StackPanel();
            page.Children.Add(GroupTitle("PROGRAMME GUIDE (EIT)"));
            page.Children.Add(top.Grid);
            page.Children.Add(hint);
            page.Children.Add(_txtEitVars);
            var sv = new ScrollViewer { Content = page };
            _eitPage = sv;

            _eitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _eitTimer.Tick += (o, e) => { if (sv.IsEffectivelyVisible) UpdateEitPreview(); };
            _eitTimer.Start();
            UpdateEitPreview();
            return sv;
        }

        private int _eitCaret = -1;

        /// <summary>Puts the variable on the clicked line of the list into the guide text, where its cursor was.</summary>
        private void InsertEitVariable()
        {
            string all = _txtEitVars.Text ?? "";
            if (_txtEitVars.SelectionEnd != _txtEitVars.SelectionStart) return;   // selecting text to copy
            int at = Math.Max(0, Math.Min(all.Length, _txtEitVars.CaretIndex));
            int a = all.LastIndexOf('\n', Math.Max(0, at - 1)); a = at == 0 ? 0 : a + 1;
            int b = all.IndexOf('\n', a); if (b < 0) b = all.Length;
            var m = System.Text.RegularExpressions.Regex.Match(all.Substring(a, b - a), @"^%[A-Z]+%");
            if (!m.Success) return;
            string t = _txtEitText.Text ?? "";
            if (t.Length + m.Value.Length > EitInserter.MaxText) return;
            int pos = _eitCaret >= 0 && _eitCaret <= t.Length ? _eitCaret : t.Length;
            _txtEitText.Text = t.Insert(pos, m.Value);
            _eitCaret = pos + m.Value.Length;
            _txtEitText.CaretIndex = _eitCaret;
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
            _c.SetGuide(_txtEitTitle.Text ?? "", _txtEitText.Text ?? "");
            SaveSettings();
            _lblEitSent.Text = _c.EitWanted ? "Sent " + DateTime.Now.ToString("HH:mm:ss", Inv) + (_running ? "" : " (goes out with START)") : "Guide off";
            AppendLog(_c.EitWanted ? "Guide: " + _c.GuideTextNow() : "Guide off.");
            UpdateEitPreview();
            ShowGuideState();
        }

        private void UpdateEitPreview()
        {
            if (_lblEitPreview == null) return;
            var ctx = _c.GuideContext();
            string tt = (_txtEitTitle.Text ?? "").Trim();
            string title = tt.Length == 0 ? (_s.Callsign ?? "").Trim().ToUpperInvariant() : EitVariables.Expand(tt, ctx);
            string text = EitVariables.Expand(_txtEitText.Text ?? "", ctx).Replace("\r", "").Replace("\n", " / ");
            _lblEitPreview.Text = _chkEit.IsChecked != true ? "(guide off)" : (title + (text.Length > 0 ? "  -  " + text : ""));
            var sb = new System.Text.StringBuilder();
            foreach (var v in EitVariables.All(ctx)) sb.AppendLine(string.Format(Inv, "{0,-10} {1,-24} {2}", "%" + v.Item1 + "%", v.Item3, v.Item2));
            string vars = sb.ToString();
            if (_txtEitVars.Text != vars) _txtEitVars.Text = vars;
        }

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
            var top = new LTheme.FieldGrid(130);
            var delay = new NumericUpDown { Minimum = 0, Maximum = 120, Increment = 0.5m, FormatString = "0.0", Value = (decimal)Math.Max(0, Math.Min(120, _s.OutputDelaySeconds)),
                                            Background = LTheme.B(LTheme.Surface2), Foreground = LTheme.B(LTheme.Text), BorderBrush = LTheme.B(LTheme.SoftBorder), CornerRadius = new CornerRadius(LTheme.Radius), Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
            delay.ValueChanged += (o, e) => { _s.OutputDelaySeconds = (double)(delay.Value ?? 0); SaveSettings(); };
            top.Add("Delay (s)", delay);

            var port = LTheme.Edit();
            port.Items.Add("");
            try { foreach (var n in System.IO.Ports.SerialPort.GetPortNames()) port.Items.Add(n); } catch { }
            port.Text = _s.ArduinoPort ?? "";
            port.TextChanged += (o, e) =>
            {
                if ((_s.ArduinoPort ?? "") == (port.Text ?? "").Trim()) return;
                _s.ArduinoPort = (port.Text ?? "").Trim();
                SaveSettings();
                if (!_running) Outputs.Reset();
            };
            top.Add("Arduino port", port);

            var tas = LTheme.TextBox();
            tas.Text = _s.TasmotaDevices ?? "";
            ToolTip.SetTip(tas, "Up to 4 Tasmota relays / smart plugs, comma separated: IP, or IP:relay for multi-relay boards. They are Tasmota 1-4 below.");
            tas.LostFocus += (o, e) =>
            {
                if ((_s.TasmotaDevices ?? "") == (tas.Text ?? "").Trim()) return;
                _s.TasmotaDevices = (tas.Text ?? "").Trim(); SaveSettings();
                if (!_running) Outputs.Reset();
            };
            top.Add("Tasmota devices", tas);

            var pa = LTheme.Combo();
            foreach (var x in new[] { "none", "Tasmota 1", "Tasmota 2", "Tasmota 3", "Tasmota 4" }) pa.Items.Add(x);
            pa.SelectedIndex = Math.Max(0, Math.Min(4, _s.PaTasmota));
            pa.SelectionChanged += (o, e) => { _s.PaTasmota = Math.Max(0, pa.SelectedIndex); SaveSettings(); };
            ToolTip.SetTip(pa, "Which Tasmota the PA button in the TRANSMIT panel switches; a plug with energy monitoring also shows power and voltage there.");
            top.Add("PA button", pa);

            var table = LTheme.TextBox();
            table.Text = _s.PaPowerTable ?? "";
            ToolTip.SetTip(table, "For the guide variable %TXPOWER% (idea from DG7NDV): 1 to 3 pairs \"PA plug watts=transmit watts\", e.g. 20=1.5; 45=8; 70=20. Blank: %TXPOWER% shows the plug's watts.");
            table.LostFocus += (o, e) => { if ((_s.PaPowerTable ?? "") != (table.Text ?? "").Trim()) { _s.PaPowerTable = (table.Text ?? "").Trim(); SaveSettings(); } };
            top.Add("PA power table", table);

            var confirm = LTheme.Check("PTT waits for Tasmota outputs ticked for PTT to say ON (no answer = no transmit)");
            confirm.IsChecked = _s.PttConfirmTasmota;
            confirm.IsCheckedChanged += (o, e) => { _s.PttConfirmTasmota = confirm.IsChecked == true; SaveSettings(); };
            ToolTip.SetTip(confirm, "Idea from DG7NDV: a Tasmota relay or PA plug ticked under PTT is switched first, and the radio only goes on air once it reports ON (up to 3 s).");
            top.Add("", confirm);

            var hw = LTheme.Label("Press CHECK to look for a USB relay board.", 11.5, false, LTheme.Muted);
            hw.VerticalAlignment = VerticalAlignment.Center;
            var check = LTheme.Button("CHECK"); check.Width = 80;
            check.Click += (o, e) => { hw.Text = DatvTx.Core.Outputs.OutputController.DescribeHardware(); };
            top.Add("Hardware", Inline(hw, check));

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("130,96,96,96"), Margin = new Thickness(0, 8, 0, 0) };
            Action<Control, int, int> put = (c, r, col) => { Grid.SetRow(c, r); Grid.SetColumn(c, col); grid.Children.Add(c); };
            grid.RowDefinitions.Add(new RowDefinition(24, GridUnitType.Pixel));
            string[] heads = { "OUTPUT", "START", "DELAYED", "PTT" };
            for (int c = 0; c < 4; c++) put(LTheme.Label(heads[c], 11.5, true, LTheme.Muted), 0, c);
            int row = 1;
            foreach (var ch0 in OutputChannels)
            {
                grid.RowDefinitions.Add(new RowDefinition(30, GridUnitType.Pixel));
                string ch = ch0;
                var rule = Rule(ch);
                var name = LTheme.Label(DatvTx.Core.Outputs.OutputController.Name(ch).Replace("relay", "Relay"), 12.5);
                name.VerticalAlignment = VerticalAlignment.Center;
                put(name, row, 0);
                for (int c = 0; c < 3; c++)
                {
                    int which = c;
                    var cb = LTheme.Check("");
                    cb.IsChecked = which == 0 ? rule.Start : which == 1 ? rule.Delayed : rule.Ptt;
                    cb.IsCheckedChanged += (o, e) =>
                    {
                        bool v = cb.IsChecked == true;
                        var rr = Rule(ch);   // _s is replaced when Settings is saved
                        if (which == 0) rr.Start = v; else if (which == 1) rr.Delayed = v; else rr.Ptt = v;
                        SaveSettings();
                        if (!_running) Outputs.Reset();
                    };
                    put(cb, row, c + 1);
                }
                row++;
            }

            var note = LTheme.Label(
                "Each output is on while any ticked condition holds: START (from START to STOP), DELAYED (from START + the delay, e.g. a PA after the relays " +
                "have changed over) and PTT. At STOP the PTT and DELAYED outputs go off first, the START outputs a second later; all go off when DATV-TX closes.\n" +
                "Relays: USB HID relay boards (USBRelay1/2/4/8); Linux needs a udev rule for access (see HELP). Arduino: load Arduino/DATV-TX-Outputs/DATV-TX-Outputs.ino " +
                "from the program folder; D2-D5 go off by themselves if DATV-TX stops talking to it. A Pluto with F5OEO firmware switches its GPO0 pin with PTT on its own.\n" +
                "Tasmota: Wi-Fi relays and smart plugs with Tasmota firmware, switched over the network (a password goes in Settings → Remote control).", 11);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 10, 0, 0);

            var page = new StackPanel();
            page.Children.Add(GroupTitle("AMPLIFIER / RELAY OUTPUTS"));
            page.Children.Add(top.Grid);
            page.Children.Add(grid);
            page.Children.Add(note);
            return new ScrollViewer { Content = page };
        }

        private Control BuildStatusPage()
        {
            _lblStatus = new TextBlock { Text = "No radio status yet.", FontFamily = LTheme.Mono, FontSize = 12, Foreground = LTheme.B(LTheme.Muted) };
            var logBtn = LTheme.Button("OPEN LOG FOLDER");
            logBtn.Height = 30;
            logBtn.Click += (o, e) => { try { Directory.CreateDirectory(LogFolder); OpenUrl(LogFolder); } catch { } };
            var dock = new DockPanel();
            var title = GroupTitle("RADIO / MODULATOR STATUS");
            DockPanel.SetDock(title, Dock.Top);
            DockPanel.SetDock(logBtn, Dock.Bottom);
            dock.Children.Add(title);
            dock.Children.Add(logBtn);
            dock.Children.Add(new ScrollViewer { Content = _lblStatus });
            return dock;
        }

        // ------------------------------------------------------------------ transmit column

        private Control BuildTransmitColumn()
        {
            var stack = new StackPanel();

            var freqLabel = LTheme.Label("FREQUENCY MHz", 11.5, true);
            freqLabel.Margin = new Thickness(0, 0, 0, 2);
            stack.Children.Add(freqLabel);

            _cmbFreq = LTheme.Edit();
            _cmbFreq.Box.FontSize = 20;
            _cmbFreq.Box.FontWeight = FontWeight.SemiBold;
            _cmbFreq.Height = 40;
            for (int i = 0; i < 28; i++) _cmbFreq.Items.Add((2403.25 + i * 0.25).ToString("0.00", Inv));
            _cmbFreq.SelectionChanged += (s, e) => { if (!_loading) UI(async () => await FrequencyCommitted()); };
            _cmbFreq.Box.KeyDown += async (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; await FrequencyCommitted(); } };
            _cmbFreq.Box.LostFocus += async (s, e) => await FrequencyCommitted();
            stack.Children.Add(_cmbFreq);

            _lblDownlink = LTheme.Label("", 12);
            _lblDownlink.VerticalAlignment = VerticalAlignment.Center;
            // Fine tune (kHz) beside the downlink: sent live, saved
            _numFine = new NumericUpDown { Minimum = -(decimal)TxController.MaxFineTuneKHz, Maximum = (decimal)TxController.MaxFineTuneKHz, Increment = 0.1m, FormatString = "0.0", Width = 130, Height = 30, MinHeight = 30, FontSize = 12,
                ButtonSpinnerLocation = Location.Right, VerticalAlignment = VerticalAlignment.Center,
                Background = LTheme.B(LTheme.Surface2), Foreground = LTheme.B(LTheme.Text), BorderBrush = LTheme.B(LTheme.SoftBorder), CornerRadius = new CornerRadius(LTheme.Radius) };
            _fineLoading = true; _numFine.Value = (decimal)Math.Max(-TxController.MaxFineTuneKHz, Math.Min(TxController.MaxFineTuneKHz, _s.FineTuneKHz)); _fineLoading = false;
            ToolTip.SetTip(_numFine, "Fine tune in kHz, added to the TX frequency (live while transmitting). 0 = off.");
            _fineTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _fineTimer.Tick += async (s, e) => { _fineTimer.Stop(); await _c.FineTuneCommitted((double)(_numFine.Value ?? 0)); double ff = FirstNumber(CText(_cmbFreq), 0); if (ff >= 70) UpdateDownlink(ff); };
            _numFine.ValueChanged += (s, e) => { if (_fineLoading) return; _fineTimer.Stop(); _fineTimer.Start(); };
            _lblDownlink.Margin = new Thickness(0, 4, 0, 2);
            stack.Children.Add(_lblDownlink);
            var fineLbl = LTheme.Label("Fine tune (kHz)", 11.5);
            fineLbl.VerticalAlignment = VerticalAlignment.Center;
            var fineRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4), LastChildFill = true };
            DockPanel.SetDock(_numFine, Dock.Right);
            fineRow.Children.Add(_numFine); fineRow.Children.Add(fineLbl);
            stack.Children.Add(fineRow);

            _lblDbb = LTheme.Label("", 13.5, true);
            _dbbBox = new Border { Background = LTheme.B(LTheme.Surface2), CornerRadius = new CornerRadius(LTheme.Radius), BorderBrush = LTheme.B(LTheme.SoftBorder), BorderThickness = new Thickness(1), Padding = new Thickness(6, 4), Child = _lblDbb, Margin = new Thickness(0, 2, 0, 6) };
            _btnLevel = LTheme.Button("LEVEL"); _btnLevel.Width = 70; _btnLevel.Margin = new Thickness(6, 2, 0, 6);
            ToolTip.SetTip(_btnLevel, "Bring the signal to the level target against the beacon (Settings → Station → Level target) and hold it there while on air.");
            _btnLevel.Click += (s, e) => { _c.SetLevel(!_c.LevelOn); UpdateLevelButton(); };
            var dbbRow = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_btnLevel, Dock.Right);
            dbbRow.Children.Add(_btnLevel); dbbRow.Children.Add(_dbbBox);
            stack.Children.Add(dbbRow);

            stack.Children.Add(LTheme.Label("TRANSMISSION", 11.5, true));
            _light = new TrafficLightView { Margin = new Thickness(0, 4, 0, 0), Height = 52, ShowWarningText = false };
            stack.Children.Add(_light);
            // audio level between the traffic light and the encoder figures; the warning goes under it
            _txMeter = new AudioMeterView { Compact = true, Margin = new Thickness(0, 6, 0, 4) };
            stack.Children.Add(_txMeter);
            _lblWarn = LTheme.Label("", 11.5, false, LTheme.Amber);
            _lblWarn.MinHeight = 18;
            _lblWarn.TextTrimming = TextTrimming.CharacterEllipsis;
            stack.Children.Add(_lblWarn);

            _lblStats = LTheme.Label("", 11.5);
            _lblStats.MinHeight = 22;
            _lblStats.TextWrapping = TextWrapping.NoWrap;
            _lblStats.TextTrimming = TextTrimming.CharacterEllipsis;
            stack.Children.Add(_lblStats);
            _lblHealth = LTheme.Label("", 11.5);
            _lblHealth.TextWrapping = TextWrapping.NoWrap;
            _lblHealth.TextTrimming = TextTrimming.CharacterEllipsis;
            stack.Children.Add(_lblHealth);
            _btnPa = LTheme.Button("PA"); _btnPa.Width = 96;
            ToolTip.SetTip(_btnPa, "Switch the PA's Tasmota plug / relay on or off by hand (OUTPUTS tab).");
            _btnPa.Click += async (s, e) => await _c.PaToggleAsync();
            _lblPa = LTheme.Label("", 13, true);
            _lblPa.VerticalAlignment = VerticalAlignment.Center; _lblPa.Margin = new Thickness(10, 0, 0, 0);
            _paRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4), IsVisible = false };
            _paRow.Children.Add(_btnPa); _paRow.Children.Add(_lblPa);
            stack.Children.Add(_paRow);

            _btnStart = LTheme.Button("START", true);
            _btnStart.FontSize = 17; _btnStart.Height = 46; _btnStart.Margin = new Thickness(0, 4);
            _btnStart.Click += async (s, e) => await StartStopAsync();
            stack.Children.Add(_btnStart);

            _btnPtt = LTheme.Button("PTT");
            _btnPtt.FontSize = 17; _btnPtt.Height = 46; _btnPtt.Margin = new Thickness(0, 4);
            _btnPtt.Click += async (s, e) => await TogglePttAsync();
            stack.Children.Add(_btnPtt);

            _btnMonitor = LTheme.Button("MONITOR STREAM");
            _btnMonitor.Height = 32; _btnMonitor.Margin = new Thickness(0, 4);
            _btnMonitor.Click += (s, e) => OpenMonitor();
            stack.Children.Add(_btnMonitor);

            _lblSummary = LTheme.Label("", 11.5);
            _lblSummary.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(_lblSummary);

            // power slider (DATV-Easy style)
            _trkPower = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = -200, Maximum = 0,
                TickFrequency = 20, SmallChange = 1, LargeChange = 4,
                TickPlacement = TickPlacement.Outside,
                IsSnapToTickEnabled = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            // One 0.25 dB step per wheel notch (Shift: 1 dB).
            _trkPower.AddHandler(PointerWheelChangedEvent, (s, e) =>
            {
                e.Handled = true;
                int notches = Math.Sign(e.Delta.Y);
                if (notches == 0) return;
                int step = (e.KeyModifiers & KeyModifiers.Shift) != 0 ? 4 : 1;
                _trkPower.Value = Math.Max(_trkPower.Minimum, Math.Min(_trkPower.Maximum, Math.Round(_trkPower.Value) + notches * step));
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble);
            _trkPower.PropertyChanged += (s, e) =>
            {
                if (e.Property != RangeBase.ValueProperty) return;
                double snapped = Math.Round(_trkPower.Value);
                if (snapped != _trkPower.Value) { _trkPower.Value = snapped; return; }
                _lblPower.Text = SliderGainDb().ToString("0.00", Inv) + "\ndB";
                if (CanLive()) { _gainTimer.Stop(); _gainTimer.Start(); }
                else if (_running && !_loading) WhyNotLive("Power");
            };
            _lblPower = LTheme.Label("", 11, true, LTheme.Text);
            _lblPower.TextAlignment = TextAlignment.Center;
            _lblPower.HorizontalAlignment = HorizontalAlignment.Center;
            var powerBox = new Border { Background = LTheme.B(LTheme.Surface2), CornerRadius = new CornerRadius(LTheme.Radius), BorderBrush = LTheme.B(LTheme.SoftBorder), BorderThickness = new Thickness(1), Child = _lblPower, Height = 40, Padding = new Thickness(2) };
            var powerTitle = LTheme.Label("POWER", 10, true);
            powerTitle.HorizontalAlignment = HorizontalAlignment.Center;
            var power = new Grid { RowDefinitions = new RowDefinitions("22,*,40"), Margin = new Thickness(4, 0, 0, 0) };
            Grid.SetRow(_trkPower, 1);
            Grid.SetRow(powerBox, 2);
            power.Children.Add(powerTitle);
            power.Children.Add(_trkPower);
            power.Children.Add(powerBox);

            var cols = new Grid { ColumnDefinitions = new ColumnDefinitions("*,62") };
            cols.Children.Add(new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Grid.SetColumn(power, 1);
            cols.Children.Add(power);

            var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,6,Auto"), Height = 32, Margin = new Thickness(0, 0, 0, 6) };
            titleRow.Children.Add(LTheme.Label("TRANSMIT", 13.5, true, LTheme.Text));
            _btnTop = LTheme.Button("ON TOP"); _btnTop.FontSize = 11; _btnTop.Width = 66;
            _btnTop.Click += (s, e) => { _s.AlwaysOnTop = !_s.AlwaysOnTop; ApplyTopMost(); SaveSettings(); };
            _btnCompact = LTheme.Button("COMPACT"); _btnCompact.FontSize = 11; _btnCompact.Width = 84;
            _btnCompact.Click += (s, e) => SetCompact(!_compact);
            Grid.SetColumn(_btnTop, 1);
            Grid.SetColumn(_btnCompact, 3);
            titleRow.Children.Add(_btnTop);
            titleRow.Children.Add(_btnCompact);

            var dock = new DockPanel();
            DockPanel.SetDock(titleRow, Dock.Top);
            dock.Children.Add(titleRow);
            dock.Children.Add(cols);
            return LTheme.Card(dock, new Thickness(10, 8, 6, 10));
        }

        public void ToggleCompactForScreenshot() { SetCompact(!_compact); }

        private double SliderGainDb() { return _trkPower.Value / 4.0; }

        /// <summary>Slider range for the selected hardware: its lowest power (ESP32-C3: -10.5 to -6 dB) up to the power limit.</summary>
        private void ApplyPowerRange()
        {
            double min = Math.Round(Math.Max(_tx != null ? _tx.MinGainDb : -50, Math.Min(_s.PowerSliderMinDb, (_tx != null ? _tx.MaxGainDb : 0) - 1)) * 4);
            double max = Math.Max(min + 4, Math.Round(Math.Min(_tx != null ? _tx.MaxGainDb : 0, _s.PowerLimitDb) * 4));
            double v = Math.Max(min, Math.Min(max, _trkPower.Value));
            _trkPower.Minimum = min;
            _trkPower.Maximum = max;
            _trkPower.Value = v;
            _trkPower.TickFrequency = max - min > 80 ? 20 : 4;
            if (_lblPower != null) _lblPower.Text = SliderGainDb().ToString("0.00", Inv) + "\ndB";
        }

        private void SetGainSlider(double db)
        {
            double v = Math.Round(db * 4);
            _trkPower.Value = Math.Max(_trkPower.Minimum, Math.Min(_trkPower.Maximum, v));
            _lblPower.Text = SliderGainDb().ToString("0.00", Inv) + "\ndB";
        }


        private async Task ChannelPicked(double downlinkMHz, int srKs)
        {
            double up = downlinkMHz - SpectrumView.UplinkOffsetMHz;
            if (srKs > 0)
            {
                if (_running && _active != null && _active.SymbolRateKs != srKs)
                    AppendLog("That channel is for " + srKs + " KS. Stop and START again to change the symbol rate.");
                else if (!_running)
                    SelectOrText(_cmbSr, srKs.ToString(Inv));
            }
            _loading = true;
            SelectOrText(_cmbFreq, up.ToString("0.00", Inv));
            _loading = false;
            AppendLog(string.Format(Inv, "QO-100 channel {0:0.00} MHz ↓ → TX {1:0.00} MHz{2}", downlinkMHz, up, srKs > 0 ? ", " + srKs + " KS" : ""));
            await FrequencyCommitted();
        }

        // ---- lip sync (2E0ILY): moves the sound against the picture, on air, in 1 ms steps
        // the same control is on the DVB tab and the MONITOR tab (2E0ILY), so it can be moved while watching the picture
        private readonly List<Slider> _sldLips = new List<Slider>();
        private readonly List<TextBlock> _lblLips = new List<TextBlock>();
        private bool _lipFromCode;

        private Control BuildLipSync(bool compact = false)
        {
            var lbl = LTheme.Label("", 12, true, LTheme.Text);
            lbl.Width = 150; lbl.VerticalAlignment = VerticalAlignment.Center; lbl.Margin = new Thickness(8, 0, 0, 0);
            ToolTip.SetTip(lbl, "Double-click: back to 0");
            lbl.DoubleTapped += (o, e) => LipSyncTo(0, true);
            Func<string, int, Button> nudge = (t, d) =>
            {
                var bt = LTheme.Button(t); bt.Width = 30; bt.Height = 26; bt.Padding = new Thickness(0);
                bt.Click += (o, e) => LipSyncTo(_s.LipSyncMs + d, true);
                ToolTip.SetTip(bt, "Sound " + Math.Abs(d) + " ms " + (d > 0 ? "later" : "earlier"));
                return bt;
            };
            var sld = new Slider
            {
                Minimum = -AudioShifter.MaxMs, Maximum = AudioShifter.MaxMs, SmallChange = 1, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0), Value = _s.LipSyncMs
            };
            ToolTip.SetTip(sld, "Lip sync: right = sound later, left = sound earlier. Arrow keys move 1 ms. Changes on air at once.");
            sld.ValueChanged += (o, e) => { if (!_lipFromCode) LipSyncTo((int)Math.Round(sld.Value), false); };
            sld.AddHandler(InputElement.PointerReleasedEvent, (o, e) => SaveSettings(), Avalonia.Interactivity.RoutingStrategies.Bubble, true);
            sld.KeyUp += (o, e) => SaveSettings();
            var minus = nudge("−", -1); var plus = nudge("+", 1);
            var row = new DockPanel { LastChildFill = true };
            if (compact)
            {
                var name = LTheme.Label("LIP SYNC", 11, true, LTheme.Muted);
                name.VerticalAlignment = VerticalAlignment.Center; name.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(name, Dock.Left); row.Children.Add(name);
            }
            DockPanel.SetDock(minus, Dock.Left); DockPanel.SetDock(lbl, Dock.Right); DockPanel.SetDock(plus, Dock.Right);
            row.Children.Add(minus); row.Children.Add(lbl); row.Children.Add(plus); row.Children.Add(sld);
            _sldLips.Add(sld); _lblLips.Add(lbl);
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
            try { foreach (var x in _sldLips) if ((int)Math.Round(x.Value) != _s.LipSyncMs) x.Value = _s.LipSyncMs; }
            finally { _lipFromCode = false; }
            foreach (var l in _lblLips) l.Text = AudioShifter.Text(_s.LipSyncMs);
        }

        private int _channelsBeforeNoSound = 2;
        private string[] _beforeNarrow;   // picture / sound settings to put back above 35 KS

        /// <summary>DG7NDV: 35 KS and below carry only some 10-45 kbit/s, so the picture and sound are set for that
        /// (320x180, 10 or 5 fps, mono 8 kbit/s); the former settings come back above 35 KS.</summary>
        private void NarrowProfile()
        {
            if (_loading) return;
            int sr = (int)FirstNumber(CText(_cmbSr), 0);
            if (DvbCalc.IsNarrow(sr))
            {
                if (_beforeNarrow == null)
                    _beforeNarrow = new[] { CText(_cmbSize), CText(_cmbFps), CText(_cmbAbr), _cmbChannels.SelectedIndex.ToString(Inv) };
                string fps = sr <= 25 ? "5" : "10";
                if (CText(_cmbSize) == "320x180" && CText(_cmbFps) == fps) return;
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
            if (cb != null) { cb.SelectionChanged += (s, e) => Recalc(); return; }
            var ec = c as EditCombo;
            if (ec != null) { ec.TextChanged += (s, e) => Recalc(); return; }
            var ch = c as CheckBox;
            if (ch != null) ch.IsCheckedChanged += (s, e) => Recalc();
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

        private async Task DeleteMemory()
        {
            var m = _lstMem.SelectedItem as TxMemory;
            if (m == null) return;
            if (!await Dialogs.Show(this, "Delete memory \"" + m.Name + "\"?", true)) return;
            _s.Memories.Remove(m);
            SaveSettings();
            RefreshMemories();
        }

        // ================================================================== parameters <-> UI

        private static string CText(ComboBox cb) { return cb.SelectedItem != null ? cb.SelectedItem.ToString() : ""; }
        private static string CText(EditCombo cb) { return cb.Text; }

        private string Constellation() { return (CText(_cmbConst) == "" ? "QPSK" : CText(_cmbConst)).ToLowerInvariant(); }

        private bool DvbS2() { return _cmbStandard.SelectedIndex != 1; }

        private void RefillFec()
        {
            string keep = _cmbFec.SelectedItem as string;
            if (!DvbS2() && Constellation() != "qpsk") { _loading = true; _cmbConst.SelectedIndex = 0; _loading = false; }
            _loading = true;
            _cmbFec.Items.Clear();
            foreach (var f in DvbCalc.FecsFor(Constellation(), DvbS2())) _cmbFec.Items.Add(f);
            int idx = keep != null ? _cmbFec.Items.IndexOf(keep) : -1;
            _cmbFec.SelectedIndex = idx >= 0 ? idx : Math.Min(_cmbFec.Items.Count - 1, Math.Max(0, _cmbFec.Items.Count / 2));
            _loading = false;
            Recalc();
        }

        private void RefillCodecs(string keep)
        {
            _cmbCodec.Items.Clear();
            foreach (var c in Codecs.ForPlatform()) _cmbCodec.Items.Add(c);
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
            value = value ?? "";
            for (int i = 0; i < cb.Items.Count; i++)
            {
                string it = Convert.ToString(cb.Items[i], Inv);
                if (it == value || it.StartsWith(value + " ", StringComparison.Ordinal)) { cb.SelectedIndex = i; return; }
            }
            if (cb.Items.Count > 0 && cb.SelectedIndex < 0) cb.SelectedIndex = 0;
        }

        private static void SelectOrText(EditCombo cb, string value)
        {
            value = value ?? "";
            for (int i = 0; i < cb.Items.Count; i++)
            {
                string it = Convert.ToString(cb.Items[i], Inv);
                if (it == value || it.StartsWith(value + " ", StringComparison.Ordinal)) { cb.SelectedIndex = i; return; }
            }
            cb.Text = value;
        }

        private TxParams ReadParams()
        {
            return new TxParams
            {
                Input = (InputType)Math.Max(0, _cmbInput.SelectedIndex),
                PassThrough = _chkPass != null && _chkPass.IsChecked == true,
                VideoDevice = CText(_cmbVideo).Trim(),
                AudioDevice = CText(_cmbAudio).Trim(),
                InputFile = (_txtFile.Text ?? "").Trim(),
                PictureAudioFile = (_txtPicAudio.Text ?? "").Trim(),
                Codec = _cmbCodec.SelectedItem is Codecs.CodecChoice ? ((Codecs.CodecChoice)_cmbCodec.SelectedItem).Value : "libx265",
                Preset = Codecs.PresetFromLabel(_cmbPreset.SelectedItem as string),
                ImageSize = CText(_cmbSize).Trim(),
                Fps = FirstNumber(CText(_cmbFps), 25),
                AudioChannels = _cmbChannels.SelectedIndex == 3 ? _channelsBeforeNoSound : new[] { 1, 2, 6 }[Math.Min(2, Math.Max(0, _cmbChannels.SelectedIndex))],
                AudioMode = _cmbChannels.SelectedIndex == 3 ? 1 : 0,
                AudioBitrateK = (int)FirstNumber(CText(_cmbAbr), 32),
                DvbS2 = DvbS2(),
                Constellation = Constellation(),
                SymbolRateKs = (int)FirstNumber(CText(_cmbSr), 333),
                Fec = (_cmbFec.SelectedItem as string) ?? "1/2",
                ShortFrames = _cmbFrame.SelectedIndex == 1,
                Pilots = _chkPilots.IsChecked == true,
                SmoothMotion = _chkSmooth.IsChecked == true,
                RollOff = SelectedRollOff(),
                TxFrequencyMHz = FirstNumber(CText(_cmbFreq), 2403.25),
                GainDb = SliderGainDb(),
                Expert = _expert.Clone()
            };
        }

        private void ApplyParams(TxParams p)
        {
            _loading = true;
            try
            {
                _cmbInput.SelectedIndex = (int)p.Input;
                if (_chkPass != null) _chkPass.IsChecked = p.PassThrough;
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
                _chkPilots.IsChecked = p.Pilots;
                _chkSmooth.IsChecked = p.SmoothMotion;
                SelectRollOff(p.RollOff);
                SelectOrText(_cmbFreq, p.TxFrequencyMHz.ToString("0.00", Inv));
                ApplyPowerRange();
                SetGainSlider(p.GainDb);
                _numDGain.Value = 0;
                _numDGain.IsEnabled = p.Constellation == "qpsk";
                _expert = p.Expert != null ? p.Expert.Clone() : new ExpertParams();
                FillExpert();
            }
            finally { _loading = false; }
            UpdateInputVisibility();
            Recalc();
        }

        private double SelectedRollOff() { return FirstNumber(CText(_cmbRollOff), 0.20); }

        private void SelectRollOff(double value)
        {
            int best = 0; double diff = double.MaxValue;
            for (int i = 0; i < _cmbRollOff.Items.Count; i++)
            {
                double d = Math.Abs(FirstNumber(Convert.ToString(_cmbRollOff.Items[i], Inv), 0.20) - value);
                if (d < diff) { diff = d; best = i; }
            }
            if (_cmbRollOff.Items.Count > 0) _cmbRollOff.SelectedIndex = best;
        }

        private void UpdateInputVisibility()
        {
            var t = (InputType)Math.Max(0, _cmbInput.SelectedIndex);
            bool idle = !_running && !_busy;
            _cmbVideo.IsEnabled = t == InputType.Capture && idle;
            _btnRefresh.IsEnabled = t == InputType.Capture && idle;
            _cmbAudio.IsEnabled = t == InputType.Capture && idle;
            _txtFile.IsEnabled = (t == InputType.File || t == InputType.Pictures) && idle;
            _btnBrowse.IsEnabled = (t == InputType.File || t == InputType.Pictures) && idle;
            _txtPicAudio.IsEnabled = t == InputType.Pictures && idle;
            _btnPicAudio.IsEnabled = t == InputType.Pictures && idle;
            if (_txtNetUrl == null) return;
            bool net = NetworkSource.IsNetwork(t);
            _txtNetUrl.IsEnabled = net && idle;
            _chkPass.IsEnabled = net && idle;
            bool was = _loading; _loading = true;
            _txtNetUrl.Text = net ? NetworkSource.Get(_s, t) : "";
            _loading = was;
            _lblNetHint.Text = net ? NetworkSource.Hint(t, _s.RtmpListen) : _defaultSourceHint;
        }

        private void Recalc()
        {
            if (_loading || _cmbFec == null || _cmbFec.SelectedItem == null || _lblTs == null) return;
            if (_running) return;
            try
            {
                var p = ReadParams();
                UpdateDownlink(p.TxFrequencyMHz);
                var plan = _c.PlanFor(p);
                ShowPlan(p, plan);
            }
            catch { }
        }

        private void ShowPlan(TxParams p, EncodePlan plan)
        {
            _lblTs.Text = plan.TsBitrateK.ToString("0", Inv) + " kb/s" + (plan.TsFromDevice ? "  ✓" : "");
            _lblVideo.Text = plan.VideoBitrateK.ToString("0", Inv) + " kb/s";
            string advice = Codecs.LowRateAdvice(p.Codec, p.ImageSize, p.Fps, plan.VideoBitrateK);
            _lblTsTitle.Text = plan.TsSetByHand ? "Target TS bitrate  •  expert (calculated " + plan.CalcTsBitrateK.ToString("0", Inv) + ")" : "Target TS bitrate";
            _lblTsTitle.Foreground = LTheme.B(plan.TsSetByHand ? LTheme.Accent : LTheme.Muted);
            string calc = plan.VideoSetByHand || plan.TsSetByHand ? "  •  expert (calculated " + plan.CalcVideoBitrateK.ToString("0", Inv) + ")" : "";
            _lblVideoTitle.Text = "Video bitrate" + calc + (advice == null ? "" : "  •  " + advice);
            _lblVideoTitle.Foreground = LTheme.B(advice != null ? LTheme.Amber : calc.Length > 0 ? LTheme.Accent : LTheme.Muted);
            ToolTip.SetTip(_lblVideoTitle, advice);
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
                _btnConnect.Content = "READY"; _btnConnect.IsEnabled = false;
                LTheme.Paint(_btnConnect, LTheme.GreenFill, LTheme.GreenBorder);
            }
            else if (_busy && !_tx.IsConnected)
            {
                _btnConnect.Content = "WAITING"; _btnConnect.IsEnabled = false;
                LTheme.Paint(_btnConnect, LTheme.Grey, LTheme.GreyBorder);
            }
            else if (_tx.IsConnected)
            {
                _btnConnect.Content = "CONNECTED"; _btnConnect.IsEnabled = !_running;
                LTheme.Paint(_btnConnect, LTheme.GreenFill, LTheme.GreenBorder);
            }
            else
            {
                _btnConnect.Content = "CONNECT"; _btnConnect.IsEnabled = true;
                LTheme.Paint(_btnConnect, LTheme.Accent, LTheme.Accent);
            }
            UpdateButtons();
        }


        private void UpdateButtons()
        {
            if (_btnStart == null || _tx == null) return;
            _btnStart.IsEnabled = !_busy;
            if (_running) { _btnStart.Content = "STOP"; LTheme.Paint(_btnStart, LTheme.Surface2, LTheme.RedBorder); }
            else { _btnStart.Content = _s.Mode == RunMode.Encode ? "START" : "START CONTROL"; LTheme.Paint(_btnStart, LTheme.Accent, LTheme.Accent); }

            _btnPtt.IsEnabled = _running && _tx.SupportsPtt && !_busy;
            if (!_tx.SupportsPtt) { _btnPtt.Content = "PTT N/A"; LTheme.Paint(_btnPtt, LTheme.Surface2, LTheme.Border); }
            else if (_ptt) { _btnPtt.Content = "ON AIR"; LTheme.Paint(_btnPtt, LTheme.Red, LTheme.RedBorder); }
            else { _btnPtt.Content = "PTT"; LTheme.Paint(_btnPtt, LTheme.Surface2, LTheme.Border); }

            foreach (var c in _lockWhileRunning) c.IsEnabled = !_running && !_busy;
            _btnSettings.IsEnabled = !_running && !_busy;
            ShowGuideState();
            _btnMonitor.IsEnabled = _s.Hardware == HardwareType.LocalTest || (_running && _relay != null);
            UpdateInputVisibility();
        }





        private async Task FrequencyCommitted()
        {
            if (_loading) return;
            double f = FirstNumber(CText(_cmbFreq), 0);
            if (f < 70 || f > 6000) return;
            UpdateDownlink(f);
            await _c.FrequencyCommitted(f);
        }

        // ================================================================== start / stop






        // ================================================================== players

        private void OpenMonitor() { OpenMonitor(_monitorTab >= 0 && _tabPages[_monitorTab].IsVisible); }

        /// <param name="embedded">Play into the MONITOR tab (mpv on X11), else in its own window.</param>
        private void OpenMonitor(bool embedded)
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
            try
            {
                ClosePlayer();
                ProcessStartInfo psi;
                int vol = Math.Max(0, Math.Min(100, _s.MonitorVolume));
                bool mute = _s.MonitorMute || vol == 0;
                string mpv = MpvExe();
                bool useMpv = mpv != null && (embedded || _s.Player == RxPlayer.Mpv);
                bool emb = embedded && useMpv && _monHost != null && _monHost.Xid != IntPtr.Zero;
                if (embedded && !emb && mpv != null)
                    AppendLog("The monitor can't show in the tab here (no X11 window) - it opens in its own window.");
                _monSock = null;
                if (useMpv)
                {
                    _monSock = Path.Combine(Path.GetTempPath(), "datvtx_monitor_" + Environment.ProcessId.ToString(Inv) + ".sock");
                    try { File.Delete(_monSock); } catch { }
                    psi = new ProcessStartInfo(mpv, (emb ? "--wid=" + _monHost.Xid.ToInt64().ToString(Inv) + " --no-config --no-osc --really-quiet --keepaspect=yes --gpu-context=x11egl " : "")
                        + "--profile=low-latency --title=Monitor --volume=" + vol.ToString(Inv) + (mute ? " --mute=yes" : "")
                        + " --input-ipc-server=" + FfmpegBuilder.Q(_monSock) + " " + FfmpegBuilder.Q(url));
                }
                else
                {
                    if (!File.Exists(_s.FfplayExe)) { AppendLog("ffplay not found in " + _s.EffectiveFfmpegFolder + " (sudo apt install ffmpeg)."); return; }
                    psi = new ProcessStartInfo(_s.FfplayExe, "-hide_banner -fflags nobuffer -window_title Monitor " + (mute ? "-an " : "-volume " + vol.ToString(Inv) + " ") + FfmpegBuilder.Q(url));
                }
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                if (emb) psi.Environment.Remove("WAYLAND_DISPLAY");   // --wid works with X11 only
                var proc = Process.Start(psi);
                _player = proc;
                _monEmbedded = emb;
                if (emb)
                {
                    // the picture in the tab died (e.g. mpv's video output failed): say so once, POP OUT still works
                    proc.EnableRaisingEvents = true;
                    proc.Exited += (o, e) => Dispatcher.UIThread.Post(() =>
                    {
                        if (!ReferenceEquals(_player, proc)) return;
                        _player = null; _monEmbedded = false;
                        if (_running) AppendLog("The monitor in the tab stopped (mpv exited " + SafeExit(proc) + "). POP OUT plays it in its own window.");
                        UpdateMonitorHint();
                    });
                }
                if (_relay != null) _relay.Monitoring = true;
                AppendLog("Monitor " + (emb ? "in the MONITOR tab" : "player") + " on " + url + (mute ? " (muted)" : " (volume " + vol + " %)"));
            }
            catch (Exception ex) { AppendLog("Could not start player: " + ex.Message); }
            UpdateMonitorHint();
        }

        private static string SafeExit(Process p) { try { return "with " + p.ExitCode.ToString(Inv); } catch { return ""; } }

        private void ClosePlayer()
        {
            if (_relay != null) _relay.Monitoring = false;
            var p = _player; _player = null; _monEmbedded = false;
            try { if (p != null && !p.HasExited) p.Kill(); } catch { }
            if (_monSock != null) { try { File.Delete(_monSock); } catch { } _monSock = null; }
            UpdateMonitorHint();
        }





        // ================================================================== devices, files, settings

        private async Task RefreshDevicesAsync()
        {
            string v = CText(_cmbVideo), a = CText(_cmbAudio);
            var lists = await FfmpegRunner.ListDirectShowDevicesAsync(_s.FfmpegExe);
            _cmbVideo.Items.Clear(); foreach (var x in lists.Item1) _cmbVideo.Items.Add(x);
            _cmbAudio.Items.Clear(); foreach (var x in lists.Item2) _cmbAudio.Items.Add(x);
            if (!string.IsNullOrEmpty(v)) SelectOrText(_cmbVideo, v); else if (_cmbVideo.Items.Count > 0) _cmbVideo.SelectedIndex = 0;
            if (!string.IsNullOrEmpty(a)) SelectOrText(_cmbAudio, a); else if (_cmbAudio.Items.Count > 0) _cmbAudio.SelectedIndex = 0;
            AppendLog("Found " + lists.Item1.Count + " video and " + lists.Item2.Count + " audio capture devices.");
            if (!File.Exists(_s.FfmpegExe))
                AppendLog("FFmpeg not found - install it with: sudo apt install ffmpeg (or set Settings → FFmpeg folder).");
            else
                AppendLog("Using FFmpeg: " + _s.FfmpegExe);
        }

        private async Task BrowseFile()
        {
            bool pics = _cmbInput.SelectedIndex == (int)InputType.Pictures;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = pics,
                Title = pics ? "Choose a picture (choose several to show every picture in that folder)" : "Choose a video file",
                FileTypeFilter = pics
                    ? new[] { new FilePickerFileType("Pictures") { Patterns = new[] { "*.jpg", "*.jpeg", "*.png", "*.bmp", "*.JPG", "*.JPEG", "*.PNG", "*.BMP" } }, FilePickerFileTypes.All }
                    : new[] { new FilePickerFileType("Video files") { Patterns = new[] { "*.ts", "*.mp4", "*.mkv", "*.mov", "*.avi", "*.mpg" } }, FilePickerFileTypes.All }
            });
            if (files == null || files.Count == 0) return;
            string first = files[0].TryGetLocalPath() ?? files[0].Path.LocalPath;
            _txtFile.Text = pics && files.Count > 1 ? System.IO.Path.GetDirectoryName(first) : first;
        }

        private async Task BrowsePictureAudio()
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Choose a sound file for the pictures (blank = test card tune)",
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Sound files") { Patterns = new[] { "*.mp3", "*.wav", "*.m4a", "*.aac", "*.ogg", "*.opus", "*.flac", "*.MP3", "*.WAV" } },
                    FilePickerFileTypes.All
                }
            });
            if (files != null && files.Count > 0) _txtPicAudio.Text = files[0].TryGetLocalPath() ?? files[0].Path.LocalPath;
        }

        private async Task OpenSettings()
        {
            if (_running) return;
            var current = ReadParams();
            var w = new SettingsWindow(_s.Clone(), _tx, c => !RadioProfiles.IsRadioCategory(c));
            bool ok = await w.ShowDialog<bool>(this);
            if (!ok) return;
            w.Result.LastRun = current;
            w.Result.Profiles = _s.Profiles;
            w.Result.Memories = _s.Memories;
            w.Result.ShowSpectrum = _s.ShowSpectrum;
            _s = w.Result;
            try { _s.Save(); } catch (Exception ex) { AppendLog("Could not save settings: " + ex.Message); }
            ShowExpertTab();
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
                var r = await UpdateChecker.CheckAsync(Program.Version);
                if (r == null) return;
                _lblCredit.Text = "v" + Program.Version + "  •";
                _lnkUpdate.Content = r.Tag + " available - click to download";
                _updateUrl = r.Url;
                _lnkUpdate.IsVisible = true;
                Title = ProductTitle + "  v" + Program.Version + "   (" + r.Tag + " available)";
                AppendLog("New version " + r.Tag + " available: " + r.Url);
            }
            catch { }
        }

        private static void OpenUrl(string target)
        {
            try { Process.Start(new ProcessStartInfo("xdg-open", "\"" + target + "\"") { UseShellExecute = false }); } catch { }
        }

        private void ShowDbb()
        {
            if (_lblDbb == null) return;
            bool onAir = _running && _ptt;
            string text; Color colour;
            if (!_spectrum.Started && !_demo) { text = "QO-100 level: spectrum hidden"; colour = LTheme.Muted; }
            else if (double.IsNaN(_dbb)) { text = onAir ? "QO-100 level: not seen yet" : "QO-100 level vs beacon: -"; colour = LTheme.Muted; }
            else
            {
                string v = (_dbb >= 0 ? "+" : "") + _dbb.ToString("0.0", Inv) + " dBb";
                text = (onAir ? "Your signal  " : "Channel  ") + v + (BeaconLevel.IsOver(_dbb) ? "   OVER POWER" : "");
                colour = onAir ? SpectrumView.DbbColour(_dbb) : LTheme.Muted;
            }
            if (_lblDbb.Text != text) _lblDbb.Text = text;
            var b = _lblDbb.Foreground as SolidColorBrush;
            if (b == null || b.Color != colour) _lblDbb.Foreground = LTheme.B(colour);
        }

        private void UpdateDownlink(double uplinkMHz)
        {
            double down = _c.OnAirMHz(uplinkMHz) + SpectrumView.UplinkOffsetMHz;
            _lblDownlink.Text = down > 10490 && down < 10500 ? "QO-100 downlink " + down.ToString(_s.FineTuneKHz != 0 ? "0.0000" : "0.00", Inv) + " MHz" : "";
        }

        private void RefreshLive()
        {
            var shown = _running ? null : new TxParams { TxFrequencyMHz = FirstNumber(CText(_cmbFreq), 0), SymbolRateKs = (int)FirstNumber(CText(_cmbSr), 0) };
            var r = _c.GetLiveStatus(_dbb, shown);
            ShowLipSync();   // MQTT / web control can change it
            // MONITOR tab open at START: play into it once the stream is there (one try per START)
            if (_monitorTab >= 0 && _tabPages[_monitorTab].IsVisible)
            {
                if (!_running) _monAutoTried = false;
                else if (!_monAutoTried && CanMonitor() && (_player == null || _player.HasExited)) { _monAutoTried = true; OpenMonitor(true); }
                UpdateMonitorHint();
            }
            _light.State = (TxLight)(int)r.Light;
            _light.SetWarning(r.Warning != null, r.Warning);
            if (_lblWarn != null && _lblWarn.Text != (r.Warning ?? "")) _lblWarn.Text = r.Warning ?? "";
            ShowDbb();
            _light.Tick();
            if (_spectrum != null && (_spectrum.Started || _demo)) _spectrum.SetTransmit(r.MarkerMHz, r.MarkerKs, r.MarkerOnAir);
            if (r.StatsText != null)
            {
                _lblStats.Text = r.StatsText;
                _lblStats.Foreground = r.OverRate ? LTheme.B(Color.FromRgb(255, 80, 80)) : LTheme.B(r.Slow ? LTheme.Amber : LTheme.Muted);
            }
            if (_paRow.IsVisible != r.PaShown) _paRow.IsVisible = r.PaShown;
            if (r.PaShown)
            {
                string pt = "PA " + (r.PaOn == true ? "ON" : r.PaOn == false ? "off" : "?");
                if (!Equals(_btnPa.Content, pt)) _btnPa.Content = pt;
                LTheme.Paint(_btnPa, r.PaOn == true ? LTheme.GreenFill : LTheme.Surface2, r.PaOn == true ? LTheme.GreenBorder : LTheme.Border);
                if (_lblPa.Text != (r.PaText ?? "")) _lblPa.Text = r.PaText ?? "";
            }
            UpdateLevelButton();
            _lblHealth.Text = r.HealthText ?? "";
            _lblHealth.Foreground = LTheme.B(r.HealthBad ? Color.FromRgb(255, 80, 80) : LTheme.Muted);
            _lblStatus.Text = r.StatusText;
        }

        /// <summary>Screenshot helper: show the on-air state with sample readings.</summary>
        public void DemoOnAir()
        {
            _c.DemoState(ReadParams(), new EncoderStats { Fps = 15.0, Bitrate = "614.2kbits/s", Speed = "1.00x", SpeedNow = 1.0, Elapsed = 20 });
            _telemetry["tx/mute"] = "0";
            _telemetry["tx/gain"] = "-10";
            _telemetry["system/temperature"] = "41.2";
            _telemetry["tx/dvbs2/queue"] = "2";
            _telemetry["tx/dvbs2/ts/ccerror"] = "0";
            AppendLog("PTT ON - transmitting.");
            UpdateButtons();
            RefreshLive();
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
        void ITxHost.ShowPlan(TxParams p, EncodePlan plan) { ShowPlan(p, plan); }
        Task ITxHost.Warn(string message) { return Dialogs.Show(this, message); }
        bool ITxHost.MonitorPlaying { get { return _player != null && !_player.HasExited; } }
        void ITxHost.OpenMonitor() { OpenMonitor(); }
        void ITxHost.CloseMonitor() { ClosePlayer(); }
        string ITxHost.VersionText { get { return Program.Version; } }

        private void AppendLog(string line) { _c.Log(line); }

        /// <summary>GUIDE: edit the programme guide; it goes into the stream at once (on air) and is saved.</summary>
        private async Task EditGuide()
        {
            // full window: the EIT tab (variables, saved texts); compact view: the small dialog
            if (!_compact) { SelectTab(_eitTab); return; }
            var w = new GuideWindow(_s.EitTitle, _s.EitText, (_s.Callsign ?? "").Trim().ToUpperInvariant());
            await w.ShowDialog(this);
            if (!w.Sent) return;
            _c.SetGuide(w.GuideTitle, w.GuideText);
            try { _c.SaveSettings(); } catch (Exception ex) { AppendLog("Could not save settings: " + ex.Message); }
            AppendLog(_c.EitWanted ? "Programme guide set: \"" + (w.GuideTitle.Length > 0 ? w.GuideTitle : _s.Callsign) + "\"" + (_running ? " (on air now)." : " (sent from the next START).") : "Programme guide off.");
            ShowGuideState();
            if (_txtEitTitle != null) { _txtEitTitle.Text = _s.EitTitle ?? ""; _txtEitText.Text = _s.EitText ?? ""; }
        }

        private void UpdateLevelButton()
        {
            if (_btnLevel == null) return;
            bool on = _c.LevelOn;
            LTheme.Paint(_btnLevel, on ? LTheme.Accent : LTheme.Surface2, on ? LTheme.Accent : LTheme.Border);
        }

        /// <summary>GUIDE lights while a guide is set.</summary>
        private void ShowGuideState()
        {
            if (_btnGuide == null) return;
            bool on = _c.EitWanted;
            LTheme.Paint(_btnGuide, on ? LTheme.GreenFill : LTheme.Surface2, on ? LTheme.GreenBorder : LTheme.Border);
        }

        /// <summary>TEST beside the codec: try every codec briefly and report which work here.</summary>
        private async Task TestEncoders()
        {
            if (_encTest != null) { _encTest.Cancel(); return; }
            if (_running) { await Dialogs.Show(this, "Stop transmitting first: the test uses the encoders."); return; }
            _encTest = new System.Threading.CancellationTokenSource();
            object was = _btnTestEnc.Content;
            _btnTestEnc.Content = "STOP";
            AppendLog("Testing encoders (4 s of 1280x720 test card each, through the FFmpeg each one uses)...");
            try
            {
                var results = await EncoderTest.RunAsync(_s, r => Dispatcher.UIThread.Post(() => AppendLog("  " + EncoderTest.Line(r))), _encTest.Token);
                if (_encTest.IsCancellationRequested) { AppendLog("Encoder test stopped."); return; }
                var ok = results.Where(r => r.Ok).Select(r => "  ✓ " + r.Name).ToList();
                var bad = results.Where(r => !r.Ok).Select(r => "  ✗ " + r.Name + " - " + r.Problem).ToList();
                await Dialogs.Show(this, "Work on this PC:\n" + (ok.Count > 0 ? string.Join("\n", ok) : "  (none)") + (bad.Count > 0 ? "\n\nDon't work:\n" + string.Join("\n", bad) : "")
                    + "\n\nSpeeds are in the log: below about 1.1x real time a codec is too slow for 1280x720 at 25 fps.");
            }
            finally { _encTest = null; _btnTestEnc.Content = was; }
        }

        void ITxHost.ShowLog(string line)
        {
            if (_log == null) return;
            // Setting a TextBox's whole text re-lays it out, so lines that arrive together go in with one update.
            _logPending.Append(DateTime.Now.ToString("HH:mm:ss ")).Append(line).Append('\n');
            if (_logFlushQueued) return;
            _logFlushQueued = true;
            Dispatcher.UIThread.Post(FlushLog, DispatcherPriority.Background);
        }

        private readonly System.Text.StringBuilder _logPending = new System.Text.StringBuilder();
        private bool _logFlushQueued;

        private void FlushLog()
        {
            _logFlushQueued = false;
            if (_log == null || _logPending.Length == 0) return;
            string t = (_log.Text ?? "") + _logPending.ToString();
            _logPending.Clear();
            if (t.Length > 60000) t = t.Substring(t.Length - 30000);
            _log.Text = t;
            _log.CaretIndex = t.Length;
        }

        public static string LogFolder { get { return Path.Combine(Path.GetDirectoryName(AppSettings.SettingsPath), "logs"); } }




        private static void UI(Action a)
        {
            Action safe = () => { try { a(); } catch (Exception ex) { var w = _internalError; if (w != null) w("Internal error: " + ex); } };
            if (Dispatcher.UIThread.CheckAccess()) safe();
            else Dispatcher.UIThread.Post(safe);
        }

        private async void OnClosing(object sender, WindowClosingEventArgs e)
        {
            if (_closing) return;
            if (_running)
            {
                e.Cancel = true;
                await StopAsync("Stopped on exit.");
                _closing = true;
                Close();
                return;
            }
            if (WindowState == WindowState.Normal)
            {
                if (_compact) { _s.CompactWidth = (int)Width; _s.CompactHeight = (int)Height; }
                else { _s.NormalWidth = (int)Width; _s.NormalHeight = (int)Height; }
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
