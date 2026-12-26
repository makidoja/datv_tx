using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DatvTx.UI
{
    /// <summary>
    /// ComboBox drawn in the OpenTuner style: flat dark face, light text, thin border and a ▼ glyph.
    /// Editable combos keep their text box; everything around it (and the button) is painted over.
    /// Disabled combos are drawn dark as well, instead of Windows' light grey.
    /// </summary>
    public class DarkCombo : ComboBox
    {
        private bool _hover;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct COMBOBOXINFO
        {
            public int cbSize;
            public RECT rcItem;
            public RECT rcButton;
            public int stateButton;
            public IntPtr hwndCombo, hwndItem, hwndList;
        }

        [DllImport("user32.dll")]
        private static extern bool GetComboBoxInfo(IntPtr hwnd, ref COMBOBOXINFO info);
        [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hwnd, int x, int y, int w, int h, bool repaint);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

        /// <summary>
        /// Editable combos: Windows puts the text box at the top left of the item area, so its text sat higher and
        /// further left than in the list combos (VK3IE). Move it to where a list combo draws its text: S(7) from the
        /// left edge and centred top to bottom.
        /// </summary>
        private void PlaceEdit()
        {
            if (DropDownStyle != ComboBoxStyle.DropDown || !IsHandleCreated) return;
            var info = new COMBOBOXINFO { cbSize = Marshal.SizeOf(typeof(COMBOBOXINFO)) };
            if (!GetComboBoxInfo(Handle, ref info) || info.hwndItem == IntPtr.Zero) return;
            const int EM_SETMARGINS = 0x00D3, EC_LEFTMARGIN = 1;
            SendMessage(info.hwndItem, EM_SETMARGINS, (IntPtr)EC_LEFTMARGIN, IntPtr.Zero);
            // list combos draw with TextRenderer, which adds its own small left padding: match it
            int pad = Math.Max(0, (TextRenderer.MeasureText("Ag", Font).Width - TextRenderer.MeasureText("Ag", Font, Size.Empty, TextFormatFlags.NoPadding).Width) / 2);
            int left = Theme.S(7) + pad, right = info.rcButton.Left > 0 ? info.rcButton.Left - Theme.S(2) : Width - Theme.S(24);
            int h = TextRenderer.MeasureText("Ag", Font).Height;
            int top = Math.Max(1, (ClientSize.Height - h + 1) / 2);
            if (right - left < 10 || h >= ClientSize.Height) return;
            RECT cur;
            if (GetWindowRect(info.hwndItem, out cur))
            {
                var tl = PointToClient(new Point(cur.Left, cur.Top));
                if (tl.X == left && tl.Y == top && cur.Right - cur.Left == right - left && cur.Bottom - cur.Top == h) return;
            }
            MoveWindow(info.hwndItem, left, top, right - left, h, true);
            Invalidate();
        }

        private void PlaceEditLater()
        {
            if (DropDownStyle != ComboBoxStyle.DropDown || !IsHandleCreated) return;
            try { BeginInvoke((Action)PlaceEdit); } catch { }
        }

        private static readonly Color DisabledBack = Theme.Surface2; // same face as enabled; only the text greys out

        [StructLayout(LayoutKind.Sequential)]
        private struct PAINTSTRUCT
        {
            public IntPtr hdc; public bool fErase; public RECT rcPaint; public bool fRestore, fIncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
        }
        [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);
        [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);

        [DllImport("gdi32.dll")] private static extern int SetTextColor(IntPtr hdc, int color);
        [DllImport("gdi32.dll")] private static extern int SetBkColor(IntPtr hdc, int color);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(int color);

        private static IntPtr _enabledBrush, _disabledBrush;

        private static IntPtr Brush(bool enabled)
        {
            if (_enabledBrush == IntPtr.Zero) _enabledBrush = CreateSolidBrush(ColorTranslator.ToWin32(Theme.Surface2));
            if (_disabledBrush == IntPtr.Zero) _disabledBrush = CreateSolidBrush(ColorTranslator.ToWin32(DisabledBack));
            return enabled ? _enabledBrush : _disabledBrush;
        }

        public DarkCombo()
        {
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
        }

        protected override void WndProc(ref Message m)
        {
            // The edit box inside an editable combo asks its parent (this combo) for colours.
            // When disabled Windows would paint it white; answer with the dark theme instead.
            const int WM_CTLCOLOREDIT = 0x0133, WM_CTLCOLORSTATIC = 0x0138;
            if (m.Msg == WM_CTLCOLOREDIT || m.Msg == WM_CTLCOLORSTATIC)
            {
                SetTextColor(m.WParam, ColorTranslator.ToWin32(Enabled ? Theme.Text : Theme.Muted));
                SetBkColor(m.WParam, ColorTranslator.ToWin32(Enabled ? Theme.Surface2 : DisabledBack));
                m.Result = Brush(Enabled);
                return;
            }
            // Editable combos: the text is a separate edit window, so the combo itself only draws its
            // frame and button. Paint those ourselves instead of letting Windows draw its white frame
            // first, which flashed whenever the combo repainted.
            if (m.Msg == 0x000F && DropDownStyle == ComboBoxStyle.DropDown && IsHandleCreated)
            {
                PAINTSTRUCT ps;
                BeginPaint(Handle, out ps);
                PaintFace();
                EndPaint(Handle, ref ps);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            const int WM_PAINT = 0x000F, WM_ENABLE = 0x000A, WM_SETFOCUS = 0x0007, WM_KILLFOCUS = 0x0008;
            if (m.Msg == WM_PAINT || m.Msg == WM_ENABLE || m.Msg == WM_SETFOCUS || m.Msg == WM_KILLFOCUS)
                PaintFace();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (DropDownStyle == ComboBoxStyle.DropDown && IsHandleCreated)
                try { SelectionLength = 0; } catch { }
            Invalidate(true);
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            ClearSelectionLater();
            Invalidate();
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            ClearSelectionLater();
        }

        protected override void OnLeave(EventArgs e)
        {
            base.OnLeave(e);
            ClearSelectionLater();
        }

        // Windows selects the whole text of an editable combo whenever it is resized or laid out
        // (and when its text is set from code), which shows as a blue highlight. Clear it whenever
        // nobody is typing in the box.
        protected override void OnResize(EventArgs e) { base.OnResize(e); ClearSelectionNow(); ClearSelectionLater(); PlaceEditLater(); }
        protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); ClearSelectionNow(); ClearSelectionLater(); PlaceEditLater(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); ClearSelectionLater(); }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (DropDownStyle == ComboBoxStyle.DropDown)
            {
                var info = new COMBOBOXINFO { cbSize = Marshal.SizeOf(typeof(COMBOBOXINFO)) };
                if (GetComboBoxInfo(Handle, ref info) && info.hwndItem != IntPtr.Zero)
                {
                    if (_edit != null) _edit.ReleaseHandle();
                    _edit = new EditGuard(this);
                    _edit.AssignHandle(info.hwndItem);
                }
                PlaceEditLater();
            }
            ClearSelectionLater();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (_edit != null) { _edit.ReleaseHandle(); _edit = null; }
            base.OnHandleDestroyed(e);
        }

        private EditGuard _edit;

        /// <summary>
        /// Sits on the edit box inside the combo. Windows (and WinForms) send it "select all" on resize,
        /// layout and when text is set from code; unless the user is typing, turn that into "no selection".
        /// </summary>
        private sealed class EditGuard : NativeWindow
        {
            private readonly DarkCombo _owner;
            public EditGuard(DarkCombo owner) { _owner = owner; }

            protected override void WndProc(ref Message m)
            {
                const int EM_SETSEL = 0x00B1;
                if (m.Msg == EM_SETSEL && !_owner.Typing)
                {
                    m.WParam = IntPtr.Zero;
                    m.LParam = IntPtr.Zero;
                }
                base.WndProc(ref m);
            }
        }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); ClearSelectionLater(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PlaceEditLater(); }

        // Scrolling the page over a dropdown must not change its value (that's how 7.1 audio got picked
        // by accident). The wheel only changes a dropdown you have clicked into.
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!Focused && !ContainsFocus && !DroppedDown)
            {
                var h = e as HandledMouseEventArgs;
                if (h != null) { h.Handled = true; return; }
            }
            base.OnMouseWheel(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            // After Enter the value is committed: put the caret at the end instead of highlighting it all.
            if (e.KeyCode == Keys.Enter && DropDownStyle == ComboBoxStyle.DropDown && IsHandleCreated)
                try { BeginInvoke((Action)(() => { try { SelectionStart = Text.Length; SelectionLength = 0; } catch { } })); } catch { }
        }

        private bool Typing { get { return Enabled && (Focused || ContainsFocus); } }

        private void ClearSelectionNow()
        {
            if (DropDownStyle != ComboBoxStyle.DropDown || !IsHandleCreated || Typing) return;
            try { if (SelectionLength != 0) SelectionLength = 0; } catch { }
        }

        /// <summary>Stops the whole text showing highlighted when it is set from code.</summary>
        private void ClearSelectionLater()
        {
            if (DropDownStyle != ComboBoxStyle.DropDown || !IsHandleCreated || Typing) return;
            try { BeginInvoke((Action)ClearSelectionNow); } catch { }
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool face = (e.State & DrawItemState.ComboBoxEdit) == DrawItemState.ComboBoxEdit;
            using (var bg = new SolidBrush(selected && !face ? Theme.Accent : Theme.Surface2))
                e.Graphics.FillRectangle(bg, e.Bounds);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font,
                new Rectangle(e.Bounds.X + Theme.S(5), e.Bounds.Y, e.Bounds.Width - Theme.S(5), e.Bounds.Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }

        private void PaintFace()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
            var r = ClientRectangle;
            int bw = Theme.S(22);
            var btn = new Rectangle(r.Right - bw, r.Top, bw, r.Height);
            Color back = Enabled ? Theme.Surface2 : DisabledBack;
            Color fore = Enabled ? Theme.Text : Theme.Muted;
            Color border = !Enabled ? Theme.Border : (Focused || ContainsFocus || _hover || DroppedDown) ? Theme.Accent : Theme.Border;

            using (var g = Graphics.FromHwnd(Handle))
            using (var b = new SolidBrush(back))
            using (var outside = new SolidBrush(Rounded.ParentColour(this)))
            {
                bool drawText = DropDownStyle == ComboBoxStyle.DropDownList || !Enabled;
                Rectangle item = Rectangle.Empty;
                if (!drawText)
                {
                    // editable: keep the live edit box, paint the rounded frame and button round it
                    var info = new COMBOBOXINFO { cbSize = Marshal.SizeOf(typeof(COMBOBOXINFO)) };
                    RECT er;
                    if (GetComboBoxInfo(Handle, ref info) && info.hwndItem != IntPtr.Zero && GetWindowRect(info.hwndItem, out er))
                    {
                        // the edit box itself (it has been moved off the item area: see PlaceEdit)
                        var tl = PointToClient(new Point(er.Left, er.Top));
                        item = new Rectangle(tl.X, tl.Y, er.Right - er.Left, er.Bottom - er.Top);
                    }
                    if (!item.IsEmpty) g.SetClip(item, System.Drawing.Drawing2D.CombineMode.Exclude);
                }
                g.FillRectangle(outside, r);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Rounded.RoundRect(new Rectangle(0, 0, r.Width - 1, r.Height - 1), Rounded.Radius))
                using (var p = new Pen(border == Theme.Border ? Rounded.SoftBorder : Rounded.FocusBorder))
                {
                    g.FillPath(b, path);
                    g.DrawPath(p, path);
                }
                if (drawText)
                {
                    string text = SelectedIndex >= 0 ? GetItemText(SelectedItem) : Text;
                    TextRenderer.DrawText(g, text, Font, new Rectangle(r.Left + Theme.S(7), r.Top, r.Width - bw - Theme.S(7), r.Height), fore,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }

                // chevron, as OpenTuner (M0CKE) and the Linux drop-downs
                float cx = btn.Left + btn.Width / 2f - Theme.S(2), cy = btn.Top + btn.Height / 2f;
                float w = Theme.S(4) + 0.5f, h = Theme.S(2) + 0.5f;
                using (var p = new Pen(Rounded.Blend(fore, back, 0.2f), 1.6f * Theme.Scale))
                {
                    p.StartCap = p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLines(p, new[] { new PointF(cx - w, cy - h), new PointF(cx, cy + h), new PointF(cx + w, cy - h) });
                }
            }
        }
    }
}
