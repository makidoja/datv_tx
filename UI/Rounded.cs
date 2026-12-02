using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Windows.Forms;

namespace DatvTx.UI
{
    /// <summary>
    /// The rounded look of OpenTuner (M0CKE) 1.7 (its ModernRoundedStyle), applied to a whole window:
    /// cards, buttons, value boxes, text and number fields, the memories list and the log get
    /// slightly rounded corners and a soft border. Dropdowns round themselves (DarkCombo).
    /// Applies to controls present now and any added later.
    /// </summary>
    internal static class Rounded
    {
        public static int Radius { get { return Theme.S(6); } }
        public static readonly Color SoftBorder = Color.FromArgb(46, 78, 108);
        public static readonly Color FocusBorder = Color.FromArgb(72, 150, 230);

        private static readonly HashSet<Control> Done = new HashSet<Control>();
        private static readonly Dictionary<Control, Padding> Framed = new Dictionary<Control, Padding>();
        private static readonly HashSet<Control> FrameParents = new HashSet<Control>();
        private static readonly HashSet<Panel> Cards = new HashSet<Panel>();
        private static readonly HashSet<Control> CardParents = new HashSet<Control>();

        public const string CardTag = "rounded-card";

        /// <summary>Style every control in the window, now and as controls are added.</summary>
        public static void Apply(Control root)
        {
            if (root == null) return;
            Walk(root);
            Hook(root);
        }

        private static void Hook(Control parent)
        {
            parent.ControlAdded += (s, e) => { try { Walk(e.Control); Hook(e.Control); } catch { } };
            foreach (Control c in parent.Controls) Hook(c);
        }

        private static void Walk(Control c)
        {
            if (c == null || c.IsDisposed || c is PropertyGrid) return; // the settings grid draws itself
            try { Style(c); } catch { }
            foreach (Control child in c.Controls) Walk(child);
        }

        private static void Style(Control c)
        {
            if (Done.Contains(c)) return;

            var b = c as Button;
            if (b != null && b.FlatStyle == FlatStyle.Flat && b.Image == null)
            {
                Done.Add(b); RoundButton(b); return;
            }

            var p = c as Panel;
            if (p != null && CardTag.Equals(p.Tag))
            {
                Done.Add(p); RoundCard(p); return;
            }

            // Read-only value boxes (TS / video bitrate, beacon level, power value): a label with its own face.
            var l = c as Label;
            if (l != null && l.BackColor.ToArgb() == Theme.Surface2.ToArgb())
            {
                Done.Add(l); RoundLabel(l); return;
            }

            // Text and number fields (bordered by the theme): borderless, the parent draws a rounded field round them.
            var t = c as TextBoxBase;
            if (t != null && !t.Multiline && t.BorderStyle == BorderStyle.FixedSingle)
            {
                Done.Add(t); t.BorderStyle = BorderStyle.None; Frame(t, new Padding(Theme.S(6), Theme.S(5), Theme.S(6), Theme.S(5))); return;
            }
            var n = c as NumericUpDown;
            if (n != null && n.BorderStyle == BorderStyle.FixedSingle)
            {
                Done.Add(n); n.BorderStyle = BorderStyle.None; Frame(n, new Padding(Theme.S(6), Theme.S(5), Theme.S(2), Theme.S(5))); return;
            }

            // The log and the memories list: a rounded panel of their own colour behind them.
            if ((t != null && t.Multiline) || c is ListBox)
            {
                if (c.Parent != null && c.BackColor.ToArgb() != c.Parent.BackColor.ToArgb())
                {
                    Done.Add(c); Frame(c, new Padding(Theme.S(4))); return;
                }
            }
        }

        // ------------------------------------------------------------------ buttons

        private static void RoundButton(Button b)
        {
            bool hover = false, down = false;
            b.MouseEnter += delegate { hover = true; b.Invalidate(); };
            b.MouseLeave += delegate { hover = false; down = false; b.Invalidate(); };
            b.MouseDown += delegate { down = true; b.Invalidate(); };
            b.MouseUp += delegate { down = false; b.Invalidate(); };
            b.EnabledChanged += delegate { b.Invalidate(); };
            b.TextChanged += delegate { b.Invalidate(); };
            b.BackColorChanged += delegate { b.Invalidate(); };
            SetDoubleBuffered(b);
            InsertFirstPaintHandler(b, (s, e) => PaintButton(b, e, hover, down));
            b.Invalidate();
        }

