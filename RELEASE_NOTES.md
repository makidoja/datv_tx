## DATV-TX v1.9.11

### New
- **PTT lock when the channel is in use** (QO-100; idea from DH1RK's OpenTransmitter): just before going on air, DATV-TX looks at
  the last few seconds of the BATC spectrum. If there is another signal on your channel, PTT is refused and the log says how strong it is.
  **Press PTT again within 5 seconds to transmit anyway.** It covers the PTT button, the web control page and MQTT
  (`cmd/ptt force` transmits anyway). Without the spectrum, PTT works as usual with a note in the log.
  On by default: Settings → Station → *PTT lock: channel in use*, with the signal level that counts (2.5 dB over the noise) below it.
  The spectrum is a few seconds behind, so still look before you transmit.
- **Warning for wide signals above 10497 MHz**: the QO-100 band plan keeps that part for 333 KS and below. A wider signal reaching
  into it shows a warning after START. It doesn't stop you.

### Changed
- With SPECTRUM hidden, the BATC feed keeps running while the PTT lock is on, so the dBb reading, LEVEL and automatic power back-off
  go on working too.

## DATV-TX v1.9.10

### New
- **Lip sync on the MONITOR tab** (suggested by 2E0ILY): the lip sync slider is now also under the picture on the MONITOR tab,
  so you can watch the lips while you adjust it, with no POP OUT window and no switching to the DVB tab. It stays in step with
  the DVB tab's slider.

## DATV-TX v1.9.9

### New
- **EXPERT tab buttons** (asked for by VK3IE):
  - **FILL FROM CURRENT** fills every field with what DATV-TX uses now, so the values can be seen and changed one at a time.
    It gives exactly the same transmission as leaving them blank. The two bitrates stay blank so they keep following the
    symbol rate; the DVB tab shows both.
  - **SAVE AS DEFAULT** and **LOAD DEFAULT** keep a known-good set. **LOAD PREVIOUS** goes back to the default before the
    last save.

## DATV-TX v1.9.8

### Fixed
- With no sound (Audio → No sound, or a narrow signal), the capture sound device was still opened but never read. Windows then
  filled FFmpeg's buffer, and the log showed "real-time buffer [OBS-Audio] ... too full ... frame dropped!" about 200,000 times a
  second, costing CPU. With no sound, the device is now not opened at all.

### New
- **Pass-through, no second encode (OBS)**: a new SOURCE tab option for the network inputs. OBS encodes once and sends its stream
  to DATV-TX over UDP (Recording → Custom Output (FFmpeg)), and DATV-TX only re-packs it to the channel rate with its PIDs,
  service name, PCR timing, guide and lip sync. That means a better picture, less delay, much less CPU, and the sound comes
  with it. The DVB summary and the log at START give the exact OBS settings. HELP → OBS.
- **DATV-TX's controls inside OBS**: the web control page works as an OBS Custom Browser Dock. In a narrow dock it lays out
  smaller and folds its sections, and asks for the token on the page.

## DATV-TX v1.9.7

### Changed
- Help (PCR clock): explains the "stream vs channel" figure more fully. It covers the last minute before STOP; a camera, capture card
  or sound card can put it 50-200 ppm out with its own clock; and with a file, the test card or pictures, short pauses in FFmpeg can
  leave the stream a few milliseconds behind, reading as minus a few hundred ppm (VK3IE). All of these are harmless.

## DATV-TX v1.9.6

### New
- **Lip sync on air** (asked for by 2E0ILY): a *Lip sync* slider on the DVB tab moves the sound against the picture while
  transmitting, in 1 ms steps up to ±500 ms, with − / + buttons, arrow keys, and double-click for 0. DATV-TX changes the sound's
  time stamps as the stream passes through on its way to the radio, so FFmpeg keeps running and receivers follow at once.
  The slider is also on the web control page, and MQTT `cmd/lipsync` takes a value too.

## DATV-TX v1.9.5

### Changed
- **Speed preset is now Picture quality** (DVB tab), from **1 Best quality (most CPU)** to **7 Lowest quality (least CPU)**,
  with **5 Fair quality** as the standard. The encoder's names (veryfast, slow) made fast look better, when a slower preset gives
  the better picture. Saved settings and memories carry over unchanged.

## DATV-TX v1.9.4

### New
- **LEVEL targets by symbol rate**: narrower signals need more against the beacon. Settings → Station → *Level targets
  by symbol rate*: 66 KS +1.0, 125 KS +0.5, 250 and 333 KS 0, 500 KS -0.8 dBb as standard; above 500 KS *Level target* (-1.0).

### Fixed
- The PCR "stream vs channel" figure in the log at STOP read about +1 % (e.g. +10121 ppm) when nothing was wrong:
  FFmpeg sends what it still holds in one burst as it stops, and its first half-second comes fast too. The figure is now
  taken before STOP and leaves out the first 5 s.
- Windows: the text in the drop-downs you can type into (Symbol rate, Image size, Frame rate) now lines up with the others (VK3IE).

## DATV-TX v1.9.3

### Fixed
- **PCR clock accuracy**: the TS muxer now gets the channel's exact bitrate to the bit per second (e.g. 4626128 instead of
  4626K). Rounding down to a whole kbit/s made the PCR clock run fast on air: 28 ppm at 4 MS and over 1000 ppm at narrow
  symbol rates, against the 30 ppm MPEG allows. For every radio, LimeSDR and HackRF included.

### New
- **PCR measurement** at the top of the STATUS tab while transmitting (and in the log at STOP): PCR interval, accuracy,
  clock error and how fast the PC makes the stream against the channel rate.

### New, from DG7NDV's fork (thank you, DG7NDV)
- **Narrow signals, 1 to 35 KS**: symbol rates from 1 KS. At 35 KS and below DATV-TX sets 320x180 at 10 fps with mono sound
  (5 fps and no sound at 25 KS and below) and restores your settings above 35 KS. It also uses a still test card with a large
  callsign, sends the PCR every 100 ms and the PAT / SDT every 2 / 5 s, and sends the guide every 10 s in padding only.
  The DVB summary shows the margin above the noise for the chosen mode against your receive MER at beacon level, and the
  spectrum marks the narrow-band channels in a fifth row. **Audio → No sound** turns sound off at any rate. A Pluto with
  F5OEO MQTT firmware is held at its real minimum of 19 KS.
