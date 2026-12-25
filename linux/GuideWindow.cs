using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DatvTx.Core;

namespace DatvTx.LinuxUi
{
    /// <summary>
    /// The programme guide (EIT) title and text, editable while on air (Settings is locked then):
    /// SEND puts it in the stream straight away and keeps it for next time (as Windows).
    /// </summary>
    public sealed class GuideWindow : Window
    {
        private readonly TextBox _title, _text;
        public bool Sent { get; private set; }
        public string GuideTitle => (_title.Text ?? "").Trim();
        public string GuideText => (_text.Text ?? "").Trim();

        public GuideWindow(string title, string text, string callsign)
        {
            Title = "Programme guide (EIT)";
            Width = 540; Height = 380; CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = LTheme.B(LTheme.Bg);

            var help = new TextBlock
            {
                Text = "Receivers show this as the programme on now (DATV-OT in its PIDs tab, OpenTuner as TELE, set-top boxes in their guide). " +
                       "It changes straight away, on air too. Blank title: your callsign (" + callsign + "). Both blank: no guide.",
                TextWrapping = TextWrapping.Wrap, Foreground = LTheme.B(LTheme.Muted), Margin = new Thickness(0, 0, 0, 8)
            };
            _title = LTheme.TextBox(); _title.Text = title ?? ""; _title.MaxLength = EitInserter.MaxTitle;
            _text = LTheme.TextBox(); _text.Text = text ?? ""; _text.MaxLength = EitInserter.MaxText;
            _text.AcceptsReturn = true; _text.TextWrapping = TextWrapping.Wrap; _text.Height = 120;
            _text.VerticalContentAlignment = VerticalAlignment.Top;

            var off = LTheme.Button("GUIDE OFF"); off.Width = 100;
            off.Click += (s, e) => { _title.Text = ""; _text.Text = ""; Sent = true; Close(); };
            var send = LTheme.Button("SEND", true); send.Width = 100;
            send.Click += (s, e) => { Sent = true; Close(); };
            var cancel = LTheme.Button("CANCEL"); cancel.Width = 100;
            cancel.Click += (s, e) => Close();
            var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(off, Dock.Left); buttons.Children.Add(off);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            right.Children.Add(send); right.Children.Add(cancel);
            DockPanel.SetDock(right, Dock.Right); buttons.Children.Add(right);

            var stack = new StackPanel { Margin = new Thickness(14), Spacing = 4 };
            stack.Children.Add(help);
            stack.Children.Add(LTheme.Label("Title"));
            stack.Children.Add(_title);
            stack.Children.Add(LTheme.Label("Text (up to " + EitInserter.MaxText + " characters)"));
            stack.Children.Add(_text);
            stack.Children.Add(buttons);
            Content = stack;
        }
    }
}
