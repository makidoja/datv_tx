using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DatvTx.UI
{
    /// <summary>
    /// Puts a player's window (ffplay, a separate program) inside a panel of the main window:
    /// waits for the window to appear, makes it a borderless child of the panel and keeps it
    /// sized to the panel. (mpv embeds itself with --wid and needs none of this.)
    /// </summary>
    internal static class PlayerEmbed
    {
        [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hwnd, int x, int y, int w, int h, bool repaint);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);

        private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        private const int WS_CHILD = 0x40000000, WS_POPUP = unchecked((int)0x80000000), WS_CAPTION = 0x00C00000,
                          WS_THICKFRAME = 0x00040000, WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000,
                          WS_VISIBLE = 0x10000000;
        private const int WS_EX_APPWINDOW = 0x00040000, WS_EX_WINDOWEDGE = 0x00000100, WS_EX_DLGMODALFRAME = 0x00000001,
                          WS_EX_CLIENTEDGE = 0x00000200, WS_EX_STATICEDGE = 0x00020000;

        /// <summary>Calls back on the UI thread with the process's main window once it exists (up to 60 s).</summary>
        public static void WhenWindowReady(Process p, Control ui, Action<IntPtr> ready)
        {
            if (p == null) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    for (int i = 0; i < 300; i++)
                    {
                        if (p.HasExited) return;
                        p.Refresh();
                        IntPtr h = p.MainWindowHandle;
                        if (h != IntPtr.Zero)
                        {
                            System.Threading.Thread.Sleep(100);
                            if (!ui.IsDisposed) ui.BeginInvoke((Action)(() => ready(h)));
                            return;
                        }
                        System.Threading.Thread.Sleep(200);
                    }
                }
                catch { }
            });
        }

        /// <summary>Make the window a borderless child of host, filling it.</summary>
        public static void Embed(IntPtr h, Control host)
        {
            try
            {
                int style = GetWindowLong(h, GWL_STYLE);
                style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
                style |= WS_CHILD | WS_VISIBLE;
                SetWindowLong(h, GWL_STYLE, style);
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                ex &= ~(WS_EX_APPWINDOW | WS_EX_WINDOWEDGE | WS_EX_DLGMODALFRAME | WS_EX_CLIENTEDGE | WS_EX_STATICEDGE);
                SetWindowLong(h, GWL_EXSTYLE, ex);
                SetParent(h, host.Handle);
                Fit(h, host);
                ShowWindow(h, 5 /* SW_SHOW */);
            }
            catch { }
        }

        public static void Fit(IntPtr h, Control host)
        {
            try { if (h != IntPtr.Zero) MoveWindow(h, 0, 0, Math.Max(1, host.ClientSize.Width), Math.Max(1, host.ClientSize.Height), true); }
            catch { }
        }
    }
}
