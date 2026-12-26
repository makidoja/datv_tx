using System;

namespace DatvTx.Core
{
    /// <summary>
    /// Lip sync on the fly (asked for by 2E0ILY): moves the sound's time stamps (PES PTS / DTS on the audio PID) as the
    /// stream passes through the relay, so the receiver plays the sound earlier or later than the picture. FFmpeg keeps
    /// running; the change takes effect within a frame. 90 kHz clock, 33-bit wrap.
    /// </summary>
    public static class AudioShifter
    {
        public const int MaxMs = 500;

        /// <summary>Shifts the PTS / DTS of PES headers on <paramref name="audioPid"/> in whole 188-byte packets by
        /// <paramref name="shiftMs"/> (positive = sound later). Returns how many time stamps were moved.</summary>
        public static int Process(byte[] buf, int len, int audioPid, int shiftMs)
        {
            if (shiftMs == 0) return 0;
            long ticks = (long)shiftMs * 90;
            int moved = 0;
            for (int i = 0; i + 188 <= len; i += 188)
            {
                if (buf[i] != 0x47) return moved;
                if ((buf[i + 1] & 0x40) == 0) continue;                       // not the start of a PES
                int pid = ((buf[i + 1] & 0x1F) << 8) | buf[i + 2];
                if (pid != audioPid) continue;
                int afc = (buf[i + 3] >> 4) & 3;
                if ((afc & 1) == 0) continue;                                  // no payload
                int o = i + 4 + ((afc & 2) != 0 ? 1 + buf[i + 4] : 0);
                if (o + 14 > i + 188) continue;
                if (buf[o] != 0 || buf[o + 1] != 0 || buf[o + 2] != 1) continue;
                int sid = buf[o + 3];
                if (!((sid >= 0xC0 && sid <= 0xDF) || sid == 0xBD)) continue;  // audio streams / private stream 1
                if ((buf[o + 6] & 0xC0) != 0x80) continue;                     // MPEG-2 PES header
                int flags = buf[o + 7] >> 6;
                if (flags == 2 || flags == 3) { Shift(buf, o + 9, ticks); moved++; }
                if (flags == 3 && o + 19 <= i + 188) { Shift(buf, o + 14, ticks); moved++; }
            }
            return moved;
        }

        public static long Read(byte[] b, int at)
        {
            return ((long)(b[at] >> 1 & 0x07) << 30) | ((long)b[at + 1] << 22) | ((long)(b[at + 2] >> 1) << 15) | ((long)b[at + 3] << 7) | ((long)b[at + 4] >> 1);
        }

        private static void Shift(byte[] b, int at, long ticks)
        {
            long v = (Read(b, at) + ticks) & 0x1FFFFFFFFL;
            b[at] = (byte)((b[at] & 0xF0) | (int)((v >> 29) & 0x0E) | 1);   // keeps the '0010' / '0011' / '0001' prefix
            b[at + 1] = (byte)(v >> 22);
            b[at + 2] = (byte)(((v >> 14) & 0xFE) | 1);
            b[at + 3] = (byte)(v >> 7);
            b[at + 4] = (byte)(((v << 1) & 0xFE) | 1);
        }

        /// <summary>"+40 ms (sound later)", "-25 ms (sound earlier)", "0 ms".</summary>
        public static string Text(int ms)
        {
            return ms == 0 ? "0 ms" : (ms > 0 ? "+" : "") + ms + " ms (sound " + (ms > 0 ? "later" : "earlier") + ")";
        }
    }
}