- **Web control**: a web page and JSON API (Settings → Web control, off by default) for START, STOP, PTT, power, LEVEL,
  the PA, memories and the guide from a browser or phone. It's for this PC only unless you allow other computers, which
  needs a token. "Allow transmit" can limit it to STOP and PTT off.
- **PTT waits for Tasmota**: a Tasmota relay or PA plug ticked for PTT is switched first, and the radio only goes on air
  once it reports ON. If it doesn't answer within 3 s, PTT is cancelled. MQTT and web control get a `pa` command.
- **Guide variables %PAWATT% and %TXPOWER%**: the PA plug's watts, and your output from a PA power table on the OUTPUTS tab.
  Click a variable on the EIT tab to put it in the text.
- **Linux: MONITOR tab** with the picture in the tab (mpv on X11), POP OUT, volume and MUTE.

## DATV-TX v1.9.2

### Fixed
- **NVIDIA preset** (Settings → Encoder) is now a list: (follow Speed preset) or p1-p7. A stray value such as "True"
  stopped NVENC from starting ("Error setting option preset"); anything that isn't a real preset is now ignored and an
  existing bad value is cleared.

## DATV-TX v1.9.1

### Fixed
- Windows: the Fine tune number is no longer cut off at the bottom of its box.

## DATV-TX v1.9.0

A milestone release: everything since v1.8.0 in one version, tested on air.

