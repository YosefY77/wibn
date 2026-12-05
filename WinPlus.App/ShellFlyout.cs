using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// Opens one of Windows' own panels (quick settings, the calendar, search, Win+X…) with its
    /// keys, then moves it next to the button that asked for it. Windows always puts them by its
    /// own taskbar at the bottom; with Wibn's bar at the top (or a side) they'd open far away.
    /// </summary>
    internal static class ShellFlyout
    {
        private static DispatcherTimer? _timer;

        public static void Open(FrameworkElement anchor, params byte[] keys)
        {
            if (!TryAnchor(anchor, out var a, out double scale)) { KeyPress.Send(keys); return; }
            int side = SideOf(a, out var mon);
            if (side == 0) { KeyPress.Send(keys); return; }   // bottom: Windows already puts it there

            var before = new HashSet<IntPtr>(ShownPopups());
            KeyPress.Send(keys);

            _timer?.Stop();
            var started = DateTime.Now;
            DateTime? found = null;
            var t = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(10) };
            t.Tick += (_, _) =>
            {
                var now = DateTime.Now;
                // Look for up to 2 s; once it's there, keep it in place a little longer (Windows may move it back while it animates in).
                if ((found == null && now - started > TimeSpan.FromSeconds(2)) || (found != null && now - found > TimeSpan.FromMilliseconds(900)))
                { t.Stop(); return; }
                foreach (var h in ShownPopups())
                {
                    if (before.Contains(h)) continue;
                    if (Place(h, a, mon, side, scale)) found ??= now;
                }
            };
            _timer = t;
            t.Start();
        }

        /// <summary>The button's rectangle on screen (in pixels) and the screen's scale.</summary>
        private static bool TryAnchor(FrameworkElement e, out CustomTaskbar.RECT r, out double scale)
        {
            r = default; scale = 1;
            try
            {
                if (PresentationSource.FromVisual(e) == null) return false;
                var p1 = e.PointToScreen(new Point(0, 0));
                var p2 = e.PointToScreen(new Point(e.ActualWidth, e.ActualHeight));
                r = new CustomTaskbar.RECT
                {
                    Left = (int)Math.Min(p1.X, p2.X), Top = (int)Math.Min(p1.Y, p2.Y),
                    Right = (int)Math.Max(p1.X, p2.X), Bottom = (int)Math.Max(p1.Y, p2.Y),
                };
                scale = VisualTreeHelper.GetDpi(e).DpiScaleX;
                return true;
            }
            catch { return false; }
        }

        /// <summary>Which edge of its screen the button sits on: 0 bottom, 1 top, 2 left, 3 right.</summary>
        private static int SideOf(CustomTaskbar.RECT a, out CustomTaskbar.RECT mon)
        {
            mon = default;
            var c = new CustomTaskbar.POINT { X = (a.Left + a.Right) / 2, Y = (a.Top + a.Bottom) / 2 };
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromPoint(c, 2), ref mi)) return 0;
            mon = mi.rcMonitor;
            int toTop = c.Y - mon.Top, toBottom = mon.Bottom - c.Y, toLeft = c.X - mon.Left, toRight = mon.Right - c.X;
            int least = Math.Min(Math.Min(toTop, toBottom), Math.Min(toLeft, toRight));
            return least == toBottom ? 0 : least == toTop ? 1 : least == toLeft ? 2 : 3;
        }

        /// <summary>Moves the panel beside the button. False when it isn't one to move.</summary>
        private static bool Place(IntPtr h, CustomTaskbar.RECT a, CustomTaskbar.RECT mon, int side, double scale)
        {
            if (!GetWindowRect(h, out var r)) return false;
            int w = r.Width, ht = r.Height;
            if (w <= 0 || ht <= 0) return false;
            bool across = side is 1;   // top: below the button; sides: beside it
            if (across ? ht > mon.Height * 0.9 : w > mon.Width * 0.9) return false;   // fills the screen: nothing to move

            int gap = (int)Math.Round(10 * scale);
            int x, y;
            if (across)
            {
                y = a.Bottom + gap;
                x = Math.Clamp((a.Left + a.Right) / 2 - w / 2, mon.Left + gap, Math.Max(mon.Left + gap, mon.Right - w - gap));
            }
            else
            {
                x = side == 2 ? a.Right + gap : a.Left - gap - w;
                y = Math.Clamp((a.Top + a.Bottom) / 2 - ht / 2, mon.Top + gap, Math.Max(mon.Top + gap, mon.Bottom - ht - gap));
            }
            if (r.Left != x || r.Top != y)
                SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            return true;
        }

        /// <summary>Windows' panels showing now: by their program, visible and not hidden away (cloaked).</summary>
        private static List<IntPtr> ShownPopups()
        {
            var list = new List<IntPtr>();
            uint own = (uint)Environment.ProcessId;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == own) return true;
                string cls = ClassOf(h);
                if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW") return true;
                string proc = ProcessName(pid);
                bool shell = proc is "ShellExperienceHost" or "ShellHost" or "SearchHost" or "SearchApp"
                                  or "TextInputHost" or "StartMenuExperienceHost";
                if (shell || (proc == "explorer" && cls == "#32768")) list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        private static readonly Dictionary<uint, string> _names = new();

        private static string ProcessName(uint pid)
        {
            if (_names.TryGetValue(pid, out var n)) return n;
            try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); n = p.ProcessName; }
            catch { n = ""; }
            if (_names.Count > 200) _names.Clear();
            return _names[pid] = n;
        }

        private static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int cbSize; public CustomTaskbar.RECT rcMonitor, rcWork; public uint dwFlags; }

        private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out CustomTaskbar.RECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(CustomTaskbar.POINT p, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    }
}
