using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DatvTx.Core
{
    /// <summary>
    /// Web control: a small web page and JSON API (idea and first version by DG7NDV). Its own small HTTP server on a
    /// TcpListener, so it needs no URL reservation or admin rights on Windows.
    ///   GET  /               the page
    ///   GET  /api/status     state (JSON)          GET /api/log?n=60   last log lines (text)    GET /api/help
    ///   POST /api/&lt;command&gt;  start, stop, ptt, power, level, pa, memory, radio, guide, monitor, substream
    ///        body: {"on":true} / {"toggle":true} / {"db":-8.5} / {"name":"QO-100 333"} / {"title":"..","text":".."}
    /// Safety: this PC only (127.0.0.1) unless "Allow other computers" is on, which needs a token. The Host header must
    /// be local in this-PC mode (DNS rebinding), POST needs Content-Type: application/json (a page on another site
    /// can't send that without a preflight, which is never answered), one command runs at a time.
    /// </summary>
    public sealed class WebControl : IDisposable
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const int MaxHeader = 16 * 1024, MaxBody = 64 * 1024;
        public static readonly string[] Commands = { "start", "stop", "ptt", "power", "level", "pa", "memory", "radio", "guide", "monitor", "substream", "lipsync" };

        private readonly AppSettings _s;
        private readonly Func<Task<JObject>> _status;
        private readonly Func<string, string, Task<string>> _command;
        private readonly Func<int, string> _log;
        private readonly Action<string> _say;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);
        private TcpListener _l;
        private volatile bool _stop;

        public string Url { get; private set; }
        public int Port { get; private set; }

        public WebControl(AppSettings s, Func<Task<JObject>> status, Func<string, string, Task<string>> command, Func<int, string> logTail, Action<string> say)
        {
            _s = s; _status = status; _command = command; _log = logTail; _say = say ?? (t => { });
        }

        public bool Start()
        {
            if (_s.WebApiLan && string.IsNullOrEmpty(_s.WebApiToken))
            {
                _say("Web control not started: \"Allow other computers\" needs a token (Settings → Web control).");
                return false;
            }
            try
            {
                _l = new TcpListener(_s.WebApiLan ? IPAddress.Any : IPAddress.Loopback, _s.WebApiPort);
                _l.Start();
                Port = ((IPEndPoint)_l.LocalEndpoint).Port;
                Url = "http://" + (_s.WebApiLan ? LanAddress() : "127.0.0.1") + ":" + Port.ToString(Inv) + "/";
                _say("Web control: " + Url + (_s.WebApiLan ? "  (other computers allowed, token required)" : "  (this PC only)") + (_s.WebApiAllowTx ? "" : " - transmit commands off"));
                Task.Run(() => Loop());
                return true;
            }
            catch (Exception ex)
            {
                _say("Web control couldn't start on port " + _s.WebApiPort + ": " + ex.Message);
                try { if (_l != null) _l.Stop(); } catch { }
                _l = null;
                return false;
            }
        }

        private static string LanAddress()
        {
            try
            {
                using (var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    u.Connect("10.255.255.255", 1);   // no packet is sent: this only picks the interface
                    return ((IPEndPoint)u.LocalEndPoint).Address.ToString();
                }
            }
            catch { return Environment.MachineName; }
        }

        private async Task Loop()
        {
            while (!_stop)
            {
                TcpClient c;
                try { c = await _l.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { if (_stop) return; await Task.Delay(200).ConfigureAwait(false); continue; }
                var ignored = Task.Run(() => Serve(c));
            }
        }

        // ------------------------------------------------------------------ HTTP

        private sealed class Request
        {
            public string Method = "", Path = "", Query = "";
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Body = "";
            public string Header(string n) { string v; return Headers.TryGetValue(n, out v) ? v : null; }
        }

        private async Task Serve(TcpClient c)
        {
            using (c)
            {
                try
                {
                    c.ReceiveTimeout = 5000; c.SendTimeout = 5000;
                    var st = c.GetStream();
                    var req = await ReadRequest(st).ConfigureAwait(false);
                    if (req == null) { await Send(st, 400, "bad request", "text/plain").ConfigureAwait(false); return; }
                    await Handle(st, req).ConfigureAwait(false);
                }
                catch { }
            }
        }

        private static async Task<Request> ReadRequest(NetworkStream st)
        {
            var buf = new byte[4096];
            var head = new MemoryStream();
            int end = -1;
            var cts = new CancellationTokenSource(5000);
            while (end < 0)
            {
                int n = await st.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
                if (n <= 0) return null;
                head.Write(buf, 0, n);
                if (head.Length > MaxHeader + MaxBody) return null;
                end = IndexOf(head.GetBuffer(), (int)head.Length, new byte[] { 13, 10, 13, 10 });
                if (end < 0 && head.Length > MaxHeader) return null;
            }
            byte[] all = head.ToArray();
            string text = Encoding.ASCII.GetString(all, 0, end);
            var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 3) return null;
            var r = new Request { Method = first[0].ToUpperInvariant() };
            string target = first[1];
            int q = target.IndexOf('?');
            r.Path = Uri.UnescapeDataString(q >= 0 ? target.Substring(0, q) : target);
            r.Query = q >= 0 ? target.Substring(q + 1) : "";
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0) r.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }
            int len = 0;
            string cl = r.Header("Content-Length");
            if (cl != null && (!int.TryParse(cl, NumberStyles.None, Inv, out len) || len < 0 || len > MaxBody)) return null;
            var body = new MemoryStream();
            body.Write(all, end + 4, all.Length - end - 4);
            while (body.Length < len)
            {
                int n = await st.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                body.Write(buf, 0, n);
            }
            var b = body.ToArray();
            r.Body = Encoding.UTF8.GetString(b, 0, Math.Min(b.Length, len));
            return r;
        }

        private static int IndexOf(byte[] h, int length, byte[] n)
        {
            for (int i = 0; i + n.Length <= length; i++)
            {
                int k = 0;
                while (k < n.Length && h[i + k] == n[k]) k++;
                if (k == n.Length) return i;
            }
            return -1;
        }

        private static async Task Send(Stream st, int code, string body, string type)
        {
            byte[] b = Encoding.UTF8.GetBytes(body ?? "");
            string reason = code == 200 ? "OK" : code == 400 ? "Bad Request" : code == 401 ? "Unauthorized" : code == 403 ? "Forbidden"
                : code == 404 ? "Not Found" : code == 405 ? "Method Not Allowed" : code == 409 ? "Conflict" : code == 415 ? "Unsupported Media Type" : "Error";
            string h = "HTTP/1.1 " + code.ToString(Inv) + " " + reason + "\r\nContent-Type: " + type + "; charset=utf-8\r\nContent-Length: " + b.Length.ToString(Inv)
                + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(h);
            await st.WriteAsync(hb, 0, hb.Length).ConfigureAwait(false);
            await st.WriteAsync(b, 0, b.Length).ConfigureAwait(false);
            await st.FlushAsync().ConfigureAwait(false);
        }

        private static Task Json(Stream st, int code, JObject o) { return Send(st, code, o.ToString(Newtonsoft.Json.Formatting.None), "application/json"); }

        private static JObject Err(string e) { return new JObject { { "ok", false }, { "error", e } }; }

        /// <summary>"localhost:8450", "127.0.0.1", "[::1]:8450" → true.</summary>
        public static bool LocalHost(string hostHeader)
        {
            if (string.IsNullOrEmpty(hostHeader)) return false;
            string h = hostHeader.Trim();
            if (h.StartsWith("[")) { int e = h.IndexOf(']'); h = e > 0 ? h.Substring(0, e + 1) : h; }
            else { int c = h.LastIndexOf(':'); if (c > 0) h = h.Substring(0, c); }
            h = h.ToLowerInvariant();
            return h == "localhost" || h == "127.0.0.1" || h == "[::1]";
        }

        /// <summary>Constant-time token check (header X-Token or Authorization: Bearer). A blank token lets everyone in.</summary>
        public static bool TokenOk(string token, string xToken, string authorization)
        {
            if (string.IsNullOrEmpty(token)) return true;
            string given = xToken;
            if (string.IsNullOrEmpty(given) && authorization != null && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                given = authorization.Substring(7).Trim();
            if (given == null) return false;
            byte[] a = Encoding.UTF8.GetBytes(token), b = Encoding.UTF8.GetBytes(given);
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ (i < b.Length ? b[i] : 0);
            return diff == 0;
        }

        /// <summary>The command's payload from the JSON body, in the MQTT form: "on" / "off" / "toggle", a number, a name,
        /// or "title|text" for the guide.</summary>
        public static string Payload(string cmd, JObject a)
        {
            if (a == null) return "";
            JToken t;
            if (cmd == "ptt" && a.TryGetValue("force", out t) && t.Type == JTokenType.Boolean && (bool)t) return "force";
            if (a.TryGetValue("toggle", out t) && t.Type == JTokenType.Boolean && (bool)t) return "toggle";
            if (a.TryGetValue("on", out t) && t.Type == JTokenType.Boolean) return (bool)t ? "on" : "off";
            if (a.TryGetValue("db", out t) && (t.Type == JTokenType.Float || t.Type == JTokenType.Integer)) return ((double)t).ToString("0.##", Inv);
            if (cmd == "guide" && (a["title"] != null || a["text"] != null))
                return ((string)a["title"] ?? "").Replace("|", "/") + "|" + ((string)a["text"] ?? "");
            if (a.TryGetValue("name", out t)) return (string)t ?? "";
            if (a.TryGetValue("value", out t)) return t.Type == JTokenType.String ? (string)t : t.ToString(Newtonsoft.Json.Formatting.None);
            return "";
        }

        private async Task Handle(Stream st, Request r)
        {
            string path = r.Path.Length > 1 ? r.Path.TrimEnd('/') : r.Path;
            if (!_s.WebApiLan && !LocalHost(r.Header("Host"))) { await Send(st, 403, "Host not allowed", "text/plain").ConfigureAwait(false); return; }

            if (r.Method == "GET" && (path == "/" || path == "/index.html")) { await Send(st, 200, WebControlPage.Html, "text/html").ConfigureAwait(false); return; }
            if (!path.StartsWith("/api/", StringComparison.Ordinal)) { await Send(st, 404, "not found", "text/plain").ConfigureAwait(false); return; }
            if (!TokenOk(_s.WebApiToken, r.Header("X-Token"), r.Header("Authorization"))) { await Json(st, 401, Err("token missing or wrong")).ConfigureAwait(false); return; }

            if (r.Method == "GET")
            {
                if (path == "/api/status") { await Json(st, 200, await Status().ConfigureAwait(false)).ConfigureAwait(false); return; }
                if (path == "/api/log")
                {
                    int n = 60;
                    foreach (var kv in r.Query.Split('&')) if (kv.StartsWith("n=", StringComparison.Ordinal)) int.TryParse(kv.Substring(2), NumberStyles.None, Inv, out n);
                    await Send(st, 200, _log(Math.Max(1, Math.Min(400, n))), "text/plain").ConfigureAwait(false);
                    return;
                }
                if (path == "/api/help")
                {
                    await Json(st, 200, new JObject
                    {
                        { "get", new JArray("/api/status", "/api/log?n=60", "/api/help") },
                        { "post", new JArray("/api/start", "/api/stop", "/api/ptt {\"on\":true}", "/api/ptt {\"force\":true}", "/api/power {\"db\":-8.5}", "/api/level {\"on\":true}",
                            "/api/pa {\"on\":true}", "/api/memory {\"name\":\"...\"}", "/api/radio {\"name\":\"...\"}", "/api/guide {\"title\":\"...\",\"text\":\"...\"}",
                            "/api/monitor {\"on\":true}", "/api/substream {\"on\":true}") },
                        { "note", "POST needs Content-Type: application/json. A token, when set, goes in the header X-Token or Authorization: Bearer." }
                    }).ConfigureAwait(false);
                    return;
                }
                await Send(st, 404, "not found", "text/plain").ConfigureAwait(false);
                return;
            }
            if (r.Method != "POST") { await Send(st, 405, "method not allowed", "text/plain").ConfigureAwait(false); return; }

            string ct = r.Header("Content-Type") ?? "";
            if (!ct.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) { await Json(st, 415, Err("Content-Type: application/json needed")).ConfigureAwait(false); return; }
            string cmd = path.Substring(5).ToLowerInvariant();
            if (Array.IndexOf(Commands, cmd) < 0) { await Json(st, 404, Err("unknown command")).ConfigureAwait(false); return; }
            JObject args = new JObject();
            if (!string.IsNullOrWhiteSpace(r.Body))
            {
                try { args = JObject.Parse(r.Body); }
                catch { await Json(st, 400, Err("not valid JSON")).ConfigureAwait(false); return; }
            }
            if (!await _one.WaitAsync(1000).ConfigureAwait(false)) { await Json(st, 409, Err("another command is still running")).ConfigureAwait(false); return; }
            try
            {
                string msg;
                try
                {
                    var work = _command(cmd, Payload(cmd, args));
                    if (await Task.WhenAny(work, Task.Delay(90000)).ConfigureAwait(false) != work) throw new TimeoutException("no answer within 90 s");
                    msg = await work.ConfigureAwait(false);
                }
                catch (Exception ex) { await Json(st, 409, Err(ex.Message)).ConfigureAwait(false); return; }
                var o = new JObject { { "ok", true }, { "message", msg } };
                try { o["status"] = await Status().ConfigureAwait(false); } catch { }
                await Json(st, 200, o).ConfigureAwait(false);
            }
            finally { _one.Release(); }
        }

        private async Task<JObject> Status()
        {
            var t = _status();
            if (await Task.WhenAny(t, Task.Delay(5000)).ConfigureAwait(false) != t) throw new TimeoutException("the window didn't answer");
            return await t.ConfigureAwait(false);
        }

        public void Dispose()
        {
            _stop = true;
            try { if (_l != null) _l.Stop(); } catch { }
            _l = null;
        }
    }
}