### Highlights since v1.8.0
- **Programme guide (EIT)** in the stream, with the time: an EIT tab with live **%VARIABLES%**, saved texts and
  SEND / UPDATE on air. Confirmed in DATV-OT 2.0.18 (receiver's PIDs tab) and in DG7NDV's multituner.
- **LEVEL**: brings your signal to a set level against the QO-100 beacon (-1.0 dBb by default) and holds it.
- **Tasmota relays / plugs** as outputs and a **PA button** with power and voltage.
- **Tezuka**: PTT waits for the frame queue, so the picture starts without a delay.
- **Safety**: time-out timer, automatic power back-off, OVER POWER from -0.5 dBb, encoder over-rate warning.
- **Radio health line**, **fine tune** and per-radio **frequency correction** and **power offset**, encoder **TEST**.
- **Pictures**: your own picture slideshow with sound file, banner message, locator and local time on the test card.
- **Clean stereo bass** (FFmpeg 8.0), small screens / laptops, dark scroll bars.

### Changed
- Help and hints: DATV-OT shows the guide in the receiver's PIDs tab.

## DATV-TX v1.8.7

### New (ideas from DG7NDV's version)
- **EIT tab** for the programme guide: title and text, SEND / UPDATE live on air, a tick to switch it off, saved texts to
  switch between, and **%VARIABLES%** filled in as it goes out (time, callsign, locator, frequency, profile, codec, power,
  beacon level, radio temperature, PC CPU, time on air...), refreshed every 10 s. GUIDE opens it.
- **LEVEL** (TRANSMIT panel): brings your signal to a set level against the QO-100 beacon and holds it there.
  Settings → Station → *Level target (dBb)*, -1.0 by default (at 500 kS the BATC monitor can show over power from
  about -0.8 dBb). MQTT `cmd/level`.
- **Tasmota relays and plugs** as outputs (up to 4, over the network), and a **PA button** in the TRANSMIT panel to
  switch the PA's Tasmota by hand, showing its power and voltage from an energy-monitoring plug.

## DATV-TX v1.8.6

### New
- **GUIDE button** (top bar, beside SPECTRUM): set the programme guide (EIT) title and text, **on air too** (Settings is
  locked while transmitting). SEND puts it in the stream straight away, GUIDE OFF stops it, and GUIDE is green while a
  guide is set. DATV-OT 2.0.18 shows it in its PIDs tab.

### Changed
- Fine tune: larger text in its box; the up / down arrows of number boxes are in the dark theme (Windows).

## DATV-TX v1.8.5

### New
- **Programme guide (EIT)**: a title and text sent in the stream with the time (TDT). OpenTuner shows it as TELE, DATV-OT
  and set-top boxes in their guide. Settings → Station → *Guide title / Guide text*; changes live when you save Settings,
  or over MQTT with `cmd/guide`. Uses the stream's padding, so the bitrate doesn't change. For radios fed over UDP.
  Idea from DH1RK's OpenTransmitter.
- **Banner message** (Settings → Station): your own text in the scrolling banner of the test card and the Pictures
  slideshow, e.g. "All the Best - Xmas Greets and the usual BAH humbug".

## DATV-TX v1.8.4

### Changed
- The spectrum keeps its full height on small screens again; the tabs and the TRANSMIT panel scroll instead.
- Scrolled panels stay where you put them (clicking START or the power slider no longer scrolls the frequency out of view).
- Windows: Settings and Expert Mode lists have dark scroll bars, drop-down buttons and drop-down lists.

## DATV-TX v1.8.3

### Fixed
- **Laptops / small screens**: the window no longer opens bigger than the screen, and can be made smaller. On a short
  window the spectrum and log shrink to make room, and the DVB and SOURCE tabs and the TRANSMIT panel scroll instead of
  cutting off rows (START / PTT always reachable).
- Windows: scroll bars are dark to match the rest of the window (Windows 10 1809 or later).

## DATV-TX v1.8.2

### New
- **Time-out timer** (Settings → Station, minutes; 0 = off): PTT goes off by itself after that long on air, with a
  countdown under the traffic light in the last minute.
- **Radio health line** on the TRANSMIT panel for Pluto Tezuka / F5OEO MQTT: frame queue, underflows, CC errors per
  minute and temperature; red with a warning while underflows or CC errors are rising (network or PC not keeping up).
- **Automatic power back-off** (Settings → Station, off by default): at OVER POWER against the QO-100 beacon for 5 s,
  the power goes down 0.5 dB every 5 s until it is back in the amber.

## DATV-TX v1.8.1

### New
- **Tezuka: no more late picture after PTT.** In standby the board keeps filling its frame queue and unmuting doesn't
  empty it, so the picture could start up to ~10 s late and stay late for minutes. PTT now goes on just after the board
  has emptied the queue ("PTT waiting…" for up to one queue cycle; PTT again cancels). Also for the F5OEO MQTT firmware.
  Settings → Pluto modulator → *PTT: wait for empty frame queue* (on). Found by DH1RK (OpenTransmitter).
- **Encoder over the channel rate**: the Encoder line turns red, with a warning, when the encoder sends more than 5 %
  above what the channel carries, or FFmpeg reports the TS overfilled.
- **Power offset per radio** (RADIOS → EDIT): added to every memory recalled on that radio, so one set of memories
  suits radios of different strength. (The existing *Power limit* caps the slider per radio.)
- **Fine tune** (TRANSMIT panel, "fine kHz", ±50 kHz in 0.1 kHz steps, live) and **Frequency correction (kHz)** per
  radio for its frequency error.
- **TEST** beside the codec (DVB tab): tries every codec for a few seconds and lists which work on this PC and how fast.

## DATV-TX v1.8.0

### Fixed
- **Buzzy, rough bass on music in stereo** (Windows). The bundled FFmpeg is now FFmpeg 8.0 instead of a recent
  development (master) build. Measured on a bass-heavy test track, the development build's AAC audio encoder had
  three to four times more error in the bass at 16–24 kbit/s than FFmpeg 6.1, 7.1 and 8.0 (which all match).
  Thanks to Chris 2E0ILY for tracking it down with NotSoEasy's FFmpeg 6.1.
  If you pointed Settings → Encoder → FFmpeg folder at another FFmpeg to work round this, you can clear it.

## DATV-TX v1.7.9

### Changed
- QO-100 level against the beacon: -0.5 dBb or more now shows as **OVER POWER** (red, with a warning), -0.9 to -0.6 dBb
  amber, -1.0 dBb or less green. Before, red only started at 0 dBb (level with the beacon).

### Help
- New "What you need for OBS" section with download links: OBS Studio, the OBS-VirtualCam plugin for Windows (gives
  DATV-TX OBS's picture and sound, so a video played in OBS is heard on air) and v4l2loopback for Linux.

## DATV-TX v1.7.8

### New
- **Sound file for Pictures**: a *Sound file (pictures)* box on the SOURCE tab plays any MP3, WAV, M4A, OGG, FLAC…
  on a loop with the slideshow (blank = the test card tune). A cover picture inside the file is ignored.

### Changed
- **Smoother scrolling banners** on the test card and Pictures: half the speed, in smaller steps (2 px a frame at
  25 fps, 1 px at 50 fps). The Pictures banner no longer jumps when the clock's digits change width.

### Help
- OBS sound: the picture comes from the virtual camera and the sound from the audio device chosen on the SOURCE tab
  (no virtual cable needed).

## DATV-TX v1.7.7

### New
- **Pictures input**: your own test card or slideshow. Choose *Pictures* on the SOURCE tab and pick one JPG, PNG or BMP,
  or a folder of them (played in name order, then repeated). Any size or mix of formats; each is fitted with black bars.
  Settings → Input → *Pictures: seconds each* and *Pictures: scrolling banner* (callsign, locator, time and transmission
  details along the bottom). Sound is the test card tune.
- **Locator** (Settings → Station): shown on the test card and in the banners.
- **Test card time** (Settings → Station): UTC (default), Local (the PC's time zone, daylight saving included) or a fixed
  offset such as +10, +11 or -5.

### Fixed
- Windows: a capture device that has both sound and picture (listed by FFmpeg as "audio, video") was left out of the
  device lists.

### Help
- How DATV-TX works with OBS (it starts OBS but doesn't change its settings) and how to get a video file's sound from OBS.
- Audio device list showing only virtual devices: Windows microphone privacy setting.

## DATV-TX v1.7.6

### Fixed
- **Rough-sounding singing and some music in stereo** (fine in mono): FFmpeg's AAC encoder uses "intensity stereo" by
  default, which at DATV bitrates rebuilds both channels from one and roughens near-mono sources (a single microphone,
  mono uploads). It is now off for AAC; the coding error measured 4-10 dB lower at 16-32 kb/s.

## DATV-TX v1.7.5

### Fixed
- **Rough, "hum-like" bass on loud music since v1.6.1**: the audio limiter added in v1.6.1 (50 ms release) worked
  all the time on loud music and roughened sustained bass. It is now **off by default** (Settings → Transport stream →
  *Audio limiter*), and when switched on it releases more slowly. The audio meter is unchanged.

## DATV-TX v1.7.4

### Fixed
- **Pluto 0303 power control coarse since v1.5.1**: power changes again go straight to the Pluto's TX gain (checked by
  reading it back), as early versions did: smooth 0.25 dB steps with no restart. The Pluto's MQTT is now only used
  when the firmware doesn't allow that. New radio setting *0303: live power method* (Auto / Direct / MQTT / Save and
  restart) to force one.

## DATV-TX v1.7.3

### Fixed
- **MONITOR STREAM did nothing in Compact view**: it now opens the monitor in its own window (Compact view has no
  MONITOR tab), and a monitor playing in the tab moves to a window when you switch to Compact.
- **Audio meter placement**: it now sits centred between the traffic light and the encoder figures; traffic-light
  warnings show on their own line beneath it.

## DATV-TX v1.7.2

### Added
- **Audio meter in the TRANSMIT column**, under the traffic light, so the level is visible while transmitting and in
  Compact mode (the same meter as *Audio peak* on the DVB tab).

### Help
- New **Audio level** section (meter, limiter, Audio level setting, bitrate); contents now link to Network inputs,
  Portsdown, Audio level and Test cards.

## DATV-TX v1.7.1

### Added
- **Pluto / LibreSDR with F5OEO's Tezuka firmware** as a new radio type: DVB-S/S2 transmit with live power, frequency
  and PTT, using the same commands as the F5OEO MQTT firmware, and Tezuka's own status (firmware version,
  temperature, TX underflows) on the STATUS tab. Its dashboard is at http://<board IP>:8000/.
- **Network inputs on the SOURCE tab**: the address is now typed under the input choice, and a new **Network URL**
  input takes IP cameras and other streams over RTSP (TCP), HTTP / HTTPS (with reconnect) and RTP.
- **RTMP input can play another server's stream**: Settings → Input → *RTMP: wait for the stream (listen)* (on by
  default, as before; off plays the address instead of waiting for OBS).
- **The radio in use is shown** above the DVB summary under MONITOR STREAM, so it's visible in Compact mode too.

