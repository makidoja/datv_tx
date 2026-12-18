using System;
using System.Drawing;
using System.Windows.Forms;

namespace DatvTx.UI
{
    /// <summary>
    /// The transmitted audio's peak level (dBFS, after Settings → Audio level, before the limiter), -48 to 0 dB:
    /// green to -12, amber to -3, red above. When the audio reaches the limiter (-1 dBFS) it says so: the input
    /// is too hot (clipped audio sounds scratchy, bass most of all).
    /// </summary>
    public sealed class AudioMeter : Control
    {
        private const double MinDb = -48;
        private double _db = double.NaN;
        private bool _limiting;

        public AudioMeter()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface2;
            Margin = new Padding(0, 6, 0, 6);
            Dock = DockStyle.Fill;
        }

        /// <summary>NaN: no audio measured (not transmitting).</summary>
        /// <summary>Narrow form for the TRANSMIT column: a short text area, so the bar gets most of the width.</summary>
        public bool Compact { get; set; }

        public void SetLevel(double db, bool limiting)
        {
            if ((double.IsNaN(db) && double.IsNaN(_db)) || (Math.Abs(db - _db) < 0.2 && limiting == _limiting)) return;
            _db = db; _limiting = limiting;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = ClientRectangle;
            g.Clear(BackColor);
            int textW = Compact ? TextRenderer.MeasureText("LIMITING", Font).Width + 8
                                : Math.Min(r.Width / 2, TextRenderer.MeasureText("LIMITING: lower the input", Font).Width + 8);
            var bar = new Rectangle(r.X + 2, r.Y + 3, r.Width - textW - 6, r.Height - 6);
            if (bar.Width < 10) bar.Width = Math.Max(10, r.Width - 4);

            // scale: -48 .. 0 dB; zones green / amber (-12) / red (-3)
            Func<double, int> x = db => bar.X + (int)Math.Round((Math.Max(MinDb, Math.Min(0, db)) - MinDb) / -MinDb * bar.Width);
            using (var back = new SolidBrush(Theme.Bg)) g.FillRectangle(back, bar);
            if (!double.IsNaN(_db))
            {
                int end = x(_db);
                Fill(g, bar, x(MinDb), Math.Min(end, x(-12)), Theme.Green);
                if (end > x(-12)) Fill(g, bar, x(-12), Math.Min(end, x(-3)), Theme.Amber);
                if (end > x(-3)) Fill(g, bar, x(-3), end, Theme.Red);
            }
            using (var tick = new Pen(Theme.Border))
                foreach (double t in new double[] { -36, -24, -12, -6, -3 }) g.DrawLine(tick, x(t), bar.Top, x(t), bar.Bottom);
            using (var border = new Pen(Theme.Border)) g.DrawRectangle(border, bar.X, bar.Y, bar.Width - 1, bar.Height - 1);

            string text = double.IsNaN(_db) ? "—" : _limiting ? (Compact ? "LIMITING" : "LIMITING: lower the input") :
                (_db <= -119 ? "silence" : _db.ToString("0") + " dB");
            Color tc = double.IsNaN(_db) ? Theme.Muted : _limiting ? Theme.RedBorder : Theme.Text;
            TextRenderer.DrawText(g, text, Font, new Rectangle(bar.Right + 6, r.Y, r.Right - bar.Right - 6, r.Height), tc,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private static void Fill(Graphics g, Rectangle bar, int x0, int x1, Color c)
        {
            if (x1 <= x0) return;
            using (var b = new SolidBrush(c)) g.FillRectangle(b, x0, bar.Y + 1, x1 - x0, bar.Height - 2);
        }
    }
}
