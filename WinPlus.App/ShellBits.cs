using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinPlus
{
    /// <summary>
    /// The look the small windows (Start menu, menus, the date box…) share: the font and the background.
    /// Plain and dark: there's no glass and no custom color any more.
    /// </summary>
    internal static class UiLook
    {
        public static FontFamily Font() => new("Segoe UI");

        /// <summary>A color of the user's under the windows: none (they use their own dark background).</summary>
        public static (Color Color, double Alpha)? BackColor() => null;

        /// <summary>How light a color is (0–1), to pick dark or light text on it.</summary>
        public static double Lightness(Color c) => (c.R * 3 + c.G * 6 + c.B) / 10.0 / 255;
    }

    /// <summary>A quick blur for screen pictures (screen capture's bar).</summary>
    internal static class ImageBlur
    {
        /// <summary>Two passes of a sliding box blur (rows, then columns).</summary>
        public static void BoxBlur(int[] px, int[] tmp, int w, int h, int r)
        {
            if (r < 1) return;
            int div = 2 * r + 1;
            for (int y = 0; y < h; y++)
            {
                int row = y * w, sr = 0, sg = 0, sb = 0;
                for (int k = -r; k <= r; k++)
                {
                    int c = px[row + Math.Clamp(k, 0, w - 1)];
                    sr += (c >> 16) & 0xFF; sg += (c >> 8) & 0xFF; sb += c & 0xFF;
                }
                for (int x = 0; x < w; x++)
                {
                    tmp[row + x] = ((sr / div) << 16) | ((sg / div) << 8) | (sb / div);
                    int a = px[row + Math.Clamp(x - r, 0, w - 1)], b = px[row + Math.Clamp(x + r + 1, 0, w - 1)];
                    sr += ((b >> 16) & 0xFF) - ((a >> 16) & 0xFF);
                    sg += ((b >> 8) & 0xFF) - ((a >> 8) & 0xFF);
                    sb += (b & 0xFF) - (a & 0xFF);
                }
            }
            for (int x = 0; x < w; x++)
            {
                int sr = 0, sg = 0, sb = 0;
                for (int k = -r; k <= r; k++)
                {
                    int c = tmp[Math.Clamp(k, 0, h - 1) * w + x];
                    sr += (c >> 16) & 0xFF; sg += (c >> 8) & 0xFF; sb += c & 0xFF;
                }
                for (int y = 0; y < h; y++)
                {
                    px[y * w + x] = ((sr / div) << 16) | ((sg / div) << 8) | (sb / div);
                    int a = tmp[Math.Clamp(y - r, 0, h - 1) * w + x], b = tmp[Math.Clamp(y + r + 1, 0, h - 1) * w + x];
                    sr += ((b >> 16) & 0xFF) - ((a >> 16) & 0xFF);
                    sg += ((b >> 8) & 0xFF) - ((a >> 8) & 0xFF);
                    sb += (b & 0xFF) - (a & 0xFF);
                }
            }
        }
    }

    /// <summary>Opening apps and getting their icons the way Explorer does.</summary>
    internal static class ShellApps
    {
        /// <summary>Explorer starts it, so it isn't Wibn's child (Task Manager would count it as part of Wibn).</summary>
        public static void Launch(string what)
        {
            if (string.IsNullOrEmpty(what)) return;
            AllowSetForegroundWindow(-1 /* ASFW_ANY */);
            try { ShellLauncher.Open(what); }
            catch (Exception ex) { CrashLog.Write("launch", ex); }
        }

        /// <summary>Brings a window to the front, borrowing the front window's input for a moment if Windows refuses.</summary>
        public static void Activate(IntPtr h)
        {
            if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
            uint me = GetCurrentThreadId(), front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            bool attached = front != 0 && front != me && AttachThreadInput(me, front, true);
            try { SetForegroundWindow(h); }
            finally { if (attached) AttachThreadInput(me, front, false); }
        }

        /// <summary>The icon of a program, shortcut or Store app, with its see-through parts.</summary>
        internal static ImageSource? ShellImage(string path, int size)
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IShellItemImageFactory factory) != 0 || factory == null) return null;
            try
            {
                if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY, out IntPtr hbmp) != 0 || hbmp == IntPtr.Zero)
                    return null;
                try { return FromHBitmap(hbmp); }
                finally { DeleteObject(hbmp); }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }

        /// <summary>A shell bitmap with its see-through parts kept (WPF's own way loses them).</summary>
        private static BitmapSource? FromHBitmap(IntPtr hbmp)
        {
            var bm = new BITMAP();
            if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
            int w = bm.bmWidth, h = bm.bmHeight;
            var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var pixels = new byte[w * h * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            try { if (GetDIBits(dc, hbmp, 0, (uint)h, pixels, ref bi, 0) == 0) return null; }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            bool anyAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha) for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
            src.Freeze();
            return src;
        }

        /// <summary>A shortcut's target as a full path, lower case ("{known folder}\..." resolved; a shell name like "File Explorer" gives null).</summary>
        internal static string? PlainPath(string? target)
        {
            if (string.IsNullOrEmpty(target)) return null;
            if (target.StartsWith("{")) return AumidPath(target);
            return Path.IsPathRooted(target) ? target.ToLowerInvariant() : null;
        }

        /// <summary>
        /// Normal programs in Start have their path as app id, sometimes with a known folder in front
        /// ("{6D809377-…}\Google\Chrome\Application\chrome.exe"): the program's full path, lower case.
        /// </summary>
        internal static string? AumidPath(string? aumid)
        {
            if (string.IsNullOrEmpty(aumid) || !aumid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                if (aumid.StartsWith("{") && aumid.IndexOf('}') is int end and > 0 && Guid.TryParse(aumid.Substring(0, end + 1), out var id))
                {
                    if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr p) != 0) return null;
                    try { return Path.Combine(Marshal.PtrToStringUni(p)!, aumid.Substring(end + 1).TrimStart('\\')).ToLowerInvariant(); }
                    finally { Marshal.FreeCoTaskMem(p); }
                }
                return Path.IsPathRooted(aumid) ? aumid.ToLowerInvariant() : null;
            }
            catch { return null; }
        }

        /// <summary>A shortcut's target and app id.</summary>
        internal static (string? Target, string? Aumid) LinkInfo(string lnk)
        {
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreFromParsingName(lnk, IntPtr.Zero, 0, ref iid, out IPropertyStore store) != 0 || store == null) return (null, null);
                try { return (ReadString(store, PKEY_Link_TargetParsingPath), ReadString(store, PKEY_AppUserModel_ID)); }
                finally { Marshal.ReleaseComObject(store); }
            }
            catch { return (null, null); }
        }

        private static string? ReadString(IPropertyStore store, PROPERTYKEY key)
        {
            var k = key;
            var pv = new PROPVARIANT();
            if (store.GetValue(ref k, out pv) != 0) return null;
            try
            {
                if (pv.vt == 31 /* VT_LPWSTR */ && pv.ptr != IntPtr.Zero)
                {
                    var s = Marshal.PtrToStringUni(pv.ptr);
                    return string.IsNullOrWhiteSpace(s) ? null : s;
                }
                return null;
            }
            finally { PropVariantClear(ref pv); }
        }

        private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
        private static readonly PROPERTYKEY PKEY_Link_TargetParsingPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
        [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bc, int flags, ref Guid riid, out IPropertyStore store);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY
        {
            public Guid fmtid; public int pid;
            public PROPERTYKEY(Guid g, int p) { fmtid = g; pid = p; }
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr ptr;
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            [PreserveSig] int Commit();
        }

        private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, ref BITMAP bm);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItemImageFactory item);

        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
        }
    }

    /// <summary>
    /// Hears every mouse button going down anywhere (a mouse hook on its own thread) and
    /// tells the UI thread which window it went down on.
    /// </summary>
    internal sealed class OutsideClickWatcher
    {
        public event Action<IntPtr>? Clicked;

        private Thread? _thread;
        private uint _threadId;
        private HookProc? _proc;   // kept alive (the hook calls it)

        public void Start()
        {
            if (_thread != null) return;
            var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                _proc = Proc;
                IntPtr hook = SetWindowsHookEx(14 /* WH_MOUSE_LL */, _proc, GetModuleHandle(null), 0);
                ready.Set();
                while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
                if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            }) { IsBackground = true, Name = "Wibn outside clicks" };
            _thread.Start();
            ready.Wait(1000);
        }

        public void Stop()
        {
            if (_thread == null) return;
            PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            _thread = null;
        }

        private IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
        {
            int msg = (int)wParam;
            if (code >= 0 && msg is 0x0201 /* left */ or 0x0204 /* right */ or 0x0207 /* middle */ or 0x020B /* side */)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                IntPtr hwnd = WindowFromPoint(info.pt);
                Application.Current?.Dispatcher.BeginInvoke(() => Clicked?.Invoke(hwnd));
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }

        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    }
}