## DATV-TX v1.7.0 (beta, included in v1.7.1)

### Changed
- **More shared code between Windows and Linux**: the traffic light and its warnings, the encoder figures, the
  radio readings on STATUS, the bitrate figures, storing memories and the AV1 monitor now come from the shared
  controller, so both versions show exactly the same thing.
- **Every build now runs DATV-TX end to end against a pretend radio** before release: START (the stream must reach
  the radio), PTT, live power and frequency, the traffic light, refusing a radio change while on air, STOP (PTT off
  before the radio shuts down) and an encoder crash taking the radio off air.

## DATV-TX v1.6.2

### Fixed
- **Linux with FFmpeg 4.4 (Ubuntu 22.04, Linux Mint 21)**: v1.6.1's audio limiter used an option this FFmpeg doesn't
  have, so START could fail. DATV-TX now checks what the FFmpeg supports. Every build is now also tested with
  FFmpeg 4.4.

### Improved
- **Settings can't be lost to a crash**: settings are written to a new file and swapped in, keeping the previous
  save as a backup. A damaged settings file is recovered from the backup automatically (and kept aside), instead of
  starting again with defaults.
- If the amplifier outputs can't be switched off (e.g. the relay board was unplugged), the log now warns you to check
  the amplifier.

## DATV-TX v1.6.1

### Fixed
- **Power slider too coarse with the mouse wheel**: each notch now moves 0.25 dB (Shift: 1 dB) instead of Windows'
  3 steps (0.75 dB). New radio setting **Power slider bottom (dB)**: with *Power limit*, it narrows the slider to the
  range you use so dragging is finer (handy with a high-gain dish).
- **Mono audio 3 dB too loud**: FFmpeg's stereo-to-mono mix made mono 3 dB louder than stereo, which clipped sources
  peaking near full scale ("scratchy" bass). Mono is now brought down 3 dB, and Settings → Transport stream →
  **Audio level (dB)** turns the sound up or down before encoding.

### New
- **Audio peak meter**: under *Audio kbit/s*, the audio's peak level while transmitting (after Audio level): green
  to -12 dB, amber to -3 dB, red above. Keep the peaks around -12 to -3 dB.
- **Limiter**: loud moments are held at -1 dBFS instead of clipping (quieter audio is not raised). When the input is
  hot enough to reach it, the meter shows **LIMITING: lower the input**: turn down OBS's output or the microphone, or
  set Audio level to e.g. -6.

## DATV-TX v1.6.0

### Changed
- **Windows and Linux now share one controller** for everything apart from drawing the window: START / STOP / PTT,
  the encoder, the stream relay, amplifier outputs, the sub-stream, MQTT remote control, radios and memories, live
  power and frequency changes, logging and exit. About 800 lines of duplicated code are gone, and the two versions
  can no longer behave differently in these areas (a likely cause of power changes that worked on Windows but not
  on Linux).

## DATV-TX v1.5.3

### Improved
- **Smaller Windows download**: the installer is down from about 200 MB to 126 MB (portable zip 277 → 173 MB) by using
  FFmpeg's shared build, where ffmpeg, ffplay and ffprobe share one set of libraries.
- **Smoother window when FFmpeg is chatty**: the log file is written in the background, and FFmpeg messages that
  repeat with only the numbers changing (e.g. x265 "VBV underflow") are shown once with a count. On Linux, log lines
  that arrive together are added in one go.
- **Faster, safer exit**: amplifier outputs go off first, then MQTT, the sub-stream, the encoder and the radio are
  closed side by side with a 3-second limit, so an unanswering radio or broker can't hang the window.
- **Errors no longer disappear**: failed settings saves, a failed PTT OFF at STOP and internal errors are now logged.
- Builds use a fixed MediaMTX version (and can pin FFmpeg), so a new outside release can't change a build by surprise.
- The sub-stream copy no longer creates a new object per packet.

## DATV-TX v1.5.2

### Fixed
- **Portsdown (IPTS in, port 10000) sometimes got sound but no picture.** The UDP stream went out in a burst per video
  frame and the Portsdown lost the big keyframes. Local test UDP output is now paced evenly at the TS bitrate
  (radio setting *Pace UDP output*, on by default), and the log reminds you to match the DVB settings to the
  Portsdown. New HELP section: Feeding a Portsdown.

## DATV-TX v1.5.1

### Fixed
- **Pluto 0303 power slider** now changes power live over the Pluto's own MQTT (`plutodvb/subvar/power`, MQTT 3.1.1),
  with no modulator restart. Pluto firmware without it still falls back to saving the setting.
- When a power change made while running can't be sent to the radio, the log now says why.

## DATV-TX v1.5.0

### Added
- **RADIOS tab** (before DVB): keep several radios, each with its own hardware settings (type, address / port,
  power limits, Pluto / Lime / HackRF / Muntjac / ESP32 options), and switch with USE. These settings have moved
  out of SETTINGS. **Memories remember their radio**, so recalling one switches radio too. Your current hardware
  settings become the first radio. MQTT: `cmd/radio`, `<base>/radios`, and `Radio` in `state`.
- **Sub-stream for remote viewing** (Settings → Sub-stream): a small re-encode of what you transmit (default H.264
  640×360, 10 fps, 500 kb/s with sound) served over RTSP by the bundled MediaMTX at `rtsp://<this PC>:8554/datvtx`,
  for Home Assistant, VLC or a phone. Starts with START; can publish to your own RTSP/RTMP/SRT server instead.
- **MQTT `cmd/monitor`** (`on` / `off` / `toggle`) opens or closes the monitor player, and `state` now includes
  `Monitor`.
- **MQTT `cmd/substream`** (`on` / `off` / `toggle`); `state` includes `SubStream` and `SubStreamUrl`.

## DATV-TX v1.4.5

### Changed
- **Header**: the "based on DATV-NotSoEasy" text is removed so the connected hardware name has more room
  (the credit to DL5OCD stays in HELP and the README).

## DATV-TX v1.4.4

### Added
- **Remote control over MQTT** (Settings → Remote control (MQTT)). DATV-TX connects to your broker (e.g. Mosquitto)
  and publishes its status (`datvtx/<callsign>/state`, `status`, `memories`, `log`). It accepts `cmd/start`,
  `cmd/stop`, `cmd/ptt` (on/off/toggle), `cmd/memory` (name) and `cmd/power` (dB) for Node-RED, Home Assistant or
  scripts. START, PTT ON and power need "Allow transmit commands", which is off by default. See HELP → Remote control.

