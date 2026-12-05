using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// The small helper that gives the Windows key (and Windows' own Start button) to Wibn's Start menu.
    /// It runs as administrator, so the key works over windows opened as administrator too (Windows doesn't
    /// let a normal program see keys typed into them), while Wibn itself stays a normal program: dragging
    /// files from Explorer into it keeps working, and what it opens doesn't open as administrator.
    ///
    /// It's WinPlus.exe --start-key, started by a scheduled task when you sign in (Windows asks for admin
    /// only once, when it's set up). It does nothing by itself: only while Wibn runs with its Start menu on
    /// (Wibn holds <see cref="OnName"/>) does a lone Windows key open Wibn's menu instead of Windows'.
    /// Wibn gone (closed, crashed, updating) → the key is Windows' again at once, and the helper leaves.
    /// </summary>
    internal static class StartKey
    {
        public const string TaskName = "Wibn Start Key";
        /// <summary>Held by Wibn while its Start menu is on.</summary>
        public const string OnName = "Wibn.StartMenu.On";
        /// <summary>Set by the helper: open (or close) Wibn's Start menu.</summary>
        public const string OpenName = "Wibn.StartMenu.Open";
        private const string HelperName = "Wibn.StartKey.Helper";
        private const string Key = @"Software\WinPlus\StartMenu";
        private static readonly IntPtr Marker = (IntPtr)0x57424E53;   // our own key presses carry it

        // ---- In Wibn ----------------------------------------------------------------------------------

        /// <summary>The task is there and starts this Wibn.</summary>
        public static bool Installed
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key);
                return string.Equals(k?.GetValue("TaskExe") as string, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
                       && Schtasks($"/query /tn \"{TaskName}\"") == 0;
            }
        }

        public static bool HelperRunning => Exists(HelperName);

        /// <summary>Makes the task and starts the helper (Windows asks for admin once). False if the user said no.</summary>
        public static bool Install()
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = true, Verb = "runas", Arguments = "--start-key install",
                });
                p?.WaitForExit(60_000);
                if (p == null || p.ExitCode != 0) return false;
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                k.SetValue("TaskExe", Environment.ProcessPath!);
                return true;
            }
            catch { return false; }   // "No" on the admin prompt
        }

        /// <summary>Removes the task (asks for admin). The helper leaves by itself once the menu is off.</summary>
        public static bool Uninstall()
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = true, Verb = "runas", Arguments = "--start-key uninstall",
                });
                p?.WaitForExit(30_000);
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                k.DeleteValue("TaskExe", false);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Starts the helper if it's set up and not running (the task allows it without admin).</summary>
        public static void EnsureHelper()
        {
            try
            {
                if (HelperRunning || !Installed) return;
                if (Schtasks($"/run /tn \"{TaskName}\"") != 0) CrashLog.Note("start key: couldn't run the task");
            }
            catch (Exception ex) { CrashLog.Write("start key", ex); }
        }

        private static int Schtasks(string args)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                });
                if (p == null) return -1;
                p.StandardOutput.ReadToEnd();
                p.WaitForExit(15_000);
                return p.ExitCode;
            }
            catch { return -1; }
        }

        /// <summary>Is there a named lock with this name (made by any Wibn, normal or admin)?</summary>
        private static bool Exists(string name)
        {
            try { using var m = Mutex.OpenExisting(name); return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }   // there, but made by the admin side
            catch { return false; }
        }

        // ---- The admin part: WinPlus.exe --start-key [install|uninstall] ----------------------------

        public static int RunElevated(string[] args)
        {
            try
            {
                string mode = args.Length > 1 ? args[1] : "";
                if (mode == "install")
                {
                    string file = Path.Combine(Path.GetTempPath(), "wibn-start-key.xml");
                    File.WriteAllText(file, TaskXml(), Encoding.Unicode);
                    int code = Schtasks($"/create /tn \"{TaskName}\" /xml \"{file}\" /f");
                    try { File.Delete(file); } catch { }
                    if (code != 0) return 3;
                    Schtasks($"/run /tn \"{TaskName}\"");
                    return 0;
                }
                if (mode == "uninstall")
                {
                    Schtasks($"/delete /tn \"{TaskName}\" /f");
                    StopHelper();
                    return 0;
                }
                return RunHelper();
            }
            catch (Exception ex) { CrashLog.Write("start key helper", ex); return 1; }
        }

        /// <summary>Closes the running helper (only it: found by its command line, never Wibn itself).</summary>
        private static void StopHelper()
        {
            try
            {
                using var search = new System.Management.ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'WinPlus.exe'");
                foreach (System.Management.ManagementObject p in search.Get())
                {
                    using (p)
                    {
                        string cmd = (p["CommandLine"] as string ?? "").TrimEnd();
                        int pid = Convert.ToInt32(p["ProcessId"]);
                        if (pid == Environment.ProcessId || !cmd.EndsWith("--start-key", StringComparison.OrdinalIgnoreCase)) continue;
                        try { using var proc = Process.GetProcessById(pid); proc.Kill(); } catch { }
                    }
                }
            }
            catch (Exception ex) { CrashLog.Write("start key stop", ex); }
        }

        private static string TaskXml()
        {
            var me = WindowsIdentity.GetCurrent();
            string user = me.Name, sid = me.User?.Value ?? "";
            static string X(string s) => System.Security.SecurityElement.Escape(s) ?? "";
            // The user may run it (Wibn starts it again if it was closed) but not change it.
            string sddl = $"D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;{sid})";
            return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <SecurityDescriptor>{X(sddl)}</SecurityDescriptor>
    <Description>Wibn: the Windows key opens Wibn's Start menu, over windows opened as administrator too</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled><UserId>{X(user)}</UserId></LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{X(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{X(Environment.ProcessPath!)}</Command>
      <Arguments>--start-key</Arguments>
    </Exec>
  </Actions>
</Task>";
        }

        // ---- The helper itself ---------------------------------------------------------------------

        private static HookProc? _keyProc, _mouseProc;   // kept alive (the hooks call them)
        private static bool _winDown, _eatEscUp, _eatClickUp, _eatLUp;
        // The Windows key while it's down: kept from Windows (alone so far), handed to it (with another key, or
        // Wibn's menu off), or used up (Win + L) — then its "up" is kept from Windows too and opens nothing.
        private const int WinHeld = 0, WinPassed = 1, WinUsed = 2;
        private static int _win = WinPassed;
        private static uint _winVk;
        // Held keys repeat at least every second; longer than that since its last "down" = its "up" was missed.
        private const int StaleMs = 1500;
        private static readonly Stopwatch _winSince = new();
        private static readonly object _gate = new();
        private static readonly Dictionary<IntPtr, RECT> _startButtons = new();   // Windows' Start buttons (per taskbar)

        private static int RunHelper()
        {
            using var me = new Mutex(true, HelperName, out bool first);
            if (!first) return 0;   // one is enough
            // Real pixels everywhere: the mouse hook and the taskbar's Start button must agree on a scaled screen.
            try { SetProcessDpiAwarenessContext((IntPtr)(-4) /* PER_MONITOR_AWARE_V2 */); } catch { }

            uint hookThread = 0;
            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                hookThread = GetCurrentThreadId();
                _keyProc = KeyProc;
                _mouseProc = MouseProc;
                IntPtr module = GetModuleHandle(null);
                IntPtr kh = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _keyProc, module, 0);
                IntPtr mh = SetWindowsHookEx(14 /* WH_MOUSE_LL */, _mouseProc, module, 0);
                ready.Set();
                while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
                if (kh != IntPtr.Zero) UnhookWindowsHookEx(kh);
                if (mh != IntPtr.Zero) UnhookWindowsHookEx(mh);
            }) { IsBackground = true, Name = "Wibn start key", Priority = ThreadPriority.Highest };
            thread.Start();
            ready.Wait(2000);

            var buttons = new Thread(WatchStartButtons) { IsBackground = true, Name = "Wibn start buttons" };
            buttons.Start();

            // Here only while Wibn's Start menu is on. At sign-in Wibn may start a while after this.
            // Gone within half a second of Wibn: an update can replace WinPlus.exe right away.
            var since = Stopwatch.StartNew();
            bool seen = false;
            while (true)
            {
                Thread.Sleep(500);
                if (Exists(OnName)) { seen = true; continue; }
                if (seen || since.Elapsed > TimeSpan.FromMinutes(3)) break;
            }
            PostThreadMessage(hookThread, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            thread.Join(2000);
            return 0;
        }

        /// <summary>Tells Wibn to open (or close) its menu.</summary>
        private static void Signal()
        {
            AllowSetForegroundWindow(-1 /* ASFW_ANY */);   // it may come to the front (the key was pressed here)
            try { if (EventWaitHandle.TryOpenExisting(OpenName, out var e)) using (e) e.Set(); }
            catch { }
        }

        private static IntPtr KeyProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0) return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (k.extraInfo == Marker) return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
            int msg = (int)wParam;
            bool down = msg is 0x0100 or 0x0104, up = msg is 0x0101 or 0x0105;
            uint vk = k.vkCode;

            bool injected = (k.flags & 0x10) != 0;   // typed by a program (Wibn's own Win + S…): left alone
            if (vk is 0x5B or 0x5C && !injected)   // the Windows keys
            {
                // While Wibn's menu is on, Windows doesn't see the key go down at all: a lone press never
                // reaches it, so its own Start can't open (masking it with another key wasn't always enough,
                // e.g. pressed again to close Wibn's menu). With another key it's handed over, see below.
                if (down)
                {
                    if (!_winDown || _winSince.ElapsedMilliseconds > StaleMs)
                    {
                        _winDown = true;
                        _winVk = vk;
                        _win = Exists(OnName) ? WinHeld : WinPassed;
                    }
                    _winSince.Restart();
                    return _win == WinPassed ? CallNextHookEx(IntPtr.Zero, code, wParam, lParam) : (IntPtr)1;
                }
                if (up)
                {
                    if (!_winDown) return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    int was = _win;
                    if (vk == _winVk) { _winDown = false; _win = WinPassed; }
                    if (was == WinPassed) return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    if (was == WinHeld && vk == _winVk && Exists(OnName)) Signal();
                    return (IntPtr)1;   // Windows never saw it go down
                }
                return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
            }
            if (down && _winDown && _win == WinHeld && !injected)
            {
                if (_winSince.ElapsedMilliseconds > StaleMs)
                    _winDown = false;   // its "up" was missed (the lock screen, a UAC prompt): not held any more
                else
                {
                    // Win + E, Win + D…: Windows' own. It gets the Windows key now, then this key after it.
                    _win = WinPassed;
                    if (vk == 0x4C /* L */)
                    {
                        // Windows doesn't take Win + L from a program: lock it directly.
                        _win = WinUsed;
                        _eatLUp = true;
                        LockWorkStation();
                        return (IntPtr)1;
                    }
                    Send(new[]
                    {
                        Input((ushort)_winVk, false, extended: true),
                        new INPUT { type = 1, ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)k.scanCode,
                            dwFlags = (k.flags & 1) != 0 ? 1u : 0u, dwExtraInfo = Marker } },
                    });
                    return (IntPtr)1;
                }
            }
            if (vk == 0x4C && up && _eatLUp) { _eatLUp = false; return (IntPtr)1; }

            if (vk == 0x1B)   // Ctrl + Esc opens Start too
            {
                if (down && !_winDown && (GetAsyncKeyState(0x11) & 0x8000) != 0 && Exists(OnName))
                {
                    _eatEscUp = true;
                    Signal();
                    return (IntPtr)1;
                }
                if (up && _eatEscUp) { _eatEscUp = false; return (IntPtr)1; }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private static IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0) return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
            int msg = (int)wParam;
            if (msg is 0x0201 or 0x0204 or 0x0207 or 0x020B && _winDown && _win == WinHeld
                && _winSince.ElapsedMilliseconds <= StaleMs)
            {
                // Win + click: Windows gets the Windows key now (no Start menu after it).
                _win = WinPassed;
                Send(new[] { Input((ushort)_winVk, false, extended: true) });
            }
            if (msg == 0x0201 /* left down */)
            {
                var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (OnStartButton(m.pt) && Exists(OnName))
                {
                    _eatClickUp = true;
                    Signal();
                    return (IntPtr)1;
                }
            }
            else if (msg == 0x0202 /* left up */ && _eatClickUp)
            {
                _eatClickUp = false;
                return (IntPtr)1;
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private static bool OnStartButton(POINT p)
        {
            // Only a click that really lands on Windows' own taskbar: its Start button's place stays remembered, and
            // Wibn's taskbar (or any window) over that place gets its clicks as usual.
            string cls = ClassOf(GetAncestor(WindowFromPoint(p), 2 /* GA_ROOT */));
            if (cls is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return false;
            lock (_gate)
                foreach (var r in _startButtons.Values)
                    if (p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) return true;
            return false;
        }

        /// <summary>Where Windows' Start buttons are. On a centered taskbar it moves as apps open and close,
        /// so it's looked up again whenever the mouse comes onto a taskbar (and now and then while it's there).</summary>
        private static void WatchStartButtons()
        {
            IntPtr lastBar = IntPtr.Zero;
            var lastLook = Stopwatch.StartNew();
            while (true)
            {
                Thread.Sleep(150);
                try
                {
                    if (!GetCursorPos(out POINT p)) continue;
                    IntPtr root = GetAncestor(WindowFromPoint(p), 2 /* GA_ROOT */);
                    string cls = ClassOf(root);
                    bool bar = cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
                    if (!bar) { lastBar = IntPtr.Zero; continue; }
                    if (root == lastBar && lastLook.ElapsedMilliseconds < 1500) continue;
                    lastBar = root;
                    lastLook.Restart();
                    var rect = FindStartButton(root);
                    lock (_gate)
                    {
                        if (rect is { } r) _startButtons[root] = r;
                        else _startButtons.Remove(root);
                    }
                }
                catch { }
            }
        }

        private static RECT? FindStartButton(IntPtr bar)
        {
            // Windows 10: a real window.
            IntPtr old = FindWindowEx(bar, IntPtr.Zero, "Start", null);
            if (old != IntPtr.Zero && GetWindowRect(old, out var wr) && wr.Right > wr.Left) return wr;
            // Windows 11: part of the taskbar's XAML.
            try
            {
                var root = System.Windows.Automation.AutomationElement.FromHandle(bar);
                var start = root?.FindFirst(System.Windows.Automation.TreeScope.Descendants,
                    new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.AutomationIdProperty, "StartButton"));
                if (start == null) return null;
                var b = start.Current.BoundingRectangle;
                if (b.IsEmpty || b.Width < 4) return null;
                return new RECT { Left = (int)b.Left, Top = (int)b.Top, Right = (int)b.Right, Bottom = (int)b.Bottom };
            }
            catch { return null; }
        }

        private static string ClassOf(IntPtr h)
        {
            if (h == IntPtr.Zero) return "";
            var sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static INPUT Input(ushort vk, bool up, bool extended = false) => new()
        {
            type = 1 /* KEYBOARD */,
            ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? 2u : 0u) | (extended ? 1u : 0u), dwExtraInfo = Marker },
        };

        private static void Send(INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

        // ---- Win32 -----------------------------------------------------------------------------------

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }
        [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct INPUT
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(8)] public KEYBDINPUT ki;
            [FieldOffset(8)] public MOUSEINPUT mi;   // (the union's size)
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] private static extern bool LockWorkStation();
    }
}
