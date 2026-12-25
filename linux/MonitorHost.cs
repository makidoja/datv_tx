using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace DatvTx.LinuxUi
{
    /// <summary>
    /// Native X11 child window inside the main window; mpv draws the transmit monitor into it (--wid=Xid). From DG7NDV's fork.
    /// Xid stays 0 where there is no X11 (then the monitor falls back to its own window).
    /// </summary>
    public sealed class MonitorHost : NativeControlHost
    {
        [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr dpy);
        [DllImport("libX11.so.6")] private static extern IntPtr XCreateSimpleWindow(IntPtr dpy, IntPtr parent, int x, int y, uint w, uint h, uint border, ulong borderColor, ulong background);
        [DllImport("libX11.so.6")] private static extern int XMapWindow(IntPtr dpy, IntPtr win);
        [DllImport("libX11.so.6")] private static extern int XDestroyWindow(IntPtr dpy, IntPtr win);
        [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr dpy);

        private IntPtr _dpy;
        public IntPtr Xid { get; private set; }

        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            if (parent.HandleDescriptor == "XID")
            {
                try
                {
                    _dpy = XOpenDisplay(IntPtr.Zero);
                    if (_dpy != IntPtr.Zero)
                    {
                        Xid = XCreateSimpleWindow(_dpy, parent.Handle, 0, 0, 16, 16, 0, 0, 0);
                        XMapWindow(_dpy, Xid);
                        XFlush(_dpy);
                        return new PlatformHandle(Xid, "XID");
                    }
                }
                catch { Xid = IntPtr.Zero; }
            }
            return base.CreateNativeControlCore(parent);
        }

        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            if (_dpy != IntPtr.Zero && Xid != IntPtr.Zero)
            {
                try { XDestroyWindow(_dpy, Xid); XFlush(_dpy); XCloseDisplay(_dpy); } catch { }
                _dpy = IntPtr.Zero; Xid = IntPtr.Zero;
            }
            else base.DestroyNativeControlCore(control);
        }
    }
}