### Fixed
- OUTPUTS tab ticks kept working on the old settings after Settings was saved.

### Help
- New Remote control section; Getting started, Troubleshooting (relay board, Arduino, MQTT, SRT, 0303 power) updated.

## DATV-TX v1.4.3

### Added
- **Network SRT input** (SOURCE → Input). DATV-TX listens on port 9000 by default (Settings → Input → SRT input);
  in OBS set Stream → Custom, server `srt://<DATV-TX PC address>:9000`.

### Fixed
- **Pluto 0303 power slider**: where the firmware can't set the power live, a power change is now saved to the Pluto
  the same way as its own Apply Settings (the modulator restarts for about 2 seconds, PTT is kept as it was). The
  slider waits until you stop moving it, so there is one restart per change.

## DATV-TX v1.4.2

### Changed
- **Tab buttons are narrower** (sized to their names), so all the tabs, including OUTPUTS and EXPERT, fit
  without making the window wider.

## DATV-TX v1.4.1

### Added
- **OUTPUTS tab** for amplifier / sequencer control, as in DATV-Easy: USB HID relay boards (1–8 relays, no DLL
  needed, Windows and Linux) and Arduino pins D2–D5 (sketch included in the program folder). Each output can be
  ticked for START, DELAYED (after a set delay) and PTT, and is on while any ticked condition holds. Outputs go off
  in order at STOP and all go off on exit. See HELP → OUTPUTS (Linux needs a one-off udev rule for the relay board).

### Changed
- **Renamed DATV-TX** (was "DATV TX (M0CKE)"): window titles, the Start menu and Linux applications menu, the help
  page and the download files (`DATV-TX-x.y.z-Setup.exe` etc.). Installing over an older version keeps your
  settings and memories, and replaces the old "DATV TX (M0CKE)" Start menu and desktop shortcuts.

## DATV TX (M0CKE) v1.3.11

### Changed
- **Test card banner** now scrolls the transmission details after your callsign: frequency (with the QO-100
  downlink), DVB-S/S2, constellation, symbol rate, FEC, codec (H.264 / H.265 / AV1 / H.266), image size and
  frame rate, e.g. "M0CKE - DATV TEST TRANSMISSION - 2406.25 MHz (QO-100 10495.75) - DVB-S2 QPSK 333 KS FEC 3/4 -
  H.265 1280x720 15 fps".

## DATV TX (M0CKE) v1.3.10

### Help
- **The help page (HELP button) is up to date:** installing and updating on Windows and Linux, the MONITOR tab and
  stream relay, AV1 (which encoder runs on what, and which receivers decode it), lip sync, Expert Mode (every field,
  including the TS and video bitrates with the calculated guide), callsigns with a name after them, and new
  troubleshooting entries ("connected but no carrier", "dts < pcr, TS is invalid", the power slider).

## DATV TX (M0CKE) v1.3.9

### Fixed
- **SVT-AV1 overfilled the transport stream** on busy pictures ("dts < pcr, TS is invalid" in the log, break-up on
  air), especially at lower FEC/symbol rates. Its CBR mode ignored the bitrate ceiling and overshot by up to ~70%.
  SVT-AV1 now runs in capped-quality mode with a hard ceiling just inside the video budget (tested: on target, no
  errors), preset 9. Latency goes up by about half a second. libaom AV1 and the GPU encoders were not affected.

## DATV TX (M0CKE) v1.3.8

### Added (Expert Mode)
- **Target TS bitrate** can be set by hand (EXPERT tab → Bitrates), next to the video bitrate. The DVB tab then
  shows your value with the calculated one beside it as a guide, e.g. "Target TS bitrate • expert (calculated 495)".
  If you set only the TS bitrate, the video bitrate follows it.
- **Service ID**, **Transport stream ID** and **Network ID** in the EXPERT tab's transport stream section
  (Service ID is also in Settings → Transport stream; default 1).

### Diagnostics
- Live power changes now log what the radio reports back: the 0303 Pluto's TX gain read back after each change,
  and the LimeSDR's gain as LimeSuite reads it. Please send a log if the power slider doesn't act while on air.

## DATV TX (M0CKE) v1.3.7

### Added
- **MONITOR STREAM shows AV1** (picture and sound). ffplay and MPV can't read AV1 in a transport stream, so the
  monitor copy is converted to Matroska on your PC using DH1RK's AV1 converter from his OpenTuner (GPL-3.0, with
  thanks), and the player reads that. The picture starts at the first keyframe (up to 5 s).

## DATV TX (M0CKE) v1.3.6

### AV1 on air
- **AV1 is now sent in the normal DVB transport stream**, like H.264/H.265, instead of DL5OCD's experimental
  NUT container (which needed GSE). It uses FFmpeg's form (private data PID, one AV1 temporal unit per PES,
  a sequence header at every keyframe), which **DH1RK's OpenTuner** decodes. Tested on air. Many other receivers (VLC, older
  OpenTuner, Ryde) don't decode AV1 in a TS yet: tell viewers what to use. All AV1 encoders (SVT-AV1, libaom,
  NVIDIA RTX 40+, AMD RX 7000+) are rate-controlled to the TS like the others, with a keyframe every 5 s so
  viewers can tune in part-way.

### Added
- **Expert Mode** (Settings → Encoder → *Expert Mode*): an **EXPERT** tab to set by hand what DATV TX normally
  works out for you: video bitrate, keyframe interval, encoder preset / tune / profile, constant video rate,
  encoder buffer, audio codec / sample rate / sync offset, service name and provider, video / audio / PMT PIDs,
  PCR and PAT periods, max delay, and your own extra FFmpeg options (video and output). Blank = as before.
  The values are **saved with each memory**, so recalling a memory brings its whole setup back. With Expert
  Mode off they are ignored. Wrong values are reported at START; a wrong extra FFmpeg option stops FFmpeg
  (shown in the log).
- **Symbol rates 3000 and 4000 KS** in the list (any rate from 25 to 4000 KS could already be typed), for
  terrestrial DATV and repeaters. Each radio's own limits still apply (Muntjac: 125-1000 KS, ESP32-C3: up to 1000 KS).

