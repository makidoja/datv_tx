using System;

namespace DatvTx.Core
{
    /// <summary>The network inputs: which setting holds each one's address, and how FFmpeg opens a general URL.</summary>
    public static class NetworkSource
    {
        public static bool IsNetwork(InputType t)
        {
            return t == InputType.NetworkUdp || t == InputType.NetworkRtmp || t == InputType.NetworkSrt || t == InputType.NetworkUrl;
        }

        public static string Get(AppSettings s, InputType t)
        {
            switch (t)
            {
                case InputType.NetworkUdp: return s.InputUdp;
                case InputType.NetworkRtmp: return s.InputRtmp;
                case InputType.NetworkSrt: return s.InputSrt;
                case InputType.NetworkUrl: return s.InputUrl;
                default: return "";
            }
        }

        public static void Set(AppSettings s, InputType t, string url)
        {
            url = (url ?? "").Trim();
            switch (t)
            {
                case InputType.NetworkUdp: s.InputUdp = url; break;
                case InputType.NetworkRtmp: s.InputRtmp = url; break;
                case InputType.NetworkSrt: s.InputSrt = url; break;
                case InputType.NetworkUrl: s.InputUrl = url; break;
            }
        }

        /// <summary>A line explaining the address for the chosen input.</summary>
        public static string Hint(InputType t, bool rtmpListen)
        {
            switch (t)
            {
                case InputType.NetworkUdp: return "MPEG-TS over UDP, e.g. udp://230.0.0.11:20000 (multicast) or udp://0.0.0.0:20000.";
                case InputType.NetworkRtmp: return rtmpListen
                    ? "DATV-TX waits for OBS: stream to rtmp://<this PC>:20000/live/aaaa. (Settings → Input → RTMP listen off to play another server's stream.)"
                    : "Plays the RTMP stream at this address from another server.";
                case InputType.NetworkSrt: return "srt://0.0.0.0:9000?mode=listener waits for OBS (server srt://<this PC>:9000).";
                case InputType.NetworkUrl: return "IP camera or stream: rtsp://, rtsps://, http://, https:// or rtp:// (e.g. rtsp://user:pass@192.168.1.100:554/stream1).";
                default: return "";
            }
        }

        /// <summary>FFmpeg input options for a general network URL (IP cameras etc.).</summary>
        public static string InputArgs(string url)
        {
            url = (url ?? "").Trim();
            string q = "\"" + url.Replace("\"", "") + "\"";
            string low = url.ToLowerInvariant();
            if (low.StartsWith("rtsp://") || low.StartsWith("rtsps://"))
                return "-rtsp_transport tcp -i " + q;   // TCP: no lost packets through routers and firewalls
            if (low.StartsWith("http://") || low.StartsWith("https://"))
                return "-reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 5 -i " + q;
            return "-i " + q;
        }
    }
}
