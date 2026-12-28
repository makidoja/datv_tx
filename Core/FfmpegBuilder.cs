using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DatvTx.Core
{
    /// <summary>
    /// Builds the ffmpeg command line exactly as DATV-TX.bat does (:ENCODER section).
    /// </summary>
    public static class FfmpegBuilder
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>
        /// At 10 fps and below, average the source frames that would otherwise be dropped into each kept
        /// frame (like a camera's shutter blur), so motion looks smooth instead of stepped. The source is
        /// first brought to 30 fps, a whole multiple of the output rate, so the blend is even.
        /// VMAF tests: a 3-frame blend at 10 fps also encodes better (+2 to +8); a 2-frame blend
        /// (12.5 / 15 fps) gives ghosted double edges that encode worse, so those rates are left alone.
        /// </summary>
        public static string SmoothMotionFilter(TxParams p)
        {
            if (!p.SmoothMotion || p.Fps <= 0 || p.Fps > 10 || DvbCalc.IsNarrow(p.SymbolRateKs)) return null;   // DG7NDV: blending blurs narrow signals
            if (p.Input == InputType.SyncTest || p.Input == InputType.Pictures) return null;   // blending would smear the one-frame sync marks
            int k = Math.Max(3, (int)Math.Round(30.0 / p.Fps));
            double norm = p.Fps * k;
            string size = (p.ImageSize ?? "").Replace('x', ':');
            return "scale=" + size + ",fps=" + N(norm) + ",tmix=frames=" + k + ",fps=" + N(p.Fps);
        }

        public static string Q(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            if (s.IndexOfAny(new[] { ' ', '&', '"', '(', ')', ',' }) < 0) return s;
            return "\"" + s.Replace("\"", "\\\"") + "\"";
        }

        private static string N(double d) { return d.ToString("0.###", Inv); }

        /// <summary>
        /// Audio sample rate: AAC at very low bitrates sounds better (and ffmpeg stops warning) at a lower rate.
        /// FFmpeg's own AAC encoder also has a minimum bitrate that depends on the sample rate (it cannot
        /// go lower however low -b:a is set), so below that the sample rate is lowered until the minimum
        /// fits the requested bitrate.
        /// </summary>
        public static int AudioRate(TxParams p, AppSettings s)
        {
            int ch = AudioChannelCount(p);
            double perChannel = p.AudioBitrateK / (double)ch;
            int rate = s.AudioSampleRate;
            if (s.AudioCodec == "aac" || s.AudioCodec == "libfdk_aac")
            {
                if (perChannel <= 8) rate = System.Math.Min(rate, 24000);
                else if (perChannel <= 16) rate = System.Math.Min(rate, 32000);
            }
            if (s.AudioCodec == "aac" && AacMinimumK(ch, rate) > p.AudioBitrateK + 1.5)
            {
                foreach (int r in new[] { 32000, 24000, 16000 })
                {
                    if (r >= rate) continue;
                    rate = r;
                    if (AacMinimumK(ch, r) <= p.AudioBitrateK + 1.5) break;
                }
            }
            return rate;
        }

        private static int AudioChannelCount(TxParams p)
        {
            return p.AudioChannels == 1 || p.AudioChannels == 6 ? p.AudioChannels : 2;
        }

        /// <summary>
        /// Lowest bitrate (kbit/s, including the ADTS headers carried in the TS) that FFmpeg's built-in
        /// AAC encoder produces, measured with FFmpeg 6.1. Asking for less still gives this much.
        /// </summary>
        public static double AacMinimumK(int channels, int sampleRate)
        {
            double mono = sampleRate <= 16000 ? 9.0 : sampleRate <= 24000 ? 11.7 : sampleRate <= 32000 ? 13.2 : 17.0;
            double stereo = sampleRate <= 16000 ? 13.0 : sampleRate <= 24000 ? 16.8 : sampleRate <= 32000 ? 18.8 : 24.2;
            if (channels == 1) return mono;
            if (channels == 2) return stereo;
            return stereo * channels / 2.0;
        }

        /// <summary>
        /// PCR, PAT and SDT intervals. DG7NDV: at 35 KS and below the tables and time stamps alone would fill much of the
        /// channel, so they go less often: a PCR at least every 100 ms, the PAT every 2 s, the SDT every 5 s.
        /// </summary>
        public static string TableTiming(TxParams p, AppSettings s)
        {
            bool narrow = DvbCalc.IsNarrow(p.SymbolRateKs);
            return "-pcr_period " + (narrow ? Math.Max(s.PcrPeriod, NarrowPcrMs) : s.PcrPeriod) + " -pat_period " + N(narrow ? Math.Max(s.PatPeriod, 2) : s.PatPeriod)
                + (narrow ? " -sdt_period 5" : "");
        }

        /// <summary>Shortest PCR interval on a narrow signal (ms).</summary>
        public const int NarrowPcrMs = 100;

        /// <summary>The longest PCR gap to call good: DVB's 40 ms, or on a narrow signal 150 ms or 5 packets' time, whichever is
        /// longer (at 23 kbit/s one packet takes 65 ms, and the muxer can only put a PCR on a video packet).</summary>
        public static double PcrLimitMs(bool narrow, double tsK)
        {
            if (!narrow) return 40;
            return Math.Max(NarrowPcrMs + 50, tsK > 0 ? 5 * 188 * 8 / tsK : 0);
        }

        /// <summary>Audio bitrate the encoder will really use (kbit/s), for the TS budget.</summary>
        public static double ExpectedAudioK(TxParams p, AppSettings s)
        {
            if (s.AudioCodec != "aac") return p.AudioBitrateK;
            return System.Math.Max(p.AudioBitrateK, AacMinimumK(AudioChannelCount(p), AudioRate(p, s)));
        }

        /// <param name="inputOverride">Replaces the input section (used by the build self-test).</param>
        /// <param name="outputPrefix">Inserted before the output (e.g. "-t 4" for the self-test).</param>
        public static string BuildArgs(TxParams p, AppSettings s, EncodePlan e, string outputUrl, string inputOverride = null, string outputPrefix = null)
        {
            var a = new List<string>();
            a.Add("-hide_banner");
            a.Add("-itsoffset " + N(s.AudioOffset + e.LipSyncS));
            // ---- input
            // Current FFmpeg (7.x/8.x) no longer accepts -thread_queue_size on inputs, so only the
            // DirectShow real-time buffer is set here.
            string rtbuf = "-rtbufsize " + s.RtBufMb + "M";
            // No sound (DVB tab, or a narrow signal): the sound device isn't opened at all. Opened and never read, Windows
            // filled its buffer and FFmpeg logged "real-time buffer ... too full ... frame dropped!" ~200,000 times a second.
            bool skipAudioDevice = DvbCalc.NoSound(p, e.TsBitrateK);
            if (inputOverride != null)
            {
                a.Add(inputOverride);
            }
            else
            {
                switch (p.Input)
                {
                    case InputType.Capture:
                        if (Platform.IsWindows)
                        {
                            a.Add("-f dshow " + rtbuf + " -i " + Q("video=" + p.VideoDevice));
                            if (!string.IsNullOrWhiteSpace(p.AudioDevice) && !skipAudioDevice)
                                a.Add("-f dshow " + rtbuf + " -i " + Q("audio=" + p.AudioDevice));
                        }
                        else
                        {
                            // Linux: V4L2 camera (incl. OBS Virtual Camera via v4l2loopback), PulseAudio/PipeWire audio
                            a.Add("-f v4l2 -i " + Q(Platform.DeviceId(p.VideoDevice)));
                            if (!string.IsNullOrWhiteSpace(p.AudioDevice) && !skipAudioDevice)
                                a.Add("-f pulse -i " + Q(Platform.DeviceId(p.AudioDevice)));
                        }
                        break;
                    case InputType.NetworkUdp:
                        a.Add("-i " + Q(s.InputUdp));
                        break;
                    case InputType.NetworkRtmp:
                        a.Add("-f flv " + (s.RtmpListen ? "-listen 1 " : "") + "-i " + Q(s.InputRtmp));
                        break;
                    case InputType.NetworkUrl:
                        a.Add(NetworkSource.InputArgs(s.InputUrl));
                        break;
                    case InputType.NetworkSrt:
                        a.Add("-i " + Q(s.InputSrt));
                        break;
                    case InputType.File:
                        a.Add("-re -stream_loop " + s.FileLoop + " -i " + Q(p.InputFile));
                        break;
                    case InputType.SyncTest:
                        a.Add(SyncTestCard.InputArgs(p, s.Callsign));
                        break;
                    case InputType.TestCard:
                        a.Add(TestCard.InputArgs(p, s));
                        break;
                    case InputType.Pictures:
                        a.Add(PictureCard.InputArgs(p, s));
                        break;
                }
            }

            if (IsPassThrough(p, inputOverride))
                return PassThroughTail(a, p, s, e, !s.Vbr, "-muxrate " + MuxrateBps(e.TsBitrateK).ToString(Inv), outputUrl, outputPrefix);

            bool noSound = DvbCalc.NoSound(p, e.TsBitrateK);
            if (!noSound) a.Add("-ar " + AudioRate(p, s));
            a.Add("-vcodec " + p.Codec);
            string smooth = p.Input == InputType.Pictures && inputOverride == null ? PictureCard.VideoFilter(p, s) : SmoothMotionFilter(p);
            // DG7NDV: camera, file and screen at 35 KS and below get the callsign in large letters over the picture
            if (DvbCalc.IsNarrow(p.SymbolRateKs) && (inputOverride != null || (p.Input != InputType.TestCard && p.Input != InputType.Pictures))
                && !string.IsNullOrWhiteSpace(s.Callsign))
                smooth = (smooth ?? "scale=" + (p.ImageSize ?? "").Replace('x', ':')) + ",drawtext=" + SyncTestCard.FontOption()
                    + ":text='" + SyncTestCard.CleanText(s.Callsign.Trim().ToUpperInvariant())
                    + "':fontsize=h/5:fontcolor=white:box=1:boxcolor=black:boxborderw=4:x=(w-tw)/2:y=h-th-8";
            if (smooth != null) a.Add("-vf " + Q(smooth));
            a.Add("-s " + p.ImageSize);
            // Webcams often deliver MJPEG/YUY2 (4:2:2). GPU encoders reject 4:2:2 and DATV receivers
            // expect 4:2:0, so always convert. VVC picks its own 10-bit format.
            if (p.Codec.EndsWith("_qsv", StringComparison.Ordinal)) a.Add("-pix_fmt nv12");
            else if (p.Codec != "libvvenc") a.Add("-pix_fmt yuv420p");
            // SVT-AV1 runs in capped-CRF mode (below), where a -b:v target makes it refuse to start.
            if (p.Codec != "libsvtav1") a.Add("-b:v " + N(e.VideoBitrateK) + "K");

            string fps = N(p.Fps);
            var expert = ExpertParams.Active(p, s);
            string preset = expert != null && !string.IsNullOrWhiteSpace(expert.Preset) ? expert.Preset.Trim()
                          : string.IsNullOrEmpty(p.Preset) ? s.PresetSoft : p.Preset;
            // The TS muxer pads to the exact channel rate (-muxrate), so the encoder need not be forced
            // constant: cap it (maxrate) and let it spend less on still scenes. The buffer stays at the
            // original size; a bigger one let bursts exceed the channel rate.
            string shaping = s.StrictCbr
                ? "-minrate " + N(e.VideoBitrateK) + "K -maxrate " + N(e.VideoBitrateK) + "K -bufsize " + N(e.BufSizeK) + "K"
                : "-maxrate " + N(e.VideoBitrateK) + "K -bufsize " + N(e.BufSizeK) + "K";
            string muxrate = "-muxrate " + MuxrateBps(e.TsBitrateK).ToString(Inv);   // bit/s, exact
            bool cbr = !s.Vbr;

            switch (p.Codec)
            {
                case "h264_nvenc":
                case "hevc_nvenc":
                    a.Add("-preset " + Codecs.NvencPresetFor(s.PresetHard, preset) + " -r " + fps + " -rc-lookahead 10 -no-scenecut 1 -zerolatency 1 -b_ref_mode 0 -bf 0");
                    a.Add(shaping);
                    break;
                case "libx264":
                    a.Add("-preset " + preset + " -r " + fps + " -x264-params rc-lookahead=10:no-scenecut=1");
                    a.Add(shaping);
                    break;
                case "libx265":
                    a.Add("-preset " + preset + " -r " + fps);
                    a.Add(shaping);
                    break;
                case "h264_amf":
                    a.Add("-usage lowlatency -quality " + Codecs.AmfQuality(preset) + " -rc cbr -bf 0 -r " + fps);
                    a.Add(shaping);
                    break;
                case "hevc_amf":
                case "av1_amf":
                    a.Add("-usage lowlatency -quality " + Codecs.AmfQuality(preset) + " -rc cbr -r " + fps);
                    a.Add(shaping);
                    break;
                case "h264_qsv":
                case "hevc_qsv":
                    a.Add("-preset " + preset.Replace("ultrafast", "veryfast").Replace("superfast", "veryfast") + " -look_ahead 0 -r " + fps);
                    a.Add(shaping);
                    break;
                case "libvvenc":
                    // DL5OCD's custom build had -subjopt; standard FFmpeg's libvvenc does not.
                    a.Add("-preset " + s.PresetVvc + " -r " + fps);
                    a.Add("-vvenc-params RefreshSec=2:targetBitrate=" + e.TargetBitrate + ":MaxBitrate=" + e.MaxBitrate + ":FirstPassMode=2:POC0IDR=1");
                    break;
                // AV1 goes in the transport stream like the other codecs (FFmpeg's form: private data PID 0x06, one
                // temporal unit per PES, sequence header at each keyframe), which DH1RK's OpenTuner receives.
                case "av1_nvenc":
                    a.Add("-preset " + Codecs.NvencPresetFor(s.PresetHard, preset) + " -r " + fps + " -rc-lookahead 10 -no-scenecut 1 -zerolatency 1 -bf 0");
                    a.Add(shaping);
                    break;
                case "libaom-av1":
                    a.Add("-usage realtime -cpu-used 8 -row-mt 1 -r " + fps);
                    a.Add(shaping);
                    break;
                case "libsvtav1":
                    // Capped CRF: SVT-AV1's CBR mode ignores -maxrate and overshot the video budget by up to ~70% on busy
                    // pictures, overfilling the TS ("dts < pcr, TS is invalid"). CRF 30 with a hard ceiling (mbr) at 93% of
                    // the video budget stays inside it. Short hierarchy (8 frames) keeps the delay down; preset 9 is the
                    // fastest SVT recommends for live use in this mode.
                    a.Add("-preset 9 -r " + fps + " -crf 30 -svtav1-params tune=0:hierarchical-levels=3:mbr="
                          + N(Math.Max(10, Math.Floor(e.VideoBitrateK * 0.93))));
                    break;
            }

            a.Add("-g " + e.Keyframe);
            if (expert != null)
            {
                if (!string.IsNullOrWhiteSpace(expert.Tune)) a.Add("-tune " + expert.Tune.Trim());
                if (!string.IsNullOrWhiteSpace(expert.Profile)) a.Add("-profile:v " + expert.Profile.Trim());
                if (!string.IsNullOrWhiteSpace(expert.ExtraVideoArgs)) a.Add(expert.ExtraVideoArgs.Trim());
            }
            if (noSound) a.Add("-an");   // DG7NDV: on the narrowest signals there is no room for sound next to a picture
            else
            {
                a.Add("-acodec " + s.AudioCodec);
                // AAC in a DVB transport stream (ADTS) carries mono, stereo or 5.1 here; anything else -> stereo.
                a.Add("-ac " + (p.AudioChannels == 1 || p.AudioChannels == 6 ? p.AudioChannels : 2));
                a.Add("-b:a " + p.AudioBitrateK + "k");
                // FFmpeg's own AAC encoder uses "intensity stereo" by default: at DATV bitrates it rebuilds both channels from
                // one, and near-mono sources (a single microphone, mono uploads) come out rough. Off, the error measured
                // 4-10 dB lower at 16-32 kb/s, matching what mono sounds like.
                if (string.Equals((s.AudioCodec ?? "").Trim(), "aac", StringComparison.OrdinalIgnoreCase)) a.Add("-aac_is 0");
            }
            a.Add("-f mpegts");
            if (cbr) a.Add(muxrate);
            a.Add("-streamid 0:" + s.VideoPid + (noSound ? "" : " -streamid 1:" + s.AudioPid));
            a.Add("-max_delay " + e.MaxDelayMs + "K");
            a.Add("-max_interleave_delta " + e.MaxInterleaveS + "M");
            a.Add(TableTiming(p, s));
            a.Add("-mpegts_original_network_id " + s.NetworkId + " -mpegts_transport_stream_id " + s.StreamId + " -mpegts_service_id " + s.ServiceId);
            a.Add("-mpegts_pmt_start_pid " + s.PmtPid + " -mpegts_start_pid " + s.StartPid);
            a.Add("-metadata service_provider=" + Q(s.ServiceProvider));
            a.Add("-metadata service_name=" + Q(s.Callsign));
            if (!noSound) a.Add("-af " + AudioFilter(p, s));
            if (expert != null && !string.IsNullOrWhiteSpace(expert.ExtraOutputArgs)) a.Add(expert.ExtraOutputArgs.Trim());
            if (outputPrefix != null) a.Add(outputPrefix);
            a.Add(Q(outputUrl));

            var sb = new StringBuilder();
            foreach (var part in a) { if (sb.Length > 0) sb.Append(' '); sb.Append(part); }
            return sb.ToString();
        }

        /// <summary>Pass-through applies to the network inputs only (UDP, SRT, RTMP, URL).</summary>
        public static bool IsPassThrough(TxParams p, string inputOverride = null)
        {
            return inputOverride == null && p != null && p.PassThrough && NetworkSource.IsNetwork(p.Input);
        }

        /// <summary>
        /// Pass-through: the first picture and sound of the input are copied as they are (no decoding, no second
        /// encode, so no second loss of quality and less delay) and re-packed into a transport stream at the channel
        /// rate, with DATV-TX's PIDs, service name, tables and PCR timing. The sender must keep its bitrate inside the
        /// channel: see <see cref="ObsAdvice"/>.
        /// </summary>
        private static string PassThroughTail(List<string> a, TxParams p, AppSettings s, EncodePlan e, bool cbr, string muxrate, string outputUrl, string outputPrefix)
        {
            a.Add("-map 0:v:0 -map 0:a:0? -c copy");
            a.Add("-f mpegts");
            if (cbr) a.Add(muxrate);
            a.Add("-streamid 0:" + s.VideoPid + " -streamid 1:" + s.AudioPid);
            a.Add("-max_delay " + e.MaxDelayMs + "K");
            a.Add("-max_interleave_delta " + e.MaxInterleaveS + "M");
            a.Add(TableTiming(p, s));
            a.Add("-mpegts_original_network_id " + s.NetworkId + " -mpegts_transport_stream_id " + s.StreamId + " -mpegts_service_id " + s.ServiceId);
            a.Add("-mpegts_pmt_start_pid " + s.PmtPid + " -mpegts_start_pid " + s.StartPid);
            a.Add("-metadata service_provider=" + Q(s.ServiceProvider));
            a.Add("-metadata service_name=" + Q(s.Callsign));
            if (outputPrefix != null) a.Add(outputPrefix);
            a.Add(Q(outputUrl));
            return string.Join(" ", a);
        }

        /// <summary>What to set in OBS (Settings → Output → Recording, Type: Custom Output (FFmpeg)) so its stream fits the
        /// channel: video a little under DATV-TX's video budget, capped, a keyframe every 5 s, and the audio.</summary>
        public static string ObsAdvice(TxParams p, AppSettings s, EncodePlan e)
        {
            int v = (int)Math.Max(10, Math.Floor(e.VideoBitrateK * 0.9));
            int gop = (int)Math.Round(Math.Max(1, p.Fps) * 5);
            string url = (s.InputUdp ?? "").Trim();
            if (!url.StartsWith("udp://", StringComparison.OrdinalIgnoreCase)) url = "udp://127.0.0.1:10000";
            int q = url.IndexOf('?');
            string send = (q > 0 ? url.Substring(0, q) : url).Replace("@", "") + "?pkt_size=1316";
            bool hevc = p.Codec.Contains("265") || p.Codec.Contains("hevc");
            return "OBS → Settings → Output → Output Mode: Advanced → Recording → Type: Custom Output (FFmpeg)\n"
                 + "  FFmpeg Output Type: Output to URL     File path or URL: " + send + "     Container Format: mpegts\n"
                 + "  Video Bitrate: " + v + " Kbps     Keyframe interval: " + gop + " frames     Rescale Output: " + p.ImageSize + "\n"
                 + "  Video Encoder: " + (hevc ? "hevc_nvenc (NVIDIA) or libx265" : "h264_nvenc (NVIDIA) or libx264")
                 + "     Video Encoder Settings: maxrate=" + v + "k bufsize=" + v + "k" + (hevc ? "" : " bf=0") + "\n"
                 + "  Audio Bitrate: " + p.AudioBitrateK + " Kbps     Audio Encoder: aac\n"
                 + "  OBS → Settings → Video: FPS " + N(p.Fps) + ".  Then press Start Recording in OBS (any order with START here).";
        }

        /// <summary>
        /// Audio filters: keep sync, and set the level. FFmpeg mixes stereo to mono as 0.71·L + 0.71·R, which is 3 dB louder
        /// than either channel and clips a source that peaks near full scale (harsh, "scratchy" bass), so mono is brought
        /// down 3 dB. Settings → Audio level (dB) adds to that.
        /// </summary>
        public static string AudioFilter(TxParams p, AppSettings s)
        {
            double db = Math.Max(-30, Math.Min(20, s.AudioGainDb)) + (p.AudioChannels == 1 ? -3 : 0);
            string f = "aresample=async=1";
            if (Math.Abs(db) >= 0.05) f += ",volume=" + db.ToString("0.#", CultureInfo.InvariantCulture) + "dB";
            f += AudioMeter;
            if (!s.AudioLimiter) return f;
            // FFmpeg 4.4 (Ubuntu 22.04 / Mint 21) has no alimiter "level" option (and no auto level to switch off).
            if (!FfmpegCaps.FilterHasOption(s.FfmpegExeFor(p.Codec), "alimiter", "level"))
                return f + AudioLimiterFilter.Replace(":level=disabled", "");
            return f + AudioLimiterFilter;
        }

        /// <summary>
        /// After the level: the peak level, for the transmit window's audio meter (measured before the limiter,
        /// so it shows when the input is too hot), then a gentle limiter at -1 dBFS (no make-up gain), so a loud
        /// moment is held just below full scale instead of clipping.
        /// </summary>
        public const string AudioMeter =
            ",astats=metadata=1:reset=1" +
            ",ametadata=mode=print:key=lavfi.astats.Overall.Peak_level";

        /// <summary>
        /// Optional limiter (Settings → Transport stream → Audio limiter, off by default). Testers heard v1.6.1's fast
        /// limiter (50 ms release) roughen sustained bass: on loud music it works all the time and its gain moves within
        /// each bass cycle. Now a slower release and auto release control, and only when asked for.
        /// </summary>
        public const string AudioLimiterFilter = ",alimiter=limit=0.891:attack=5:release=300:asc=1:level=disabled";

        /// <summary>Meter and limiter together (as used when the limiter is on).</summary>
        public const string AudioMeterAndLimiter = AudioMeter + AudioLimiterFilter;

        /// <summary>UDP/SRT URL with the packet options the script uses.</summary>
        /// <summary>
        /// Makes FFmpeg send UDP at an even rate (just above the TS bitrate) instead of a burst per video frame.
        /// Receivers with small buffers, like a Portsdown's IPTS input on port 10000, lose the big keyframe bursts
        /// otherwise: audio gets through but the picture never starts.
        /// </summary>
        /// <summary>The TS muxer rate in bit/s for a TS bitrate in kbit/s (to the bit, as the PCR clock depends on it).</summary>
        public static long MuxrateBps(double tsK) { return (long)Math.Floor(tsK * 1000 + 1e-6); }

        public static string Paced(string url, double tsBitrateK)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("udp://", StringComparison.OrdinalIgnoreCase) || tsBitrateK <= 0) return url;
            if (url.IndexOf("bitrate=", StringComparison.OrdinalIgnoreCase) >= 0) return url;
            long bps = (long)Math.Round(tsBitrateK * 1000 * 1.02);
            // With bitrate= FFmpeg really allocates the fifo, and fifo_size counts 188-byte packets: "50M" would be
            // ~9 GB and fails (Cannot allocate memory). Use about 4 s of stream instead.
            long fifo = Math.Max(20000, (long)(tsBitrateK * 1000 * 4 / 8 / 188));
            int q = url.IndexOf('?');
            string head = q < 0 ? url : url.Substring(0, q);
            var parts = new System.Collections.Generic.List<string>();
            if (q >= 0)
                foreach (var kv in url.Substring(q + 1).Split('&'))
                    if (kv.Length > 0 && !kv.StartsWith("fifo_size=", StringComparison.OrdinalIgnoreCase)) parts.Add(kv);
            parts.Add("fifo_size=" + fifo.ToString(CultureInfo.InvariantCulture));
            parts.Add("bitrate=" + bps.ToString(CultureInfo.InvariantCulture));
            parts.Add("burst_bits=" + (1316 * 8 * 2).ToString(CultureInfo.InvariantCulture));
            return head + "?" + string.Join("&", parts);
        }

        public static string StreamUrl(string host, int port, StreamProtocol protocol, int fifoMb)
        {
            if (protocol == StreamProtocol.Srt)
                return "srt://" + host + ":" + port + "?pkt_size=1316";
            return "udp://" + host + ":" + port + "?pkt_size=1316&overrun_nonfatal=1&fifo_size=" + fifoMb + "M";
        }
    }
}