### Fixed
- **Pluto (F5OEO MQTT) didn't transmit when the callsign field had a name after it**, e.g. "ON6AJ - ALEX":
  the commands went to `cmd/pluto/ON6AJ - ALEX`, which the Pluto ignores. Now only the callsign itself
  (up to the first space) addresses the Pluto (`cmd/pluto/ON6AJ`), and the full text is still the DVB service name
  receivers show. *Send callsign* also sends just the callsign. The log notes both at START.
- **Pluto (F5OEO MQTT): commands now go to the callsign the Pluto itself is set to.** The Pluto announces its
  callsign in its status messages; DATV TX picks that up and uses it, so a Pluto set to a different callsign
  (or the factory default) still transmits. The log says so when it differs from Settings, and warns if the
  Pluto sends no status at all.

## DATV TX (M0CKE) v1.3.5

### Added
- **Monitor volume and mute (Windows):** a volume slider and MUTE button on the MONITOR tab. They change only the
  monitor player's own sound (in the tab or popped out, ffplay or mpv) and are remembered between sessions.

### Changed
- **MONITOR STREAM** turns green (MONITORING) while the monitor is playing; press it again to stop monitoring.

## DATV TX (M0CKE) v1.3.4

### Changed
- **Test card:** the test audio is now a proper 8-bit style music track, played on a loop. (It starts with a
  few quiet seconds before the full tune comes in.)

## DATV TX (M0CKE) v1.3.3

### Fixed
- Closing the pop-out monitor window while transmitting now brings the monitor back into the MONITOR tab
  (it used to stop).

## DATV TX (M0CKE) v1.3.2

### Added
- **MONITOR tab (Windows):** a fifth tab that plays the stream going on air inside the main window. Open the tab
  while transmitting, or press MONITOR STREAM, and the picture fills the tab. **POP OUT** opens it in a window of
  its own instead. With ffplay the monitor restarts at the new size a moment after you resize the main window;
  mpv rescales by itself.

### Changed
- The pop-out monitor window now has the dark title bar, the DATV TX icon and the title *DATV TX (M0CKE) - Monitor*.
- **Test card:** the sliding block and scrolling banner now move smoothly (they stepped unevenly before).

## DATV TX (M0CKE) v1.3.1

### Added
- **Test card input:** choose *Test card (callsign, clock, tune)* as the input for a test transmission with no camera
  or OBS. Colour bars, greyscale and your callsign (from Settings) in a black box, a UTC clock and date, a sliding block
  and a scrolling banner, with an 8-bit style tune as test audio.
- **Sync test card input:** choose *Sync test card (callsign, A/V timing)* to check audio/video timing over the air.
  The top half is the test card; in the bottom half, once a second a square flashes and a short beep plays, and a
  cursor runs along a scale. Note where the cursor is when you hear the beep on your receiver: +0.12 means the sound
  arrives 120 ms after the picture. Settings → *Audio sync offset* applies to it as it does to a camera or OBS, so you
  can check a correction on air. At 12.5 fps the flash and beep come every 2 s.
- Both cards are made live by FFmpeg at the picture size and frame rate you choose.

## DATV TX (M0CKE) v1.3.0

### Added
- **MONITOR STREAM now works while transmitting, with every radio** (Pluto, LimeSDR, HackRF, Muntjac, ESP32-C3).
  The encoder sends to DATV TX, which passes every packet on to the radio unchanged and, while the monitor is
  open, sends a copy to the player, so you see exactly what goes on air. Press START, then MONITOR STREAM.
  Settings → Encoder → *Relay stream for monitoring* turns it off (the stream then goes straight to the radio);
  it isn't used with the SRT protocol.

## DATV TX (M0CKE) v1.2.9

### Changed
- **The OpenTuner (M0CKE) look:** rounded buttons, cards, value boxes, fields and dropdowns (with chevrons),
  with softer borders, on Windows and Linux.
- **♥ DONATE** button next to HELP (ko-fi.com/m0cke).
- Header: "based on DATV-NotSoEasy"; the radio's name now sits beside the title and no longer covers the
  buttons when the window is made small.

## DATV TX (M0CKE) v1.2.8

### Added
- **HELP button** in the header opens a help page: getting started, each radio's settings, getting the best picture,
  power, OBS, troubleshooting, where the log files are, and how to report a bug
  (email **jim@m0cke.co.uk** with the log file). Windows also has a *DATV TX (M0CKE) Help* shortcut in the Start menu.
- If you'd like to support DATV TX, there's a donation link in the help page: [ko-fi.com/m0cke](https://ko-fi.com/m0cke).

## DATV TX (M0CKE) v1.2.7

### Changed
- **Linux installs properly now:** download `DatvTx-M0CKE-1.2.7-linux-installer.run` and run
  `sh DatvTx-M0CKE-1.2.7-linux-installer.run` (no sudo). It installs into your home folder, adds
  **DATV TX (M0CKE)** with the same icon as Windows to the applications menu, and a `datvtx` command. Running a
  newer installer updates it; your settings are kept. Remove it with `~/.local/share/datvtx/uninstall.sh`.
  The installer also reminds you if FFmpeg is missing or you need the `dialout` group for a Muntjac / ESP32-C3.
- The Linux window now shows the app icon in the dock / taskbar.
- The `.tar.gz` now has the program in an `app/` folder with `install.sh` alongside. The AppImage is unchanged.

## DATV TX (M0CKE) v1.2.6

### Added
- **QO-100 band plan on the spectrum:** a coloured strip along the bottom shows the **Beacon**, **Wide & Narrow DATV**
  (1 MS to 500 kS) and **Narrow DATV** (333 kS and below) sections, with dashed lines through the trace at each edge.

### Changed
- **Low audio bitrates:** FFmpeg's AAC encoder has a minimum bitrate (about 17 kbit/s stereo or 12 kbit/s mono at
  24 kHz) and uses that much however low the audio bitrate is set, which is why very low settings seemed to be
  ignored (DATV-NotSoEasy behaves the same). Below that minimum the audio sample rate is now lowered, down to
  16 kHz, which gets close to the setting: 8 kbit/s mono now uses about 9 kbit/s instead of 12.
- The video bitrate now allows for the audio bitrate really used, so the transport stream no longer overfills at
  low symbol rates when the audio is set below the encoder's minimum.

