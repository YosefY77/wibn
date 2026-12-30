using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinPlus
{
    /// <summary>
    /// One app on Wibn's taskbar: pinned, running, or both. Its windows come from ManagedShell's
    /// list of taskbar windows (the same rules Windows' taskbar uses); several windows of one app
    /// are one item, like on Windows' taskbar.
    /// </summary>
    internal sealed class TaskbarApp
    {
        /// <summary>How the app is recognized: its AppUserModelID (how Windows groups windows) and/or its program file.</summary>
        public string Aumid = "", Exe = "";
        /// <summary>Set when it's pinned (the stored pin).</summary>
        public string? Pin;
        /// <summary>ManagedShell's ApplicationWindow objects, in the order Windows lists them.</summary>
        public readonly List<object> Windows = new();

        public bool Running => Windows.Count > 0;

        public string Name
        {
            get
            {
                if (Windows.Count > 0 && TaskbarApps.Prop(Windows[0], "Title") is string t && t.Length > 0) return t;
                if (Exe.Length > 0)
                {
                    try
                    {
                        var info = FileVersionInfo.GetVersionInfo(Exe);
                        if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription!;
                    }
                    catch { }
                    return Path.GetFileNameWithoutExtension(Exe);
                }
                return Aumid;
            }
        }

        public bool Matches(string aumid, string exe) =>
            (Aumid.Length > 0 && aumid.Length > 0 && string.Equals(Aumid, aumid, StringComparison.OrdinalIgnoreCase)) ||
            (Exe.Length > 0 && exe.Length > 0 && string.Equals(Exe, exe, StringComparison.OrdinalIgnoreCase));

        /// <summary>Starts it (another window if it's already running).</summary>
        public void Launch()
        {
            try
            {
                if (Exe.Length > 0 && File.Exists(Exe))
                    Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(Exe) ?? "" })?.Dispose();
                else if (Aumid.Length > 0)
                    Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + Aumid) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { CrashLog.Write("taskbar launch " + Name, ex); }
        }
    }

    /// <summary>The apps on the taskbar (pinned first, then the other running ones) and the pins.</summary>
    internal static class TaskbarApps
    {
        /// <summary>The list changed (an app opened, closed, was pinned…). Always on the UI thread.</summary>
        public static event Action? Changed;
        /// <summary>A window's title or state changed (the buttons redraw their tooltip / attention mark).</summary>
        public static event Action? WindowUpdated;

        public static IReadOnlyList<TaskbarApp> Apps => _apps;
        private static List<TaskbarApp> _apps = new();
        private static INotifyCollectionChanged? _source;
        private static System.Collections.IEnumerable? _view;
        private static readonly HashSet<INotifyPropertyChanged> _watched = new();

        /// <summary>Starts following ManagedShell's window list.</summary>
        public static void Attach(System.Collections.IEnumerable groupedWindows)
        {
            Detach();
            _view = groupedWindows;
            _source = groupedWindows as INotifyCollectionChanged;
            if (_source != null) _source.CollectionChanged += OnWindowsChanged;
            if (!TaskbarSettings.PinsImported) ImportWindowsPins();
            Rebuild();
        }

        public static void Detach()
        {
            if (_source != null) _source.CollectionChanged -= OnWindowsChanged;
            _source = null;
            _view = null;
            foreach (var w in _watched) w.PropertyChanged -= OnWindowPropertyChanged;
            _watched.Clear();
            _apps = new List<TaskbarApp>();
        }

        private static void OnWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnUi(Rebuild);

        /// <summary>
        /// ManagedShell sends some changes from other threads (a window's icon is loaded on a
        /// background thread). The taskbars are UI, so every change is handed to the UI thread.
        /// </summary>
        private static void OnUi(Action action)
        {
            var ui = Application.Current?.Dispatcher;
            if (ui == null || ui.HasShutdownStarted) return;
            if (ui.CheckAccess()) action();
            else ui.BeginInvoke(action);
        }

        private static void OnWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is "Title" or "State" or "Icon") OnUi(() => WindowUpdated?.Invoke());
        }

        /// <summary>Puts the list together again from the pins and the open windows.</summary>
        public static void Rebuild()
        {
            var apps = new List<TaskbarApp>();
            foreach (var pin in TaskbarSettings.Pins)
            {
                var (aumid, exe) = SplitPin(pin);
                if (aumid.Length == 0 && exe.Length == 0) continue;
                apps.Add(new TaskbarApp { Aumid = aumid, Exe = exe, Pin = pin });
            }

            var seen = new HashSet<INotifyPropertyChanged>();
            if (_view != null)
            {
                foreach (var window in _view)
                {
                    if (window == null) continue;
                    var (aumid, exe) = Identify(window);
                    var app = apps.FirstOrDefault(a => a.Matches(aumid, exe));
                    if (app == null)
                    {
                        app = new TaskbarApp { Aumid = aumid, Exe = exe };
                        apps.Add(app);
                    }
                    else
                    {
                        // A pin made from a program file learns the app's ID, and the other way round.
                        if (app.Aumid.Length == 0) app.Aumid = aumid;
                        if (app.Exe.Length == 0) app.Exe = exe;
                    }
                    app.Windows.Add(window);
                    if (window is INotifyPropertyChanged npc)
                    {
                        seen.Add(npc);
                        if (_watched.Add(npc)) npc.PropertyChanged += OnWindowPropertyChanged;
                    }
                }
            }
            foreach (var gone in _watched.Where(w => !seen.Contains(w)).ToList())
            {
                gone.PropertyChanged -= OnWindowPropertyChanged;
                _watched.Remove(gone);
            }
            _apps = apps;
            Changed?.Invoke();
        }

        // ---- A window: which app, its handle -------------------------------------------------------

        /// <summary>A property of a ManagedShell object by name (read this way so a renamed member doesn't break the build).</summary>
        public static object? Prop(object o, string name)
        {
            try { return o.GetType().GetProperty(name)?.GetValue(o); }
            catch { return null; }
        }

        public static IntPtr HandleOf(object window) => Prop(window, "Handle") is IntPtr h ? h : IntPtr.Zero;

        /// <summary>The window's app: ManagedShell's AppUserModelID (it knows Store apps too), else the window's own, and its program file.</summary>
        public static (string aumid, string exe) Identify(object window)
        {
            IntPtr h = HandleOf(window);
            string aumid = Prop(window, "AppUserModelID") as string ?? "";
            if (aumid.Length == 0 && h != IntPtr.Zero) aumid = TaskbarNative.AumidOf(h) ?? "";
            string exe = Prop(window, "WinFileName") as string ?? "";
            if (exe.Length == 0 && h != IntPtr.Zero) exe = TaskbarNative.ExeOf(h) ?? "";
            // An ID that is just a file path is the program file, not a real ID.
            if (aumid.Length > 2 && aumid[1] == ':' ) { if (exe.Length == 0) exe = aumid; aumid = ""; }
            return (aumid, exe);
        }

        // ---- Pins ----------------------------------------------------------------------------------

        private static (string aumid, string exe) SplitPin(string pin)
        {
            int bar = pin.IndexOf('|');
            return bar < 0 ? ("", pin) : (pin[..bar], pin[(bar + 1)..]);
        }

        private static string MakePin(string aumid, string exe) => aumid + "|" + exe;

        public static void PinApp(TaskbarApp app)
        {
            if (app.Pin != null) return;
            var pins = TaskbarSettings.Pins;
            pins.Add(MakePin(app.Aumid, app.Exe));
            TaskbarSettings.Pins = pins;
            Rebuild();
        }

        public static void UnpinApp(TaskbarApp app)
        {
            if (app.Pin == null) return;
            var pins = TaskbarSettings.Pins;
            pins.Remove(app.Pin);
            TaskbarSettings.Pins = pins;
            Rebuild();
        }

        /// <summary>Moves a pinned app to another place among the pins.</summary>
        public static void MovePin(TaskbarApp app, int toIndex)
        {
            if (app.Pin == null) return;
            var pins = TaskbarSettings.Pins;
            if (!pins.Remove(app.Pin)) return;
            pins.Insert(Math.Clamp(toIndex, 0, pins.Count), app.Pin);
            TaskbarSettings.Pins = pins;
            Rebuild();
        }

        /// <summary>Once: the apps pinned to Windows' own taskbar become Wibn's pins (from their shortcuts).</summary>
        private static void ImportWindowsPins()
        {
            var pins = new List<string>();
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                if (Directory.Exists(folder))
                {
                    foreach (var lnk in Directory.GetFiles(folder, "*.lnk").OrderBy(File.GetCreationTimeUtc))
                    {
                        var (target, aumid) = ShortcutInfo.Read(lnk);
                        if (string.IsNullOrEmpty(target) && string.IsNullOrEmpty(aumid)) continue;
                        if (target.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase) && aumid.Length == 0) aumid = "Microsoft.Windows.Explorer";
                        string pin = MakePin(aumid, target);
                        if (!pins.Contains(pin)) pins.Add(pin);
                    }
                }
            }
            catch (Exception ex) { CrashLog.Write("taskbar pins import", ex); }
            TaskbarSettings.Pins = pins;
            TaskbarSettings.PinsImported = true;
        }

        // ---- Icons of apps that aren't running ------------------------------------------------------

        private static readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The app's icon when it has no window to take one from.</summary>
        public static void IconOf(TaskbarApp app, Action<ImageSource?> done)
        {
            if (app.Exe.Length > 0 && File.Exists(app.Exe))
            {
                if (!_icons.TryGetValue(app.Exe, out var icon))
                {
                    icon = ExeIcon(app.Exe);
                    _icons[app.Exe] = icon;
                }
                done(icon);
            }
            else if (app.Aumid.Length > 0)
            {
                StartMenu.Icon(@"shell:AppsFolder\" + app.Aumid, img => Application.Current?.Dispatcher.BeginInvoke(new Action(() => done(img))));
            }
            else done(null);
        }

        private static ImageSource? ExeIcon(string exe)
        {
            try
            {
                var info = new SHFILEINFO();
                // The big (32 px) shell icon, as File Explorer shows it.
                if (SHGetFileInfo(exe, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 /* SHGFI_ICON */) == IntPtr.Zero || info.hIcon == IntPtr.Zero)
                    return null;
                try
                {
                    var img = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    img.Freeze();
                    return img;
                }
                finally { DestroyIcon(info.hIcon); }
            }
            catch { return null; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    }

    /// <summary>Reads a shortcut (.lnk): the program it opens and the AppUserModelID it gives it.</summary>
    internal static class ShortcutInfo
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int max, IntPtr findData, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid clsid);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint count);
            int GetAt(uint index, out PROPERTYKEY key);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            int Commit();
        }

        [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr pointer;
            [FieldOffset(16)] public IntPtr pad;
        }

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

        public static (string target, string aumid) Read(string lnk)
        {
            object? link = null;
            try
            {
                link = new ShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new System.Text.StringBuilder(1024);
                ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string target = sb.ToString();
                string aumid = "";
                if (link is IPropertyStore store)
                {
                    var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                    if (store.GetValue(ref key, out var value) == 0)
                    {
                        try { if (value.vt == 31) aumid = Marshal.PtrToStringUni(value.pointer) ?? ""; }
                        finally { PropVariantClear(ref value); }
                    }
                }
                return (target, aumid);
            }
            catch { return ("", ""); }
            finally { if (link != null) Marshal.ReleaseComObject(link); }
        }
    }
}
