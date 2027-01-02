using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.WindowsTray;
using Microsoft.Win32;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>
    /// Runs Wibn's taskbars: one main taskbar per screen, the extra ones, and Windows' own taskbar
    /// hidden while they're on (and back as soon as they're off or Wibn closes).
    ///
    /// ManagedShell (open source, the library RetroBar is built on) gives the list of taskbar
    /// windows and the icons next to the clock, and hides Explorer's taskbar the proper way.
    ///
    /// "Hide while a window is maximized": Windows reports every window that comes to the front,
    /// is minimized or changes size; on each report the screens are looked at once. Nothing is
    /// checked on a timer.
    /// </summary>
    internal static class TaskbarHost
    {
        private static ShellManager? _shell;
        private static readonly List<WibnAppBar> _bars = new();
        private static readonly List<EdgeTrigger> _triggers = new();
        /// <summary>What covers each screen now (screens not in here: nothing).</summary>
        private static readonly Dictionary<IntPtr, Cover> _cover = new();
        private enum Cover { None, Maximized, FullScreen }
        private static readonly List<IntPtr> _hooks = new();
        private static readonly Dictionary<IntPtr, int> _shape = new();   // per window: maximized? full screen? (as last seen)
        private static WinEventProc? _hookProc;   // kept alive while Windows calls it
        private static bool _evaluateQueued, _rebuildQueued;
        private static readonly uint _ownPid = (uint)Environment.ProcessId;

        public static bool Running => _shell != null;

        /// <summary>The icons next to the clock (null while Wibn's taskbar is off): the floating island shows them too.</summary>
        public static ManagedShell.WindowsTray.NotificationArea? Tray => _shell?.NotificationArea;

        /// <summary>The last window in front that isn't one of Wibn's (for the "in front" mark and minimize on click).</summary>
        public static IntPtr Foreground { get; private set; }
        public static event Action? ForegroundChanged;

        /// <summary>On or off, as the feature (side menu) and the page's switch are set.</summary>
        public static void Apply()
        {
            if (Features.IsOn("wibnbar") && TaskbarSettings.Enabled) Start();
            else
            {
                Stop();
                RecoverExplorer();   // Wibn closed by an error last time while its taskbar was on
            }
        }

        private static void Start()
        {
            if (_shell != null) { QueueRebuild(); return; }
            RecoverExplorer();
            try
            {
                RememberExplorer();
                var config = ShellManager.DefaultShellConfig;
                config.EnableTasksService = true;
                config.AutoStartTasksService = false;
                // Windows' big icons (32 px), not the 16 px ones ManagedShell asks for by default.
                config.TaskIconSize = ManagedShell.Common.Enums.IconSize.Large;
                config.EnableTrayService = true;
                config.AutoStartTrayService = false;
                config.PinnedNotifyIcons = NotificationArea.DEFAULT_PINNED;
                _shell = new ShellManager(config);
                _shell.Tasks.Initialize(false);
                _shell.NotificationArea.Initialize();
                _shell.ExplorerHelper.HideExplorerTaskbar = true;
            }
            catch (Exception ex)
            {
                CrashLog.Write("taskbar start", ex);
                Stop();
                return;
            }

            TaskbarGuard.Launch();   // Windows' taskbar comes back even if Wibn ends in a way it can't catch
            TaskbarApps.Attach(_shell.Tasks.GroupedWindows);
            Foreground = GetForegroundWindow();
            Hook();
            SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
            TaskbarSettings.Changed += QueueRebuild;
            WibnAppBar.ExplorerRestarted += QueueExplorerHide;
            RebuildBars();
            TaskbarDiag.StartWatch(Application.Current.Dispatcher);
            CrashLog.Note("Wibn taskbar on");
        }

        public static void Stop()
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
            TaskbarSettings.Changed -= QueueRebuild;
            WibnAppBar.ExplorerRestarted -= QueueExplorerHide;
            TaskbarDiag.StopWatch();
            Unhook();
            CloseBars();
            TaskbarApps.Detach();
            if (_shell != null)
            {
                try { _shell.ExplorerHelper.HideExplorerTaskbar = false; } catch (Exception ex) { CrashLog.Write("taskbar show explorer", ex); }
                try { _shell.Dispose(); } catch (Exception ex) { CrashLog.Write("taskbar stop", ex); }
                _shell = null;
                ShowWindowsTaskbars();
                ForgetExplorer();
                TaskbarGuard.Release();   // put back the normal way: the guard can go
                CrashLog.Note("Wibn taskbar off");
            }
        }

        /// <summary>For the guard process (Wibn ended): Windows' taskbar shown and set as it was.</summary>
        public static void RecoverAfterCrash()
        {
            ShowWindowsTaskbars();
            try { RecoverExplorer(); } catch (Exception ex) { CrashLog.Write("taskbar guard", ex); }
        }

        /// <summary>Wibn is closing because of an error: Windows' taskbar back as it was, the best it can.</summary>
        public static void EmergencyStop()
        {
            try { if (_shell != null) _shell.ExplorerHelper.HideExplorerTaskbar = false; } catch { }
            _shell = null;   // Wibn is going: only Windows' own taskbar from here on
            ShowWindowsTaskbars();
            try { RecoverExplorer(); } catch { }
        }

        // ---- Windows' taskbar as it was -----------------------------------------------------------
        // Hiding it also sets it to auto-hide. ManagedShell puts the old setting back when stopped;
        // if Wibn is closed by an error first, it's put back here from what was saved.

        private const string StateKey = @"Software\WinPlus\WibnTaskbar";
        private const int ABM_GETSTATE = 4, ABM_SETSTATE = 10;

        private static void RememberExplorer()
        {
            using var key = Registry.CurrentUser.CreateSubKey(StateKey);
            if (key.GetValue("ExplorerHidden") is int hidden && hidden == 1) return;   // already saved (and put back above)
            var abd = new APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>(), hWnd = ExplorerWindows("Shell_TrayWnd").FirstOrDefault() };
            int state = (int)SHAppBarMessage(ABM_GETSTATE, ref abd).ToUInt32();
            key.SetValue("ExplorerState", state, RegistryValueKind.DWord);
            key.SetValue("ExplorerHidden", 1, RegistryValueKind.DWord);
        }

        private static void ForgetExplorer()
        {
            using var key = Registry.CurrentUser.CreateSubKey(StateKey);
            key.SetValue("ExplorerHidden", 0, RegistryValueKind.DWord);
        }

        /// <summary>If Windows' taskbar was left hidden (Wibn closed by an error), its saved setting and the taskbar come back.</summary>
        private static void RecoverExplorer()
        {
            if (_shell != null) return;
            using var key = Registry.CurrentUser.CreateSubKey(StateKey);
            if (key.GetValue("ExplorerHidden") is not int hidden || hidden != 1) return;
            int state = key.GetValue("ExplorerState") is int s ? s : 2 /* ABS_ALWAYSONTOP */;
            var abd = new APPBARDATA
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>(),
                hWnd = ExplorerWindows("Shell_TrayWnd").FirstOrDefault(), lParam = (IntPtr)state,
            };
            SHAppBarMessage(ABM_SETSTATE, ref abd);
            ShowWindowsTaskbars();
            key.SetValue("ExplorerHidden", 0, RegistryValueKind.DWord);
            CrashLog.Note("Windows' taskbar put back as it was (Wibn had closed with its taskbar on)");
        }

        /// <summary>
        /// Windows' own taskbars shown again directly (no ManagedShell), for when Wibn is closing
        /// because of an error and can't stop the taskbar the normal way.
        /// </summary>
        public static void ShowWindowsTaskbars()
        {
            try
            {
                foreach (var h in ExplorerWindows("Shell_TrayWnd").Concat(ExplorerWindows("Shell_SecondaryTrayWnd")))
                    ShowWindow(h, SW_SHOWNA);
            }
            catch { }
        }

        // ---- The taskbars ------------------------------------------------------------------------

        private static void QueueRebuild()
        {
            if (_rebuildQueued || _shell == null) return;
            _rebuildQueued = true;
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _rebuildQueued = false;
                if (_shell != null) RebuildBars();
            }));
        }

        /// <summary>A new Explorer shows its own taskbar again: hidden once more (once, however many bars heard it).</summary>
        private static bool _explorerHideQueued;
        private static void QueueExplorerHide()
        {
            if (_explorerHideQueued || _shell == null) return;
            _explorerHideQueued = true;
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _explorerHideQueued = false;
                if (_shell == null) return;
                try
                {
                    _shell.ExplorerHelper.HideExplorerTaskbar = false;
                    _shell.ExplorerHelper.HideExplorerTaskbar = true;
                }
                catch (Exception ex) { CrashLog.Write("taskbar re-hide explorer", ex); }
            }));
        }

        private static void OnDisplaysChanged(object? sender, EventArgs e) => QueueRebuild();

        private static void RebuildBars()
        {
            CloseBars();
            var tray = _shell?.NotificationArea;
            foreach (var monitor in Screens())
            {
                // The main one first, so the extra ones on the same edge stack beyond it.
                var main = new MainBar(monitor, tray);
                _bars.Add(main);
                // (The extra taskbars are in the main one's row: see MainBar.)
            }
            // What covers each screen is known before the bars show, so a bar doesn't take its part of
            // the screen just to give it back a moment later (Windows would lay out everything twice).
            _cover.Clear();
            foreach (var m in _bars.Select(b => b.Monitor).Distinct()) _cover[m] = CoverOf(m, Cover.None);
            // Bars that don't keep their part of the screen line up themselves, one after another from the edge.
            foreach (var group in _bars.GroupBy(b => (b.Monitor, b.Edge)))
            {
                double offset = 0;
                foreach (var b in group) { b.EdgeOffset = offset; offset += b.Thickness; }
            }
            foreach (var bar in _bars)
            {
                bar.MouseLeave += (_, _) => OnBarMouseLeave(bar);
                ApplyCover(bar, _cover[bar.Monitor]);
            }
            foreach (var m in _cover.Keys) UpdateTriggers(m, _cover[m] == Cover.Maximized);
        }

        /// <summary>
        /// A bar for what covers its screen (with "hide for maximized windows" off):
        ///  - nothing: shown, keeping its part of the screen;
        ///  - a maximized window: hidden, and its part of the screen given to the window (the feature);
        ///  - a full-screen window: just out of sight, its part of the screen still kept, as Windows' own
        ///    taskbar does. Nothing about the screen changes, so the full-screen app goes full screen once,
        ///    normally, and the windows and desktop icons behind it don't move.
        /// </summary>
        private static void ApplyCover(WibnAppBar bar, Cover cover)
        {
            bar.CatchMouse = false;   // (only while brought up from the edge)
            if (bar.Monitor == _startScreen && cover != Cover.None)
            {
                // The Start menu is open on this screen: its taskbars show with it, over the window,
                // as Windows' taskbar does, without taking space from the screen.
                bar.SetState(visible: true, reserve: !TaskbarSettings.HideOnMaximize && cover == Cover.FullScreen);
                return;
            }
            if (TaskbarSettings.HideOnMaximize)
            {
                // Hiding for maximized windows: the bars never keep their part of the screen (as Windows'
                // taskbar on auto-hide). A window that's maximized fills the whole screen at once, and the
                // bars just go out of sight. If they kept their part and gave it back after, Windows would
                // grow the window a second time (it looked like maximizing twice, with a freeze) and
                // move the desktop icons.
                bar.SetState(visible: cover == Cover.None, reserve: false);
                return;
            }
            switch (cover)
            {
                case Cover.Maximized: bar.SetState(visible: false, reserve: false); break;
                case Cover.FullScreen: bar.SetState(visible: false, reserve: true); break;
                default: bar.SetState(visible: true, reserve: true); break;
            }
        }

        private static void CloseBars()
        {
            foreach (var bar in _bars.ToList())
            {
                try { bar.Close(); } catch (Exception ex) { CrashLog.Write("taskbar close", ex); }
            }
            _bars.Clear();
            foreach (var t in _triggers.ToList()) t.Close();
            _triggers.Clear();
        }

        /// <summary>The screens that get taskbars: all of them, or the main one.</summary>
        private static List<IntPtr> Screens()
        {
            var all = new List<IntPtr>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECT r, IntPtr d) => { all.Add(m); return true; }, IntPtr.Zero);
            if (TaskbarSettings.AllScreens) return all;
            return all.Where(m => (MonitorInfo(m).dwFlags & 1 /* MONITORINFOF_PRIMARY */) != 0).Take(1).ToList();
        }

        // ---- Hide while a window is maximized ---------------------------------------------------------

        private static void Hook()
        {
            WinEventProc proc = OnWinEvent;
            _hookProc = proc;   // kept in a field so it isn't collected while Windows still calls it
            void Add(uint from, uint to) =>
                _hooks.Add(SetWinEventHook(from, to, IntPtr.Zero, proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS));
            Add(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND);
            Add(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND);
            Add(EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE);       // closed / shown / hidden
            Add(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE);
        }

        private static void Unhook()
        {
            foreach (var h in _hooks) if (h != IntPtr.Zero) UnhookWinEvent(h);
            _hooks.Clear();
            _shape.Clear();
            _hookProc = null;
        }

        private static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
            switch (ev)
            {
                case EVENT_SYSTEM_FOREGROUND:
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    // Windows' own Start menu (when Wibn's isn't the one in use) came to the front, or left it.
                    if (pid != _ownPid) SetStartOpen(IsWindowsStart(pid), windows: true, hwnd);
                    if (pid != _ownPid && hwnd != Foreground)
                    {
                        Foreground = hwnd;
                        ForegroundChanged?.Invoke();
                    }
                    QueueEvaluate();
                    break;
                case EVENT_OBJECT_LOCATIONCHANGE:
                    // Moves and resizes come often; only a window becoming (or no longer) maximized or
                    // full screen matters.
                    int shape = (IsZoomed(hwnd) ? 1 : 0) | (FillsScreen(hwnd, MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)) ? 2 : 0);
                    if (!_shape.TryGetValue(hwnd, out int was) || was != shape)
                    {
                        _shape[hwnd] = shape;
                        QueueEvaluate();
                    }
                    break;
                case EVENT_OBJECT_DESTROY:
                    _shape.Remove(hwnd);
                    QueueEvaluate();
                    break;
                default:
                    QueueEvaluate();
                    break;
            }
        }

        /// <summary>Several reports in a row are looked at once, when the UI is free.</summary>
        private static void QueueEvaluate()
        {
            if (_evaluateQueued) return;
            _evaluateQueued = true;
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _evaluateQueued = false;
                Evaluate();
            }));
        }

        /// <summary>For every screen: is the window on top there maximized? Then its taskbars give the screen to it.</summary>
        private static void Evaluate()
        {
            if (_shell == null) return;
            var sw = Stopwatch.StartNew();
            foreach (var m in _bars.Select(b => b.Monitor).Distinct().ToList())
            {
                var was = _cover.TryGetValue(m, out var c) ? c : Cover.None;
                var now = CoverOf(m, was);
                if (now == was) continue;
                _cover[m] = now;
                TaskbarDiag.Log($"screen {m.ToInt64():X}: {was} -> {now} (front {ClassOf(GetForegroundWindow())})");
                foreach (var bar in _bars.Where(b => b.Monitor == m)) ApplyCover(bar, now);
                UpdateTriggers(m, now == Cover.Maximized);
            }
            if (sw.ElapsedMilliseconds >= 15) TaskbarDiag.Log($"SLOW evaluate: {sw.ElapsedMilliseconds} ms");
        }

        /// <summary>
        /// What covers a screen: its top window, maximized or full screen (a video, a game, F11 in a browser).
        /// A window that covers the whole screen while the bars there have already given their space to a
        /// maximized one is still "maximized" (it looks the same): nothing changes for it.
        /// </summary>
        private static Cover CoverOf(IntPtr monitor, Cover now)
        {
            IntPtr top = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (!Counts(h) || MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST) != monitor) return true;
                top = h;
                return false;
            }, IntPtr.Zero);
            if (top == IntPtr.Zero) return Cover.None;
            bool zoomed = IsZoomed(top), fills = FillsScreen(top, monitor);
            bool hideOnMax = TaskbarSettings.HideOnMaximize;
            if (now == Cover.Maximized && hideOnMax && (zoomed || fills)) return Cover.Maximized;
            if (zoomed && hideOnMax) return Cover.Maximized;   // (with the bars not keeping space, a maximized window fills the screen too)
            if (fills) return Cover.FullScreen;
            return Cover.None;
        }

        /// <summary>The window covers its whole screen (full screen).</summary>
        private static bool FillsScreen(IntPtr h, IntPtr monitor)
        {
            if (!GetWindowRect(h, out var r)) return false;
            var s = MonitorInfo(monitor).rcMonitor;
            return r.Left <= s.Left && r.Top <= s.Top && r.Right >= s.Right && r.Bottom >= s.Bottom;
        }

        // ---- The Start menu: the taskbars show with it -------------------------------------------------

        private static IntPtr _startScreen;        // the screen the Start menu is open on (zero: closed)
        private static bool _windowsStartOpen;
        private static readonly Dictionary<uint, bool> _startPids = new();

        /// <summary>Wibn's Start menu opened or closed (StartMenuWindow tells).</summary>
        public static void OnWibnStart(bool open) => SetStartOpen(open, windows: false, IntPtr.Zero);

        /// <summary>A Start menu opened on this screen, or closed (zero). The floating island comes up with it.</summary>
        public static event Action<IntPtr>? StartChanged;

        /// <summary>The screen a Start menu is open on now (zero: none).</summary>
        public static IntPtr StartScreen => _startScreen;

        private static void SetStartOpen(bool open, bool windows, IntPtr startWindow)
        {
            if (windows)
            {
                if (open == _windowsStartOpen) return;
                _windowsStartOpen = open;
                if (!open && StartMenu.IsOpen) return;   // Wibn's is the one open
            }
            if (_shell == null) return;
            IntPtr screen = IntPtr.Zero;
            if (open)
            {
                // Windows' Start: the screen its own window is on (the Win key opens it on the screen of the window
                // in front, not always the one the mouse is on: with the mouse on the other screen, the wrong
                // screen's taskbar came up). Wibn's: the screen the mouse is on (it opens there).
                if (startWindow != IntPtr.Zero) screen = MonitorFromWindow(startWindow, MONITOR_DEFAULTTONEAREST);
                else
                {
                    GetCursorPos(out var p);
                    screen = MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST);
                }
            }
            if (screen == _startScreen) return;
            var before = _startScreen;
            _startScreen = screen;
            TaskbarDiag.Log(open ? $"start menu open on screen {screen.ToInt64():X} ({(windows ? "Windows'" : "Wibn's")})" : "start menu closed");
            StartChanged?.Invoke(screen);
            foreach (var bar in _bars.Where(b => b.Monitor == before || b.Monitor == screen))
                ApplyCover(bar, _cover.TryGetValue(bar.Monitor, out var c) ? c : Cover.None);
            // With a Start menu: the bars on its screen over everything now, also if they were shown already (a
            // game on top of them then stayed on top: only the menu showed).
            if (screen != IntPtr.Zero)
                foreach (var bar in _bars.Where(b => b.Monitor == screen)) bar.ToTop();
        }

        /// <summary>Is this process Windows' Start menu?</summary>
        private static bool IsWindowsStart(uint pid)
        {
            if (_startPids.TryGetValue(pid, out bool known)) return known;
            bool start = false;
            try
            {
                using var p = Process.GetProcessById((int)pid);
                // StartMenuExperienceHost on most Windows 11; on newer builds the Start menu is drawn by SearchHost
                // (seen in the log: the Win key brought SearchHost's CoreWindow to the front). Windows' search is
                // SearchHost too: the taskbar shows with it, as with Windows' own taskbar.
                start = p.ProcessName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)
                     || p.ProcessName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            if (_startPids.Count > 256) _startPids.Clear();
            _startPids[pid] = start;
            if (start) TaskbarDiag.Log($"start menu process: {pid}");
            return start;
        }

        /// <summary>
        /// How much of a screen's bottom and top the taskbars cover without keeping it (pixels), so the
        /// Start menu opens above them and not under them.
        /// </summary>
        public static (int top, int bottom) UncountedEdges(System.Drawing.Rectangle screen)
        {
            int top = 0, bottom = 0;
            foreach (var bar in _bars)
            {
                if (bar.Reserving || bar.ScreenRect() is not RECT r) continue;
                var m = MonitorInfo(bar.Monitor).rcMonitor;
                if (m.Left != screen.Left || m.Top != screen.Top || m.Right != screen.Right || m.Bottom != screen.Bottom) continue;
                int thick = (int)Math.Ceiling(bar.Thickness * bar.PixelsPerDip);
                if (bar.Edge == ABE_TOP) top += thick; else bottom += thick;
            }
            return (top, bottom);
        }

        /// <summary>A normal app window that's showing (not Wibn's, not the desktop, not a tool window or a small always-on-top one).</summary>
        private static bool Counts(IntPtr h)
        {
            if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) return false;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == _ownPid) return false;
            long ex = ExStyle(h);
            if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return false;
            // Small always-on-top windows (a picture-in-picture video…) don't decide; a full-screen one does.
            if ((ex & WS_EX_TOPMOST) != 0 && !IsZoomed(h) && !FillsScreen(h, MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST))) return false;
            string cls = ClassOf(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
            if (!GetWindowRect(h, out var r) || r.Width <= 1 || r.Height <= 1) return false;
            return true;
        }

        // ---- The screen's edge while hidden: the mouse there shows the taskbars over the window --------------

        private static void UpdateTriggers(IntPtr monitor, bool hidden)
        {
            foreach (var t in _triggers.Where(t => t.Monitor == monitor).ToList())
            {
                t.Close();
                _triggers.Remove(t);
            }
            if (!hidden) return;
            // Only under where the bars are: the mouse at the edge under a gap (between the clock's bar and
            // the main one, beside a Mac-style dock) brings nothing up.
            var places = new List<(bool top, int from, int to)>();
            foreach (var bar in _bars.Where(b => b.Monitor == monitor))
            {
                bool top = bar.Edge == ABE_TOP;
                if (bar.ScreenRect() is not RECT r) { places.Add((top, 0, 0)); continue; }
                double px = bar.PixelsPerDip;
                foreach (var (from, to) in bar.Spans())
                    places.Add((top, r.Left + (int)Math.Floor(from * px), r.Left + (int)Math.Ceiling(to * px)));
            }
            foreach (var (top, from, to) in places.Distinct())
            {
                var trigger = new EdgeTrigger(monitor, top, from, to);
                trigger.Touched += OnEdgeTouched;
                trigger.Gone += OnEdgeLeft;
                _triggers.Add(trigger);
                trigger.Show();
            }
        }

        // The mouse has to stay at the edge a moment (the delay set on the page) before the taskbars
        // come up, so passing by the edge (to a window's scroll bar, say) doesn't bring them up.
        private static DispatcherTimer? _peekWait;
        private static EdgeTrigger? _peekAt;

        private static void OnEdgeTouched(EdgeTrigger trigger)
        {
            _peekWait?.Stop();
            int delay = TaskbarSettings.PeekDelay;
            if (delay <= 0) { PeekNow(trigger); return; }
            _peekAt = trigger;
            _peekWait ??= new DispatcherTimer();
            _peekWait.Interval = TimeSpan.FromMilliseconds(delay);
            _peekWait.Tick -= OnPeekWaited;
            _peekWait.Tick += OnPeekWaited;
            _peekWait.Start();
        }

        private static void OnPeekWaited(object? sender, EventArgs e)
        {
            _peekWait?.Stop();   // once: this is a delay, not a repeating check
            if (_peekAt != null && _triggers.Contains(_peekAt)) PeekNow(_peekAt);
            _peekAt = null;
        }

        private static void OnEdgeLeft(EdgeTrigger trigger)
        {
            if (_peekAt != trigger) return;
            _peekWait?.Stop();   // the mouse left the edge before the delay: nothing comes up
            _peekAt = null;
        }

        private static void PeekNow(EdgeTrigger trigger)
        {
            if (!_cover.TryGetValue(trigger.Monitor, out var c) || c != Cover.Maximized) return;
            int edge = trigger.AtTop ? ABE_TOP : ABE_BOTTOM;
            // Over the window, without taking space from it.
            foreach (var bar in _bars.Where(b => b.Monitor == trigger.Monitor && b.Edge == edge))
            {
                bar.CatchMouse = true;   // the mouse is over it as soon as it shows, wherever it is on it
                bar.SetState(visible: true, reserve: false);
            }
        }

        private static void OnBarMouseLeave(WibnAppBar bar)
        {
            if (!_cover.TryGetValue(bar.Monitor, out var c) || c != Cover.Maximized) return;
            if (GlassMenu.AnyOpen) return;   // its right-click menu is open
            // Gone again once the mouse has left all of this edge's taskbars.
            var edgeBars = _bars.Where(b => b.Monitor == bar.Monitor && b.Edge == bar.Edge).ToList();
            if (edgeBars.Any(b => b.IsMouseOver)) return;
            foreach (var b in edgeBars) ApplyCover(b, Cover.Maximized);
        }

        /// <summary>
        /// Explorer's windows of this class only. ManagedShell makes a window called Shell_TrayWnd too (so the
        /// apps' icons next to the clock come to Wibn), and that one must never be shown or changed.
        /// </summary>
        private static List<IntPtr> ExplorerWindows(string cls)
        {
            var found = new List<IntPtr>();
            IntPtr h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero)
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == _ownPid) continue;
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    if (string.Equals(p.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase)) found.Add(h);
                }
                catch { }
            }
            return found;
        }

        // ---- Win32 not in TaskbarNative ------------------------------------------------------------

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
    }
}
