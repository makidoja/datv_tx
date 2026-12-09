using System;
using System.ComponentModel;
using System.Globalization;
using Newtonsoft.Json;

namespace DatvTx.Core
{
    /// <summary>
    /// Expert Mode: per-transmission overrides of the encoder, audio and transport stream settings,
    /// saved with each memory so a recalled memory brings its whole setup back. Every field is
    /// text and blank means "as in Settings / as calculated", so a memory saved without expert
    /// values behaves exactly as before. Used only when Expert Mode is on in Settings.
    /// </summary>
    public class ExpertParams
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---- video
        [Category("1 Video"), DisplayName("Video bitrate (kbit/s)"), Description("Blank = calculated from the symbol rate, FEC and audio (recommended). A higher value than the channel carries overflows it and breaks the picture.")]
        public string VideoBitrateK { get; set; } = "";

        [Category("1 Video"), DisplayName("Keyframe interval (s)"), Description("Blank = 5 s (10 s for AV1). Shorter = faster picture after a dropout, but fewer bits for detail.")]
        public string KeyframeSeconds { get; set; } = "";

        [Category("1 Video"), DisplayName("Encoder preset"), Description("Blank = the Speed preset on the SOURCE tab. E.g. ultrafast ... veryslow (x264/x265), p1 ... p7 (NVIDIA).")]
        public string Preset { get; set; } = "";

        [Category("1 Video"), DisplayName("Encoder tune"), Description("Blank = none. E.g. zerolatency, film, animation (x264/x265).")]
        public string Tune { get; set; } = "";

        [Category("1 Video"), DisplayName("Encoder profile"), Description("Blank = the encoder's default. E.g. main, high (H.264), main10 (H.265).")]
        public string Profile { get; set; } = "";

        [Category("1 Video"), DisplayName("Constant video rate"), Description("Blank = as in Settings. yes = minrate = maxrate (fixed rate), no = capped rate.")]
        public string ConstantRate { get; set; } = "";

        [Category("1 Video"), DisplayName("Buffer factor"), Description("Blank = as in Settings. Encoder buffer in seconds of video.")]
        public string BufferFactor { get; set; } = "";

        [Category("1 Video"), DisplayName("Extra video options"), Description("Added after the encoder options, e.g. -x265-params bframes=0  or  -bf 0. For experiments: a wrong option stops FFmpeg.")]
        public string ExtraVideoArgs { get; set; } = "";

        // ---- audio
        [Category("2 Audio"), DisplayName("Audio codec"), Description("Blank = as in Settings (aac). E.g. aac, libfdk_aac, ac3, mp2.")]
        public string AudioCodec { get; set; } = "";

        [Category("2 Audio"), DisplayName("Audio sample rate (Hz)"), Description("Blank = as in Settings.")]
        public string AudioSampleRate { get; set; } = "";

        [Category("2 Audio"), DisplayName("Audio sync offset (s)"), Description("Blank = as in Settings.")]
        public string AudioOffset { get; set; } = "";

        // ---- transport stream
        [Category("3 Transport stream"), DisplayName("Service name"), Description("Blank = your callsign from Settings.")]
        public string ServiceName { get; set; } = "";

        [Category("3 Transport stream"), DisplayName("Service provider"), Description("Blank = as in Settings.")]
        public string ServiceProvider { get; set; } = "";

        [Category("3 Transport stream"), DisplayName("Video PID"), Description("Blank = as in Settings (256).")]
        public string VideoPid { get; set; } = "";

        [Category("3 Transport stream"), DisplayName("Audio PID"), Description("Blank = as in Settings (257).")]
        public string AudioPid { get; set; } = "";

        [Category("3 Transport stream"), DisplayName("PMT PID"), Description("Blank = as in Settings (4095).")]
        public string PmtPid { get; set; } = "";

        [Category("3 Transport stream"), DisplayName("PCR period (ms)"), Description("Blank = as in Settings.")]
        public string PcrPeriodMs { get; set; } = "";

        [Category("3 Transport stream"), DisplayName("PAT period (s)"), Description("Blank = as in Settings.")]
        public string PatPeriodS { get; set; } = "";

        [Category("3 Transport stream"), DisplayName("Max delay (ms)"), Description("Blank = as in Settings.")]
        public string MaxDelayMs { get; set; } = "";

        [Category("3 Transport stream"), DisplayName("Extra output options"), Description("Added just before the output, e.g. -mpegts_flags +resend_headers. For experiments: a wrong option stops FFmpeg.")]
        public string ExtraOutputArgs { get; set; } = "";

        public ExpertParams Clone() { return JsonConvert.DeserializeObject<ExpertParams>(JsonConvert.SerializeObject(this)) ?? new ExpertParams(); }