## DATV TX (M0CKE) v1.2.5

### Changed
- **ESP32-C3 power:** the slider now covers firmware levels **75 to 125** (-10.5 dB to -6 dB), the clean part of
  the board's range; about -8 dB (level 100) is best. Use an attenuator if you need less power. The ends are
  Settings → ESP32-C3 DATV → *lowest level* (75) and *highest level* (125). Saved memories outside the range load
  at the nearest end.

## DATV TX (M0CKE) v1.2.4

### Changed
- A new install starts with the **callsign blank** (it was M0CKE). START asks you to enter yours in
  Settings → Station first, as it's used as the DVB service name and in the Pluto MQTT topics.
  An existing install keeps the callsign it has.

## DATV TX (M0CKE) v1.2.3

### Changed
- **ESP32-C3 power:** the slider now covers the usable firmware levels 15 to 250 (about -24.4 to 0 dB). Level 250 is
  at 0 dB (was 100), and the bottom of the slider is level 15, below which the board's carrier leak shows as a spike.
  Both are in Settings → ESP32-C3 DATV, and the slider range follows them.
  **Note:** the same dB setting now gives about 8 dB more output than in 1.2.2 (if you'd kept the old default of 100).
- OBS auto-start opens OBS as a normal window instead of minimised to the system tray.

## DATV TX (M0CKE) v1.2.2

### Fixed in 1.2.2
- **Encoder failed at start with audio set to 7.1** (FFmpeg: "channelConfiguration > 7 is not supported in ADTS").
  AAC in a DVB transport stream can't carry 7.1, so it has been removed: the choices are Mono, Stereo and 5.1.
  A saved 7.1 setting or memory now loads as Stereo.
- Windows: scrolling the mouse wheel over a dropdown no longer changes it unless you've clicked into it first
  (this is how settings could change by accident).

## DATV TX (M0CKE) v1.2.1

### New in 1.2.1
- **Starts OBS for you:** when the video device is OBS's virtual camera and OBS isn't running, START opens OBS
  (virtual camera on) and waits for it before encoding. Settings → Input: *Start OBS automatically* (on),
  *OBS program* (blank = find it), *OBS start-up wait*.

### Fixed in 1.2.1
- Compact view was always on top whatever the ON TOP button showed; ON TOP now decides in both views.
- ESP32-C3 / Muntjac port: "23" or "com23" now means COM23. The error now says whether the port doesn't exist or is in
  use by another program (close C3CAST or serial monitors first). Leaving the port blank finds the board automatically.


### New in 1.2.0: Pluto with the standard ADI firmware (and clones)
- **"Pluto - standard ADI firmware (PC modulator)"**: for a Pluto or Pluto clone without F5OEO firmware, as used with
  DATV-Easy. The app makes the DVB-S/S2 signal on the PC and streams it to the Pluto with ADI's libiio, over the
  network (Pluto IP, e.g. 192.168.2.1) or USB (set Pluto IP to `usb`). PTT, power and frequency are live; 0 dB = full Pluto output.
- libiio is included in the Windows download; on Linux: `sudo apt install libiio0`.
- *Not yet tested on a real Pluto: start on a dummy load.*

### New in 1.2.0: ESP32-C3 transmitter (SP8ESA ESP32-DATV firmware)
- **"ESP32-C3 DATV (SP8ESA firmware, 13 cm, USB)"**: a ~5 EUR Seeed XIAO ESP32-C3 whose own Wi-Fi radio transmits
  DVB-S2 QPSK on 13 cm (2300-2450 MHz, 25-1000 KS). Flash the board with HB9IIU's C3CAST first; the app finds it
  on USB and sends it the DVB-S2 symbols. PTT on pin D10. The power slider maps to the board's level (0 dB = level 100,
  set in Settings); level and frequency changes restart the transmission briefly.
- Checked offline against C3CAST's own encoder (identical frames); *not yet tested with a real board.* On air it needs
  RF filtering and an amplifier: see SP8ESA's and HB9IIU's notes. The firmware is not included (PolyForm Noncommercial).

### New in 1.1.1: Pluto with F5OEO 0303 firmware, controlled from the app
- Choose **"Pluto - F5OEO 0303 firmware (web control)"** in Settings → Transmitter. The app sets frequency, DVB-S/S2,
  constellation, symbol rate, FEC, pilots, frame, roll-off, power and callsign, and switches PTT. It does this through
  the Pluto's own web pages, so the browser isn't needed.
- Power and frequency change live. Changes to SR, FEC or mode apply at the next START (the 0303 firmware restarts its
  modulator to take them). The carrier is kept off across that restart and switched off at STOP.
- One-time setup on the Pluto: Main mode **DATV**, operating mode **UDP** (System → Setup).
- *Built from F5OEO's 0303 source and checked against a simulated Pluto; not yet tested on a real 0303 Pluto.* Please
  test into a dummy load with the Controller page open alongside, and send the log (OPEN LOG FOLDER) with any problems.

### New in 1.1.0: Linux version (new, not yet tested on air)
- **DATV TX for Linux PCs (x86-64)**: `DatvTx-M0CKE-1.2.1-x86_64.AppImage` (make it executable and run it), or
  the `.tar.gz`. It has the same layout and controls as the Windows app, built on the same core code. The .NET
  runtime is included.
- It uses the system FFmpeg (`sudo apt install ffmpeg`). Cameras use V4L2 (including the OBS Virtual Camera via
  v4l2loopback). Audio uses PulseAudio / PipeWire, including "Monitor of …" sources to send what the PC is playing.
- Radios: Pluto (F5OEO MQTT), HackRF (`sudo apt install hackrf`), LimeSDR Mini (`sudo apt install limesuite limesuite-udev`),
  and the BATC Muntjac on `/dev/ttyACM*` (join the `dialout` group). See the README's Linux section.
- The build was checked on Linux: the encoder self-test and screenshots of every view. **It has not yet been tested
  with real radios on a Linux PC.** Please test into a dummy load first and send the log (OPEN LOG FOLDER) with any problems.

### Fixed in 1.0.2
- **Pluto: the full channel bit rate is used after a mode change.** After switching mode (for example DVB-S to
  DVB-S2), the app could take the Pluto's figure for the old mode and encode for too little. For example,
  614 kb/s instead of about 744 kb/s for DVB-S2 QPSK 3/4 at 500 KS. It now only accepts the new mode's figure, and
  and checks it against the calculation (which matches the Pluto to 0.04%).

