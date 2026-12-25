using System;
using System.Collections.Generic;
using System.Text;

namespace DatvTx.Core
{
    /// <summary>
    /// Puts a programme guide entry into the transport stream on its way to the radio (DVB EN 300 468): an EIT
    /// "present/following" table with the title and text you set (receivers such as DATV-OT (PIDs tab) and OpenTuner show it,
    /// OpenTuner as "TELE"), and the time (TDT). The new packets take the place of null packets, so the bitrate
    /// doesn't change; if the encoder leaves none for 2 s they are sent as extra packets (a few hundred bytes a
    /// second). The SDT is marked as having present/following information. Title and text can change while on air.
    /// Idea from DH1RK's OpenTransmitter; written for DATV-TX.
    /// </summary>
    public sealed class EitInserter
    {
        private const int Ts = 188;
        private const int PidEit = 0x12, PidSdt = 0x11, PidTdt = 0x14, PidNull = 0x1FFF;
        /// <summary>Each guide entry covers this many minutes; a new one starts after it.</summary>
        public const int BlockMinutes = 15;
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);
        /// <summary>How often the guide goes out (1 s; narrow signals 10 s).</summary>
        public TimeSpan Every = TimeSpan.FromSeconds(1);
        /// <summary>False: guide packets go only into null packets, never as extra (narrow signals, where an extra
        /// packet would overfill the channel).</summary>
        public bool AllowExtra = true;
        public const int MaxTitle = 80, MaxText = 1500;

        private readonly Func<DateTime> _now;
        private readonly object _lock = new object();
        private string _title = "", _text = "";
        private bool _changed = true;

        private readonly int _serviceId, _tsid, _onid;
        private int _version, _ccEit, _ccTdt;
        private DateTime _blockStart = DateTime.MinValue, _next = DateTime.MinValue, _queuedAt;
        private readonly Queue<byte[]> _pending = new Queue<byte[]>();

        /// <summary>How many guide packets have gone out (in null packets or as extra).</summary>
        public long Inserted { get; private set; }
        public long SentExtra { get; private set; }

