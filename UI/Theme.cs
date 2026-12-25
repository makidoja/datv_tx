using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DatvTx.UI
{
    /// <summary>Colours and control styling copied from OpenTuner M0CKE (ModernConceptForm / ModernWindowTheme).</summary>
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(7, 17, 29);
        public static readonly Color Surface = Color.FromArgb(13, 28, 45);
        public static readonly Color Surface2 = Color.FromArgb(18, 38, 60);
        public static readonly Color Border = Color.FromArgb(37, 67, 94);
        public static readonly Color Accent = Color.FromArgb(28, 139, 253);
        public static readonly Color Green = Color.FromArgb(40, 222, 126);
        public static readonly Color GreenFill = Color.FromArgb(17, 91, 59);
        public static readonly Color GreenBorder = Color.FromArgb(38, 140, 86);
        public static readonly Color Grey = Color.FromArgb(75, 84, 95);
        public static readonly Color GreyBorder = Color.FromArgb(108, 119, 131);
        public static readonly Color Red = Color.FromArgb(214, 48, 49);
        public static readonly Color RedBorder = Color.FromArgb(255, 99, 99);
        public static readonly Color Amber = Color.FromArgb(240, 170, 40);
        public static readonly Color Text = Color.FromArgb(242, 247, 252);
        public static readonly Color Muted = Color.FromArgb(142, 165, 190);
        public static readonly Color LogBg = Color.FromArgb(9, 24, 39);

        /// <summary>Display scaling (DPI / 96). Set once at start-up; all layout pixel sizes go through S().</summary>
        public static float Scale = 1f;
        public static int S(int px) { return (int)Math.Round(px * Scale); }

        public static Font Ui(float size) { return new Font("Segoe UI", size); }
        public static Font Semi(float size) { return new Font("Segoe UI Semibold", size); }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void DarkTitleBar(Form f) { DarkTitleBar(f.Handle); }

        public static void DarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
            }
            catch { }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        /// <summary>
        /// Dark scroll bars (Windows 10 1809 and later) on every control under <paramref name="root"/> that can
        /// scroll, now and when added later. Older Windows keeps the normal ones.
        /// </summary>
        public static void DarkScrollbars(Control root)
        {
            if (root == null) return;
            if (CanScroll(root))
            {
                if (root.IsHandleCreated) ApplyDarkScroll(root);
                root.HandleCreated -= OnScrollHandle;
                root.HandleCreated += OnScrollHandle;
            }
            root.ControlAdded -= OnScrollChildAdded;
            root.ControlAdded += OnScrollChildAdded;
            foreach (Control c in root.Controls) DarkScrollbars(c);
        }

        private static bool CanScroll(Control c)
        {
            return c is TextBoxBase || c is ListBox || c is ListView || c is TreeView || c is DataGridView || c is ScrollBar
                || (c is ScrollableControl && ((ScrollableControl)c).AutoScroll) || c is Form;
        }

        private static void OnScrollHandle(object sender, EventArgs e) { ApplyDarkScroll((Control)sender); }

        /// <summary>
        /// A PropertyGrid's own parts in the dark theme: its scroll bar, the drop-down arrow button beside a value
        /// and the drop-down list. These are internal to WinForms, so they are found by type name; if a future
        /// .NET changes them, the grid simply keeps the light parts.
        /// </summary>
        public static void DarkPropertyGrid(PropertyGrid g)
        {
            if (g == null) return;
            EventHandler apply = null;
            apply = (s, e) =>
            {
                try
                {
                    DarkScrollbars(g);
                    Control view = null;
                    foreach (Control c in g.Controls) if (c.GetType().Name == "PropertyGridView") view = c;
                    if (view == null) return;
                    const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                    // create the lazily-made drop-down parts now, so they can be styled
                    foreach (var pr in view.GetType().GetProperties(F))
                    {
                        if (pr.GetIndexParameters().Length != 0 || !pr.CanRead) continue;
                        string n = pr.PropertyType.Name;
                        if (n == "DropDownButton" || n == "GridViewListBox" || pr.Name == "DropDownListBox" || pr.Name == "DropDownButton")
                            try { pr.GetValue(view, null); } catch { }
                    }
                    foreach (var f in view.GetType().GetFields(F))
                    {
                        object v;
                        try { v = f.GetValue(view); } catch { continue; }
                        var btn = v as Button;
                        if (btn != null) { DarkDropButton(btn); continue; }
                        var lb = v as ListBox;
                        if (lb != null)
                        {
                            lb.BackColor = Surface2; lb.ForeColor = Text; lb.BorderStyle = BorderStyle.None;
                            DarkScrollbars(lb);
                            continue;
                        }
                        var holder = v as Form;
                        if (holder != null) holder.BackColor = Border;
                    }
                }
                catch { }
            };
            if (g.IsHandleCreated) apply(g, EventArgs.Empty);
            g.HandleCreated += apply;
            g.SelectedGridItemChanged += (s, e) => apply(s, e);
        }

        private static void DarkDropButton(Button b)
        {
            if (b.Tag as string == "dark") return;
            b.Tag = "dark";
            try
            {
                var p = b.GetType().GetProperty("UseComboBoxTheme", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (p != null && p.CanWrite) p.SetValue(b, false, null);
            }
            catch { }
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Border;
            b.FlatAppearance.BorderSize = 1;
            b.BackColor = Surface2;
            b.ForeColor = Text;
            b.Image = null;
            b.Paint += (s, e) =>
            {
                var r = b.ClientRectangle;
                using (var br = new SolidBrush(b.BackColor)) e.Graphics.FillRectangle(br, r);
                using (var pen = new Pen(Border)) e.Graphics.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
                if (b.Text == "...")
                {
                    TextRenderer.DrawText(e.Graphics, "…", b.Font, r, Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    return;
                }
                // a small down chevron like the app's own combo boxes
                int cx = r.Width / 2, cy = r.Height / 2, w = Math.Max(3, r.Width / 5);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var pen = new Pen(Text, 1.6f))
                    e.Graphics.DrawLines(pen, new[] { new Point(cx - w, cy - w / 2), new Point(cx, cy + w / 2), new Point(cx + w, cy - w / 2) });
            };
            b.Invalidate();
        }
        private static void OnScrollChildAdded(object sender, ControlEventArgs e) { DarkScrollbars(e.Control); }

        private static void ApplyDarkScroll(Control c)
        {
            try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { }
        }

        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(IntPtr hwnd, string text);
        private static Icon _smallIcon;

        /// <summary>
        /// Give a player window (ffplay / mpv, a separate program) the app's look: dark title bar, app icon
        /// and title. The window only appears once the player has video, so wait for it in the background.
        /// </summary>
        public static void StyleExternalWindow(System.Diagnostics.Process p, string title)
        {
            if (p == null) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    for (int i = 0; i < 300; i++)                       // up to 60 s
                    {
                        if (p.HasExited) return;
                        p.Refresh();
                        IntPtr h = p.MainWindowHandle;
                        if (h != IntPtr.Zero)
                        {
                            System.Threading.Thread.Sleep(150);       // let the player finish creating it
                            DarkTitleBar(h);
                            Icon big = AppIcon();
                            if (_smallIcon == null)
                                try { _smallIcon = new Icon(big, SystemInformation.SmallIconSize); } catch { _smallIcon = big; }
                            SendMessage(h, 0x0080 /* WM_SETICON */, (IntPtr)1 /* ICON_BIG */, big.Handle);
                            SendMessage(h, 0x0080, IntPtr.Zero /* ICON_SMALL */, _smallIcon.Handle);
                            if (!string.IsNullOrEmpty(title)) SetWindowText(h, title);
                            // redraw the frame so the dark title bar shows straight away
                            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020); // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED
                            return;
                        }
                        System.Threading.Thread.Sleep(200);
                    }
                }
                catch { }
            });
        }

        public static Panel Card()
        {
            return new Panel { BackColor = Surface, ForeColor = Text, Padding = new Padding(S(14), S(10), S(14), S(12)), Tag = Rounded.CardTag };
        }

        public static Label CardTitle(string text)
        {
            return new Label { Text = text, Dock = DockStyle.Top, Height = S(30), ForeColor = Text, Font = Semi(10f), TextAlign = ContentAlignment.MiddleLeft };
        }

        public static Label FieldLabel(string text)
        {
            return new Label { Text = text, AutoSize = false, Dock = DockStyle.Fill, ForeColor = Muted, Font = Ui(9f), TextAlign = ContentAlignment.MiddleLeft };
        }

        public static Button Button(string text, bool accent = false)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = accent ? Accent : Surface2,
                ForeColor = Text,
                Font = Semi(9f),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderColor = accent ? Accent : Border;
            b.FlatAppearance.BorderSize = 1;
            return b;
        }

        public static void Paint(Button b, Color fill, Color border)
        {
            b.BackColor = fill;
            b.FlatAppearance.BorderColor = border;
        }

        public static ComboBox Combo(bool editable = false)
        {
            var cb = new DarkCombo
            {
                DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList,
                BackColor = Surface2,
                ForeColor = Text,
                Font = Ui(9.5f),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, S(3), 0, S(3)),
                IntegralHeight = false,
                MaxDropDownItems = 16
            };
            cb.ItemHeight = S(20);
            return cb;
        }

        public static NumericUpDown Number(decimal min, decimal max, decimal step, int decimals)
        {
            var n = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Increment = step,
                DecimalPlaces = decimals,
                BackColor = Surface2,
                ForeColor = Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Ui(9.5f),
                Dock = DockStyle.Fill,
                Margin = new Padding(S(0), S(3), S(0), S(3))
            };
            DarkArrows(n);
            return n;
        }

        /// <summary>
        /// The up / down arrows of a number box in the dark theme (Windows draws them light grey):
        /// drawn over the buttons, the pressed half lit.
        /// </summary>
        public static void DarkArrows(NumericUpDown n)
        {
            if (n.Controls.Count == 0) return;
            Control buttons = n.Controls[0];
            int pressed = 0;   // 1 up, 2 down
            buttons.MouseDown += (s, e) => { pressed = e.Y < buttons.Height / 2 ? 1 : 2; buttons.Invalidate(); };
            buttons.MouseUp += (s, e) => { pressed = 0; buttons.Invalidate(); };
            buttons.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int w = buttons.Width, h = buttons.Height, half = h / 2;
                using (var back = new SolidBrush(Surface2)) g.FillRectangle(back, 0, 0, w, h);
                using (var lit = new SolidBrush(Color.FromArgb(28, 70, 120)))
                {
                    if (pressed == 1) g.FillRectangle(lit, 0, 0, w, half);
                    if (pressed == 2) g.FillRectangle(lit, 0, half, w, h - half);
                }
                using (var line = new Pen(Border)) { g.DrawLine(line, 0, 0, 0, h); g.DrawLine(line, 0, half, w, half); }
                float cx = w / 2f, a = Math.Max(3f, Math.Min(w, half) / 3.2f);
                using (var arrow = new SolidBrush(Text))
                {
                    float uy = half / 2f;
                    g.FillPolygon(arrow, new[] { new PointF(cx - a, uy + a / 2), new PointF(cx + a, uy + a / 2), new PointF(cx, uy - a / 2) });
                    float dy = half + (h - half) / 2f;
                    g.FillPolygon(arrow, new[] { new PointF(cx - a, dy - a / 2), new PointF(cx + a, dy - a / 2), new PointF(cx, dy + a / 2) });
                }
            };
        }

        public static TextBox TextBox()
        {
            return new TextBox
            {
                BackColor = Surface2,
                ForeColor = Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Ui(9.5f),
                Dock = DockStyle.Fill,
                Margin = new Padding(S(0), S(3), S(0), S(3))
            };
        }

        public static CheckBox Check(string text)
        {
            return new CheckBox { Text = text, ForeColor = Text, Font = Ui(9.5f), Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, Margin = new Padding(S(0), S(3), S(0), S(3)) };
        }

        /// <summary>A two-column label/control grid used inside each card.</summary>
        public static TableLayoutPanel FieldGrid(int labelWidth = 118)
        {
            var t = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                BackColor = Surface,
                Padding = new Padding(S(0), S(4), S(0), S(0))
            };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(labelWidth)));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return t;
        }

        public static void AddRow(TableLayoutPanel t, string label, Control c, int height = 32)
        {
            int row = t.RowCount;
            t.RowCount = row + 1;
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, S(height)));
            t.Controls.Add(FieldLabel(label), 0, row);
            t.Controls.Add(c, 1, row);
        }

        private static Icon _appIcon;

        /// <summary>The app logo (multi-size .ico embedded in the program), for windows and the taskbar.</summary>
        public static Icon AppIcon()
        {
            if (_appIcon != null) return _appIcon;
            try
            {
                using (var s = typeof(Theme).Assembly.GetManifestResourceStream("DatvTx.ico"))
                    if (s != null) _appIcon = new Icon(s);
            }
            catch { }
            return _appIcon ?? (_appIcon = BuildIcon());
        }

        /// <summary>Fallback: the logo drawn in code.</summary>
        public static Icon BuildIcon()
        {
            using (var bmp = new Bitmap(64, 64))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                var outer = new Rectangle(2, 2, 60, 60);
                using (var bg = new LinearGradientBrush(outer, Color.FromArgb(17, 72, 126), Color.FromArgb(5, 22, 38), 55f))
                    g.FillEllipse(bg, outer);
                using (var rim = new Pen(Color.FromArgb(70, 170, 255), 2.5f))
                    g.DrawEllipse(rim, new Rectangle(3, 3, 58, 58));
                using (var pen = new Pen(Color.White, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, 32, 26, 22, 52);
                    g.DrawLine(pen, 32, 26, 42, 52);
                    g.DrawLine(pen, 26, 42, 38, 42);
                }
                using (var dot = new SolidBrush(Color.FromArgb(255, 99, 99)))
                    g.FillEllipse(dot, 28, 20, 8, 8);
                using (var wave = new Pen(Color.FromArgb(140, 210, 255), 2.2f))
                {
                    g.DrawArc(wave, 20, 12, 24, 24, 200, 50);
                    g.DrawArc(wave, 20, 12, 24, 24, 290, 50);
                    g.DrawArc(wave, 13, 5, 38, 38, 205, 40);
                    g.DrawArc(wave, 13, 5, 38, 38, 295, 40);
                }
                IntPtr h = bmp.GetHicon();
                return (Icon)Icon.FromHandle(h).Clone();
            }
        }
    }

    /// <summary>
    /// A scrolling panel that stays where the user scrolled it. A normal one jumps to whichever control gets focus
    /// (clicking START or the power slider would scroll the frequency box out of view).
    /// </summary>
    internal sealed class StayPanel : Panel
    {
        protected override Point ScrollToControl(Control activeControl) { return DisplayRectangle.Location; }
    }
}
