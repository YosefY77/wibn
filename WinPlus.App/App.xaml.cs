using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace WinPlus
{
    public partial class App : Application
    {
        private Mutex? _singleInstance;
        private EventWaitHandle? _showEvent;
        private const string ShowEventName = "WinPlus.App.ShowWindow";
        private Forms.NotifyIcon? _tray;
        private MainWindow? _window;
        private HwndSource? _messageWindow;

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        /// <summary>
        /// Wibn writes its numbers with 0-9 (the Hijri dates too). WPF, by default, swaps them for Arabic-Indic digits
        /// (٠١٢…) in Arabic text when Windows' region setting says to, but only as it draws, inside the font already
        /// picked for them: Segoe UI Variable (most of Wibn's text) has no Arabic-Indic digits, so those numbers showed
        /// as boxes. Every window, menu and tooltip draws the digits it's given.
        /// </summary>
        private static void LatinDigits()
        {
            static void Set(object sender) { if (sender is DependencyObject d) System.Windows.Media.NumberSubstitution.SetSubstitution(d, System.Windows.Media.NumberSubstitutionMethod.European); }
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => Set(s)), true);
            EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => Set(s)), true);
            EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ToolTip), System.Windows.Controls.ToolTip.OpenedEvent, new RoutedEventHandler((s, _) => Set(s)), true);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            bool probe = e.Args.Length == 0 || (e.Args.Length == 1 && e.Args[0] == "--tray");
            if (probe) BootProbe.Begin(e.Args.Length == 1);   // TEMPORARY: boot.log, how long starting takes
            // Settings brought in from a file (General settings → Bring in settings): before anything reads one,
            // the language too. Not in the helper processes.
            if (e.Args.Length == 0) SettingsTransfer.ApplyPending();
            Lang.Init(this);  // Arabic or English, before any window
            AccentColor.Init(this);   // the app's color (white, or the one picked), before any window
            if (probe) Features.CaptureOnForEveryone();   // (Wibn itself, not its helper processes)
            MenuCloser.Init();   // every right-click menu closes with a click outside it, also over other apps
            LatinDigits();       // numbers drawn as they're written (0-9): no boxes where a font has no Arabic-Indic digits
            if (probe) BootProbe.Mark("settings brought in + language");

            // The Start menu's key helper (as admin, from its scheduled task), or setting it up / removing it:
            // WinPlus.exe --start-key [install|uninstall]
            if (e.Args.Length is 1 or 2 && e.Args[0] == "--start-key")
            {
                Shutdown(StartKey.RunElevated(e.Args));
                return;
            }

            // The Start menu's icons drawn into PNG files, in a process of its own (Windows' icon code stays out of Wibn):
            // WinPlus.exe --start-icons <list file>
            if (e.Args.Length == 2 && e.Args[0] == "--start-icons")
            {
                Shutdown(StartMenu.RunIconHelper(e.Args[1]));
                return;
            }

            // While Wibn's taskbar is on: a small process that brings Windows' taskbar back if Wibn ends
            // without doing it itself (a crash it can't catch, ended from Task Manager…).
            // WinPlus.exe --taskbar-guard <Wibn's process id>
            if (e.Args.Length == 2 && e.Args[0] == "--taskbar-guard")
            {
                Shutdown(TaskbarGuard.Run(e.Args[1]));
                return;
            }

            // Uninstalling Wibn: every "Lighten Windows" setting goes back to what it was, then exit (no window).
            if (e.Args.Length == 1 && e.Args[0] == "--undo-lighten")
            {
                Shutdown(WindowsLighten.UndoAll() ? 0 : 1);
                return;
            }

            // Every right-click menu in Wibn opens as the desktop's menu (plain, dark).
            GlassMenu.Install();
            if (probe) BootProbe.Mark("glass menu installed");

            // Elevated helper: turn an all-users startup program on/off, then exit.
            if (e.Args.Length == 4 && e.Args[0] == "--startup-approve")
            {
                Shutdown(StartupApps.RunElevatedHelper(e.Args));
                return;
            }

            // Elevated helper: remove Microsoft Edge / allow it back: WinPlus.exe --edge remove|allow
            if (e.Args.Length == 2 && e.Args[0] == "--edge")
            {
                Shutdown(Uninstaller.RunElevatedHelper(e.Args));
                return;
            }

            // Elevated helper of game booster mode: WinPlus.exe --game-boost install|uninstall|on|off <folder>
            if (e.Args.Length == 3 && e.Args[0] == "--game-boost")
            {
                Shutdown(GameBoost.RunElevatedHelper(e.Args));
                return;
            }

            // Right-click on a folder → "sort files": sort, say what happened, exit.
            if (e.Args.Length == 2 && e.Args[0] == "--sort")
            {
                string text;
                try
                {
                    var counts = DownloadsOrganizer.SortNow(e.Args[1]);
                    int total = counts.Values.Sum();
                    text = total == 0
                        ? Lang.T("ما فيه ملفات تحتاج ترتيب في هالمجلد.")
                        : Lang.F("انتقل {0} ملف:\n", total) + string.Join("\n", counts.Select(kv => $"{kv.Key}: {kv.Value}")) +
                          Lang.T("\n\nتقدر تتراجع من Wibn ← ترتيب التحميلات ← تراجع.");
                }
                catch (Exception ex)
                {
                    text = Lang.T("ما قدرت أرتب المجلد: ") + ex.Message;
                }
                MessageBox.Show(text, "Wibn", MessageBoxButton.OK, MessageBoxImage.Information,
                                MessageBoxResult.OK, Lang.MsgOptions);
                Shutdown();
                return;
            }

            // Right-click "lock" / double-click on a locked file: just the password
            // window, then exit (works whether or not the main app is running).
            if (e.Args.Length == 2 && (e.Args[0] == "--lock" || e.Args[0] == "--unlock"))
            {
                try { LockDialog.Run(e.Args[1], null, openAfterUnlock: e.Args[0] == "--unlock"); }
                catch (Exception ex) { CrashLog.Write("Lock", ex); }
                // Opened: stay (tiny, no window) until it's closed and locked again.
                if (Relocker.AnyActive) { Relocker.ExitWhenDone = true; return; }
                Shutdown();
                return;
            }

            // Write any crash to the log instead of dying silently.
            DispatcherUnhandledException += (_, ex) =>
            {
                CrashLog.Write("UI", ex.Exception);
                ex.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            {
                CrashLog.Write(ex.IsTerminating ? "Domain, Wibn closes" : "Domain", ex.ExceptionObject as Exception);
                if (ex.IsTerminating) TaskbarHost.EmergencyStop();   // Windows' taskbar isn't left hidden
            };
            TaskScheduler.UnobservedTaskException += (_, ex) =>
            {
                CrashLog.Write("Task", ex.Exception);
                ex.SetObserved();
            };

            _singleInstance = new Mutex(true, "WinPlus.App.SingleInstance", out bool first);
            if (!first)
            {
                // Already running (often hidden next to the clock): opened by hand → show that one.
                if (!e.Args.Contains("--tray"))
                {
                    try { if (EventWaitHandle.TryOpenExisting(ShowEventName, out var show)) using (show) show.Set(); }
                    catch (Exception ex) { CrashLog.Write("show running", ex); }
                }
                Shutdown();
                return;
            }
            // Another copy opened by hand asks this one to show its window.
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            ThreadPool.RegisterWaitForSingleObject(_showEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(ShowWindow)), null, Timeout.Infinite, executeOnlyOnce: false);

            CrashLog.Note($"started ({(e.Args.Contains("--tray") ? "with Windows" : "by hand")})");
            CrashLog.CheckLastRun();   // closed by a crash last time? Windows' report of it goes into crash.log
            BootProbe.Mark("last run's crash check");
            SessionEnding += (_, e) => { IsSessionEnding = true; CrashLog.Note($"Windows is ending the session ({e.ReasonSessionEnding})"); CrashLog.CleanExit(); };   // Windows shutting down / signing out: not a crash
            // How Wibn ends, when it ends by itself (a kill from outside leaves no line: that says it too).
            AppDomain.CurrentDomain.ProcessExit += (_, _) => CrashLog.Note("Wibn's process is ending (exit code " + Environment.ExitCode + ")");
            SettingsStore.EnsureStartup();
            BootProbe.Mark("startup entry checked");

            _window = new MainWindow();
            _window.Hidden += (_, _) => TrimMemory();
            WindowPin.KeepNormal(_window);   // a normal window, never above the others unless pinned
            BootProbe.Mark("main window made");

            var menu = new Forms.ContextMenuStrip { RightToLeft = Lang.English ? Forms.RightToLeft.No : Forms.RightToLeft.Yes };
            var open = menu.Items.Add(Lang.T("فتح Wibn"), null, (_, _) => ShowWindow());
            open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Lang.T("إغلاق Wibn"), null, (_, _) => ExitApp());

            _tray = new Forms.NotifyIcon
            {
                Icon = LoadTrayIcon(),
                Text = "Wibn",
                Visible = true,
                ContextMenuStrip = menu,
            };
            // One click opens it (people new to computers rarely double-click a tray icon).
            _tray.MouseClick += (_, me) => { if (me.Button == Forms.MouseButtons.Left) ShowWindow(); };
            BootProbe.Mark("tray icon");

            CreateMessageWindow();
            BootProbe.Mark("message window + shortcuts");
            WindowDrag.Start();   // knows when a window is being dragged (Wibn does less meanwhile)
            BootProbe.Mark("window drag watch");
            OldFeaturesCleanup.RunOnce();   // once: Windows' taskbar back as it is without Wibn's taskbar and its add-on
            ApplyFeatures(starting: true);  // only what the user chose runs
            _ = Task.Run(ConvertHistory.Cleanup);  // drop originals older than 30 days
            _ = Task.Run(FileUndo.FinishAll);      // undo steps left from last time can't be undone now

            if (!e.Args.Contains("--tray"))
            {
                ShowWindow();
                BootProbe.Mark("main window shown");
            }

            // Extras of the chosen features (FFmpeg, yt-dlp) download in the background.
            // The file-transfer feature is gone (2.9): drop the sendme it downloaded.
            _ = Task.Run(() => { try { var d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "sendme"); if (System.IO.Directory.Exists(d)) System.IO.Directory.Delete(d, true); } catch { } });
            _ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => Welcome.Pending ? Task.CompletedTask : Features.DownloadMissingAsync());   // first run: after the welcome
            // Discord add-ons added before: they get this version's build.
            _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => DiscordMods.RefreshIfInstalled());

            // First run of a new version: show what's in it (once).
            _ = Dispatcher.BeginInvoke(new Action(() => { if (!Welcome.Pending) WhatsNew.ShowIfNew(); }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            // New version? Check a little after start, then every 12 hours.
            var updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            updateTimer.Tick += async (_, _) =>
            {
                updateTimer.Interval = TimeSpan.FromHours(12);
                var release = await UpdateChecker.CheckAsync();
                if (release == null) return;
                _window?.ShowUpdate(release);
                // (Still here: it couldn't be downloaded now. Tried again in half an hour, not in 12 hours.)
                if (release.Forced) { await InstallForcedAsync(release); updateTimer.Interval = TimeSpan.FromMinutes(30); return; }
                _tray?.ShowBalloonTip(8000, Lang.T("Wibn: نسخة جديدة ") + release.Tag,
                    Lang.T("افتح Wibn عشان تحدّث أو تتجاهلها."), Forms.ToolTipIcon.Info);
            };
            updateTimer.Start();
            if (_tray != null) _tray.BalloonTipClicked += (_, _) => ShowWindow();
            BootProbe.Mark("OnStartup done");
        }

        /// <summary>The welcome closed (the features may be new): everything follows them, then the window opens on home.</summary>
        internal void AfterWelcome()
        {
            ApplyFeatures();
            _window?.FeaturesChanged();
            ShowWindow();
            _ = Features.DownloadMissingAsync();   // the extras of what was chosen (FFmpeg, yt-dlp)
        }

        /// <summary>Starts / stops the background parts to match the chosen features.</summary>
        public void ApplyFeatures(bool starting = false)
        {
            StartMenu.Apply();       // Wibn's Start menu, if chosen
            TaskbarHost.Apply();     // Wibn's taskbar, if chosen (or Windows' put back if Wibn closed with it on)
            DeskWidgets.Apply();     // the desktop widgets (after the taskbar: their grid stays above it)
            Island.Apply();          // the floating island at the top of the screen
            DesktopCorner.Apply();   // the desktop's tab on the left edge (with the widgets' feature)
            DesktopMenu.Apply();     // the desktop's right-click menu in Wibn's look
            if (starting) BootProbe.Mark("  Start menu");
            MemoryTrim.StartIdle();
            if (Features.IsOn("discord")) DiscordTrim.Apply();   // Discord's memory it doesn't use, while it's not in front  // memory nothing uses goes back to Windows now and then
            if (starting) BootProbe.Mark("  memory trim + Discord");
            VideoDownloader.Refresh();
            ScreenCapture.Refresh();  // its shortcuts, and the "last minute" recording if on
            if (starting) BootProbe.Mark("  video downloader + screen capture");
            Wallpapers.Refresh();     // its shortcut, and a video wallpaper back on the desktop
            if (starting) BootProbe.Mark("  wallpapers");

            if (Features.IsOn("lock") && FileLockShell.Enabled) FileLockShell.Register();  // keeps it pointing at this exe
            else FileLockShell.Unregister();
            if (starting) BootProbe.Mark("  file lock menu");

            if (Features.IsOn("downloads"))
            {
                DownloadsOrganizer.Start();  // only if automatic sorting is on
                DownloadsOrganizer.RegisterShell();
            }
            else
            {
                DownloadsOrganizer.Stop();
                DownloadsOrganizer.UnregisterShell();
            }
            if (starting) BootProbe.Mark("  downloads organizer");

            if (starting) GameBoost.RecoverAtStart(); else GameBoost.Refresh();   // game booster: watches for games
            if (starting) BootProbe.Mark("  reminders + game booster");

            DragSpaceHook.Refresh();  // Space / R / C while dragging a file → convert / resize / compress
            if (starting) BootProbe.Mark("  drag keys");
            WindowPin.Refresh();      // the pin button beside the windows' own buttons, if on
            FolderViews.Refresh();    // one view for every folder, if on
            if (starting) BootProbe.Mark("  window pin + folder views");
        }

        /// <summary>The installer of a new version was started: get out of its way.</summary>
        public void ExitForUpdate() => ExitApp();

        /// <summary>The user asked to close Wibn (the X's question, the side menu's "Close Wibn").</summary>
        public void ExitFromUser() => ExitApp();

        /// <summary>Windows is shutting down or signing out (the main window then closes without asking anything).</summary>
        public static bool IsSessionEnding { get; private set; }

        private bool _forcedInstalling;

        /// <summary>
        /// An urgent fix (see UpdateChecker.Release.Forced): downloaded and installed right away without asking; the
        /// installer starts Wibn again. If it can't be downloaded now, the update bar stays (without "ignore") and the
        /// next check tries again.
        /// </summary>
        private async Task InstallForcedAsync(UpdateChecker.Release release)
        {
            if (_forcedInstalling) return;
            _forcedInstalling = true;
            CrashLog.Note("forced update to " + release.Tag);
            _tray?.ShowBalloonTip(6000, Lang.T("Wibn: نسخة جديدة ") + release.Tag,
                Lang.T("تحديث مهم، يتثبّت الحين ويرجع Wibn يشتغل لحاله."), Forms.ToolTipIcon.Info);
            try
            {
                await UpdateChecker.InstallAsync(release, null, default);
                ExitForUpdate();
            }
            catch (Exception ex)
            {
                CrashLog.Write("forced update", ex);
                _forcedInstalling = false;
            }
        }

        /// <summary>A notification from the tray icon (any thread).</summary>
        internal static void Notify(string title, string text)
        {
            Current?.Dispatcher.InvokeAsync(() =>
                (Current as App)?._tray?.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None));
        }

        /// <summary>The tray icon's tooltip, e.g. a download's progress (null = normal; any thread).</summary>
        internal static void SetTrayText(string? text)
        {
            Current?.Dispatcher.InvokeAsync(() =>
            {
                if ((Current as App)?._tray is { } tray)
                    tray.Text = text == null ? "Wibn" : (text.Length > 63 ? text[..63] : text);
            });
        }

        /// <summary>The app's logo at the tray's size (falls back to the Windows one).</summary>
        private static System.Drawing.Icon LoadTrayIcon()
        {
            try
            {
                var res = GetResourceStream(new Uri("pack://application:,,,/app.ico"));
                if (res != null)
                    using (res.Stream)
                        return new System.Drawing.Icon(res.Stream, Forms.SystemInformation.SmallIconSize);
            }
            catch { }
            return System.Drawing.SystemIcons.Application;
        }

        // An invisible window the shortcuts are registered on.
        private void CreateMessageWindow()
        {
            var p = new HwndSourceParameters("WinPlusMessageWindow") { WindowStyle = 0 };
            _messageWindow = new HwndSource(p);

            // Custom keyboard shortcuts.
            HotkeyManager.ShowAppRequested += ShowWindow;
            if (Features.IsOn("hotkeys")) HotkeyManager.Init(_messageWindow);
            VideoDownloader.Init(_messageWindow);  // its shortcut (Ctrl+H), see ApplyFeatures
            ScreenCapture.Init(_messageWindow);    // the screen capture shortcuts
            Wallpapers.Init(_messageWindow);       // the wallpapers' shortcut
            DateConvert.Init(_messageWindow);      // a date's shortcut: Hijri <-> Gregorian (Ctrl+Alt+H)
            DesktopCorner.Init(_messageWindow);    // the desktop panel's shortcut (Ctrl+Alt+D)
        }

        /// <summary>Opens Wibn on a page (by its side-menu key, e.g. "video").</summary>
        internal void ShowPage(string key)
        {
            ShowWindow();
            _window?.OpenPage(key);
        }

        private void ShowWindow()
        {
            if (_window == null) return;
            // The very first time: "what do you want from Wibn?" first, then the window.
            if (Welcome.Pending) { Welcome.Open(null, _ => AfterWelcome()); return; }
            _window.Show();
            if (_window.WindowState == WindowState.Minimized)
                _window.WindowState = WindowState.Normal;
            _window.Activate();
        }

        /// <summary>Closes and starts again (e.g. after changing the language).</summary>
        public void RestartApp()
        {
            string? exe = Environment.ProcessPath;
            ExitApp();  // lets go of the single-instance lock first
            if (exe != null)
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true }); }
                catch (Exception ex) { CrashLog.Write("restart", ex); }
            }
        }

        private void ExitApp()
        {
            CrashLog.CleanExit();
            StartMenu.Stop();       // the Windows key opens Windows' Start again
            TaskbarHost.Stop();     // Windows' taskbar back
            DeskWidgets.Stop();
            Island.Stop();
            Relocker.LockAllNow();
            DragSpaceHook.Stop();
            FileUndo.FinishAll();
            ScreenCapture.StopAll();
            Wallpapers.Shutdown();  // the video leaves the desktop (Windows keeps a frame of it)
            GameBoost.Shutdown();   // services and apps back as they were
            WindowPin.Stop();       // the pin button goes (pinned windows stay pinned)
            DateConvert.Stop();

            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
            _messageWindow?.Dispose();
            _window?.CloseForReal();
            _singleInstance?.ReleaseMutex();
            Shutdown();
        }

        private static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle,
                                     (IntPtr)(-1), (IntPtr)(-1));
        }
    }
}
