using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DatvTx.LinuxUi
{
    /// <summary>
    /// The transmitted audio's peak level (dBFS, after Settings → Audio level, before the limiter), -48 to 0 dB:
    /// green to -12, amber to -3, red above. When the audio reaches the limiter (-1 dBFS) it says so: the input
    /// is too hot (clipped audio sounds scratchy, bass most of all). As the Windows AudioMeter.
    /// </summary>
    public sealed class AudioMeterView : Control
    {
        private const double MinDb = -48;
        private double _db = double.NaN;
        private bool _limiting;

        public AudioMeterView() { Height = 22; }

        /// <summary>Narrow form for the TRANSMIT column: a short text area, so the bar gets most of the width.</summary>
        public bool Compact { get; set; }

        /// <summary>NaN: no audio measured (not transmitting).</summary>
        public void SetLevel(double db, bool limiting)
        {
            if ((double.IsNaN(db) && double.IsNaN(_db)) || (Math.Abs(db - _db) < 0.2 && limiting == _limiting)) return;
            _db = db; _limiting = limiting;
            InvalidateVisual();
        }

        public override void Render(DrawingContext g)
        {
            double w = Bounds.Width, h = Bounds.Height;
            double textW = Compact ? 64 : Math.Min(w / 2, 170);
            var bar = new Rect(1, 2, Math.Max(10, w - textW - 6), h - 4);
            Func<double, double> x = db => bar.X + (Math.Max(MinDb, Math.Min(0, db)) - MinDb) / -MinDb * bar.Width;
            g.FillRectangle(LTheme.B(LTheme.Bg), bar);
            if (!double.IsNaN(_db))
            {
                double end = x(_db);
                Fill(g, bar, x(MinDb), Math.Min(end, x(-12)), LTheme.Green);
                if (end > x(-12)) Fill(g, bar, x(-12), Math.Min(end, x(-3)), LTheme.Amber);
                if (end > x(-3)) Fill(g, bar, x(-3), end, LTheme.Red);
            }
            var tick = new Pen(LTheme.B(LTheme.Border), 1);
            foreach (double t in new double[] { -36, -24, -12, -6, -3 }) g.DrawLine(tick, new Point(x(t), bar.Top), new Point(x(t), bar.Bottom));
            g.DrawRectangle(null, tick, bar);

            string text = double.IsNaN(_db) ? "—" : _limiting ? (Compact ? "LIMITING" : "LIMITING: lower the input") :
                (_db <= -119 ? "silence" : _db.ToString("0") + " dB");
            Color tc = double.IsNaN(_db) ? LTheme.Muted : _limiting ? LTheme.RedBorder : LTheme.Text;
            var ft = TrafficLightView.Text(text, 11.5, false, tc);
            g.DrawText(ft, new Point(bar.Right + 6, (h - ft.Height) / 2));
        }

        private static void Fill(DrawingContext g, Rect bar, double x0, double x1, Color c)
        {
            if (x1 <= x0) return;
            g.FillRectangle(LTheme.B(c), new Rect(x0, bar.Y + 1, x1 - x0, bar.Height - 2));
        }
    }
}
