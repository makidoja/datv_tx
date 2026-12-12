using System;
using System.Collections.Concurrent;
using System.IO.Ports;
using System.Threading;

namespace DatvTx.Core.Outputs
{
    /// <summary>
    /// An Arduino on USB running Arduino/DATV-TX-Outputs.ino: lines "D2=1" / "D2=0" set a digital pin, "OFF" sets all
    /// off, "K" is a keep-alive sent every second. The sketch switches every output off if it hears nothing for 5 s,
    /// so a crash or a pulled USB lead can't leave an amplifier keyed. Opening the port resets an Uno, so commands
    /// wait until it has booted (about 2 s).
    /// </summary>
    public sealed class ArduinoOutputs : IDisposable
    {
        private readonly string _port;
        private readonly Action<string> _log;
        private SerialPort _sp;
        private readonly BlockingCollection<string> _queue = new BlockingCollection<string>();
        private Thread _thread;
        private volatile bool _stop;

        public ArduinoOutputs(string port, Action<string> log)
        {
            _port = PortName(port);
            _log = log ?? (t => { });
        }

        /// <summary>"5" means COM5 on Windows.</summary>
        public static string PortName(string p)
        {
            p = (p ?? "").Trim();
            int n;
            return Platform.IsWindows && int.TryParse(p, out n) ? "COM" + n : p;
        }

        public void Open()
        {
            _sp = new SerialPort(_port, 115200) { NewLine = "\n", WriteTimeout = 1000, ReadTimeout = 200, DtrEnable = true };
            _sp.Open();
            _log("Outputs: Arduino on " + _port + ".");
            _thread = new Thread(Run) { IsBackground = true, Name = "ArduinoOutputs" };
            _thread.Start();
        }

        public void Set(int pin, bool on)
        {
            if (pin < 2 || pin > 13) throw new ArgumentOutOfRangeException("pin");
            _queue.Add("D" + pin + "=" + (on ? "1" : "0"));
        }

        public void AllOff()
        {
            // straight away (closing): don't wait behind the queue
            try { if (_sp != null && _sp.IsOpen) _sp.WriteLine("OFF"); } catch { }
            _queue.Add("OFF");
        }

        private void Run()
        {
            Thread.Sleep(2000);   // the Uno resets when the port opens
            DateTime lastSend = DateTime.MinValue;
            bool told = false;
            while (!_stop)
            {
                string cmd;
                bool got = _queue.TryTake(out cmd, 250);
                try
                {
                    if (got) { _sp.WriteLine(cmd); lastSend = DateTime.UtcNow; }
                    else if ((DateTime.UtcNow - lastSend).TotalMilliseconds >= 1000) { _sp.WriteLine("K"); lastSend = DateTime.UtcNow; }
                    while (_sp.BytesToRead > 0)
                    {
                        string line = _sp.ReadLine().Trim();
                        if (line.StartsWith("DATV-TX", StringComparison.Ordinal)) _log("Outputs: " + line);
                    }
                    told = false;
                }
                catch (TimeoutException) { }
                catch (Exception ex)
                {
                    if (!told) _log("Outputs: Arduino on " + _port + ": " + ex.Message);
                    told = true;
                    Thread.Sleep(1000);
                }
            }
        }

        public void Dispose()
        {
            AllOff();
            Thread.Sleep(100);
            _stop = true;
            try { if (_thread != null) _thread.Join(1000); } catch { }
            try { if (_sp != null) _sp.Close(); } catch { }
        }
    }
}
