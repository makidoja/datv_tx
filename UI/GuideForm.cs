using System;
using System.Drawing;
using System.Windows.Forms;
using DatvTx.Core;

namespace DatvTx.UI
{
    /// <summary>
    /// The programme guide (EIT) title and text, editable while on air (Settings is locked then):
    /// SEND puts it in the stream straight away and keeps it for next time.
    /// </summary>
    public sealed class GuideForm : Form
    {
        public string GuideTitle { get { return _title.Text.Trim(); } }
        public string GuideText { get { return _text.Text.Trim(); } }
        private readonly TextBox _title, _text;

        public GuideForm(string title, string text, string callsign)
        {
            Text = "Programme guide (EIT)";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            ClientSize = new Size(Theme.S(520), Theme.S(330));

            var help = new Label
            {
                Text = "Receivers show this as the programme on now (DATV-OT in its PIDs tab, OpenTuner as TELE, set-top boxes in their guide). " +
                       "It changes straight away, on air too. Blank title: your callsign (" + callsign + "). Both blank: no guide.",
                ForeColor = Theme.Muted, Location = new Point(Theme.S(14), Theme.S(10)), Size = new Size(Theme.S(492), Theme.S(52))
            };
            var lt = new Label { Text = "Title", ForeColor = Theme.Text, AutoSize = true, Location = new Point(Theme.S(14), Theme.S(68)) };
            _title = Theme.TextBox();
            _title.Dock = DockStyle.None;
            _title.MaxLength = EitInserter.MaxTitle;
            _title.SetBounds(Theme.S(14), Theme.S(88), Theme.S(492), Theme.S(26));
            _title.Text = title ?? "";
            var lx = new Label { Text = "Text (up to " + EitInserter.MaxText + " characters)", ForeColor = Theme.Text, AutoSize = true, Location = new Point(Theme.S(14), Theme.S(124)) };
            _text = Theme.TextBox();
            _text.Dock = DockStyle.None;
            _text.Multiline = true;
            _text.ScrollBars = ScrollBars.Vertical;
            _text.MaxLength = EitInserter.MaxText;
            _text.SetBounds(Theme.S(14), Theme.S(144), Theme.S(492), Theme.S(120));
            _text.Text = text ?? "";

            var send = Theme.Button("SEND", true);
            send.Size = new Size(Theme.S(100), Theme.S(34));
            send.Location = new Point(ClientSize.Width - Theme.S(222), Theme.S(282));
            send.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            var clear = Theme.Button("GUIDE OFF");
            clear.Size = new Size(Theme.S(100), Theme.S(34));
            clear.Location = new Point(Theme.S(14), Theme.S(282));
            clear.Click += (s, e) => { _title.Text = ""; _text.Text = ""; DialogResult = DialogResult.OK; Close(); };
            var cancel = Theme.Button("CANCEL");
            cancel.Size = new Size(Theme.S(100), Theme.S(34));
            cancel.Location = new Point(ClientSize.Width - Theme.S(114), Theme.S(282));
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            CancelButton = cancel;
            Controls.AddRange(new Control[] { help, lt, _title, lx, _text, clear, send, cancel });
        }
    }
}
