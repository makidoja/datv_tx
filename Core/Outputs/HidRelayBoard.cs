using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DatvTx.Core.Outputs
{
    /// <summary>
    /// The common "USBRelay1/2/4/8" HID relay boards (VID 16C0, PID 05DF, product string "USBRelayN"), as driven by
    /// usb_relay_device.dll: a 9-byte HID feature report { 0, 0xFF = on / 0xFD = off, relay 1..8 } (0xFE / 0xFC = all).
    /// Talks to the board directly, so no DLL is needed: Windows through hid.dll, Linux through /dev/hidraw
    /// (which needs a udev rule giving the user access).
    /// </summary>
    public sealed class HidRelayBoard : IDisposable
    {
        private const ushort Vid = 0x16C0, Pid = 0x05DF;

        public string Name { get; private set; }
        public int Count { get; private set; }

        private SafeFileHandle _win;   // Windows
        private int _fd = -1;          // Linux

        /// <summary>The first relay board found, or null.</summary>
        public static HidRelayBoard Open()
        {
            return Platform.IsWindows ? OpenWindows() : OpenLinux();
        }

        public void Set(int relay, bool on)
        {
            if (relay < 1 || relay > 8) throw new ArgumentOutOfRangeException("relay");
            Send(new byte[] { 0, (byte)(on ? 0xFF : 0xFD), (byte)relay, 0, 0, 0, 0, 0, 0 });
        }

        public void AllOff() { Send(new byte[] { 0, 0xFC, 0, 0, 0, 0, 0, 0, 0 }); }

        private static int CountFrom(string product)
        {
            var m = System.Text.RegularExpressions.Regex.Match(product ?? "", @"USBRelay(\d)");
            int n;
            return m.Success && int.TryParse(m.Groups[1].Value, out n) && n >= 1 && n <= 8 ? n : 0;
        }

        private void Send(byte[] report)
        {
            if (_win != null)
            {
                if (!HidD_SetFeature(_win, report, report.Length))
                    throw new IOException("the relay board didn't accept the command (error " + Marshal.GetLastWin32Error() + ")");
            }
            else if (_fd >= 0)
            {
                // HIDIOCSFEATURE(9) = _IOC(_IOC_READ|_IOC_WRITE, 'H', 0x06, 9)
                if (ioctl(_fd, unchecked((ulong)0xC0094806), report) < 0)
                    throw new IOException("the relay board didn't accept the command (errno " + Marshal.GetLastWin32Error() + ")");
            }
            else throw new ObjectDisposedException("HidRelayBoard");
        }

        public void Dispose()
        {
            if (_win != null) { try { _win.Dispose(); } catch { } _win = null; }
            if (_fd >= 0) { try { close(_fd); } catch { } _fd = -1; }
        }

        // ---------------------------------------------------------------- Linux (hidraw)

        private static HidRelayBoard OpenLinux()
        {
            const string sys = "/sys/class/hidraw";
            if (!Directory.Exists(sys)) return null;
            string denied = null;
            foreach (var dir in Directory.GetDirectories(sys).OrderBy(d => d, StringComparer.Ordinal))
            {
                string uevent = Path.Combine(dir, "device", "uevent");
                if (!File.Exists(uevent)) continue;
                string text = File.ReadAllText(uevent);
                if (text.IndexOf("000016C0:000005DF", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string name = text.Split('\n').Where(l => l.StartsWith("HID_NAME=", StringComparison.Ordinal)).Select(l => l.Substring(9)).FirstOrDefault() ?? "";
                int count = CountFrom(name);
                if (count == 0) continue;   // another V-USB device sharing the shared VID/PID
                string dev = "/dev/" + Path.GetFileName(dir);
                int fd = open(dev, 2 /* O_RDWR */);
                if (fd < 0) { denied = dev; continue; }
                return new HidRelayBoard { _fd = fd, Count = count, Name = "USBRelay" + count };
            }
            if (denied != null)
                throw new UnauthorizedAccessException("found a relay board at " + denied + " but can't open it: add the udev rule from HELP (Outputs), then unplug and replug it");
            return null;
        }

        [DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
        [DllImport("libc", SetLastError = true)] private static extern int close(int fd);
        [DllImport("libc", SetLastError = true)] private static extern int ioctl(int fd, ulong request, byte[] data);

        // ---------------------------------------------------------------- Windows (hid.dll / SetupAPI)

        private static HidRelayBoard OpenWindows()
        {
            Guid hid;
            HidD_GetHidGuid(out hid);
            IntPtr set = SetupDiGetClassDevs(ref hid, IntPtr.Zero, IntPtr.Zero, 0x12 /* DIGCF_PRESENT | DIGCF_DEVICEINTERFACE */);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return null;
            try
            {
                for (int i = 0; ; i++)
                {
                    var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref ifd)) break;
                    int need;
                    SetupDiGetDeviceInterfaceDetail(set, ref ifd, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    string path;
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);   // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref ifd, buf, need, out need, IntPtr.Zero)) continue;
                        path = Marshal.PtrToStringUni(buf + 4);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                    if (path == null || path.IndexOf("vid_16c0&pid_05df", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    var h = CreateFile(path, 0xC0000000 /* GENERIC_READ|WRITE */, 3 /* share read|write */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
                    if (h.IsInvalid) { h.Dispose(); continue; }
                    var pb = new byte[256];
                    string product = HidD_GetProductString(h, pb, pb.Length) ? Encoding.Unicode.GetString(pb).TrimEnd('\0') : "";
                    int count = CountFrom(product);
                    if (count == 0) { h.Dispose(); continue; }
                    return new HidRelayBoard { _win = h, Count = count, Name = product.Trim() };
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_SetFeature(SafeFileHandle h, byte[] report, int length);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buffer, int length);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    }
}
