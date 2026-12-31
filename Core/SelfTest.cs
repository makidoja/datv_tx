using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using MQTTnet;
using MQTTnet.Client;

namespace DatvTx.Core
{
    /// <summary>
    /// Build-time check (DatvTx.exe --selftest): runs every CPU codec through the real command
    /// builder against the bundled ffmpeg, using a test pattern and tone, and fails if any encoder
    /// rejects its options. GPU encoders need hardware, so they are only checked for presence.
    /// </summary>
    public static class SelfTest
    {
        public static int Run(string logPath)
        {
            var log = new StringBuilder();
            var s = new AppSettings();
            s.Normalise();
            int failures = 0;
            string tmp = Path.Combine(Path.GetTempPath(), "datvtx-selftest");
            Directory.CreateDirectory(tmp);

            string[] cpu = { "libx264", "libx265", "libvvenc", "libsvtav1", "libaom-av1" };
            int[] rates = { 333, 125, 1000, 4000 };
            // Linux uses the distribution's FFmpeg, which may lack some encoders (e.g. H.266): skip those there.
            string available;
            RunFfmpeg(s.FfmpegExe, "-hide_banner -encoders", 30000, out available);
            log.AppendLine("FFmpeg: " + s.FfmpegExe);
            foreach (string codec in cpu)
                foreach (int sr in rates)
                {
                    if (!Platform.IsWindows && (available ?? "").IndexOf(" " + codec + " ", StringComparison.Ordinal) < 0)
                    {
                        if (sr == rates[0]) log.AppendLine("SKIP " + codec + " (not in this FFmpeg build)");
                        continue;
                    }
                    var p = new TxParams { Codec = codec, SymbolRateKs = sr, Fec = "2/3", Fps = 25, ImageSize = sr < 250 ? "640x360" : "1280x720", AudioBitrateK = 16 };
                    var plan = EncodePlan.Build(p, s, DvbCalc.TsBitrateK(p), false);
                    string outFile = Path.Combine(tmp, codec + "-" + sr + ".ts");
                    string input = "-f lavfi -i testsrc2=size=1280x720:rate=30,format=yuvj422p -f lavfi -i sine=frequency=1000:sample_rate=44100";
                    string args = FfmpegBuilder.BuildArgs(p, s, plan, outFile, input, "-t 3 -y");
                    string output;
                    int code = RunFfmpeg(s.FfmpegExe, args, 180000, out output);
                    long size = File.Exists(outFile) ? new FileInfo(outFile).Length : 0;
                    bool ok = code == 0 && size > 1000;
                    string av1 = "";
                    if (ok && Codecs.IsAv1(codec))
                    {
                        // the form DH1RK's OpenTuner reads: private data PID, each PES a temporal unit, a sequence header at the keyframe
                        int units, withTd, withSeq;
                        Av1TsCheck(File.ReadAllBytes(outFile), s.VideoPid, out units, out withTd, out withSeq);
                        // and the TS was never overfilled (SVT-AV1 used to overshoot: "dts < pcr, TS is invalid")
                        int overfill = System.Text.RegularExpressions.Regex.Matches(output ?? "", "dts < pcr").Count;
                        ok = units > 10 && withTd == units && withSeq >= 1 && overfill == 0;
                        if (overfill > 0) av1 = "  TS overfilled " + overfill + " times;";
                        av1 += "  AV1 in TS: " + units + " temporal units, " + withSeq + " with sequence header";
                        // and the MONITOR converter turns it into Matroska (EBML header first)
                        var conv = new DatvTx.Core.Av1.Av1TsToMatroska();
                        byte[] ts = File.ReadAllBytes(outFile);
                        var convLog = new StringBuilder();
                        Action<string> grab = t => { if (convLog.Length < 3000) convLog.AppendLine("    converter: " + t); };
                        DatvTx.Core.Av1.Log.Message += grab;
                        try { conv.Push(ts, 0, ts.Length); } finally { DatvTx.Core.Av1.Log.Message -= grab; }
                        byte[] first; long mkv = 0; bool ebml = conv.Output.TryPeek(out first) && first.Length > 4 && first[0] == 0x1A && first[1] == 0x45 && first[2] == 0xDF && first[3] == 0xA3;
                        string mkvFile = Path.ChangeExtension(outFile, ".mkv");
                        using (var fs = File.Create(mkvFile)) foreach (var c in conv.Output) { fs.Write(c, 0, c.Length); mkv += c.Length; }
                        string dec;
                        int dcode = RunFfmpeg(s.FfmpegExe, "-hide_banner -i \"" + mkvFile + "\" -f null -", 60000, out dec);
                        var fr = System.Text.RegularExpressions.Regex.Matches(dec ?? "", @"frame=\s*(\d+)");
                        int frames = fr.Count > 0 ? int.Parse(fr[fr.Count - 1].Groups[1].Value) : 0;
                        bool plays = dcode == 0 && (dec ?? "").Contains("Video: av1") && (dec ?? "").Contains("Audio: aac") && frames > 10;
                        ok = ok && ebml && plays;
                        av1 += ", monitor Matroska " + mkv + " bytes, FFmpeg decodes " + frames + " frames" + (plays ? "" : " FAILED");
                        if (!plays)
                        {
                            log.AppendLine("    converter units: video " + conv.VideoUnits + ", audio frames " + conv.AudioFrames + ", dropped " + conv.DroppedUnits);
                            log.Append(convLog.ToString());
                            log.AppendLine(Indent(Tail(dec, 12)));
                        }
                    }
                    if (!ok) failures++;
                    log.AppendLine((ok ? "PASS " : "FAIL ") + codec + " " + sr + "KS  exit=" + code + " bytes=" + size + av1);
                    if (!ok)
                    {
                        log.AppendLine("  ffmpeg " + args);
                        log.AppendLine(Indent(Tail(output, 25)));
                    }
                }

            // Expert Mode: overrides reach FFmpeg and the stream; with Expert Mode off they are ignored.
            {
                var x = new ExpertParams
                {
                    VideoBitrateK = "400", KeyframeSeconds = "1", Tune = "zerolatency", Profile = "main",
                    ServiceName = "EXPERTTEST", VideoPid = "300", ExtraOutputArgs = "-mpegts_flags +resend_headers"
                };
                var p = new TxParams { Codec = "libx264", SymbolRateKs = 1000, Fec = "2/3", Fps = 25, ImageSize = "1280x720", AudioBitrateK = 32, Expert = x };
                var off = s.Clone(); off.ExpertMode = false;
                var on = s.Clone(); on.ExpertMode = true;
                string offArgs = FfmpegBuilder.BuildArgs(p, ExpertParams.Effective(p, off), EncodePlan.Build(p, ExpertParams.Effective(p, off), DvbCalc.TsBitrateK(p), false), "out.ts");
                var es = ExpertParams.Effective(p, on);
                var plan = EncodePlan.Build(p, es, DvbCalc.TsBitrateK(p), false);
                string outFile = Path.Combine(tmp, "expert.ts");
                string input = "-f lavfi -i testsrc2=size=1280x720:rate=25 -f lavfi -i sine=frequency=1000:sample_rate=48000";
                string args = FfmpegBuilder.BuildArgs(p, es, plan, outFile, input, "-t 3 -y");
                string output, probe;
                int code = RunFfmpeg(s.FfmpegExe, args, 180000, out output);
                RunFfmpeg(s.FfmpegExe, "-hide_banner -i \"" + outFile + "\"", 30000, out probe);
                bool argsOk = args.Contains("-b:v 400K") && args.Contains("-g 25") && args.Contains("-tune zerolatency") &&
                              args.Contains("-profile:v main") && args.Contains("-streamid 0:300") && args.Contains("+resend_headers") &&
                              args.Contains("service_name=") && args.Contains("EXPERTTEST");
                bool offOk = !offArgs.Contains("EXPERTTEST") && !offArgs.Contains("-tune ") && !offArgs.Contains("-b:v 400K");
                bool streamOk = probe.Contains("EXPERTTEST") && probe.IndexOf("0x12c", StringComparison.OrdinalIgnoreCase) >= 0;
                bool ok = code == 0 && argsOk && offOk && streamOk;
                if (!ok) failures++;
                log.AppendLine((ok ? "PASS " : "FAIL ") + "Expert Mode overrides  exit=" + code + " args=" + argsOk + " off-ignored=" + offOk + " stream=" + streamOk);
                if (!ok) { log.AppendLine("  ffmpeg " + args); log.AppendLine(Indent(Tail(output + "\n" + probe, 25))); }

                var bad = new ExpertParams { VideoPid = "abc" };
                bool validates = bad.Validate() != null && x.Validate() == null && new ExpertParams().IsEmpty && !x.IsEmpty;
                if (!validates) failures++;
                log.AppendLine((validates ? "PASS " : "FAIL ") + "Expert Mode value checks");
            }

            // Smooth motion: blend at 10 fps; 12.5 / 15 fps are left unblended
            foreach (double fps in new[] { 10.0, 12.5, 15.0 })
            {
                var p = new TxParams { Codec = "libx265", SymbolRateKs = 500, Fec = "2/3", Fps = fps, ImageSize = "1280x720", AudioBitrateK = 16, SmoothMotion = true };
                var plan = EncodePlan.Build(p, s, DvbCalc.TsBitrateK(p), false);
                string outFile = Path.Combine(tmp, "smooth-" + fps.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".ts");
                string input = "-f lavfi -i testsrc2=size=1280x720:rate=30,format=yuvj422p -f lavfi -i sine=frequency=1000:sample_rate=44100";
                string args = FfmpegBuilder.BuildArgs(p, s, plan, outFile, input, "-t 4 -y");
                string output, probe;
                int code = RunFfmpeg(s.FfmpegExe, args, 180000, out output);
                RunFfmpeg(s.FfmpegExe, "-hide_banner -i \"" + outFile + "\"", 30000, out probe);
                string want = fps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " fps";
                var fm = System.Text.RegularExpressions.Regex.Match(probe, @"([\d.]+) fps");
                double got;
                bool fpsOk = fm.Success && double.TryParse(fm.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out got) && Math.Abs(got - fps) < 0.01;
                bool blendExpected = fps <= 10;
                bool ok = code == 0 && args.Contains("tmix=frames=") == blendExpected && fpsOk;
                if (!ok) failures++;
                log.AppendLine((ok ? "PASS " : "FAIL ") + "smooth motion " + want + "  exit=" + code + "  " + (FfmpegBuilder.SmoothMotionFilter(p) ?? "no blend"));
                if (!ok) { log.AppendLine("  ffmpeg " + args); log.AppendLine(Indent(Tail(output + probe, 25))); }
            }

            // Generated test cards: the lavfi graphs must run with this ffmpeg (drawtext, overlay, aevalsrc)
            foreach (var tc in new[] { new { Fps = 25.0, Size = "1280x720", In = InputType.SyncTest }, new { Fps = 12.5, Size = "720x576", In = InputType.SyncTest },
                                       new { Fps = 25.0, Size = "1280x720", In = InputType.TestCard }, new { Fps = 15.0, Size = "640x360", In = InputType.TestCard } })
            {
                var p = new TxParams { Codec = "libx264", SymbolRateKs = 333, Fec = "2/3", Fps = tc.Fps, ImageSize = tc.Size, AudioBitrateK = 32, Input = tc.In };
                var plan = EncodePlan.Build(p, s, DvbCalc.TsBitrateK(p), false);
                string outFile = Path.Combine(tmp, tc.In + "-" + tc.Size + ".ts");
                var st = new AppSettings(); st.Normalise(); st.Callsign = "M0CKE";
                string args = FfmpegBuilder.BuildArgs(p, st, plan, outFile, null, "-t 3 -y");
                string output;
                int code = RunFfmpeg(s.FfmpegExe, args, 60000, out output);
                long size = File.Exists(outFile) ? new FileInfo(outFile).Length : 0;
                bool ok = code == 0 && size > 1000;
                if (!ok) failures++;
                log.AppendLine((ok ? "PASS " : "FAIL ") + (tc.In == InputType.SyncTest ? "sync test card " : "test card ") + tc.Size + " " + tc.Fps.ToString(System.Globalization.CultureInfo.InvariantCulture) + " fps  exit=" + code + " bytes=" + size);
                if (!ok) { log.AppendLine("  ffmpeg " + args); log.AppendLine(Indent(Tail(output, 25))); }
            }

            {
                bool bl = BeaconLevel.Of(-0.5) == BeaconLevel.State.Over && BeaconLevel.Of(0.3) == BeaconLevel.State.Over
                       && BeaconLevel.Of(-0.54) == BeaconLevel.State.Over && BeaconLevel.Of(-0.6) == BeaconLevel.State.Warn
                       && BeaconLevel.Of(-0.9) == BeaconLevel.State.Warn && BeaconLevel.Of(-0.94) == BeaconLevel.State.Warn
                       && BeaconLevel.Of(-0.96) == BeaconLevel.State.Ok && BeaconLevel.Of(-1.0) == BeaconLevel.State.Ok
                       && BeaconLevel.Of(-5) == BeaconLevel.State.Ok && !BeaconLevel.IsOver(double.NaN);
                if (!bl) failures++;
                log.AppendLine((bl ? "PASS " : "FAIL ") + "beacon level colours (-0.5 over, -0.9..-0.6 amber, -1.0 green)");

                // PTT queue gate
                var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
                var g1 = new PttQueueGate(t0);
                bool gq = g1.Check(20, t0.AddSeconds(0.5), t0.AddSeconds(0.6)) == PttQueueGate.Result.Wait
                       && g1.Check(30, t0.AddSeconds(1.5), t0.AddSeconds(1.6)) == PttQueueGate.Result.Wait
                       && g1.EtaSeconds.HasValue && Math.Abs(g1.EtaSeconds.Value - 7) < 0.01
                       && g1.Check(4, t0.AddSeconds(2.5), t0.AddSeconds(2.6)) == PttQueueGate.Result.JustEmptied;
                var g2 = new PttQueueGate(t0);
                gq &= g2.Check(double.NaN, DateTime.MinValue, t0.AddSeconds(1)) == PttQueueGate.Result.Wait
                   && g2.Check(double.NaN, DateTime.MinValue, t0.AddSeconds(3.1)) == PttQueueGate.Result.NoReports;
                var g3 = new PttQueueGate(t0);
                gq &= g3.Check(0, t0.AddSeconds(0.5), t0.AddSeconds(0.6)) == PttQueueGate.Result.Empty;
                var g4 = new PttQueueGate(t0);
                g4.Check(50, t0.AddSeconds(0.5), t0.AddSeconds(0.6));
                gq &= g4.Check(50, t0.AddSeconds(6), t0.AddSeconds(6.1)) == PttQueueGate.Result.NotFilling
                   && g4.Check(50, t0.AddSeconds(180), t0.AddSeconds(180.1)) == PttQueueGate.Result.TimedOut;
                if (!gq) failures++;
                log.AppendLine((gq ? "PASS " : "FAIL ") + "PTT frame-queue gate (filling waits, purge/empty opens, no reports, not filling, timeout)");

                // Radio health: rising underflows / CC errors turn it red for a while
                var rh = new RadioHealth();
                var tm = new Dictionary<string, string> { { "tx/dvbs2/queue", "12" }, { "tezuka/tx/underflow", "3" }, { "tx/dvbs2/ts/ccerror", "5" }, { "tezuka/main/temp", "52.4" } };
                rh.Update(tm, t0);
                bool rok = rh.Text == "Radio  queue 12   underflows 3   CC errors 0/min   52°C" && !rh.Bad;
                tm["tezuka/tx/underflow"] = "4"; rh.Update(tm, t0.AddSeconds(1));
                rok &= rh.Bad && rh.Problem.StartsWith("Radio underflows", StringComparison.Ordinal);
                rh.Update(tm, t0.AddSeconds(12));
                rok &= !rh.Bad;
                tm["tx/dvbs2/ts/ccerror"] = "9"; rh.Update(tm, t0.AddSeconds(13));
                rok &= rh.Bad && rh.Text.Contains("CC errors 1/min");
                if (!rok) failures++;
                log.AppendLine((rok ? "PASS " : "FAIL ") + "radio health line (queue, underflows, CC errors, temperature; red while rising)  " + rh.Text);

                // EIT variables, Tasmota replies, bring-to-level steps
                var vctx = new EitVariables.Context { S = new AppSettings { Callsign = "m0cke", Locator = "io92iq" }, P = new TxParams { TxFrequencyMHz = 2403.25, SymbolRateKs = 333, Fec = "2/3", Constellation = "qpsk", Codec = "libvvenc" }, GainDb = -12.5, Dbb = -1.04, Now = new DateTime(2026, 12, 25, 9, 5, 7) };
                string vx = EitVariables.Expand("%CALL% %LOC% %PROFILE% %CODEC% %FREQ% %GAIN% %DBB% %TIMES% %NOPE%", vctx);
                bool vok = vx == "M0CKE IO92iq 333KS QPSK 2/3 H.266 2403.250 -12.50 dB -1.0 dBb 09:05:07 %NOPE%";
                var tl = DatvTx.Core.Outputs.Tasmota.Parse("192.168.1.50, http://10.0.0.7:2/ ,host.local");
                bool tok = tl.Count == 3 && tl[0].Host == "192.168.1.50" && tl[0].Relay == 1 && tl[1].Host == "10.0.0.7" && tl[1].Relay == 2 && tl[2].Host == "host.local"
                        && DatvTx.Core.Outputs.Tasmota.State("{\"POWER\":\"ON\"}", 1) == true && DatvTx.Core.Outputs.Tasmota.State("{\"POWER2\":\"OFF\"}", 2) == false
                        && DatvTx.Core.Outputs.Tasmota.State("{}", 1) == null
                        && DatvTx.Core.Outputs.Tasmota.Energy("{\"StatusSNS\":{\"ENERGY\":{\"Total\":1.2,\"Power\":394,\"Voltage\":229}}}").Item1 == 394
                        && DatvTx.Core.Outputs.Tasmota.Energy("{\"StatusSNS\":{\"ENERGY\":{\"Power\":394,\"Voltage\":229}}}").Item2 == 229;
                bool lok = TxController.LevelStepDb(-5, -1) == 1 && TxController.LevelStepDb(-1.6, -1) == 0.5 && TxController.LevelStepDb(-1.1, -1) == 0
                        && TxController.LevelStepDb(-0.6, -1) == -0.5 && TxController.LevelStepDb(-1.3, -1) == 0.25 && TxController.LevelStepDb(double.NaN, -1) == 0;
                if (!vok) failures++;
                log.AppendLine((vok ? "PASS " : "FAIL ") + "guide variables  " + vx);
                if (!tok) failures++;
                log.AppendLine((tok ? "PASS " : "FAIL ") + "Tasmota device list and replies (power state, watts, volts)");
                if (!lok) failures++;
                log.AppendLine((lok ? "PASS " : "FAIL ") + "bring-to-level steps towards the target");

                bool np = Codecs.NvencPresetFor("True", "veryfast") == Codecs.NvencPreset("veryfast") && Codecs.NvencPresetFor(" P6 ", "veryfast") == "p6" && Codecs.NvencPresetFor("", "veryfast") == Codecs.NvencPreset("veryfast")
                       && (string)new NvencPresetConverter().ConvertFrom(null, null, "True") == "" && (string)new NvencPresetConverter().ConvertFrom(null, null, NvencPresetConverter.Follow) == "";
                if (!np) failures++;
                log.AppendLine((np ? "PASS " : "FAIL ") + "NVIDIA preset: only p1-p7 (or NVENC names) used, anything else follows the Speed preset");

                bool orate = TxController.IsOverRate(440, 416) && !TxController.IsOverRate(436, 416) && !TxController.IsOverRate(double.NaN, 416) && !TxController.IsOverRate(500, 0);
                if (!orate) failures++;
                log.AppendLine((orate ? "PASS " : "FAIL ") + "encoder over channel rate (> 5 %)");
            }

            // Pictures input: mixed JPG / PNG / BMP of different sizes in a folder, fitted, cached and
            // shown as a slideshow with the banner (clock at a fixed offset and the locator)
            try
            {
                string picDir = Path.Combine(tmp, "pictures");
                Directory.CreateDirectory(picDir);
                string picO1;
                RunFfmpeg(s.FfmpegExe, "-v error -y -f lavfi -i testsrc=s=800x600 -frames:v 1 " + FfmpegBuilder.Q(Path.Combine(picDir, "a.jpg")), 30000, out picO1);
                RunFfmpeg(s.FfmpegExe, "-v error -y -f lavfi -i smptebars=s=1920x1080 -frames:v 1 " + FfmpegBuilder.Q(Path.Combine(picDir, "b.png")), 30000, out picO1);
                RunFfmpeg(s.FfmpegExe, "-v error -y -f lavfi -i color=c=green:s=640x480 -frames:v 1 " + FfmpegBuilder.Q(Path.Combine(picDir, "c.bmp")), 30000, out picO1);
                // a sound file with a cover picture in it: the cover must not replace the slideshow
                string picSong = Path.Combine(tmp, "song.mp3");
                RunFfmpeg(s.FfmpegExe, "-v error -y -f lavfi -i sine=frequency=330:duration=3 -i " + FfmpegBuilder.Q(Path.Combine(picDir, "b.png")) + " -map 0 -map 1 -c:a libmp3lame -c:v png -disposition:v attached_pic " + FfmpegBuilder.Q(picSong), 30000, out picO1);
                var picP = new TxParams { Codec = "libx264", SymbolRateKs = 333, Fec = "2/3", Fps = 25, ImageSize = "1280x720", AudioBitrateK = 32, Input = InputType.Pictures, InputFile = picDir, PictureAudioFile = File.Exists(picSong) ? picSong : "" };
                var picPlan = EncodePlan.Build(picP, s, DvbCalc.TsBitrateK(picP), false);
                var picSt = s.Clone(); picSt.Callsign = "M0CKE"; picSt.Locator = "io92iq"; picSt.TestCardTime = "+10"; picSt.PictureSeconds = 1; picSt.PictureBanner = true; picSt.BannerMessage = "Xmas greets";
                string picOut = Path.Combine(tmp, "pictures.ts");
                string picArgs = FfmpegBuilder.BuildArgs(picP, picSt, picPlan, picOut, null, "-t 4 -y");
                string picLog;
                int picCode = RunFfmpeg(s.FfmpegExe, picArgs, 60000, out picLog);
                long picSize = File.Exists(picOut) ? new FileInfo(picOut).Length : 0;
                int picFound = PictureCard.Find(picDir).Count;
                bool picOk = picCode == 0 && picSize > 1000 && picFound == 3 && picArgs.Contains("concat") && picArgs.Contains("UTC+10") && picArgs.Contains("IO92iq") && picArgs.Contains("Xmas greets") && (picP.PictureAudioFile.Length == 0 || picArgs.Contains("-vn -stream_loop -1"));
                if (!picOk) failures++;
                log.AppendLine((picOk ? "PASS " : "FAIL ") + "pictures slideshow (JPG+PNG+BMP, banner, UTC+10, locator, sound file" + (picP.PictureAudioFile.Length > 0 ? "" : " NOT MADE") + ")  pictures=" + picFound + " exit=" + picCode + " bytes=" + picSize);
                if (!picOk) { log.AppendLine("  ffmpeg " + picArgs); log.AppendLine(Indent(Tail(picLog, 25))); }

                double picOff;
                bool picClk = TestCard.TimeMode("UTC", out picOff) == 0 && TestCard.TimeMode("Local", out picOff) == 1
                        && TestCard.TimeMode("+10", out picOff) == 2 && picOff == 10 && TestCard.TimeMode("-5.5", out picOff) == 2 && picOff == -5.5
                        && TestCard.TimeMode("UTC+11", out picOff) == 2 && picOff == 11 && TestCard.TimeMode("rubbish", out picOff) == 0
                        && TestCard.ClockLabel("-5.5") == "UTC-5.5" && TestCard.CleanLocator("io92iq") == "IO92iq";
                if (!picClk) failures++;
                log.AppendLine((picClk ? "PASS " : "FAIL ") + "test card time settings (UTC / Local / offsets) and locator");
                // and the test card itself with local time and a locator
                var picTp = new TxParams { Codec = "libx264", SymbolRateKs = 333, Fec = "2/3", Fps = 25, ImageSize = "1280x720", AudioBitrateK = 32, Input = InputType.TestCard };
                var picTst = s.Clone(); picTst.Callsign = "M0CKE"; picTst.Locator = "QF22LB"; picTst.BannerMessage = "All the Best: Xmas Greets & the usual BAH humbug! (it's \"50%\")"; picTst.TestCardTime = "Local";
                string picTout = Path.Combine(tmp, "testcard-local.ts");
                string picTargs = FfmpegBuilder.BuildArgs(picTp, picTst, EncodePlan.Build(picTp, s, DvbCalc.TsBitrateK(picTp), false), picTout, null, "-t 2 -y");
                int picTcode = RunFfmpeg(s.FfmpegExe, picTargs, 60000, out picLog);
                bool picTok = picTcode == 0 && File.Exists(picTout) && new FileInfo(picTout).Length > 1000 && picTargs.Contains("localtime") && picTargs.Contains("All the Best - Xmas Greets & the usual BAH humbug! (it\u2019s 50)");
                if (!picTok) failures++;
                log.AppendLine((picTok ? "PASS " : "FAIL ") + "test card with local time and locator  exit=" + picTcode);
                if (!picTok) { log.AppendLine("  ffmpeg " + picTargs); log.AppendLine(Indent(Tail(picLog, 25))); }

                // Programme guide (EIT): put into that test card stream, then read back
                if (picTok)
                {
                    string eitProblem = EitCheck(s.FfmpegExe, picTout, tmp);
                    if (eitProblem != null) failures++;
                    log.AppendLine((eitProblem == null ? "PASS " : "FAIL ") + "programme guide (EIT + TDT) in the stream, SDT marked, null packets used" + (eitProblem == null ? "" : ": " + eitProblem));
                }
            }
            catch (Exception picEx) { failures++; log.AppendLine("FAIL pictures / test card time: " + picEx.Message); }

            // GPU encoders: present in the ffmpeg build each codec will use?
            string enc, encCompat;
            RunFfmpeg(s.FfmpegExe, "-hide_banner -encoders", 30000, out enc);
            RunFfmpeg(s.FfmpegExeFor("h264_nvenc"), "-hide_banner -encoders", 30000, out encCompat);
            log.AppendLine("NVENC codecs use: " + s.FfmpegExeFor("h264_nvenc"));
            foreach (var c in Codecs.All)
            {
                string list = c.Value.EndsWith("_nvenc", StringComparison.Ordinal) ? encCompat : enc;
                bool present = list.Contains(" " + c.Value + " ");
                // Windows bundles its own FFmpeg, which must have every encoder; on Linux the
                // distribution's FFmpeg decides, so a missing encoder is only reported.
                if (!present && Platform.IsWindows) failures++;
                log.AppendLine((present ? "HAVE " : Platform.IsWindows ? "MISSING " : "not in this FFmpeg: ") + c.Value);
            }

            // Low-bit-rate advice
            var adv = new[] {
                new { c = "libx265", sz = "1280x720", f = 15.0, v = 375.0, warn = true },
                new { c = "libx265", sz = "1280x720", f = 10.0, v = 375.0, warn = false },
                new { c = "libx265", sz = "1280x720", f = 15.0, v = 600.0, warn = false },
                new { c = "libx264", sz = "1280x720", f = 15.0, v = 600.0, warn = true },
            };
            foreach (var t in adv)
            {
                string a = Codecs.LowRateAdvice(t.c, t.sz, t.f, t.v);
                bool ok = (a != null) == t.warn;
                log.AppendLine((ok ? "PASS" : "FAIL") + " advice " + t.c + " " + t.sz + " " + t.f + "fps " + t.v + "k -> " + (a ?? "none"));
                if (!ok) failures++;
            }

            // Update check against the real GitHub releases
            try
            {
                var old = UpdateChecker.CheckAsync("0.0.1-beta").GetAwaiter().GetResult();
                bool okOld = old != null;
                log.AppendLine((okOld ? "PASS" : "FAIL") + " update check from 0.0.1-beta -> " + (old != null ? old.Tag + " " + old.Url : "none"));
                if (!okOld) failures++;
                var none = UpdateChecker.CheckAsync("99.0.0").GetAwaiter().GetResult();
                log.AppendLine((none == null ? "PASS" : "FAIL") + " update check from 99.0.0 -> " + (none != null ? none.Tag : "none"));
                if (none != null) failures++;
            }
            catch (System.Net.Http.HttpRequestException ex) { log.AppendLine("SKIP update check (GitHub not reachable: " + ex.Message + ")"); }
            catch (Exception ex) { log.AppendLine("FAIL update check: " + ex.Message); failures++; }

            failures += Pluto0303MockTest(log);
            failures += RelayTest(log);
            failures += TasmotaTest(log);
            failures += PcrTest(s.FfmpegExe, tmp, log);
            failures += NarrowTest(s.FfmpegExe, tmp, log);
            failures += WebControlTest(log);
            failures += PttConfirmTest(log);
            failures += ChannelGuardTest(log);
            failures += PttLockTest(log);
            failures += Dg7ndvCalcTest(log);
            failures += LipSyncTest(s.FfmpegExe, tmp, log);
            failures += PassThroughTest(s.FfmpegExe, tmp, log);
            failures += ExpertFillTest(log);
            failures += RemoteMqttTest(log);
            failures += SubStreamTest(s, log);
            failures += RadioProfilesTest(log);
            failures += PacedUdpTest(s, log);
            failures += SettingsFileTest(log);
            failures += ControllerTest(s, log);
            failures += TezukaTest(log);
            {
                bool ok = NetworkSource.InputArgs("rtsp://user:pw@192.168.1.100:554/stream1") == "-rtsp_transport tcp -i \"rtsp://user:pw@192.168.1.100:554/stream1\""
                       && NetworkSource.InputArgs("https://cam.example/live.flv").StartsWith("-reconnect 1 ", StringComparison.Ordinal)
                       && NetworkSource.InputArgs("rtp://@239.0.0.1:5004") == "-i \"rtp://@239.0.0.1:5004\"";
                var ns = new AppSettings();
                NetworkSource.Set(ns, InputType.NetworkUrl, " http://x/y ");
                ok &= NetworkSource.Get(ns, InputType.NetworkUrl) == "http://x/y" && NetworkSource.IsNetwork(InputType.NetworkUrl) && !NetworkSource.IsNetwork(InputType.TestCard);
                var tp = new TxParams { Input = InputType.NetworkRtmp, Codec = "libx264" };
                var plan = EncodePlan.Build(tp, ns, DvbCalc.TsBitrateK(tp), false);
                ok &= FfmpegBuilder.BuildArgs(tp, ns, plan, "udp://127.0.0.1:1").Contains("-f flv -listen 1 -i ");
                ns.RtmpListen = false;
                string rt = FfmpegBuilder.BuildArgs(tp, ns, plan, "udp://127.0.0.1:1");
                ok &= rt.Contains("-f flv -i ") && !rt.Contains("-listen");
                log.AppendLine((ok ? "PASS " : "FAIL ") + "Network inputs (RTSP over TCP, HTTP reconnect, RTP, RTMP listen on/off)");
                if (!ok) failures++;
            }
            {
                var st = new AppSettings();
                string m = FfmpegBuilder.AudioMeter;
                bool ok = FfmpegBuilder.AudioFilter(new TxParams { AudioChannels = 2 }, st) == "aresample=async=1" + m
                       && FfmpegBuilder.AudioFilter(new TxParams { AudioChannels = 1 }, st) == "aresample=async=1,volume=-3dB" + m;
                st.AudioGainDb = -6;
                ok &= FfmpegBuilder.AudioFilter(new TxParams { AudioChannels = 1 }, st) == "aresample=async=1,volume=-9dB" + m;
                st.AudioLimiter = true;
                ok &= FfmpegBuilder.AudioFilter(new TxParams { AudioChannels = 1 }, st).EndsWith(FfmpegBuilder.AudioLimiterFilter.Replace(":level=disabled", ""), StringComparison.Ordinal)
                      || FfmpegBuilder.AudioFilter(new TxParams { AudioChannels = 1 }, st).EndsWith(FfmpegBuilder.AudioLimiterFilter, StringComparison.Ordinal);
                {
                    var tpa = new TxParams { Codec = "libx264", AudioChannels = 2 };
                    var pa = EncodePlan.Build(tpa, st, DvbCalc.TsBitrateK(tpa), false);
                    ok &= FfmpegBuilder.BuildArgs(tpa, st, pa, "udp://127.0.0.1:1").Contains(" -aac_is 0 ");
                }
                log.AppendLine((ok ? "PASS " : "FAIL ") + "Audio filter (mono -3 dB, Audio level, meter; limiter only when switched on; AAC intensity stereo off)");
                if (!ok) failures++;
            }

            // Pluto MQTT topics use only the callsign; the service name keeps the full text
            foreach (var c in new[] { new[] { "ON6AJ - ALEX", "ON6AJ" }, new[] { "M0CKE", "M0CKE" }, new[] { "G4ABC/P portable", "G4ABC/P" }, new[] { " PA3XYZ (Jan)", "PA3XYZ" } })
            {
                var cs = new AppSettings { Callsign = c[0] };
                bool ok = cs.StationCallsign == c[1] && cs.EffectiveCmdRoot == "cmd/pluto/" + c[1];
                log.AppendLine((ok ? "PASS" : "FAIL") + " callsign \"" + c[0] + "\" -> Pluto topic " + cs.EffectiveCmdRoot);
                if (!ok) failures++;
            }

            // ESP32-C3 power slider floor follows the level settings (bottom of slider = lowest level, never below it)
            foreach (var t in new[] { new { max = 250, min = 15 }, new { max = 100, min = 15 }, new { max = 480, min = 1 } })
            {
                var es = new AppSettings { Esp32MaxLevel = t.max, Esp32MinLevel = t.min };
                double floorDb;
                using (var esp = new DatvTx.Hardware.SdrHelperTransmitter(es, "esp32")) floorDb = esp.MinGainDb;
                double lvl = t.max * Math.Pow(10, floorDb / 20);
                bool ok = Math.Round(lvl) >= t.min && Math.Round(t.max * Math.Pow(10, (floorDb - 0.25) / 20)) <= t.min;
                log.AppendLine((ok ? "PASS" : "FAIL") + " ESP32 level " + t.min + "-" + t.max + " -> slider floor " + floorDb.ToString("0.##") + " dB (level " + lvl.ToString("0.0") + ")");
                if (!ok) failures++;
            }
            {
                var es = new AppSettings();
                es.Normalise();
                double lo, hi;
                using (var esp = new DatvTx.Hardware.SdrHelperTransmitter(es, "esp32")) { lo = esp.MinGainDb; hi = esp.MaxGainDb; }
                bool ok = lo == -10.5 && hi == -6;
                log.AppendLine((ok ? "PASS" : "FAIL") + " ESP32 default slider " + lo + " to " + hi + " dB (want -10.5 to -6, level 75-125)");
                if (!ok) failures++;
            }

            log.AppendLine(failures == 0 ? "SELFTEST OK" : "SELFTEST FAILED: " + failures);
            File.WriteAllText(logPath, log.ToString());
            return failures == 0 ? 0 : 1;
        }