        public EitInserter(int serviceId, int transportStreamId, int originalNetworkId, Func<DateTime> utcNow = null)
        {
            _serviceId = serviceId & 0xFFFF; _tsid = transportStreamId & 0xFFFF; _onid = originalNetworkId & 0xFFFF;
            _now = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>The guide entry's title and text. Both blank = nothing is put in.</summary>
        public void SetText(string title, string text)
        {
            title = Clean(title, MaxTitle); text = Clean(text, MaxText);
            lock (_lock)
            {
                if (title == _title && text == _text) return;
                _title = title; _text = text; _changed = true;
            }
        }

        public bool Active { get { lock (_lock) return _title.Length > 0 || _text.Length > 0; } }

        private static string Clean(string s, int max)
        {
            s = (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ').Trim();
            var sb = new StringBuilder();
            foreach (char c in s) if (c == '\n' || c >= ' ') sb.Append(c);
            s = sb.ToString();
            return s.Length > max ? s.Substring(0, max) : s;
        }

        // ------------------------------------------------------------------ stream

        /// <summary>
        /// Changes the TS packets in <paramref name="buf"/> (a whole number of 188-byte packets) in place: marks the
        /// SDT, takes out any EIT already there and puts the guide packets into null packets.
        /// </summary>
        public void Process(byte[] buf, int length)
        {
            if (length <= 0 || length % Ts != 0) return;
            for (int i = 0; i < length; i += Ts) if (buf[i] != 0x47) return;
            string title, text; bool changed;
            lock (_lock) { title = _title; text = _text; changed = _changed; _changed = false; }
            bool on = title.Length > 0 || text.Length > 0;
            if (!on) { _pending.Clear(); return; }
            var now = _now();
            if (changed) { _version = (_version + 1) & 0x1F; _next = DateTime.MinValue; _pending.Clear(); }

            for (int i = 0; i < length; i += Ts)
            {
                int pid = Pid(buf, i);
                if (pid == PidEit) { MakeNull(buf, i); pid = PidNull; }
                else if (pid == PidSdt) MarkSdt(buf, i);

                if (_pending.Count == 0 && now >= _next)
                {
                    Queue(title, text, now);
                    _queuedAt = now;
                    _next = now + Every;
                }
                if (pid == PidNull && _pending.Count > 0)
                {
                    Buffer.BlockCopy(_pending.Dequeue(), 0, buf, i, Ts);
                    Inserted++;
                }
            }
        }

        /// <summary>Guide packets that found no null packet for 2 s, to send as an extra datagram (else null).</summary>
        public byte[] TakeOverdue()
        {
            if (!AllowExtra || _pending.Count == 0 || _now() - _queuedAt < Patience) return null;
            var b = new byte[_pending.Count * Ts];
            int o = 0;
            while (_pending.Count > 0) { Buffer.BlockCopy(_pending.Dequeue(), 0, b, o, Ts); o += Ts; }
            Inserted += b.Length / Ts; SentExtra += b.Length / Ts;
            return b;
        }

        private static int Pid(byte[] b, int i) { return ((b[i + 1] & 0x1F) << 8) | b[i + 2]; }

        private static void MakeNull(byte[] b, int i)
        {
            b[i + 1] = 0x1F; b[i + 2] = 0xFF; b[i + 3] = 0x10;
            for (int k = 4; k < Ts; k++) b[i + k] = 0xFF;
        }

        /// <summary>Sets EIT_present_following_flag for every service in an SDT that fits one packet (FFmpeg's does).</summary>
        private static void MarkSdt(byte[] b, int i)
        {
            if ((b[i + 1] & 0x40) == 0) return;                    // not the start of a section
            int p = i + 4;
            int afc = (b[i + 3] >> 4) & 3;
            if ((afc & 1) == 0) return;                            // no payload
            if (afc == 3) p += 1 + b[p];
            if (p >= i + Ts) return;
            p += 1 + b[p];                                         // pointer field
            if (p + 3 > i + Ts || b[p] != 0x42) return;            // SDT actual
            int len = ((b[p + 1] & 0x0F) << 8) | b[p + 2];
            int end = p + 3 + len;
            if (end > i + Ts || len < 12 || Crc32(b, p, end - p) != 0) return;
            bool any = false;
            for (int s = p + 11; s + 5 <= end - 4; s += 5 + (((b[s + 3] & 0x0F) << 8) | b[s + 4]))
                if ((b[s + 2] & 0x01) == 0) { b[s + 2] |= 0x01; any = true; }
            if (!any) return;
            uint crc = Crc32(b, p, end - 4 - p);
            b[end - 4] = (byte)(crc >> 24); b[end - 3] = (byte)(crc >> 16); b[end - 2] = (byte)(crc >> 8); b[end - 1] = (byte)crc;
        }

        // ------------------------------------------------------------------ tables

        private void Queue(string title, string text, DateTime now)
        {
            now = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            var block = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute - now.Minute % BlockMinutes, 0, DateTimeKind.Utc);
            if (block != _blockStart) { if (_blockStart != DateTime.MinValue) _version = (_version + 1) & 0x1F; _blockStart = block; }

            // section 0: the programme now on; section 1: "following", left empty
            Packetize(PidEit, EitSection(0, PresentEvent(title, text)), ref _ccEit);
            Packetize(PidEit, EitSection(1, null), ref _ccEit);
            // TDT: the time (no CRC)
            var tdt = new List<byte> { 0x70, 0x70, 0x05 };
            tdt.AddRange(DvbTime(now));
            Packetize(PidTdt, tdt.ToArray(), ref _ccTdt);
        }

        private void Packetize(int pid, byte[] section, ref int cc)
        {
            var payload = new byte[section.Length + 1];   // pointer field 0
            Buffer.BlockCopy(section, 0, payload, 1, section.Length);
            for (int o = 0; o < payload.Length; o += Ts - 4)
            {
                var pk = new byte[Ts];
                for (int k = 0; k < Ts; k++) pk[k] = 0xFF;
                pk[0] = 0x47;
                pk[1] = (byte)((o == 0 ? 0x40 : 0) | (pid >> 8));
                pk[2] = (byte)pid;
                pk[3] = (byte)(0x10 | cc);
                cc = (cc + 1) & 0x0F;
                Buffer.BlockCopy(payload, o, pk, 4, Math.Min(Ts - 4, payload.Length - o));
                _pending.Enqueue(pk);
            }
        }

        private byte[] EitSection(int number, byte[] ev)
        {
            var s = new List<byte>
            {
                0x4E, 0, 0,                                         // table id, length (later)
                (byte)(_serviceId >> 8), (byte)_serviceId,
                (byte)(0xC1 | (_version << 1)),                     // version, current
                (byte)number, 1,                                    // section, last section
                (byte)(_tsid >> 8), (byte)_tsid, (byte)(_onid >> 8), (byte)_onid,
                1, 0x4E                                             // segment last section, last table id
            };
            if (ev != null) s.AddRange(ev);
            int len = s.Count - 3 + 4;
            s[1] = (byte)(0xF0 | (len >> 8)); s[2] = (byte)len;
            var arr = s.ToArray();
            uint crc = Crc32(arr, 0, arr.Length);
            s.Add((byte)(crc >> 24)); s.Add((byte)(crc >> 16)); s.Add((byte)(crc >> 8)); s.Add((byte)crc);
            return s.ToArray();
        }

        private byte[] PresentEvent(string title, string text)
        {
            var d = new List<byte>();
            byte[] name = DvbText(title, MaxTitle);
            byte[] shortText = DvbText(text, 245 - name.Length);
            bool fits = Encoding.UTF8.GetByteCount(text) + (IsAscii(text) ? 0 : 1) <= 245 - name.Length;
            // short event: title (+ the text when it fits)
            var se = new List<byte>(Encoding.ASCII.GetBytes("eng"));
            se.Add((byte)name.Length); se.AddRange(name);
            if (fits) { se.Add((byte)shortText.Length); se.AddRange(shortText); } else se.Add(0);
            d.Add(0x4D); d.Add((byte)se.Count); d.AddRange(se);
            // longer text: extended event descriptors, up to 16 of ~240 bytes
            if (!fits)
            {
                var parts = new List<byte[]>();
                string rest = text;
                while (rest.Length > 0 && parts.Count < 16)
                {
                    int used = Fit(rest, 240);
                    parts.Add(DvbText(rest.Substring(0, used), 240));
                    rest = rest.Substring(used);
                }
                for (int n = 0; n < parts.Count; n++)
                {
                    var x = new List<byte> { (byte)((n << 4) | (parts.Count - 1)) };
                    x.AddRange(Encoding.ASCII.GetBytes("eng"));
                    x.Add(0);                                       // no items
                    x.Add((byte)parts[n].Length); x.AddRange(parts[n]);
                    d.Add(0x4E); d.Add((byte)x.Count); d.AddRange(x);
                }
            }
            var e = new List<byte> { 0x00, 0x01 };                  // event id
            e.AddRange(DvbTime(_blockStart));
            e.Add(0x00); e.Add(Bcd(BlockMinutes)); e.Add(0x00);     // duration hh mm ss
            int st = (4 << 13) | d.Count;                           // running
            e.Add((byte)(st >> 8)); e.Add((byte)st);
            e.AddRange(d);
            return e.ToArray();
        }

        private static bool IsAscii(string s) { foreach (char c in s) if (c > 126 || (c < 32 && c != '\n')) return false; return true; }

        /// <summary>How many characters of <paramref name="s"/> fit in <paramref name="bytes"/> bytes of DVB text.</summary>
        private static int Fit(string s, int bytes)
        {
            int limit = IsAscii(s) ? bytes : bytes - 1;
            int n = Math.Min(s.Length, limit);
            while (n > 0 && (Encoding.UTF8.GetByteCount(s.Substring(0, n)) > limit || char.IsHighSurrogate(s[n - 1]))) n--;
            return n;
        }

        /// <summary>DVB text: plain ASCII as it is, anything else UTF-8 marked with 0x15. Cut to whole characters.</summary>
        public static byte[] DvbText(string s, int bytes)
        {
            s = s ?? "";
            s = s.Substring(0, Fit(s, bytes));
            if (IsAscii(s)) return Encoding.ASCII.GetBytes(s);
            var r = new List<byte> { 0x15 };
            r.AddRange(Encoding.UTF8.GetBytes(s));
            return r.ToArray();
        }

        private static byte Bcd(int v) { return (byte)(((v / 10) << 4) | (v % 10)); }

        /// <summary>DVB time: MJD (16 bits) and UTC hh mm ss in BCD.</summary>
        public static byte[] DvbTime(DateTime utc)
        {
            int mjd = (utc.Date - new DateTime(1858, 11, 17)).Days;
            return new[] { (byte)(mjd >> 8), (byte)mjd, Bcd(utc.Hour), Bcd(utc.Minute), Bcd(utc.Second) };
        }

        /// <summary>MPEG-2 CRC-32 (a whole section including its CRC gives 0).</summary>
        public static uint Crc32(byte[] b, int offset, int count)
        {
            uint crc = 0xFFFFFFFF;
            for (int i = offset; i < offset + count; i++)
            {
                crc ^= (uint)b[i] << 24;
                for (int k = 0; k < 8; k++) crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
            }
            return crc;
        }
    }
}