### Better pictures in 1.0.2
These changes are based on VMAF picture-quality tests with Xiph's 720p test footage (see README).
- **Smooth motion** (DVB tab, on by default): at 10 fps and below, the dropped frames are blended into the kept
  ones, like a camera's motion blur. Pans look smoother, and it encodes better.
- **12.5 fps** option for 25 / 50 fps sources. Pick a frame rate that divides your source: OBS at 30 fps → 10 or 15.
- The encoder no longer forces a constant rate; it is capped at the video rate and spends fewer bits on still scenes.
  The transport stream is still padded to exactly the channel rate. Settings → Constant video rate (old) restores
  the old behaviour.
- The DVB tab's "Video bitrate" title shows advice when the bit rate is low for the picture size and frame rate.

### Fixed in 1.0.1
- Boxes you can type in (frequency, symbol rate, image size, frame rate, video and audio device) no longer
  show their text highlighted in blue. The text is only selected while you're typing in the box.
- Fields that are locked while transmitting keep the normal background, with only the text greyed out.

### About DATV TX

A Windows DATV transmitter for QO-100 and terrestrial use. It's a GUI
rewrite of DL5OCD's **DATV-NotSoEasy** batch scripts in the OpenTuner M0CKE style, with the same encoder
settings and bitrate maths and no console menus. Thanks to everyone who tested the betas.

### New in 1.0.0 (since the last beta, 0.1.3)
- The version number is in the title bar.
- **Update check:** at start-up the app looks on GitHub for a newer release and shows a "click to download"
  link if there is one. It says nothing when offline. Settings → Updates turns it off.
- Fixed: the frequency box frame no longer flashes white while transmitting.

### Downloads
- **DatvTx-M0CKE-1.2.1-Setup.exe**: the installer. It needs no admin rights and installs to your user folder.
- **DatvTx-M0CKE-1.2.1-portable.zip**: the same files, to unzip and run.
- **DatvTx-M0CKE-1.2.1-x86_64.AppImage** / **DatvTx-M0CKE-1.2.1-linux-x64.tar.gz**: the Linux version (see above).

Both include FFmpeg (x264, x265, H.266 VVC, AV1, NVENC, AMD AMF, Intel QSV), the LimeSDR Mini library
(LimeSuite 23.11) and the HackRF library (libhackrf with libusb). NVIDIA encoding uses a bundled FFmpeg 7.1, which
works with drivers from 470 onwards. Windows 10/11 64-bit, .NET Framework 4.7.2 or later.

### Transmitters
- **ADALM-Pluto, F5OEO MQTT firmware**: full control (frequency, SR, FEC, mode, power, PTT, roll-off, digital gain). *Tested on air.*
- **BATC Muntjac** (70 cm / 13 cm): DVB-S2 QPSK/8PSK, 125–1000 KS over USB; the app finds the COM port itself.
  Frequency, power and PTT change live. *Tested on air on 70 cm and QO-100 (13 cm), 125 and 500 KS.*
- **ADALM-Pluto, older F5OEO firmware**: the app sends the stream; you set up the radio in its web page.
- **LimeSDR Mini / HackRF One**: built-in DVB-S/S2 modulator (`datvtx_mod.exe`, F5OEO libdvbmod)
  with RRC shaping. Frequency, power and PTT change live. *Not yet tested on air.*
- **Local test**: encode to a local stream and watch it, with no radio.

### Features
- Tabs: DVB, Source, Memories and Status, plus a transmit panel with traffic lights, PTT and a power slider
  from −50 to 0 dB. The power limit is in Settings.
- **QO-100 wideband spectrum** (BATC live feed) with the BATC band plan rows (125 / 333 / 500 KS / 1 MS).
  Click a channel to set the TX frequency and SR.
- **Level relative to the beacon (dBb)**, with a 0 dBb beacon line and a warning when you're at or above the beacon.
- **Compact mode** (just the transmit panel) and **ON TOP** to keep the window above other programs.
- Named **memories** for complete set-ups.
- CPU and GPU encoders (NVIDIA, AMD, Intel) with a speed preset. The encoder fps, bitrate and speed show
  current values, with a warning if the encoder can't keep up.
- A log file for each day in `%AppData%\DatvTx\logs` (OPEN LOG FOLDER on the STATUS tab). Please attach it to bug reports.
- Safety: START keeps the carrier muted until you press PTT. The radio is muted if the encoder stops,
  and the LimeSDR/HackRF/Muntjac modulator stops transmitting if the app closes or crashes.

### Before you start
- **Muntjac**: Windows 10/11 installs the USB driver itself. For LO calibration, copy your Portsdown
  `<serial>.mjo` file into `%AppData%\DatvTx`. Power 0 dB on the slider = Muntjac power 0.20.
- **HackRF One**: install the **WinUSB** driver with Zadig (*Options → List All Devices → HackRF One*).
  Check it with `hackrf_info.exe` in the install folder.
- **LimeSDR Mini**: needs the FTDI **D3XX** (FT601) USB driver.
- **OBS**: *Tools → Start Virtual Camera*, and route the audio to the OBS audio device or a virtual cable.
- For your first transmission on a new radio, use a dummy load and watch it on a MiniTiouner.

### Known limitations
- LimeSDR Mini and HackRF output, and the AMD and Intel GPU encoders, have had little testing on real hardware.
  Please report results.
- Changing SR, FEC or mode on the LimeSDR, HackRF or Muntjac needs a STOP and START.
- dBb uses the BATC spectrum scale (power density compared with the beacon) and is smoothed. Allow a second after a change.
- GSE/IP mode from DATV-NotSoEasy is not included.

### Credits
- **DL5OCD**: DATV-NotSoEasy, the original logic and parameters.
- **F5OEO**: Pluto DATV firmware, MQTT interface and libdvbmod (reworked from G4GUO's DATV Express).
- **G4EWJ**: the BATC Muntjac and its Portsdown 4 USB protocol (GPL-3.0).
- **BATC**: QO-100 wideband spectrum feed and band plan.
- Beta testers, including ON1AVO, for the bug reports.
- FFmpeg, LimeSuite (Lime Microsystems) and libhackrf (Great Scott Gadgets) are included under their own licences.