        /// <summary>
        /// Drives Pluto0303Transmitter against a pretend 0303 web server (settings.txt,
        /// modulator_save.php, requests.php) and checks what it writes.
        /// </summary>
        private static int Pluto0303MockTest(StringBuilder log)
        {
            int fail = 0;
            var stored = new System.Collections.Generic.List<string>
            {
                "power -10", "callsign OLDCALL", "provname OLD", "pcrpts 800", "patperiod 200", "freq 2409.750",
                "f-central 2409.750", "finefreqtune 0", "channel 2409.75-333KS14", "mode DVBS", "mod QPSK", "sr 333",
                "srselect 333", "fec 12", "pilots On", "frame ShortFrame", "rolloff 0.35", "trvlo 0", "codec H265"
            };
            var requests = new System.Collections.Generic.List<string>();
            System.Net.HttpListener http = null;
            int port = 18303;
            try
            {
                http = new System.Net.HttpListener();
                http.Prefixes.Add("http://localhost:" + port + "/");
                http.Start();
            }
            catch (Exception ex)
            {
                log.AppendLine("SKIP 0303 mock test (cannot listen on localhost: " + ex.Message + ")");
                return 0;
            }
            var server = System.Threading.Tasks.Task.Run(() =>
            {
                while (http.IsListening)
                {
                    System.Net.HttpListenerContext ctx;
                    try { ctx = http.GetContext(); } catch { break; }
                    string path = ctx.Request.Url.AbsolutePath, body = "";
                    string reply = "";
                    lock (requests)
                    {
                        if (path == "/settings.txt") reply = string.Join("\n", stored) + "\n";
                        else if (path == "/modulator_save.php")
                        {
                            using (var r = new StreamReader(ctx.Request.InputStream)) body = r.ReadToEnd();
                            stored.Clear();
                            foreach (string kv in body.Split('&'))
                            {
                                int eq = kv.IndexOf('=');
                                string k = Uri.UnescapeDataString(kv.Substring(0, eq).Replace('+', ' '));
                                string v = Uri.UnescapeDataString(kv.Substring(eq + 1).Replace('+', ' '));
                                stored.Add(k + " " + v);
                            }
                            requests.Add("SAVE");
                        }
                        else if (path == "/requests.php")
                        {
                            string q = ctx.Request.QueryString["PTT"], c = ctx.Request.QueryString["cmd"];
                            if (q != null) requests.Add("PTT=" + q);
                            if (c != null) requests.Add("CMD " + c);
                            if (ctx.Request.QueryString.AllKeys.Contains("onair")) reply = "1";
                        }
                        else if (path == "/pluto_temp.php") reply = "<b>FPGA 45</b>";
                    }
                    byte[] bytes = Encoding.UTF8.GetBytes(reply);
                    ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    ctx.Response.Close();
                }
            });

            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "0303 " + what); if (!ok) fail++; }
            try
            {
                var s = new AppSettings { PlutoIp = "localhost:" + port, Callsign = "M0CKE", ServiceProvider = "DATV-TX" };
                s.Normalise();
                var tx = new DatvTx.Hardware.Pluto0303Transmitter(s);
                tx.ConnectAsync().GetAwaiter().GetResult();
                Check(tx.IsConnected, "connect (settings.txt read)");
                var p = new TxParams { TxFrequencyMHz = 2403.25, DvbS2 = true, Constellation = "8psk", SymbolRateKs = 500, Fec = "3/4", Pilots = false, ShortFrames = false, RollOff = 0.20, GainDb = -12.5 };
                tx.ConfigureAsync(p, false).GetAwaiter().GetResult();
                tx.SetGainAsync(-15.25).GetAwaiter().GetResult();
                tx.SetFrequencyAsync(2403.75).GetAwaiter().GetResult();
                tx.SetPttAsync(true).GetAwaiter().GetResult();
                tx.ShutdownAsync().GetAwaiter().GetResult();
                tx.DisconnectAsync().GetAwaiter().GetResult();
                tx.Dispose();

                System.Collections.Generic.Dictionary<string, string> d;
                lock (requests) d = stored.Select(l => l.Split(new[] { ' ' }, 2)).ToDictionary(x => x[0], x => x.Length > 1 ? x[1] : "");
                string all = string.Join(", ", d.Select(kv => kv.Key + "=" + kv.Value));
                log.AppendLine("  settings.txt now: " + all);
                Check(d["freq"] == "2403.250" && d["f-central"] == "2403.250" && d["finefreqtune"] == "0", "frequency fields");
                Check(d["mode"] == "DVBS2" && d["mod"] == "8PSK" && d["sr"] == "500" && d["srselect"] == "500", "mode / constellation / SR");
                Check(d["fec"] == "34" && d["pilots"] == "Off" && d["frame"] == "LongFrame" && d["rolloff"] == "0.20", "FEC / pilots / frame / roll-off");
                // the simulated Pluto runs no commands, so the live power change falls back to a settings.txt save
                Check(d["power"] == "-15.25" && d["callsign"] == "M0CKE" && d["provname"] == "DATV-TX", "power (saved when not live) / callsign / provider");
                Check(d["pcrpts"] == "800" && d["patperiod"] == "200" && d["codec"] == "H265" && d["trvlo"] == "0", "other Pluto settings kept");
                string seq;
                lock (requests) seq = string.Join(" | ", requests);
                log.AppendLine("  requests: " + seq);
                int save = requests.IndexOf("SAVE");
                Check(save > 0 && requests[save - 1] == "PTT=off" && requests[save + 1] == "PTT=off", "carrier off before and after the modulator restart");
                Check(requests.Any(r => r.StartsWith("CMD echo -15.25 > /sys/bus/iio/devices/iio:device$(sh /root/device_sel.sh compact)/out_voltage0_hardwaregain", StringComparison.Ordinal)), "live power command");
                Check(requests.Any(r => r.StartsWith("CMD echo 2403750000 > ", StringComparison.Ordinal) && r.EndsWith("/out_altvoltage1_TX_LO_frequency", StringComparison.Ordinal)), "live frequency command");
                Check(requests.Count >= 2 && requests[requests.Count - 1] == "PTT=off" && requests.Contains("PTT=on"), "PTT on, then off at stop");
            }
            catch (Exception ex) { log.AppendLine("FAIL 0303 mock test: " + ex); fail++; }
            finally { try { http.Stop(); http.Close(); } catch { } }
            return fail;
        }

        /// <summary>The stream relay passes every packet to the radio, and copies to the monitor only while monitoring.</summary>
        /// <summary>
        /// Pluto Tezuka against an in-process MQTT broker and a pretend Tezuka board: it learns the board's callsign,
        /// sets up DVB-S2 TS on cmd/pluto/&lt;call&gt;/tx/..., changes power live, keys PTT, and shows Tezuka's state/... status.
        /// </summary>
        private static int TezukaTest(System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "Tezuka " + what); if (!ok) fail++; }
            int port;
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            var factory = new MqttFactory();
            var server = factory.CreateMqttServer(factory.CreateServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).Build());
            var got = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
            DatvTx.Hardware.PlutoTezukaTransmitter tx = null;
            IMqttClient board = null;
            try
            {
                server.StartAsync().GetAwaiter().GetResult();
                // the pretend board: announces itself (retained, as pluto_stream does) and records commands
                board = factory.CreateMqttClient();
                board.ApplicationMessageReceivedAsync += e => { got[e.ApplicationMessage.Topic] = e.ApplicationMessage.ConvertPayloadToString(); return System.Threading.Tasks.Task.FromResult(0); };
                board.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build()).GetAwaiter().GetResult();
                board.SubscribeAsync("cmd/pluto/#").GetAwaiter().GetResult();
                Action<string, string> retain = (topic, val) => board.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(val).WithRetainFlag(true).Build()).GetAwaiter().GetResult();
                retain("dt/pluto/F5OEO/tx/gain", "-30");
                retain("state/main/firmware_version", "tezuka-test");
                retain("state/tx/underflow", "0");

                var s = new AppSettings { Hardware = HardwareType.PlutoTezuka, PlutoIp = "127.0.0.1", PlutoMqttPort = port, Callsign = "M0CKE" };
                s.Normalise();
                var tel = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
                var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
                tx = (DatvTx.Hardware.PlutoTezukaTransmitter)DatvTx.Hardware.Transmitter.Create(s);
                tx.Telemetry += (k, val) => tel[k] = val;
                tx.Log += m => lines.Enqueue(m);
                Check(tx.DisplayName == "Pluto Tezuka 127.0.0.1" && RadioProfiles.Describe(s) == "Pluto Tezuka 127.0.0.1", "radio type and name");
                tx.ConnectAsync().GetAwaiter().GetResult();
                var p = new TxParams { DvbS2 = true, Constellation = "qpsk", Fec = "2/3", SymbolRateKs = 333, TxFrequencyMHz = 2409.25, GainDb = -20 };
                tx.ConfigureAsync(p, false).GetAwaiter().GetResult();
                tx.SetGainAsync(-12.5).GetAwaiter().GetResult();
                tx.SetPttAsync(true).GetAwaiter().GetResult();
                for (int i = 0; i < 30 && !got.ContainsKey("cmd/pluto/F5OEO/tx/mute"); i++) System.Threading.Thread.Sleep(100);
                System.Threading.Thread.Sleep(300);
                string v;
                Check(got.Keys.All(k => k.StartsWith("cmd/pluto/F5OEO/", StringComparison.Ordinal)) && got.Count > 5, "commands go to the callsign the board announced (F5OEO, not M0CKE)");
                Check(got.TryGetValue("cmd/pluto/F5OEO/tx/stream/mode", out v) && v == "dvbs2-ts", "DVB-S2 TS mode");
                Check(got.TryGetValue("cmd/pluto/F5OEO/tx/frequency", out v) && v == "2409.25e6", "frequency (" + v + ")");
                Check(got.TryGetValue("cmd/pluto/F5OEO/tx/dvbs2/sr", out v) && v == "333000", "symbol rate");
                Check(got.TryGetValue("cmd/pluto/F5OEO/tx/stream/run", out v) && v == "1", "modulator set running");
                Check(got.TryGetValue("cmd/pluto/F5OEO/tx/gain", out v) && v.StartsWith("-12.5", StringComparison.Ordinal), "live power (" + v + ")");
                Check(got.TryGetValue("cmd/pluto/F5OEO/tx/mute", out v) && v == "0", "PTT on");
                Check(tel.ContainsKey("tezuka/main/firmware_version") && lines.Any(x => x.Contains("Tezuka firmware tezuka-test")), "Tezuka status shown and firmware logged");

                // PTT waits for the frame queue to be emptied: filling 40 -> 60 keeps it waiting, a drop (purge) opens it
                Action<string, string> pub = (topic, val) => board.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(val).Build()).GetAwaiter().GetResult();
                var waitTask = tx.WaitBeforePttOnAsync(System.Threading.CancellationToken.None, t => { });
                pub("dt/pluto/F5OEO/tx/dvbs2/queue", "40"); System.Threading.Thread.Sleep(700);
                pub("dt/pluto/F5OEO/tx/dvbs2/queue", "60"); System.Threading.Thread.Sleep(700);
                bool waiting = !waitTask.IsCompleted;
                pub("dt/pluto/F5OEO/tx/dvbs2/queue", "3");
                bool opened = waitTask.Wait(2000) && waitTask.Result;
                Check(waiting && opened, "PTT waits while the frame queue fills and goes once it is emptied (waiting=" + waiting + ", opened=" + opened + ")");
                var cts = new System.Threading.CancellationTokenSource();
                var cancelled = tx.WaitBeforePttOnAsync(cts.Token, t => { });
                pub("dt/pluto/F5OEO/tx/dvbs2/queue", "10"); System.Threading.Thread.Sleep(300);
                pub("dt/pluto/F5OEO/tx/dvbs2/queue", "20"); System.Threading.Thread.Sleep(300);
                cts.Cancel();
                Check(cancelled.Wait(2000) && !cancelled.Result, "PTT wait can be cancelled");
            }
            catch (Exception ex) { Check(false, "test crashed: " + ex.Message); }
            finally
            {
                try { if (tx != null) { tx.DisconnectAsync().Wait(1000); tx.Dispose(); } } catch { }
                try { if (board != null) board.DisconnectAsync(new MqttClientDisconnectOptions()).Wait(1000); } catch { }
                try { server.StopAsync(new MQTTnet.Server.MqttServerStopOptions()).Wait(2000); server.Dispose(); } catch { }
            }
            return fail;
        }

        // ------------------------------------------------------------------ shared controller, end to end

        /// <summary>A pretend radio that records what it was asked to do, and receives the stream over UDP.</summary>
        private sealed class FakeRadio : DatvTx.Hardware.Transmitter
        {
            public readonly System.Collections.Concurrent.ConcurrentQueue<string> Calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
            public readonly int Port;
            public FakeRadio(AppSettings s, int port) : base(s) { Port = port; }
            public override string DisplayName { get { return "Test radio"; } }
            public override bool SupportsPtt { get { return true; } }
            public override bool SupportsLiveControl { get { return true; } }
            public override string StreamUrl() { return "udp://127.0.0.1:" + Port + "?pkt_size=1316&overrun_nonfatal=1&fifo_size=1M"; }
            public override System.Threading.Tasks.Task ConfigureAsync(TxParams p, bool pttOn) { Calls.Enqueue("configure"); return base.ConfigureAsync(p, pttOn); }
            public override System.Threading.Tasks.Task SetPttAsync(bool on) { Calls.Enqueue(on ? "ptt on" : "ptt off"); return base.SetPttAsync(on); }
            public override System.Threading.Tasks.Task SetGainAsync(double db) { Calls.Enqueue("gain " + db.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)); return base.SetGainAsync(db); }
            public override System.Threading.Tasks.Task SetFrequencyAsync(double mhz) { Calls.Enqueue("freq " + mhz.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)); return base.SetFrequencyAsync(mhz); }
            public override System.Threading.Tasks.Task ShutdownAsync() { Calls.Enqueue("shutdown"); return base.ShutdownAsync(); }
        }

        /// <summary>A pretend window: test card input, a power slider value, and a log.</summary>
        private sealed class FakeHost : ITxHost
        {
            public readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            public TxParams Params = new TxParams { Input = InputType.TestCard, Codec = "libx264", SymbolRateKs = 333, Fec = "2/3", ImageSize = "640x360", Fps = 15, AudioBitrateK = 32, TxFrequencyMHz = 2409.25, GainDb = -20 };
            public double Gain = -20;
            public int StateChanges, Stops;
            public void Post(Action a) { a(); }
            public void ShowLog(string line) { Lines.Enqueue(line); }
            public TxParams ReadParams() { var p = Params.Clone(); p.GainDb = Gain; return p; }
            public void ApplyParams(TxParams p) { Params = p.Clone(); Gain = p.GainDb; }
            public void ShowPlan(TxParams p, EncodePlan plan) { }
            public double SliderGainDb() { return Gain; }
            public void SetGainSlider(double db) { Gain = db; }
            public void StateChanged() { System.Threading.Interlocked.Increment(ref StateChanges); }
            public void TransmitterChanged() { }
            public void Stopped() { System.Threading.Interlocked.Increment(ref Stops); }
            public System.Threading.Tasks.Task Warn(string message) { Lines.Enqueue("WARN " + message); return System.Threading.Tasks.Task.FromResult(0); }
            public bool MonitorPlaying { get { return false; } }
            public void OpenMonitor() { }
            public void CloseMonitor() { }
            public void RelayStopping() { }
            public void RadiosChanged() { }
            public string VersionText { get { return "selftest"; } }
            public bool Loading { get { return false; } }
        }

        /// <summary>
        /// The shared controller with a pretend radio and window: START (encoder → relay → radio), PTT, live power
        /// and frequency, radio switching refused while on air, STOP (PTT off before the radio shuts down), and a
        /// crashed encoder taking the radio off air.
        /// </summary>
        private static int ControllerTest(AppSettings app, System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "Controller " + what); if (!ok) fail++; }
            var rx = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
            int port = ((System.Net.IPEndPoint)rx.Client.LocalEndPoint).Port;
            long received = 0;
            bool listening = true;
            var listener = new System.Threading.Thread(() =>
            {
                var ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                rx.Client.ReceiveTimeout = 500;
                while (listening) { try { var b = rx.Receive(ref ep); System.Threading.Interlocked.Add(ref received, b.Length); } catch { } }
            }) { IsBackground = true };
            listener.Start();
            var host = new FakeHost();
            var s = new AppSettings { FfmpegFolder = app.FfmpegFolder, Callsign = "M0CKE", Hardware = HardwareType.PlutoF5oeoMqtt, MonitorRelay = true, MonitorPort = StreamRelay.FreeUdpPort() };
            s.Normalise();
            FakeRadio radio = null;
            var c = new TxController(s, host) { WriteLogFiles = false, TransmitterFactory = st => radio = new FakeRadio(st, port) };
            Func<string> calls = () => string.Join(", ", radio.Calls);
            try
            {
                c.CreateTransmitter();
                c.StartStopAsync().GetAwaiter().GetResult();
                Check(c.Running && c.Ffmpeg.IsRunning && !c.Ptt, "START: encoder running, PTT off");
                Check(c.Relay != null, "START: stream goes through the relay");
                System.Threading.Thread.Sleep(2000);
                long r1 = System.Threading.Interlocked.Read(ref received);
                Check(r1 > 10000, "the radio receives the stream (" + r1 + " bytes)");

                Check(c.GetLiveStatus(double.NaN, null).Light == TxController.Light.Standby, "traffic light standby after START");
                c.TogglePttAsync(true).GetAwaiter().GetResult();
                Check(c.Ptt, "PTT on");
                var on = c.GetLiveStatus(1.5, null);
                Check(on.Light == TxController.Light.OnAir && on.Warning != null && on.Warning.StartsWith("Over power", StringComparison.Ordinal) && on.MarkerOnAir && c.GetLiveStatus(-0.5, null).Warning != null && c.GetLiveStatus(-0.6, null).Warning == null, "traffic light on air, over-power warning at -0.5 dBb");
                host.Gain = -12.5;
                c.GainCommitted().GetAwaiter().GetResult();
                c.FrequencyCommitted(2409.5).GetAwaiter().GetResult();
                Check(radio.Calls.Contains("gain -12.50") && radio.Calls.Contains("freq 2409.500"), "live power and frequency reach the radio");
                s.FreqCorrectionKHz = 1.0;
                c.FineTuneCommitted(2.0).GetAwaiter().GetResult();
                Check(radio.Calls.Contains("freq 2409.503") && Math.Abs(c.GetLiveStatus(double.NaN, null).MarkerMHz - 2409.502) < 1e-6, "fine tune +2 kHz and correction +1 kHz reach the radio; spectrum marker shows +2 only (" + calls() + ")");
                s.FreqCorrectionKHz = 0; c.FineTuneCommitted(0).GetAwaiter().GetResult();

                Check(s.FineTuneKHz == 0 && radio.Calls.Last() == "freq 2409.500", "fine tune back to 0");

                // automatic power back-off: over the beacon for 5 s -> 0.5 dB down, every 5 s
                s.AutoPowerBackOff = true;
                host.Gain = -10;
                c.GetLiveStatus(0.3, null);
                System.Threading.Thread.Sleep(5300);
                c.GetLiveStatus(0.3, null);
                for (int i = 0; i < 20 && !radio.Calls.Contains("gain -10.50"); i++) System.Threading.Thread.Sleep(100);
                bool backed = host.Gain == -10.5 && radio.Calls.Contains("gain -10.50");
                c.GetLiveStatus(0.3, null);   // straight after: no second step yet
                Check(backed && host.Gain == -10.5, "automatic power back-off over the beacon (" + host.Gain + " dB)");
                c.GetLiveStatus(-0.8, null);  // amber: stops
                s.AutoPowerBackOff = false;

                var other = new RadioProfile { Name = "Other" };
                RadioProfiles.Capture(s, other); s.Radios.Add(other);
                Check(!c.UseRadio(other), "radio change refused while on air");

                c.StopAsync("Stopped.").GetAwaiter().GetResult();
                var list = radio.Calls.ToList();
                int off = list.LastIndexOf("ptt off"), down = list.LastIndexOf("shutdown");
                Check(!c.Running && !c.Ptt && !c.Ffmpeg.IsRunning && c.Relay == null, "STOP: encoder and relay stopped");
                Check(c.GetLiveStatus(double.NaN, null).Light == TxController.Light.Ready, "traffic light ready after STOP");
                s.PowerOffsetDb = -6;
                var po = new TxParams { GainDb = -20 };
                var poHigh = new TxParams { GainDb = -2 };
                s.PowerOffsetDb = 6;
                double clamped = c.WithPowerOffset(poHigh, +1).GainDb;
                s.PowerOffsetDb = -6;
                Check(c.WithPowerOffset(po, +1).GainDb == -26 && c.WithPowerOffset(po, -1).GainDb == -14 && po.GainDb == -20 && clamped == 0, "radio power offset on recall / store, kept within the power limit");
                s.PowerOffsetDb = 0;
                int mems = s.Memories.Count;
                c.StoreMemory("", host.ReadParams(), null, false);
                Check(s.Memories.Count == mems + 1 && s.Memories.Last().Name == "2409.25 333KS" && s.Memories.Last().RadioId == s.ActiveRadioId, "memory stored with its radio (" + s.Memories.Last().Name + ")");
                Check(off >= 0 && down > off, "STOP: PTT off before the radio shuts down (" + calls() + ")");

                // time-out timer: PTT off after the time, countdown before
                c.StartStopAsync().GetAwaiter().GetResult();
                c.TogglePttAsync(true).GetAwaiter().GetResult();
                s.TimeOutMinutes = 0.03;   // 1.8 s
                string totWarn = c.GetLiveStatus(double.NaN, null).Warning;
                System.Threading.Thread.Sleep(2000);
                c.GetLiveStatus(double.NaN, null);
                for (int i = 0; i < 30 && c.Ptt; i++) System.Threading.Thread.Sleep(100);
                Check(totWarn != null && totWarn.StartsWith("Time-out: PTT off in", StringComparison.Ordinal) && !c.Ptt && c.Running && host.Lines.Any(l => l.StartsWith("Time-out timer", StringComparison.Ordinal)), "time-out timer: countdown, then PTT off (still running)");
                s.TimeOutMinutes = 0;
                c.StopAsync("Stopped.").GetAwaiter().GetResult();

                // encoder crash while on air → off air
                c.StartStopAsync().GetAwaiter().GetResult();
                c.TogglePttAsync(true).GetAwaiter().GetResult();
                int before = radio.Calls.Count;
                c.Ffmpeg.KillForTest();
                for (int i = 0; i < 50 && c.Running; i++) System.Threading.Thread.Sleep(100);
                var after = radio.Calls.Skip(before).ToList();
                Check(!c.Running && after.Contains("ptt off") && after.Contains("shutdown"), "encoder crash takes the radio off air (" + string.Join(", ", after) + ")");
                Check(host.Lines.Any(l => l.StartsWith("Encoder exited", StringComparison.Ordinal)), "encoder crash is logged");
            }
            catch (Exception ex) { Check(false, "test crashed: " + ex.Message + " (calls: " + (radio == null ? "-" : calls()) + ")"); }
            finally
            {
                try { if (c.Running) c.StopAsync("end").GetAwaiter().GetResult(); } catch { }
                try { c.Shutdown(); } catch { }
                listening = false;
                try { rx.Close(); } catch { }
            }
            if (fail > 0) foreach (var l in host.Lines) log.AppendLine("    | " + l);
            return fail;
        }

        /// <summary>A spectrum frame: noise, the beacon, and signals given as (downlink MHz, KS, dB over the noise).</summary>
        private static ushort[] GuardFrame(Random rnd, params double[][] signals)
        {
            var d = new ushort[918];
            for (int i = 0; i < d.Length; i++)
            {
                double f = ChannelGuard.StartMHz + i * ChannelGuard.SpanMHz / (d.Length - 1);
                double p = Math.Abs(f - 10491.5) < 0.75 ? Math.Pow(10, 1.5) : 1;
                foreach (var s in signals)
                {
                    // power against frequency of a root raised cosine signal, 35 % roll-off (the widest)
                    double x = Math.Abs(f - s[0]) / (s[1] / 1000.0), shape = x <= 0.325 ? 1 : x >= 0.675 ? 0 : 0.5 * (1 + Math.Cos(Math.PI / 0.35 * (x - 0.325)));
                    p += (Math.Pow(10, s[2] / 10) - 1) * shape;
                }
                double db = 10 * Math.Log10(p) + (rnd.NextDouble() + rnd.NextDouble() - 1) * 1.0;
                d[i] = (ushort)Math.Max(0, Math.Min(65535, 13000 + db * ChannelGuard.UnitsPerDb));
            }
            return d;
        }

        /// <summary>Channel in use or free, on made-up spectra; and the band plan's narrow section warning.</summary>
        private static int ChannelGuardTest(System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "Channel guard " + what); if (!ok) fail++; }
            var rnd = new Random(5);
            DateTime t = new DateTime(2026, 12, 31, 18, 0, 0, DateTimeKind.Utc);
            Func<double, int, double[][], ChannelGuard.Result> look = (mhz, ks, sig) =>
            {
                var g = new ChannelGuard();
                for (int i = 0; i < 10; i++) g.Feed(GuardFrame(rnd, sig), t.AddSeconds(i * 0.3));
                return g.Check(mhz, ks, 2.5, t.AddSeconds(3));
            };
            Func<double, double, double, double[]> sg = (mhz, ks, db) => new[] { mhz, ks, db };
            var none = new double[0][];
            bool empty = true;
            foreach (int ks in new[] { 25, 33, 66, 125, 250, 333, 500, 1000 })
                for (double f = 10492.75; f <= 10499.25; f += 0.25) empty &= look(f, ks, none).State == ChannelGuard.State.Clear;
            Check(empty, "empty band: every channel free at every symbol rate");
            var strong = look(10498.75, 333, new[] { sg(10498.75, 333, 10) });
            Check(strong.State == ChannelGuard.State.Busy && strong.OverNoiseDb > 9 && strong.OverNoiseDb < 12, "same channel in use (" + strong.OverNoiseDb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " dB)");
            Check(look(10498.75, 333, new[] { sg(10498.75, 333, 3.5) }).State == ChannelGuard.State.Busy, "weak station (3.5 dB) found");
            Check(look(10494.75, 1000, new[] { sg(10494.50, 33, 10) }).State == ChannelGuard.State.Busy, "33 KS station inside a 1 MS channel found");
            Check(look(10498.75, 33, new[] { sg(10498.75, 333, 8) }).State == ChannelGuard.State.Busy, "33 KS on top of a 333 KS station refused");
            Check(look(10498.75, 333, new[] { sg(10498.60, 125, 8) }).State == ChannelGuard.State.Busy, "station overlapping one side found");
            bool side = true;
            foreach (double db in new[] { 6.0, 10, 14 })
            {
                side &= look(10498.75, 333, new[] { sg(10498.25, 333, db), sg(10499.25, 333, db) }).State == ChannelGuard.State.Clear;
                side &= look(10498.75, 125, new[] { sg(10498.50, 125, db), sg(10499.00, 125, db) }).State == ChannelGuard.State.Clear;
                side &= look(10494.75, 500, new[] { sg(10494.25, 500, db), sg(10495.25, 500, db) }).State == ChannelGuard.State.Clear;
            }
            Check(side, "neighbours on their own channels don't lock this one");
            var full = new List<double[]>();
            for (double f = 10492.75; f <= 10499.25; f += 0.5) if (f != 10498.75) full.Add(sg(f, 333, 10));
            Check(look(10498.75, 333, full.ToArray()).State == ChannelGuard.State.Clear && look(10497.25, 333, full.ToArray()).State == ChannelGuard.State.Busy, "busy evening: the one free channel is free, the rest are not");
            var old = new ChannelGuard();
            bool noData = old.Check(10498.75, 333, 2.5, t).State == ChannelGuard.State.NoData;
            old.Feed(GuardFrame(rnd), t);
            noData &= old.Check(10498.75, 333, 2.5, t.AddSeconds(2)).State == ChannelGuard.State.Clear && old.Check(10498.75, 333, 2.5, t.AddSeconds(6)).State == ChannelGuard.State.NoData;
            Check(noData, "no spectrum, or an old one: no answer");
            Check(look(437 + 8089.5, 333, none).State == ChannelGuard.State.NotQo100, "70 cm: not checked");
            Check(ChannelGuard.WideWarning(10498.25, 500) != null && ChannelGuard.WideWarning(10496.75, 1000) != null && ChannelGuard.WideWarning(10496.75, 500) == null && ChannelGuard.WideWarning(10496.25, 1000) == null
                  && ChannelGuard.WideWarning(10498.25, 333) == null && ChannelGuard.WideWarning(8526.5, 1000) == null, "wide signal warning above 10497 MHz only");
            return fail;
        }

        /// <summary>PTT on a channel in use: refused, second press, double-click, remote control, own signal, no spectrum.</summary>
        private static int PttLockTest(System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "PTT lock " + what); if (!ok) fail++; }
            var rnd = new Random(6);
            var host = new FakeHost();
            var s = new AppSettings { Callsign = "M0CKE", Hardware = HardwareType.PlutoF5oeoMqtt, Mode = RunMode.ControlOnly };
            s.Normalise();
            FakeRadio radio = null;
            var c = new TxController(s, host) { WriteLogFiles = false, TransmitterFactory = st => radio = new FakeRadio(st, 9) };
            Action<double> spectrum = mhz => { for (int i = 0; i < 12; i++) c.Guard.Feed(mhz > 0 ? GuardFrame(rnd, new[] { mhz, 333, 10 }) : GuardFrame(rnd), DateTime.UtcNow); };
            Action<bool?> ptt = w => c.TogglePttAsync(w).GetAwaiter().GetResult();
            Func<string, string> remote = p => { var said = new List<string>(); c.RunCommandAsync("ptt", p, said.Add, true, "").GetAwaiter().GetResult(); return string.Join(" ", said); };
            Action clearFrames = () => System.Threading.Thread.Sleep((int)(ChannelGuard.StaleSeconds * 1000) + 200);
            try
            {
                c.CreateTransmitter();
                c.DemoState(host.ReadParams(), null);          // running, on air on 10498.75 with 333 KS
                ptt(false);
                spectrum(10498.75);
                ptt(true);
                Check(c.Ptt, "our own signal, still on the spectrum just after PTT off, doesn't refuse PTT");
                ptt(false);
                c.ForgetOffAirForTest();
                int before = radio.Calls.Count(x => x == "ptt on");
                ptt(null);
                Check(!c.Ptt && c.PttRefused && radio.Calls.Count(x => x == "ptt on") == before && (c.GetLiveStatus(double.NaN, null).Warning ?? "").StartsWith("Channel in use", StringComparison.Ordinal), "channel in use: PTT refused, the radio not keyed, warning shown");
                ptt(null);
                Check(!c.Ptt && c.PttRefused, "a double-click doesn't override");
                System.Threading.Thread.Sleep(900);
                Check(remote("on").Contains("refused") && !c.Ptt, "remote PTT is not taken as the second press, and says why");
                ptt(null);
                Check(!c.Ptt, "nor does a remote refusal arm the button");
                System.Threading.Thread.Sleep(900);
                ptt(null);
                Check(c.Ptt && host.Lines.Any(l => l.StartsWith("PTT lock overridden", StringComparison.Ordinal)), "second press transmits, and is logged");
                ptt(false); c.ForgetOffAirForTest();
                remote("force");
                Check(c.Ptt, "remote \"force\" transmits");
                ptt(false); c.ForgetOffAirForTest();
                ptt(true);
                System.Threading.Thread.Sleep((int)(TxController.OverrideToSeconds * 1000) + 200);
                spectrum(10498.75);
                ptt(true);
                Check(!c.Ptt, "a press after the 5 s is refused again");
                s.PttLockBusy = false;
                System.Threading.Thread.Sleep(900); ptt(true);
                Check(c.Ptt, "setting off: no check");
                s.PttLockBusy = true;
                ptt(false); c.ForgetOffAirForTest();
                clearFrames();
                ptt(true);
                Check(c.Ptt && host.Lines.Any(l => l.StartsWith("PTT lock: no BATC spectrum", StringComparison.Ordinal)), "no spectrum: PTT works, with a note");
                spectrum(10494.25);
                c.FrequencyCommitted(2404.75).GetAwaiter().GetResult();
                Check(host.Lines.Any(l => l.StartsWith("WARNING: on air on 10494.25", StringComparison.Ordinal)), "changing channel on air onto a station warns");
                ptt(false); c.ForgetOffAirForTest();
                clearFrames(); spectrum(0);
                ptt(true);
                Check(c.Ptt && !c.PttRefused, "free channel: PTT on");
                ptt(false);
            }
            catch (Exception ex) { Check(false, "test crashed: " + ex); }
            finally { try { c.Shutdown(); } catch { } }
            if (fail > 0) foreach (var l in host.Lines) log.AppendLine("    | " + l);
            return fail;
        }

        /// <summary>Settings file: safe save keeps a backup; a damaged file is recovered from it and kept aside.</summary>
        private static int SettingsFileTest(System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "Settings file " + what); if (!ok) fail++; }
            string dir = Path.Combine(Path.GetTempPath(), "datvtx-settings-test-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(dir);
            AppSettings.SettingsPathOverride = Path.Combine(dir, "settings.json");
            try
            {
                var a = new AppSettings { Callsign = "M0CKE" }; a.Normalise(); a.Save();
                a.Callsign = "G0ABC"; a.Save();
                Check(File.Exists(AppSettings.SettingsPath + ".bak") && !File.Exists(AppSettings.SettingsPath + ".tmp"), "save keeps a backup, no temp left");
                Check(AppSettings.Load().Callsign == "G0ABC" && AppSettings.LoadNote == null, "loads the latest save");
                File.WriteAllText(AppSettings.SettingsPath, "{ \"Callsign\": \"G0A");   // half-written
                var r = AppSettings.Load();
                Check(r.Callsign == "M0CKE" && AppSettings.LoadNote != null && AppSettings.LoadNote.Contains("restored"), "damaged file recovered from the backup");
                Check(Directory.GetFiles(dir, "settings.json.damaged-*").Length == 1, "damaged file kept aside");
            }
            catch (Exception ex) { Check(false, "test crashed: " + ex.Message); }
            finally
            {
                AppSettings.SettingsPathOverride = null;
                try { Directory.Delete(dir, true); } catch { }
            }
            return fail;
        }

        /// <summary>Paced UDP (Local test → Portsdown): a 1 s-GOP stream should arrive evenly, not in keyframe bursts.</summary>
        private static int PacedUdpTest(AppSettings app, System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "Paced UDP " + what); if (!ok) fail++; }
            string u = FfmpegBuilder.Paced("udp://192.168.1.50:10000?pkt_size=1316&overrun_nonfatal=1&fifo_size=8M", 437.5);
            Check(u == "udp://192.168.1.50:10000?pkt_size=1316&overrun_nonfatal=1&fifo_size=20000&bitrate=446250&burst_bits=21056", "URL " + u);
            Check(FfmpegBuilder.Paced("srt://1.2.3.4:9000", 400) == "srt://1.2.3.4:9000", "only UDP is paced");
            try
            {
                Func<bool, double> run = paced =>
                {
                    using (var rx = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                    {
                        rx.Client.ReceiveBufferSize = 8 << 20;
                        int port = ((System.Net.IPEndPoint)rx.Client.LocalEndPoint).Port;
                        string url = "udp://127.0.0.1:" + port + "?pkt_size=1316";
                        if (paced) url = FfmpegBuilder.Paced(url, 1000);
                        var psi = new ProcessStartInfo(app.FfmpegExe, "-hide_banner -loglevel error -re -f lavfi -i testsrc2=size=1280x720:rate=25 -t 6 "
                            + "-c:v libx264 -preset ultrafast -g 25 -b:v 800k -maxrate 800k -bufsize 1600k -f mpegts -muxrate 1000k \"" + url + "\"")
                        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                        var p = Process.Start(psi); p.BeginErrorReadLine(); p.BeginOutputReadLine();
                        var sw = Stopwatch.StartNew();
                        var bins = new Dictionary<long, long>();
                        rx.Client.ReceiveTimeout = 1500;
                        var ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                        while (sw.ElapsedMilliseconds < 9000)
                        {
                            byte[] b;
                            try { b = rx.Receive(ref ep); } catch { if (p.HasExited) break; continue; }
                            long bin = sw.ElapsedMilliseconds / 20;
                            long v; bins.TryGetValue(bin, out v); bins[bin] = v + b.Length;
                        }
                        try { if (!p.HasExited) p.Kill(); } catch { }
                        var vals = bins.Where(kv => kv.Key > 100).Select(kv => (double)kv.Value).ToList();   // skip the first 2 s
                        if (vals.Count == 0) return 0;
                        double avg = vals.Sum() / Math.Max(1, (bins.Keys.Max() - 100));
                        return vals.Max() / Math.Max(1, avg);
                    }
                };
                double burstRaw = run(false), burstPaced = run(true);
                log.AppendLine("  peak/average per 20 ms: unpaced " + burstRaw.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ", paced " + burstPaced.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                Check(burstPaced > 0 && burstPaced < 3.0, "evenly sent (peak/average " + burstPaced.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ")");
            }
            catch (Exception ex) { Check(false, "test crashed: " + ex.Message); }
            return fail;
        }

        /// <summary>Radio profiles: first-run migration, switching, memories, and a settings file round trip.</summary>
        private static int RadioProfilesTest(System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "Radios " + what); if (!ok) fail++; }
            try
            {
                var s = new AppSettings { Hardware = HardwareType.Pluto0303, PlutoIp = "192.168.1.90", PowerLimitDb = -5, Callsign = "M0CKE" };
                s.Normalise();
                Check(s.Radios.Count == 1 && s.Radios[0].Name == "Pluto 0303 192.168.1.90" && s.ActiveRadioId == s.Radios[0].Id, "current hardware becomes the first radio");
                var lime = new RadioProfile { Name = "Lime" };
                var tmp = s.Clone(); tmp.Hardware = HardwareType.LimeSdr; tmp.PowerLimitDb = -10; tmp.LimeCalibrate = false;
                RadioProfiles.Capture(tmp, lime);
                s.Radios.Add(lime);
                Check(!lime.Values.ContainsKey("Callsign") && lime.Values.ContainsKey("PlutoIp"), "only radio settings in a profile");
                RadioProfiles.Use(s, lime);
                Check(s.Hardware == HardwareType.LimeSdr && s.PowerLimitDb == -10 && !s.LimeCalibrate && s.Callsign == "M0CKE", "USE applies the radio, keeps the station");
                s.Memories.Add(new TxMemory { Name = "QO-100 Lime", RadioId = lime.Id });
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(s);
                var back = Newtonsoft.Json.JsonConvert.DeserializeObject<AppSettings>(json);
                back.Normalise();
                Check(back.Radios.Count == 2 && back.ActiveRadioId == lime.Id && back.Hardware == HardwareType.LimeSdr, "survives save / load");
                var pluto = RadioProfiles.Find(back, back.Radios[0].Id);
                RadioProfiles.Use(back, pluto);
                Check(back.Hardware == HardwareType.Pluto0303 && back.PlutoIp == "192.168.1.90" && back.PowerLimitDb == -5 && back.LimeCalibrate, "switch back restores the first radio");
                Check(RadioProfiles.Find(back, back.Memories[0].RadioId).Name == "Lime", "memory keeps its radio");
                Check(RadioProfiles.IsRadioCategory("2 Hardware") && RadioProfiles.IsRadioCategory("3d ESP32-C3 DATV") && !RadioProfiles.IsRadioCategory("5 Encoder") && !RadioProfiles.IsRadioCategory("8 Remote control (MQTT)"), "categories");
            }
            catch (Exception ex) { Check(false, "test crashed: " + ex.Message); }
            return fail;
        }

        /// <summary>Sub-stream: a test transport stream over UDP → SubStream (FFmpeg + bundled MediaMTX) → read back over RTSP.</summary>
        private static int SubStreamTest(AppSettings app, System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "Sub-stream " + what); if (!ok) fail++; }
            if (!File.Exists(SubStream.MediaMtxExe)) { log.AppendLine("SKIP Sub-stream: MediaMTX not bundled in this build"); return 0; }
            var s = new AppSettings { FfmpegFolder = app.FfmpegFolder, SubStreamEnabled = true, SubStreamRtspPort = 18554, SubStreamWidth = 640, SubStreamHeight = 360, SubStreamFps = 10, SubStreamBitrateK = 400 };
            s.Normalise();
            Check(SubStream.MediaMtxConfig(18554).Contains("rtspAddress: :18554"), "MediaMTX config");
            int port = StreamRelay.FreeUdpPort();
            Process sender = null;
            var sub = new SubStream(s, t => log.AppendLine("  " + t));
            try
            {
                // 20 s of 720p test card + tone as an MPEG-TS over UDP, in real time, like the encoder's output
                var psi = new ProcessStartInfo(app.FfmpegExe, "-hide_banner -loglevel error -re -f lavfi -i testsrc2=size=1280x720:rate=25 -f lavfi -i sine=frequency=1000:sample_rate=48000 -t 20 "
                    + "-c:v libx264 -preset ultrafast -g 25 -b:v 800k -c:a aac -b:a 64k -f mpegts udp://127.0.0.1:" + port + "?pkt_size=1316")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                sender = Process.Start(psi);
                sender.BeginErrorReadLine(); sender.BeginOutputReadLine();
                sub.Start("udp://127.0.0.1:" + port, false);
                Check(sub.ViewUrl.EndsWith(":18554/datvtx", StringComparison.Ordinal), "view address " + sub.ViewUrl);
                System.Threading.Thread.Sleep(7000);
                string probe = Path.Combine(Path.GetDirectoryName(app.FfmpegExe) ?? "", Platform.Exe("ffprobe"));
                if (!File.Exists(probe)) probe = Platform.Exe("ffprobe");
                string output;
                int code = RunFfmpeg(probe, "-hide_banner -v error -rtsp_transport tcp -i rtsp://127.0.0.1:18554/datvtx -show_entries stream=codec_name,width,height -of compact", 20000, out output);
                log.AppendLine("  ffprobe: " + output.Trim().Replace("\n", " | "));
                Check(code == 0 && output.Contains("h264") && output.Contains("width=640") && output.Contains("height=360"), "H.264 640x360 readable over RTSP");
                Check(output.Contains("aac"), "audio in the sub-stream");
            }
            catch (Exception ex) { Check(false, "test crashed: " + ex.Message); }
            finally
            {
                sub.Dispose();
                try { if (sender != null && !sender.HasExited) sender.Kill(); } catch { }
            }
            return fail;
        }

        /// <summary>MQTT remote control against an in-process broker: state is retained, commands arrive, stale retained commands are ignored.</summary>
        private static int RemoteMqttTest(System.Text.StringBuilder log)
        {
            int fail = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + "MQTT remote " + what); if (!ok) fail++; }
            int port;
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            var factory = new MQTTnet.MqttFactory();
            var server = factory.CreateMqttServer(factory.CreateServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).Build());
            try
            {
                server.StartAsync().GetAwaiter().GetResult();
                var s = new AppSettings { RemoteMqttEnabled = true, RemoteMqttHost = "127.0.0.1", RemoteMqttPort = port, Callsign = "m0cke - Jim" };
                s.Normalise();
                Check(DatvTx.Core.Remote.MqttRemote.BaseTopicFor(s) == "datvtx/M0CKE", "default topic from callsign");

                // a stale retained command, published before DATV-TX connects, must not be acted on
                var pre = factory.CreateMqttClient();
                pre.ConnectAsync(new MQTTnet.Client.MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build()).GetAwaiter().GetResult();
                pre.PublishAsync(new MQTTnet.MqttApplicationMessageBuilder().WithTopic("datvtx/M0CKE/cmd/start").WithPayload("1").WithRetainFlag(true).Build()).GetAwaiter().GetResult();

                var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var remote = new DatvTx.Core.Remote.MqttRemote(s, t => log.AppendLine("  " + t));
                remote.Command += (c, p) => got.Enqueue(c + "=" + p);
                remote.Start();
                for (int i = 0; i < 50 && !remote.IsConnected; i++) System.Threading.Thread.Sleep(100);
                Check(remote.IsConnected, "connects to broker");
                remote.PublishState(new DatvTx.Core.Remote.RemoteState { Running = true, Ptt = false, FrequencyMHz = 2409.25, Memory = "QO-100 333" });

                // a second client sees the retained state and sends commands
                var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
                var c2 = factory.CreateMqttClient();
                c2.ApplicationMessageReceivedAsync += e => { seen[e.ApplicationMessage.Topic] = e.ApplicationMessage.ConvertPayloadToString(); return System.Threading.Tasks.Task.FromResult(0); };
                c2.ConnectAsync(new MQTTnet.Client.MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build()).GetAwaiter().GetResult();
                System.Threading.Thread.Sleep(300);
                c2.SubscribeAsync("datvtx/M0CKE/#").GetAwaiter().GetResult();
                c2.PublishAsync(new MQTTnet.MqttApplicationMessageBuilder().WithTopic("datvtx/M0CKE/cmd/ptt").WithPayload("on").Build()).GetAwaiter().GetResult();
                c2.PublishAsync(new MQTTnet.MqttApplicationMessageBuilder().WithTopic("datvtx/M0CKE/cmd/Memory").WithPayload("QO-100 333").Build()).GetAwaiter().GetResult();
                for (int i = 0; i < 30 && got.Count < 2; i++) System.Threading.Thread.Sleep(100);
                string all = string.Join(", ", got);
                log.AppendLine("  commands received: " + all);
                Check(got.Contains("ptt=on") && got.Contains("memory=QO-100 333"), "commands arrive (ptt, memory)");
                Check(!all.Contains("start"), "stale retained command ignored");
                string st, status;
                seen.TryGetValue("datvtx/M0CKE/state", out st);
                seen.TryGetValue("datvtx/M0CKE/status", out status);
                Check(st != null && st.Contains("\"Running\":true") && st.Contains("2409.25"), "state retained (" + (st ?? "none") + ")");
                Check(status == "online", "status online");
                remote.Dispose();
                System.Threading.Thread.Sleep(300);
                seen.TryGetValue("datvtx/M0CKE/status", out status);
                Check(status == "offline", "status offline on close");
                try { c2.DisconnectAsync().Wait(1000); pre.DisconnectAsync().Wait(1000); } catch { }
            }
            catch (Exception ex) { Check(false, "test crashed: " + ex.Message); }
            finally { try { server.StopAsync(new MQTTnet.Server.MqttServerStopOptions()).Wait(2000); } catch { } try { server.Dispose(); } catch { } }
            return fail;
        }

        /// <summary>Narrow signals (DG7NDV): the test card at 25 KS goes out as a still card, no sound, PCR every 100 ms,
        /// and the stream fits the channel; a camera-like source at 33 KS gets the callsign over the picture.</summary>
        private static int NarrowTest(string ffmpeg, string tmp, System.Text.StringBuilder log)
        {
            int fails = 0;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            try
            {
                var st = new AppSettings(); st.Normalise(); st.Callsign = "M0CKE"; st.Locator = "IO92";
                var p = new TxParams { Codec = "libx264", Preset = "veryfast", SymbolRateKs = 25, Fec = "1/2", Fps = 5, ImageSize = "320x180", AudioBitrateK = 8, AudioChannels = 1, Input = InputType.TestCard };
                double tsK = DvbCalc.TsBitrateK(p);
                var plan = EncodePlan.Build(p, st, tsK, false);
                string ts = Path.Combine(tmp, "narrow25.ts");
                string args = FfmpegBuilder.BuildArgs(p, st, plan, ts, null, "-t 14 -y");
                string o;
                int code = RunFfmpeg(ffmpeg, args, 120000, out o);
                bool argsOk = args.Contains(" -an") && !args.Contains("-acodec") && args.Contains("-pcr_period 100") && args.Contains("-pat_period 2") && args.Contains("-sdt_period 5")
                              && !TestCard.VideoGraph(p, "M0CKE").Contains("overlay") && plan.VideoBitrateK >= 1 && plan.Keyframe == 50;
                bool ok = code == 0 && File.Exists(ts) && argsOk;
                string line = "";
                if (ok)
                {
                    byte[] b = File.ReadAllBytes(ts);
                    int n = b.Length / 188 * 188;
                    var mon = new PcrMonitor(FfmpegBuilder.MuxrateBps(plan.TsBitrateK)) { MaxIntervalMs = FfmpegBuilder.PcrLimitMs(true, plan.TsBitrateK) };
                    for (int i = 0; i < n; i += 188 * 7) { int len = Math.Min(188 * 7, n - i); var chunk = new byte[len]; Buffer.BlockCopy(b, i, chunk, 0, len); mon.Feed(chunk, len); }
                    var r = mon.Snapshot();
                    double secs = n * 8.0 / (FfmpegBuilder.MuxrateBps(plan.TsBitrateK));
                    int overfill = System.Text.RegularExpressions.Regex.Matches(o ?? "", "dts < pcr").Count;
                    ok = r.Count >= 20 && r.IntervalMs >= 80 && r.IntervalMs <= 120 && r.Good && overfill == 0 && secs > 12 && secs < 16;
                    line = r.Line() + string.Format(inv, "   {0:0.0} s of stream at {1:0.0} kbit/s, video {2} kbit/s, overfilled {3}x", secs, plan.TsBitrateK, plan.VideoBitrateK, overfill);
                }
                log.AppendLine((ok ? "PASS" : "FAIL") + " narrow signal 25 KS test card: exit=" + code + (argsOk ? "" : " (arguments wrong)") + "  " + line);
                if (!ok) { fails++; log.AppendLine("  ffmpeg " + args); log.AppendLine(Indent(Tail(o, 15))); }

                var p2 = new TxParams { Codec = "libx264", Preset = "veryfast", SymbolRateKs = 33, Fec = "2/3", Fps = 10, ImageSize = "320x180", AudioBitrateK = 8, AudioChannels = 1, Input = InputType.Capture };
                var plan2 = EncodePlan.Build(p2, st, DvbCalc.TsBitrateK(p2), false);
                string ts2 = Path.Combine(tmp, "narrow33.ts");
                string args2 = FfmpegBuilder.BuildArgs(p2, st, plan2, ts2, "-f lavfi -i testsrc2=size=640x360:rate=25 -f lavfi -i sine=frequency=1000:sample_rate=48000", "-t 4 -y");
                int code2 = RunFfmpeg(ffmpeg, args2, 60000, out o);
                bool sound = !DvbCalc.NoSound(p2, plan2.TsBitrateK);
                bool ok2 = code2 == 0 && File.Exists(ts2) && args2.Contains("drawtext") && args2.Contains("M0CKE") && (sound == args2.Contains("-acodec"));
                log.AppendLine((ok2 ? "PASS" : "FAIL") + " narrow signal 33 KS camera: callsign over the picture, " + (sound ? "mono sound" : "no sound") + string.Format(inv, " ({0:0.0} kbit/s)", plan2.TsBitrateK) + "  exit=" + code2);
                if (!ok2) { fails++; log.AppendLine("  ffmpeg " + args2); log.AppendLine(Indent(Tail(o, 15))); }

                // no sound: the capture card's sound device is not opened (it filled up and flooded the log, VK3IE/M0CKE)
                var cap = new TxParams { Codec = "libx264", SymbolRateKs = 333, Fec = "2/3", Fps = 25, ImageSize = "960x540", Input = InputType.Capture,
                                         VideoDevice = "OBS Virtual Camera", AudioDevice = "OBS-Audio", AudioMode = 1 };
                string capArgs = FfmpegBuilder.BuildArgs(cap, st, EncodePlan.Build(cap, st, DvbCalc.TsBitrateK(cap), false), "x.ts");
                cap.AudioMode = 0;
                string capArgs2 = FfmpegBuilder.BuildArgs(cap, st, EncodePlan.Build(cap, st, DvbCalc.TsBitrateK(cap), false), "x.ts");
                bool okDev = !capArgs.Contains("OBS-Audio") && capArgs.Contains(" -an") && capArgs2.Contains("OBS-Audio");
                log.AppendLine((okDev ? "PASS" : "FAIL") + " no sound: the sound device isn't opened");
                if (!okDev) { fails++; log.AppendLine("  " + capArgs); }

                var wide = new TxParams { Codec = "libx264", SymbolRateKs = 333, Fec = "2/3", Fps = 25, ImageSize = "1280x720" };
                string wa = FfmpegBuilder.BuildArgs(wide, st, EncodePlan.Build(wide, st, DvbCalc.TsBitrateK(wide), false), "x.ts");
                bool ok3 = wa.Contains("-pcr_period 20") && wa.Contains("-acodec") && !wa.Contains("sdt_period");
                log.AppendLine((ok3 ? "PASS" : "FAIL") + " wide signals unchanged by the narrow settings (PCR 20 ms, sound)");
                if (!ok3) fails++;
            }
            catch (Exception ex) { log.AppendLine("FAIL narrow signal: " + ex.Message); fails++; }
            return fails;
        }

        /// <summary>EXPERT FILL FROM CURRENT (VK3IE): the filled values are valid and give exactly the same FFmpeg command as
        /// leaving them blank; values already typed in are kept.</summary>
        private static int ExpertFillTest(System.Text.StringBuilder log)
        {
            try
            {
                int checkedCases = 0, same = 0;
                var notes = new List<string>();
                foreach (var sr in new[] { 25, 125, 333, 1500 })
                foreach (var codec in new[] { "libx264", "libx265", "hevc_nvenc" })
                {
                    var st = new AppSettings(); st.Normalise(); st.Callsign = "VK3IE"; st.ExpertMode = true;
                    var p = new TxParams { Codec = codec, SymbolRateKs = sr, Fec = "2/3", Fps = sr <= 35 ? 5 : 25, ImageSize = "960x540", Input = InputType.TestCard, Preset = "fast" };
                    string plain = FfmpegBuilder.BuildArgs(p, st, EncodePlan.Build(p, st, DvbCalc.TsBitrateK(p), false), "x.ts");
                    var x = ExpertParams.FromCurrent(p, st);
                    var p2 = p.Clone(); p2.Expert = x;
                    var es = ExpertParams.Effective(p2, st);
                    var plan2 = EncodePlan.Build(p2, es, DvbCalc.TsBitrateK(p2), false);
                    string filled = FfmpegBuilder.BuildArgs(p2, es, plan2, "x.ts");
                    checkedCases++;
                    if (x.Validate() == null && filled == plain && string.IsNullOrEmpty(x.TsBitrateK) && string.IsNullOrEmpty(x.VideoBitrateK) && x.Preset == "fast") same++;
                    else if (notes.Count < 2) notes.Add(sr + " KS " + codec + ": " + (x.Validate() ?? "") + "\n    blank : " + plain + "\n    filled: " + filled);
                }
                var typed = new TxParams { Codec = "libx265", SymbolRateKs = 333, Fec = "2/3", Fps = 25, Expert = new ExpertParams { Tune = "zerolatency", PcrPeriodMs = "30" } };
                var t = ExpertParams.FromCurrent(typed, new AppSettings());
                bool kept = t.Tune == "zerolatency" && t.PcrPeriodMs == "30" && t.VideoPid == "256";
                bool ok = same == checkedCases && kept;
                log.AppendLine((ok ? "PASS" : "FAIL") + " expert FILL FROM CURRENT: " + same + "/" + checkedCases + " give the same FFmpeg command as blank; typed values kept " + kept);
                foreach (var n in notes) log.AppendLine("  " + n);
                return ok ? 0 : 1;
            }
            catch (Exception ex) { log.AppendLine("FAIL expert fill: " + ex.Message); return 1; }
        }

        /// <summary>Pass-through (OBS): a stream made elsewhere is copied, not encoded again, and re-packed at the channel
        /// rate with DATV-TX's PIDs and PCR timing.</summary>
        private static int PassThroughTest(string ffmpeg, string tmp, System.Text.StringBuilder log)
        {
            try
            {
                string src = Path.Combine(tmp, "obs-like.ts"), dst = Path.Combine(tmp, "passthrough.ts");
                string o;
                // what OBS's Custom Output (FFmpeg) sends: H.264 capped at 270 kbit/s + AAC, keyframe every 5 s, own PIDs
                if (RunFfmpeg(ffmpeg, "-hide_banner -f lavfi -i testsrc2=size=640x360:rate=25 -f lavfi -i sine=frequency=800:sample_rate=48000 -t 8 "
                    + "-c:v libx264 -preset veryfast -b:v 270k -maxrate 270k -bufsize 270k -g 125 -bf 0 -c:a aac -b:a 32k -f mpegts -y " + FfmpegBuilder.Q(src), 60000, out o) != 0)
                { log.AppendLine("FAIL pass-through: couldn't make the source stream"); return 1; }
                var st = new AppSettings(); st.Normalise(); st.Callsign = "M0CKE"; st.InputUdp = src;
                var p = new TxParams { Input = InputType.NetworkUdp, PassThrough = true, Codec = "libx264", SymbolRateKs = 333, Fec = "2/3", Fps = 25, ImageSize = "640x360", AudioBitrateK = 32 };
                var plan = EncodePlan.Build(p, st, DvbCalc.TsBitrateK(p), false);
                string args = FfmpegBuilder.BuildArgs(p, st, plan, dst, null, "-y");
                int code = RunFfmpeg(ffmpeg, args, 60000, out o);
                bool argsOk = args.Contains("-c copy") && !args.Contains("-vcodec") && !args.Contains("-acodec") && args.Contains("-muxrate") && args.Contains("-streamid 0:256");
                var pids = new Dictionary<int, int>();
                PcrMonitor.Result r = null;
                double secs = 0;
                if (code == 0 && File.Exists(dst))
                {
                    byte[] b = File.ReadAllBytes(dst);
                    int n = b.Length / 188 * 188;
                    var mon = new PcrMonitor(FfmpegBuilder.MuxrateBps(plan.TsBitrateK));
                    for (int i = 0; i < n; i += 188)
                    {
                        int pid = ((b[i + 1] & 0x1F) << 8) | b[i + 2];
                        int c; pids.TryGetValue(pid, out c); pids[pid] = c + 1;
                    }
                    for (int i = 0; i < n; i += 188 * 7) { int len = Math.Min(188 * 7, n - i); var ch = new byte[len]; Buffer.BlockCopy(b, i, ch, 0, len); mon.Feed(ch, len); }
                    r = mon.Snapshot();
                    secs = n * 8.0 / FfmpegBuilder.MuxrateBps(plan.TsBitrateK);
                }
                bool overfill = (o ?? "").Contains("dts < pcr");
                string advice = FfmpegBuilder.ObsAdvice(p, st, plan);
                bool adviceOk = advice.Contains("Custom Output (FFmpeg)") && advice.Contains("Keyframe interval: 125 frames") && advice.Contains("mpegts")
                                && advice.Contains("Video Bitrate: " + (int)Math.Floor(plan.VideoBitrateK * 0.9) + " Kbps");
                bool notPass = !FfmpegBuilder.BuildArgs(new TxParams { Input = InputType.File, PassThrough = true, Codec = "libx264", SymbolRateKs = 333, Fec = "2/3", InputFile = src }, st, plan, dst).Contains("-c copy");
                bool ok = code == 0 && argsOk && pids.ContainsKey(256) && pids.ContainsKey(257) && r != null && r.Good && secs > 7 && secs < 9.5 && !overfill && adviceOk && notPass;
                log.AppendLine((ok ? "PASS" : "FAIL") + string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    " pass-through (OBS): copied, not encoded again; {0:0.0} s at {1:0} kbit/s, video PID 256 {2} packets, sound PID 257 {3}; {4}",
                    secs, plan.TsBitrateK, pids.ContainsKey(256) ? pids[256] : 0, pids.ContainsKey(257) ? pids[257] : 0, r != null ? r.Line() : "no stream")
                    + (argsOk ? "" : " (arguments wrong)") + (adviceOk ? "" : " (OBS advice wrong)") + (notPass ? "" : " (applied to a file)") + (overfill ? " (overfilled)" : ""));
                if (!ok) { log.AppendLine("  ffmpeg " + args); log.AppendLine(Indent(Tail(o, 12))); }
                return ok ? 0 : 1;
            }
            catch (Exception ex) { log.AppendLine("FAIL pass-through: " + ex.Message); return 1; }
        }

        /// <summary>Lip sync on air: the relay moves only the sound's time stamps, by exactly the amount set, with the 33-bit wrap.</summary>
        private static int LipSyncTest(string ffmpeg, string tmp, System.Text.StringBuilder log)
        {
            try
            {
                string ts = Path.Combine(tmp, "lipsync.ts");
                string o;
                int code = RunFfmpeg(ffmpeg, "-hide_banner -f lavfi -i testsrc2=size=320x180:rate=25 -f lavfi -i sine=frequency=1000:sample_rate=48000 -t 3 -c:v libx264 -preset ultrafast -c:a aac -b:a 64k "
                    + "-f mpegts -streamid 0:256 -streamid 1:257 -y " + FfmpegBuilder.Q(ts), 60000, out o);
                if (code != 0) { log.AppendLine("FAIL lip sync: ffmpeg exit " + code); log.AppendLine(Indent(Tail(o, 10))); return 1; }
                byte[] a = File.ReadAllBytes(ts), b = (byte[])a.Clone();
                int len = a.Length / 188 * 188;
                int moved = AudioShifter.Process(b, len, 257, 40);
                int audioOk = 0, audioBad = 0, videoSame = 0, videoBad = 0;
                for (int i = 0; i < len; i += 188)
                {
                    long pa = PesPts(a, i), pb = PesPts(b, i);
                    if (pa < 0) continue;
                    int pid = ((a[i + 1] & 0x1F) << 8) | a[i + 2];
                    if (pid == 257) { if (pb - pa == 3600) audioOk++; else audioBad++; }
                    else { if (pb == pa) videoSame++; else videoBad++; }
                }
                // wrap: a PTS just below 2^33 moved 10 ms later comes round to 899; moved back it returns
                var w = new byte[188]; w[0] = 0x47; w[1] = 0x41; w[2] = 0x01; w[3] = 0x10;
                byte[] pes = { 0, 0, 1, 0xC0, 0, 0, 0x80, 0x80, 5 };
                Buffer.BlockCopy(pes, 0, w, 4, pes.Length);
                long big = 0x1FFFFFFFFL - 0;   // 2^33 - 1
                w[13] = (byte)(0x21 | (int)((big >> 29) & 0x0E)); w[14] = (byte)(big >> 22); w[15] = (byte)(((big >> 14) & 0xFE) | 1); w[16] = (byte)(big >> 7); w[17] = (byte)(((big << 1) & 0xFE) | 1);
                AudioShifter.Process(w, 188, 257, 10);
                long wrapped = AudioShifter.Read(w, 13);
                AudioShifter.Process(w, 188, 257, -10);
                long back = AudioShifter.Read(w, 13);
                bool markers = (w[13] & 0xF1) == 0x21 && (w[15] & 1) == 1 && (w[17] & 1) == 1;
                bool ok = moved >= 5 && audioOk == moved && audioBad == 0 && videoSame > 50 && videoBad == 0 && wrapped == 899 && back == big && markers
                          && AudioShifter.Process(b, len, 257, 0) == 0;
                log.AppendLine((ok ? "PASS" : "FAIL") + " lip sync on air: " + audioOk + " sound time stamps +40 ms, " + videoSame + " picture ones unchanged, wrap " + wrapped + "/" + (back == big) + ", markers " + markers);
                return ok ? 0 : 1;
            }
            catch (Exception ex) { log.AppendLine("FAIL lip sync: " + ex.Message); return 1; }
        }

        /// <summary>PTS of a PES starting in the packet at <paramref name="i"/>, or -1.</summary>
        private static long PesPts(byte[] b, int i)
        {
            if (b[i] != 0x47 || (b[i + 1] & 0x40) == 0) return -1;
            int afc = (b[i + 3] >> 4) & 3;
            if ((afc & 1) == 0) return -1;
            int o = i + 4 + ((afc & 2) != 0 ? 1 + b[i + 4] : 0);
            if (o + 14 > i + 188 || b[o] != 0 || b[o + 1] != 0 || b[o + 2] != 1 || (b[o + 7] & 0x80) == 0) return -1;
            return AudioShifter.Read(b, o + 9);
        }

        /// <summary>DG7NDV's calculations: Es/N0 needed, the PA power table, no-sound rule, guide timing on narrow signals.</summary>
        private static int Dg7ndvCalcTest(System.Text.StringBuilder log)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var q12 = new TxParams { DvbS2 = true, Constellation = "qpsk", Fec = "1/2" };
            var p823 = new TxParams { DvbS2 = true, Constellation = "8psk", Fec = "2/3" };
            Func<double?, double, bool> near = (a, b) => a.HasValue && Math.Abs(a.Value - b) < 0.01;
            bool es = near(DvbCalc.RequiredEsN0(q12), 1.0) && near(DvbCalc.RequiredEsN0(p823), 6.62) && DvbCalc.RequiredEsN0(new TxParams { DvbS2 = true, Constellation = "qpsk", Fec = "7/8" }) == null;
            string tbl = "20=1.5; 45=8; 70=20";
            bool table = near(EitVariables.PowerFromTable(tbl, 45), 8) && near(EitVariables.PowerFromTable(tbl, 32.5), 4.75) && near(EitVariables.PowerFromTable(tbl, 80), 24.8)
                         && near(EitVariables.PowerFromTable("40=10", 20), 5) && EitVariables.PowerFromTable("", 20) == null && EitVariables.PowerFromTable("nonsense", 20) == null;
            var ctx = new EitVariables.Context { S = new AppSettings { PaPowerTable = tbl }, P = new TxParams(), PaWatt = 45 };
            string ex = EitVariables.Expand("%PAWATT% / %TXPOWER%", ctx);
            bool vars = ex == "45W / 8.0W" && EitVariables.Expand("%TXPOWER%", new EitVariables.Context { S = new AppSettings(), P = new TxParams() }) == "-";
            bool sound = DvbCalc.NoSound(25, 30) && !DvbCalc.NoSound(35, 30) && DvbCalc.NoSound(33, 20) && !DvbCalc.NoSound(66, 10)
                         && DvbCalc.NoSound(new TxParams { SymbolRateKs = 333, AudioMode = 1 }, 400) && !DvbCalc.NoSound(new TxParams { SymbolRateKs = 20, AudioMode = 2 }, 15);
            // the guide on a narrow signal: every 10 s, never as an extra packet
            DateTime t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc), now = t0;
            var ins = new EitInserter(1, 1, 1, () => now) { Every = TimeSpan.FromSeconds(10), AllowExtra = false };
            ins.SetText("M0CKE", "test");
            var pkt = new byte[188 * 7];
            for (int i = 0; i < 7; i++) { pkt[i * 188] = 0x47; pkt[i * 188 + 1] = 0x01; pkt[i * 188 + 2] = 0x00; pkt[i * 188 + 3] = 0x10; }   // video only, no null packets
            ins.Process(pkt, pkt.Length);
            now = t0.AddSeconds(5); bool noExtra = ins.TakeOverdue() == null;
            bool guide = noExtra && ins.Inserted == 0;
            var lt = new AppSettings();
            bool level = lt.LevelTargetFor(33) == 1.0 && lt.LevelTargetFor(66) == 1.0 && lt.LevelTargetFor(100) == 0.5 && lt.LevelTargetFor(250) == 0
                         && lt.LevelTargetFor(333) == 0 && lt.LevelTargetFor(500) == -0.8 && lt.LevelTargetFor(1000) == -1.0;
            bool labels = Codecs.PresetFromLabel(Codecs.PresetLabel("slow")) == "slow" && Codecs.PresetLabel("slow").StartsWith("1 ") && Codecs.PresetLabel("ultrafast").StartsWith("7 ")
                          && Codecs.PresetFromLabel(Codecs.PresetLabel("veryfast")) == "veryfast" && Codecs.PresetFromLabel("medium") == "medium" && Codecs.PresetFromLabel("junk") == "veryfast"
                          && Codecs.QualityChoices()[0].StartsWith("1 ");
            level &= labels;
            bool ok = es && table && vars && sound && guide && level;
            log.AppendLine((ok ? "PASS" : "FAIL") + " DG7NDV calculations: Es/N0 " + es + ", PA table " + table + " (" + ex + "), no-sound rule " + sound + ", narrow guide " + guide + ", LEVEL targets by rate " + level);
            return ok ? 0 : 1;
        }

        /// <summary>The web control: page, status, commands, and its safety checks (Host, Content-Type, token).</summary>
        private static int WebControlTest(System.Text.StringBuilder log)
        {
            var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var s = new AppSettings { WebApiEnabled = true, WebApiPort = 0, WebApiToken = "" };
            var w = new WebControl(s,
                () => Task.FromResult(new Newtonsoft.Json.Linq.JObject { { "version", "test" }, { "running", false } }),
                (cmd, payload) => { said.Enqueue(cmd + "=" + payload); return Task.FromResult("did " + cmd); },
                n => "line1\nline2", t => { });
            var notes = new List<string>();
            try
            {
                if (!w.Start()) { log.AppendLine("FAIL web control: didn't start"); return 1; }
                string root = "http://127.0.0.1:" + w.Port + "/";
                using (var h = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                {
                    Func<System.Net.Http.HttpRequestMessage, Tuple<int, string>> send = m =>
                    {
                        var r = h.SendAsync(m).GetAwaiter().GetResult();
                        return Tuple.Create((int)r.StatusCode, r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                    };
                    Func<string, string, string, Tuple<int, string>> post = (path, body, type) =>
                    {
                        var m = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, root + path);
                        m.Content = new System.Net.Http.StringContent(body, Encoding.UTF8, type);
                        return send(m);
                    };
                    var page = send(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, root));
                    var status = send(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, root + "api/status"));
                    var ptt = post("api/ptt", "{\"on\":true}", "application/json");
                    var power = post("api/power", "{\"db\":-8.5}", "application/json");
                    var guide = post("api/guide", "{\"title\":\"Hi\",\"text\":\"%CALL%\"}", "application/json");
                    var form = post("api/start", "{}", "text/plain");          // a page on another site could send this
                    var unknown = post("api/format", "{}", "application/json");
                    var evil = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, root + "api/status");
                    evil.Headers.Host = "evil.example.com";                   // DNS rebinding
                    var rebind = send(evil);
                    var log2 = send(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, root + "api/log?n=5"));
                    w.Dispose();
                    // with a token
                    s.WebApiToken = "secret";
                    w = new WebControl(s, () => Task.FromResult(new Newtonsoft.Json.Linq.JObject { { "version", "t" } }), (c, p) => Task.FromResult("x"), n => "", t => { });
                    w.Start();
                    root = "http://127.0.0.1:" + w.Port + "/";
                    var noTok = send(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, root + "api/status"));
                    var good = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, root + "api/status");
                    good.Headers.Add("X-Token", "secret");
                    var withTok = send(good);
                    var bearer = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, root + "api/status");
                    bearer.Headers.Add("Authorization", "Bearer secret");
                    var withBearer = send(bearer);
                    var pageNoTok = send(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, root));
                    var cmds = string.Join(" ", said.ToArray());
                    bool ok = page.Item1 == 200 && page.Item2.Contains("DATV-TX") && status.Item1 == 200 && status.Item2.Contains("\"version\":\"test\"")
                              && ptt.Item1 == 200 && ptt.Item2.Contains("did ptt") && cmds.Contains("ptt=on") && cmds.Contains("power=-8.5") && cmds.Contains("guide=Hi|%CALL%")
                              && form.Item1 == 415 && unknown.Item1 == 404 && rebind.Item1 == 403 && log2.Item2.Contains("line2") && !cmds.Contains("start")
                              && noTok.Item1 == 401 && withTok.Item1 == 200 && withBearer.Item1 == 200 && pageNoTok.Item1 == 200
                              && WebControl.Payload("pa", Newtonsoft.Json.Linq.JObject.Parse("{\"toggle\":true}")) == "toggle"
                              && WebControl.Payload("ptt", Newtonsoft.Json.Linq.JObject.Parse("{\"force\":true}")) == "force"
                              && WebControl.Payload("memory", Newtonsoft.Json.Linq.JObject.Parse("{\"name\":\"QO 333\"}")) == "QO 333";
                    notes.Add("commands " + cmds);
                    notes.Add(string.Format("page {0} status {1} ptt {2} text/plain {3} unknown {4} foreign Host {5} token: none {6} X-Token {7} Bearer {8}",
                        page.Item1, status.Item1, ptt.Item1, form.Item1, unknown.Item1, rebind.Item1, noTok.Item1, withTok.Item1, withBearer.Item1));
                    // other computers without a token: refused
                    var lan = new WebControl(new AppSettings { WebApiLan = true, WebApiToken = "", WebApiPort = 0 }, null, null, null, null);
                    ok &= !lan.Start();
                    lan.Dispose();
                    log.AppendLine((ok ? "PASS" : "FAIL") + " web control: " + string.Join("; ", notes));
                    return ok ? 0 : 1;
                }
            }
            catch (Exception ex) { log.AppendLine("FAIL web control: " + ex.Message + " " + string.Join("; ", notes)); return 1; }
            finally { w.Dispose(); }
        }

        /// <summary>PTT waits for a Tasmota output ticked for PTT to say ON; a device that stays off, or none, stops PTT.</summary>
        private static int PttConfirmTest(System.Text.StringBuilder log)
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            bool stop = false;
            try
            {
                listener.Start();
                int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                var server = new System.Threading.Thread(() =>
                {
                    while (!stop)
                    {
                        try
                        {
                            using (var c = listener.AcceptTcpClient())
                            using (var st = c.GetStream())
                            {
                                var buf = new byte[4096];
                                int n = st.Read(buf, 0, buf.Length);
                                string line = Uri.UnescapeDataString(Encoding.ASCII.GetString(buf, 0, n).Split('\n')[0]);
                                // relay 1 obeys; relay 2 is "stuck" off
                                string body = line.Contains("Power2") ? "{\"POWER2\":\"OFF\"}" : line.Contains("Off") ? "{\"POWER1\":\"OFF\"}" : "{\"POWER1\":\"ON\"}";
                                byte[] resp = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n" + body);
                                st.Write(resp, 0, resp.Length);
                            }
                        }
                        catch { if (stop) return; }
                    }
                }) { IsBackground = true };
                server.Start();

                Func<string, string> run = channels =>
                {
                    var s = new AppSettings(); s.Normalise();
                    s.TasmotaDevices = "127.0.0.1:" + port + ":1, 127.0.0.1:" + port + ":2, 127.0.0.2:1";
                    s.OutputRules = channels.Split(',').Select(c => new DatvTx.Core.Outputs.OutputRule { Channel = c.Trim(), Ptt = true }).ToList();
                    using (var oc = new DatvTx.Core.Outputs.OutputController(s, l => { }))
                    {
                        oc.OnStart();
                        string err = oc.PttTasmotaFirstAsync(1500).GetAwaiter().GetResult();
                        oc.OnPtt(false);
                        return err;
                    }
                };
                string good = run("tas1"), stuck = run("tas1,tas2"), missing = run("tas4");
                bool ok = good == null && stuck != null && stuck.Contains("Tasmota 2") && stuck.Contains("off") && missing != null;
                log.AppendLine((ok ? "PASS" : "FAIL") + " PTT waits for Tasmota: confirmed " + (good ?? "null") + " | stuck: " + stuck + " | missing: " + missing);
                return ok ? 0 : 1;
            }
            catch (Exception ex) { log.AppendLine("FAIL PTT waits for Tasmota: " + ex.Message); return 1; }
            finally { stop = true; try { listener.Stop(); } catch { } }
        }

        /// <summary>PCR measurement on an FFmpeg stream at an exact, non-round muxrate (as from a Pluto).</summary>
        private static int PcrTest(string ffmpeg, string tmp, System.Text.StringBuilder log)
        {
            try
            {
                const long rate = 437512;   // bit/s, like 437.512 kbit/s from a radio
                string ts = Path.Combine(tmp, "pcr.ts");
                string o;
                int code = RunFfmpeg(ffmpeg, "-v error -y -f lavfi -i testsrc2=s=320x240:r=25 -t 7 -c:v libx264 -preset ultrafast -b:v 200k -maxrate 200k -bufsize 200k -g 25 -f mpegts -muxrate " + rate
                                     + " -pcr_period 20 -max_delay 2000K " + FfmpegBuilder.Q(ts), 60000, out o);
                if (code != 0 || !File.Exists(ts)) { log.AppendLine("FAIL PCR measurement: FFmpeg couldn't make the test stream: " + Tail(o, 3)); return 1; }
                byte[] b = File.ReadAllBytes(ts);
                int n = b.Length / 188 * 188;
                var exact = new PcrMonitor(rate);
                var rounded = new PcrMonitor(437000);   // what the old whole-kbit/s rounding assumed
                for (int i = 0; i < n; i += 188 * 7) { int len = Math.Min(188 * 7, n - i); var chunk = new byte[len]; Buffer.BlockCopy(b, i, chunk, 0, len); exact.Feed(chunk, len); rounded.Feed(chunk, len); }
                var e = exact.Snapshot(); var r = rounded.Snapshot();
                bool ok = e.Count > 100 && e.IntervalMs > 10 && e.IntervalMaxMs <= 40 && e.AccuracyNs < 500 && !double.IsNaN(e.ClockPpm) && Math.Abs(e.ClockPpm) < 2
                       && !double.IsNaN(r.ClockPpm) && Math.Abs(Math.Abs(r.ClockPpm) - 1171) < 30 && FfmpegBuilder.MuxrateBps(437.512) == rate;
                log.AppendLine((ok ? "PASS" : "FAIL") + " PCR measurement: exact muxrate " + e.Line() + "  |  rounded to 437 kbit/s: clock " + r.ClockPpm.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ppm");
                return ok ? 0 : 1;
            }
            catch (Exception ex) { log.AppendLine("FAIL PCR measurement: " + ex.Message); return 1; }
        }

        /// <summary>A Tasmota output switched by the output controller, against a pretend Tasmota on localhost.</summary>
        private static int TasmotaTest(System.Text.StringBuilder log)
        {
            var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            try
            {
                listener.Start();
                int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                bool stop = false;
                var server = new System.Threading.Thread(() =>
                {
                    while (!stop)
                    {
                        try
                        {
                            using (var c = listener.AcceptTcpClient())
                            using (var st = c.GetStream())
                            {
                                var buf = new byte[4096];
                                int n = st.Read(buf, 0, buf.Length);
                                string req = Encoding.ASCII.GetString(buf, 0, n);
                                string line = req.Split('\n')[0];
                                got.Enqueue(Uri.UnescapeDataString(line));
                                string body = line.Contains("Off") ? "{\"POWER1\":\"OFF\"}" : "{\"POWER1\":\"ON\"}";
                                byte[] resp = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n" + body);
                                st.Write(resp, 0, resp.Length);
                            }
                        }
                        catch { if (stop) return; }
                    }
                }) { IsBackground = true };
                server.Start();

                var s = new AppSettings();
                s.Normalise();
                s.TasmotaDevices = "127.0.0.1:" + port;
                s.OutputRules = new List<DatvTx.Core.Outputs.OutputRule> { new DatvTx.Core.Outputs.OutputRule { Channel = "tas1", Ptt = true } };
                var lines = new List<string>();
                var oc = new DatvTx.Core.Outputs.OutputController(s, l => { lock (lines) lines.Add(l); });
                oc.OnStart();
                oc.OnPtt(true);
                for (int i = 0; i < 40 && got.Count < 1; i++) System.Threading.Thread.Sleep(100);
                oc.OnPtt(false);
                for (int i = 0; i < 40 && got.Count < 2; i++) System.Threading.Thread.Sleep(100);
                var all = got.ToArray();
                bool ok = all.Length >= 2 && all[0].Contains("cmnd=Power1 On") && all[1].Contains("cmnd=Power1 Off");
                // the PA reading
                var e = DatvTx.Core.Outputs.Tasmota.GetAsync(s, DatvTx.Core.Outputs.Tasmota.Get(s, 1)).Result;
                ok &= e == false || e == true;
                stop = true;
                oc.Dispose();
                log.AppendLine((ok ? "PASS" : "FAIL") + " Tasmota output: PTT on / off reach the device (" + string.Join(" | ", all.Select(x => x.Replace("GET ", "").Replace(" HTTP/1.1", "").Trim())) + ")");
                return ok ? 0 : 1;
            }
            catch (Exception ex) { log.AppendLine("FAIL Tasmota output: " + ex.Message); return 1; }
            finally { try { listener.Stop(); } catch { } }
        }

        private static int RelayTest(System.Text.StringBuilder log)
        {
            try
            {
                using (var radio = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                using (var mon = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                using (var enc = new System.Net.Sockets.UdpClient())
                {
                    radio.Client.ReceiveTimeout = 2000; mon.Client.ReceiveTimeout = 300;
                    int radioPort = ((System.Net.IPEndPoint)radio.Client.LocalEndPoint).Port;
                    int monPort = ((System.Net.IPEndPoint)mon.Client.LocalEndPoint).Port;
                    string url = "udp://127.0.0.1:" + radioPort + "?pkt_size=1316&overrun_nonfatal=1&fifo_size=1M";
                    string host; int port;
                    if (!StreamRelay.TryParseUdp(url, out host, out port) || port != radioPort || host != "127.0.0.1")
                    { log.AppendLine("FAIL relay: could not read " + url); return 1; }
                    string redirected;
                    using (var r = new StreamRelay(host, port, monPort))
                    {
                        r.Start();
                        redirected = StreamRelay.Redirect(url, r.ListenPort);
                        var to = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, r.ListenPort);
                        var pkt = new byte[1316];
                        int gotRadio = 0, gotMon = 0;
                        for (int i = 0; i < 200; i++)
                        {
                            if (i == 100) r.Monitoring = true;
                            pkt[0] = 0x47; pkt[1] = (byte)i;
                            enc.Send(pkt, pkt.Length, to);
                            var from = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                            var got = radio.Receive(ref from);
                            if (got.Length == 1316 && got[1] == (byte)i) gotRadio++;
                            if (i >= 100)
                            {
                                try { var m = mon.Receive(ref from); if (m.Length == 1316 && m[1] == (byte)i) gotMon++; } catch { }
                            }
                        }
                        bool monBefore = mon.Available > 0;
                        bool ok = gotRadio == 200 && gotMon >= 95 && !monBefore && redirected.EndsWith("?pkt_size=1316&overrun_nonfatal=1&fifo_size=1M", StringComparison.Ordinal);
                        log.AppendLine((ok ? "PASS" : "FAIL") + " stream relay: radio got " + gotRadio + "/200 in order, monitor " + gotMon + "/100 once switched on -> " + redirected);
                        return ok ? 0 : 1;
                    }
                }
            }
            catch (Exception ex) { log.AppendLine("FAIL stream relay: " + ex.Message); return 1; }
        }

        /// <summary>Counts the AV1 PES (temporal units) on the video PID, those starting with a temporal delimiter, and those with a sequence header.</summary>
        private static void Av1TsCheck(byte[] d, int pid, out int units, out int withTd, out int withSeq)
        {
            units = withTd = withSeq = 0;
            var pes = new List<byte[]>();
            var cur = new MemoryStream();
            bool have = false;
            for (int i = 0; i + 188 <= d.Length; i += 188)
            {
                if (d[i] != 0x47 || (((d[i + 1] & 0x1F) << 8) | d[i + 2]) != pid || (d[i + 3] & 0x10) == 0) continue;
                int o = 4 + ((d[i + 3] & 0x20) != 0 ? 1 + d[i + 4] : 0);
                if (o >= 188) continue;
                if ((d[i + 1] & 0x40) != 0) { if (have) pes.Add(cur.ToArray()); cur = new MemoryStream(); have = true; }
                if (have) cur.Write(d, i + o, 188 - o);
            }
            if (have) pes.Add(cur.ToArray());
            foreach (var u in pes)
            {
                if (u.Length < 12 || u[0] != 0 || u[1] != 0 || u[2] != 1) continue;
                units++;
                int b = 9 + u[8];
                if (b + 1 < u.Length && u[b] == 0x12 && u[b + 1] == 0x00) withTd++;
                for (int k = b; k < u.Length; )
                {
                    int hdr = u[k], type = (hdr >> 3) & 15, j = k + 1 + ((hdr >> 2) & 1);
                    if ((hdr & 2) == 0) break;
                    long size = 0; int n = 0;
                    while (j + n < u.Length) { int x = u[j + n]; size |= (long)(x & 0x7F) << (7 * n); n++; if ((x & 0x80) == 0) break; }
                    if (type == 1) { withSeq++; break; }
                    k = j + n + (int)size;
                }
            }
        }

        /// <summary>Runs a TS through the EIT inserter and checks the guide, time and SDT flag; null = all right.</summary>
        private static string EitCheck(string ffmpeg, string tsFile, string tmp)
        {
            byte[] ts = File.ReadAllBytes(tsFile);
            int n = ts.Length / 188 * 188;
            var clock = new DateTime(2026, 12, 25, 10, 7, 30, DateTimeKind.Utc);
            var ins = new EitInserter(1, 4095, 1, () => clock);
            string text = "Merry Christmas from M0CKE - all the best and the usual BAH humbug! " + new string('x', 400) + " Grüße";
            ins.SetText("M0CKE Xmas special", text);
            int nullsBefore = 0, nullsAfter = 0;
            for (int i = 0; i < n; i += 188) if (((ts[i + 1] & 0x1F) << 8 | ts[i + 2]) == 0x1FFF) nullsBefore++;
            var extraAll = new List<byte>();
            for (int o = 0; o < n; o += 7 * 188)
            {
                int len = Math.Min(7 * 188, n - o);
                var chunk = new byte[len];
                Buffer.BlockCopy(ts, o, chunk, 0, len);
                ins.Process(chunk, len);
                Buffer.BlockCopy(chunk, 0, ts, o, len);
                clock = clock.AddMilliseconds(20);
                var extra = ins.TakeOverdue();
                if (extra != null) extraAll.AddRange(extra);
            }
            if (nullsBefore == 0) return "test stream has no null packets";
            // read back: first complete EIT section, TDT, SDT
            var eit = new List<byte>(); bool inEit = false, eitDone = false, tdt = false, sdtFlag = false;
            for (int i = 0; i < n; i += 188)
            {
                int pid = (ts[i + 1] & 0x1F) << 8 | ts[i + 2];
                bool pusi = (ts[i + 1] & 0x40) != 0;
                if (pid == 0x1FFF) nullsAfter++;
                if (pid == 0x12 && !eitDone)
                {
                    if (pusi) { eit.Clear(); inEit = true; for (int k = i + 5 + ts[i + 4]; k < i + 188; k++) eit.Add(ts[k]); }
                    else if (inEit) for (int k = i + 4; k < i + 188; k++) eit.Add(ts[k]);
                    if (inEit && eit.Count >= 3)
                    {
                        int slen = ((eit[1] & 0x0F) << 8 | eit[2]) + 3;
                        if (eit.Count >= slen) { eit.RemoveRange(slen, eit.Count - slen); eitDone = true; }
                    }
                }
                if (pid == 0x14 && pusi && ts[i + 5] == 0x70) tdt = true;
                if (pid == 0x11 && pusi)
                {
                    int p = i + 5 + ts[i + 4];
                    int slen = ((ts[p + 1] & 0x0F) << 8 | ts[p + 2]) + 3;
                    if (ts[p] == 0x42 && EitInserter.Crc32(ts, p, slen) == 0 && (ts[p + 11 + 2] & 1) == 1) sdtFlag = true;
                }
            }
            if (!eitDone) return "no EIT section found";
            var sec = eit.ToArray();
            if (sec[0] != 0x4E || EitInserter.Crc32(sec, 0, sec.Length) != 0) return "EIT section bad (table " + sec[0] + ")";
            string asText = Encoding.UTF8.GetString(sec);
            if (!asText.Contains("M0CKE Xmas special")) return "EIT title missing";
            if (!asText.Contains("BAH humbug") || !asText.Contains("Grüße")) return "EIT text missing";
            if (!tdt) return "no TDT";
            if (!sdtFlag) return "SDT not marked (or CRC wrong)";
            if (nullsAfter >= nullsBefore) return "null packets not used";
            // FFmpeg still reads the stream
            string outTs = Path.Combine(tmp, "eit.ts");
            File.WriteAllBytes(outTs, ts);
            string o2;
            int code = RunFfmpeg(ffmpeg, "-v error -i " + FfmpegBuilder.Q(outTs) + " -f null -", 60000, out o2);
            if (code != 0) return "FFmpeg can't read the stream after: " + Tail(o2, 3);
            return null;
        }

        private static int RunFfmpeg(string exe, string args, int timeoutMs, out string output)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            var sb = new StringBuilder();
            using (var proc = new Process { StartInfo = psi })
            {
                proc.ErrorDataReceived += (o, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                proc.OutputDataReceived += (o, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                proc.Start();
                proc.BeginErrorReadLine();
                proc.BeginOutputReadLine();
                if (!proc.WaitForExit(timeoutMs)) { try { proc.Kill(); } catch { } output = sb.ToString(); return -999; }
                proc.WaitForExit();
                output = sb.ToString();
                return proc.ExitCode;
            }
        }

        private static string Tail(string text, int lines)
        {
            var all = text.Replace("\r", "").Split('\n');
            int start = Math.Max(0, all.Length - lines);
            return string.Join("\n", all, start, all.Length - start);
        }

        private static string Indent(string text) { return "    " + text.Replace("\n", "\n    "); }
    }
}