        private static void PaintButton(Button b, PaintEventArgs e, bool hover, bool down)
        {
            var g = e.Graphics;
            g.Clear(ParentColour(b));
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color fill = b.BackColor.A == 0 ? ParentColour(b) : b.BackColor;
            if (b.Enabled && down) fill = Blend(fill, Color.Black, 0.12f);
            else if (b.Enabled && hover) fill = Blend(fill, Color.White, 0.08f);

            Color border = b.FlatAppearance.BorderSize > 0 && !b.FlatAppearance.BorderColor.IsEmpty ? b.FlatAppearance.BorderColor : fill;
            if (border.ToArgb() == Theme.Border.ToArgb()) border = SoftBorder;

            using (var path = RoundRect(new Rectangle(0, 0, b.Width - 1, b.Height - 1), Radius))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            string text = b.Text ?? "";
            Color fore = b.Enabled ? b.ForeColor : Blend(b.ForeColor, fill, 0.55f);
            if (text.StartsWith("♥", StringComparison.Ordinal))
            {
                // "♥ DONATE": a red heart with the text, centred together.
                string rest = text.Substring(1).TrimStart();
                var flags0 = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                Size ts = TextRenderer.MeasureText(g, rest, b.Font, Size.Empty, flags0);
                Size hs = TextRenderer.MeasureText(g, "♥", b.Font, Size.Empty, flags0);
                int gap = Theme.S(5);
                int x = (b.Width - (hs.Width + gap + ts.Width)) / 2;
                TextRenderer.DrawText(g, "♥", b.Font, new Rectangle(x, 0, hs.Width + 2, b.Height), Color.FromArgb(255, 94, 91),
                    flags0 | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, rest, b.Font, new Rectangle(x + hs.Width + gap, 0, ts.Width + 4, b.Height), fore,
                    flags0 | TextFormatFlags.VerticalCenter);
                return;
            }
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak |
                        TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, text, b.Font, new Rectangle(b.Padding.Left + 2, 0, b.Width - b.Padding.Horizontal - 4, b.Height), fore, flags);
        }

        // ------------------------------------------------------------------ cards

        /// <summary>A card panel: clipped to a rounded shape, with its parent painting a smooth edge underneath.</summary>
        private static void RoundCard(Panel p)
        {
            Cards.Add(p);
            Action clip = delegate
            {
                if (p.Width < 4 || p.Height < 4) return;
                using (var path = RoundRect(new Rectangle(0, 0, p.Width, p.Height), Radius + Theme.S(1)))
                {
                    var old = p.Region;
                    p.Region = new Region(path);
                    if (old != null) old.Dispose();
                }
                if (p.Parent != null) p.Parent.Invalidate(Rectangle.Inflate(p.Bounds, 2, 2));
            };
            p.SizeChanged += delegate { clip(); };
            p.LocationChanged += delegate { if (p.Parent != null) p.Parent.Invalidate(); };
            p.VisibleChanged += delegate { if (p.Parent != null) p.Parent.Invalidate(); };
            p.ParentChanged += delegate { PaintCardsIn(p.Parent); clip(); };
            p.Disposed += delegate { Cards.Remove(p); };
            PaintCardsIn(p.Parent);
            clip();
        }