        /// <summary>True when every field is blank (nothing overridden).</summary>
        [JsonIgnore, Browsable(false)]
        public bool IsEmpty
        {
            get
            {
                foreach (var p in typeof(ExpertParams).GetProperties())
                    if (p.PropertyType == typeof(string) && !string.IsNullOrWhiteSpace((string)p.GetValue(this))) return false;
                return true;
            }
        }

        // ---- applying

        private static bool Has(string v) { return !string.IsNullOrWhiteSpace(v); }

        private static int Int(string v, string name, int min, int max)
        {
            int n;
            if (!int.TryParse(v.Trim(), NumberStyles.Integer, Inv, out n) || n < min || n > max)
                throw new FormatException("Expert: " + name + " must be a whole number from " + min + " to " + max + ".");
            return n;
        }

        private static double Num(string v, string name, double min, double max)
        {
            double n;
            if (!double.TryParse(v.Trim().Replace(',', '.'), NumberStyles.Float, Inv, out n) || n < min || n > max)
                throw new FormatException("Expert: " + name + " must be a number from " + min.ToString(Inv) + " to " + max.ToString(Inv) + ".");
            return n;
        }

        private static bool YesNo(string v, string name)
        {
            string t = v.Trim().ToLowerInvariant();
            if (t == "yes" || t == "on" || t == "true" || t == "1") return true;
            if (t == "no" || t == "off" || t == "false" || t == "0") return false;
            throw new FormatException("Expert: " + name + " must be yes or no.");
        }

        /// <summary>A problem with the values, or null when they are fine.</summary>
        public string Validate()
        {
            try { Apply(new AppSettings()); Plan(new EncodePlan(), 25); return null; }
            catch (FormatException ex) { return ex.Message; }
        }

        /// <summary>
        /// The settings a transmission uses: Settings itself, or with Expert Mode on and expert values
        /// in the parameters, a copy with them applied.
        /// </summary>
        public static AppSettings Effective(TxParams p, AppSettings s)
        {
            if (s == null || p == null || !s.ExpertMode || p.Expert == null || p.Expert.IsEmpty) return s;
            return p.Expert.Apply(s);
        }

        /// <summary>Expert values in use for these parameters (null when Expert Mode is off).</summary>
        public static ExpertParams Active(TxParams p, AppSettings s)
        {
            return s != null && p != null && s.ExpertMode && p.Expert != null && !p.Expert.IsEmpty ? p.Expert : null;
        }

        /// <summary>The settings this transmission uses: a copy of Settings with the overrides applied.</summary>
        public AppSettings Apply(AppSettings s)
        {
            var e = JsonConvert.DeserializeObject<AppSettings>(JsonConvert.SerializeObject(s)) ?? s;
            if (Has(ConstantRate)) e.StrictCbr = YesNo(ConstantRate, "Constant video rate");
            if (Has(BufferFactor)) e.BufFactor = Num(BufferFactor, "Buffer factor", 0.1, 10);
            if (Has(AudioCodec)) e.AudioCodec = AudioCodec.Trim();
            if (Has(AudioSampleRate)) e.AudioSampleRate = Int(AudioSampleRate, "Audio sample rate", 8000, 96000);
            if (Has(AudioOffset)) e.AudioOffset = Num(AudioOffset, "Audio sync offset", -10, 10);
            if (Has(ServiceName)) e.Callsign = ServiceName.Trim();
            if (Has(ServiceProvider)) e.ServiceProvider = ServiceProvider.Trim();
            if (Has(VideoPid)) e.VideoPid = Int(VideoPid, "Video PID", 16, 8190);
            if (Has(AudioPid)) e.AudioPid = Int(AudioPid, "Audio PID", 16, 8190);
            if (Has(PmtPid)) e.PmtPid = Int(PmtPid, "PMT PID", 16, 8190);
            if (Has(PcrPeriodMs)) e.PcrPeriod = Int(PcrPeriodMs, "PCR period", 1, 1000);
            if (Has(PatPeriodS)) e.PatPeriod = Num(PatPeriodS, "PAT period", 0.01, 10);
            if (Has(MaxDelayMs)) e.MaxDelayMs = Int(MaxDelayMs, "Max delay", 0, 60000);
            return e;
        }

        /// <summary>Video bitrate and keyframe overrides on the calculated plan.</summary>
        public void Plan(EncodePlan plan, double fps, double bufFactor = 1)
        {
            if (Has(VideoBitrateK))
            {
                plan.VideoBitrateK = Int(VideoBitrateK, "Video bitrate", 10, 100000);
                plan.MaxBitrate = (long)plan.VideoBitrateK * 1000;
                plan.TargetBitrate = (long)(plan.MaxBitrate / 1.65);
                plan.BufSizeK = Math.Truncate(plan.VideoBitrateK * bufFactor);
            }
            if (Has(KeyframeSeconds))
                plan.Keyframe = Math.Max(1, (int)Math.Round(Num(KeyframeSeconds, "Keyframe interval", 0.1, 60) * fps));
        }
    }
}