        private static void PaintCardsIn(Control parent)
        {
            if (parent == null || CardParents.Contains(parent)) return;
            CardParents.Add(parent);
            SetDoubleBuffered(parent);
            parent.Disposed += delegate { CardParents.Remove(parent); };
            parent.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (Control c in parent.Controls)
                {
                    var p = c as Panel;
                    if (p == null || !p.Visible || !Cards.Contains(p)) continue;
                    using (var path = RoundRect(new Rectangle(p.Left, p.Top, p.Width - 1, p.Height - 1), Radius + Theme.S(1)))
                    using (var brush = new SolidBrush(p.BackColor))
                        e.Graphics.FillPath(brush, path);
                }
            };
            parent.Invalidate();
        }

        // ------------------------------------------------------------------ value boxes

        private static void RoundLabel(Label l)
        {
            SetDoubleBuffered(l);
            l.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.Clear(ParentColour(l));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = RoundRect(new Rectangle(0, 0, l.Width - 1, l.Height - 1), Radius))
                using (var brush = new SolidBrush(l.BackColor))
                using (var pen = new Pen(SoftBorder))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                var r = new Rectangle(l.Padding.Left, l.Padding.Top, l.Width - l.Padding.Horizontal, l.Height - l.Padding.Vertical);
                TextRenderer.DrawText(g, l.Text, l.Font, r, l.ForeColor, Align(l.TextAlign) | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
            l.TextChanged += delegate { l.Invalidate(); };
            l.Invalidate();
        }

        private static TextFormatFlags Align(ContentAlignment a)
        {
            TextFormatFlags f;
            switch (a)
            {
                case ContentAlignment.TopLeft: case ContentAlignment.TopCenter: case ContentAlignment.TopRight: f = TextFormatFlags.Top; break;
                case ContentAlignment.BottomLeft: case ContentAlignment.BottomCenter: case ContentAlignment.BottomRight: f = TextFormatFlags.Bottom; break;
                default: f = TextFormatFlags.VerticalCenter; break;
            }
            switch (a)
            {
                case ContentAlignment.TopCenter: case ContentAlignment.MiddleCenter: case ContentAlignment.BottomCenter: return f | TextFormatFlags.HorizontalCenter;
                case ContentAlignment.TopRight: case ContentAlignment.MiddleRight: case ContentAlignment.BottomRight: return f | TextFormatFlags.Right;
                default: return f | TextFormatFlags.Left;
            }
        }

        // ------------------------------------------------------------------ framed fields

        /// <summary>
        /// The control keeps its square window; its parent paints a rounded field of the same colour
        /// <paramref name="pad"/> pixels larger round it (and the border, blue while it has focus).
        /// The control's margins grow by the same amount so the field fits its layout cell.
        /// </summary>
        private static void Frame(Control c, Padding pad)
        {
            var m = c.Margin;
            c.Margin = new Padding(m.Left + pad.Left, Math.Max(m.Top, pad.Top), m.Right + pad.Right, Math.Max(m.Bottom, pad.Bottom));
            Framed[c] = pad;
            EventHandler redraw = delegate { if (c.Parent != null) c.Parent.Invalidate(); };
            c.LocationChanged += redraw; c.SizeChanged += redraw; c.VisibleChanged += redraw;
            c.Enter += redraw; c.Leave += redraw; c.EnabledChanged += redraw;
            c.ParentChanged += delegate { FrameParent(c.Parent); };
            c.Disposed += delegate { Framed.Remove(c); };
            FrameParent(c.Parent);
        }

        private static void FrameParent(Control parent)
        {
            if (parent == null || FrameParents.Contains(parent)) return;
            FrameParents.Add(parent);
            SetDoubleBuffered(parent);
            parent.Disposed += delegate { FrameParents.Remove(parent); };
            parent.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (Control c in parent.Controls)
                {
                    Padding pad;
                    if (!c.Visible || !Framed.TryGetValue(c, out pad)) continue;
                    var r = new Rectangle(c.Left - pad.Left, c.Top - pad.Top, c.Width + pad.Horizontal - 1, c.Height + pad.Vertical - 1);
                    bool field = !(c is ListBox) && !(c is TextBoxBase && ((TextBoxBase)c).Multiline);
                    using (var path = RoundRect(r, Radius))
                    using (var brush = new SolidBrush(c.BackColor))
                    using (var pen = new Pen(field && (c.Focused || c.ContainsFocus) ? FocusBorder : SoftBorder))
                    {
                        e.Graphics.FillPath(brush, path);
                        if (field) e.Graphics.DrawPath(pen, path);
                    }
                }
            };
            parent.Invalidate();
        }

        // ------------------------------------------------------------------ helpers

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            if (d <= 1) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color ParentColour(Control c)
        {
            for (Control p = c.Parent; p != null; p = p.Parent)
                if (p.BackColor.A == 255) return p.BackColor;
            return Theme.Bg;
        }

        public static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb(255, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        private static void SetDoubleBuffered(Control c)
        {
            try
            {
                typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(c, true, null);
            }
            catch { }
        }

        /// <summary>Our painter runs before any Paint handler already on the button, so it doesn't paint over them.</summary>
        private static void InsertFirstPaintHandler(Control c, PaintEventHandler painter)
        {
            try
            {
                var keyField = typeof(Control).GetField("EventPaint", BindingFlags.Static | BindingFlags.NonPublic);
                var eventsProp = typeof(Component).GetProperty("Events", BindingFlags.Instance | BindingFlags.NonPublic);
                object key = keyField?.GetValue(null);
                var events = eventsProp?.GetValue(c, null) as EventHandlerList;
                if (key != null && events != null)
                {
                    Delegate existing = events[key];
                    if (existing != null) events.RemoveHandler(key, existing);
                    events.AddHandler(key, painter);
                    if (existing != null) events.AddHandler(key, existing);
                    return;
                }
            }
            catch { }
            c.Paint += painter;
        }
    }
}
