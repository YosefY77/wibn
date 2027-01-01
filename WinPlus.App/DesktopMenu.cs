using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// The desktop's right-click menu in Wibn's look (its color, see-through amount and blur), with Windows' own
    /// commands in it. Windows draws its menu inside Explorer, where Wibn can't change how it looks, so Wibn shows
    /// its own: a right-click on an empty part of the desktop is kept from Explorer (a low-level mouse hook: the only
    /// way to stop Windows' menu from opening), and Wibn asks the desktop's own view for the same menu (the view's
    /// background menu: View, Sort by, Refresh, New, Display settings…), reads it and draws it. A command picked is
    /// run by that same menu, so it does exactly what Windows' menu does. A right-click on an icon goes on to
    /// Windows as it was (its menu is the file's own).
    /// </summary>
    internal static class DesktopMenu
    {
        private const string Key = @"Software\WinPlus\DesktopMenu";
        private static readonly IntPtr Ours = new(0x57494231);   // "WIB1": a right-click Wibn sends on to Windows itself

        public static bool Enabled
        {
            get { try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("Enabled") is not int v || v != 0; } catch { return true; } }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Enabled", value ? 1 : 0, RegistryValueKind.DWord);
                Apply();
            }
        }

        public static void Apply()
        {
            if (Enabled) Start(); else Stop();
        }

        // ---- The mouse: right-clicks on the desktop ---------------------------------------------------------------

        private static Thread? _thread;
        private static uint _threadId;
        private static HookProc? _proc;   // kept alive: Windows calls it
        private static bool _kept;        // the button went down on the desktop and was kept from Explorer
        private static POINT _downAt;

        private static void Start()
        {
            if (_thread != null) return;
            var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                _proc = Proc;
                IntPtr hook = SetWindowsHookEx(14 /* WH_MOUSE_LL */, _proc, GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) CrashLog.Write("desktop menu", new System.ComponentModel.Win32Exception());
                else TaskbarDiag.Log("desktop menu: watching right-clicks on the desktop");
                ready.Set();
                while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
                if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            }) { IsBackground = true, Name = "Wibn desktop menu" };
            _thread.Start();
            ready.Wait(1000);
        }

        private static void Stop()
        {
            if (_thread == null) return;
            PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            _thread = null;
        }

        // Quick: only a look at the window under the mouse (the hook has to answer at once).
        private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int msg = (int)wParam;
                if (msg is 0x0204 /* WM_RBUTTONDOWN */ or 0x0205 /* WM_RBUTTONUP */)
                {
                    var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (info.extraInfo != Ours)
                    {
                        if (msg == 0x0204 && IsDesktopList(WindowFromPoint(info.pt)))
                        {
                            _kept = true;
                            _downAt = info.pt;
                            return (IntPtr)1;   // kept from Explorer
                        }
                        if (msg == 0x0205 && _kept)
                        {
                            _kept = false;
                            var at = _downAt;
                            Application.Current?.Dispatcher.BeginInvoke(() => Clicked(at));
                            return (IntPtr)1;
                        }
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        /// <summary>
        /// The desktop: its view (SHELLDLL_DefView, in Progman or a WorkerW) or the icon list in it. The log showed the
        /// click landing on the view itself on this Windows (26300: no list window under an empty spot), so the list
        /// alone wasn't enough.
        /// </summary>
        private static bool IsDesktopList(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            string cls = ClassOf(hwnd);
            IntPtr view = cls == "SHELLDLL_DefView" ? hwnd
                        : cls is "SysListView32" or "DirectUIHWND" && ClassOf(GetParent(hwnd)) == "SHELLDLL_DefView" ? GetParent(hwnd)
                        : IntPtr.Zero;
            if (view == IntPtr.Zero) return false;
            string top = ClassOf(GetParent(view));
            return top is "Progman" or "WorkerW";
        }

        private static string ClassOf(IntPtr hwnd)
        {
            var sb = new System.Text.StringBuilder(64);
            return hwnd != IntPtr.Zero && GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        /// <summary>The right-click ended: on an icon, it goes on to Windows; on an empty part, Wibn's menu.</summary>
        private static async void Clicked(POINT at)
        {
            bool onIcon = await Task.Run(() => OnIcon(at));
            if (onIcon) { SendRightClick(); return; }
            try { Show(at); }
            catch (Exception ex)
            {
                // Couldn't read the desktop's menu: Windows' own, as if Wibn had never kept the click.
                CrashLog.Write("desktop menu", ex);
                SendRightClick();
            }
        }

        /// <summary>Whether an icon is under that point (UI Automation: the desktop list tells what's at a point).</summary>
        private static bool OnIcon(POINT at)
        {
            try
            {
                var e = AutomationElement.FromPoint(new Point(at.X, at.Y));
                for (int i = 0; i < 3 && e != null; i++)   // the item, or a part of it (its name, its picture)
                {
                    var type = e.Current.ControlType;
                    if (type == ControlType.ListItem) return true;
                    if (type == ControlType.List || type == ControlType.Pane || type == ControlType.Window) return false;
                    e = TreeWalker.RawViewWalker.GetParent(e);
                }
            }
            catch { }
            return false;
        }

        /// <summary>The right-click again, marked as Wibn's, so the hook lets it go to Windows.</summary>
        private static void SendRightClick()
        {
            var inputs = new INPUT[2];
            inputs[0].type = 0; inputs[0].mi.dwFlags = 0x0008 /* RIGHTDOWN */; inputs[0].mi.dwExtraInfo = Ours;
            inputs[1].type = 0; inputs[1].mi.dwFlags = 0x0010 /* RIGHTUP */; inputs[1].mi.dwExtraInfo = Ours;
            SendInput(2, inputs, Marshal.SizeOf<INPUT>());
        }

        // ---- The menu: the desktop view's own ----------------------------------------------------------------------

        private const uint FirstId = 1, LastId = 0x7FFF;
        private static Session? _session;

        /// <summary>A menu being shown: Windows' menu object and its items (released when it closes).</summary>
        internal sealed class Session
        {
            public IContextMenu Menu = null!;
            public IContextMenu3? Menu3;
            public IntPtr HMenu;
            public IntPtr ViewWindow;
            public POINT At;

            /// <summary>The items of a menu (a submenu is filled in by its handler first, as Windows does when it opens).</summary>
            public List<Item> Read(IntPtr hmenu, bool sub, int index)
            {
                if (sub && Menu3 != null)
                {
                    try { Menu3.HandleMenuMsg2(0x0117 /* WM_INITMENUPOPUP */, hmenu, (IntPtr)index, out _); } catch { }
                }
                var list = new List<Item>();
                int subs = 0;   // submenus so far, in the menu itself (the desktop's: View first, Sort by second)
                int n = GetMenuItemCount(hmenu);
                for (int i = 0; i < n; i++)
                {
                    var mii = new MENUITEMINFO { cbSize = (uint)Marshal.SizeOf<MENUITEMINFO>(), fMask = 0x1 | 0x2 | 0x4 | 0x40 | 0x80 | 0x100 /* STATE ID SUBMENU STRING BITMAP FTYPE */ };
                    var text = new char[512];
                    var handle = GCHandle.Alloc(text, GCHandleType.Pinned);
                    try
                    {
                        mii.dwTypeData = handle.AddrOfPinnedObject();
                        mii.cch = (uint)text.Length;
                        if (!GetMenuItemInfo(hmenu, (uint)i, true, ref mii)) continue;
                        if ((mii.fType & 0x800 /* MFT_SEPARATOR */) != 0) { list.Add(new Item { Separator = true }); continue; }
                        string s = new string(text, 0, (int)Math.Min(mii.cch, (uint)text.Length));
                        if (s.Length == 0) continue;   // drawn by its own code (no words to show)
                        var item = new Item
                        {
                            Id = mii.wID, Sub = mii.hSubMenu, Index = i,
                            Disabled = (mii.fState & 0x3 /* MFS_DISABLED | MFS_GRAYED */) != 0,
                            Checked = (mii.fState & 0x8 /* MFS_CHECKED */) != 0,
                            Radio = (mii.fType & 0x200 /* MFT_RADIOCHECK */) != 0,
                            Default = (mii.fState & 0x1000 /* MFS_DEFAULT */) != 0,
                            // (No picture: the menu's pictures are Explorer's, made in its process, and a picture is
                            // Windows' object of the process that made it: Wibn can't read them. The icons are Wibn's own.)
                            SubOrder = mii.hSubMenu != IntPtr.Zero && !sub ? subs++ : -1,
                        };
                        int tab = s.IndexOf('\t');
                        if (tab >= 0) { item.Keys = s[(tab + 1)..]; s = s[..tab]; }
                        item.Text = Plain(s);
                        if (mii.hSubMenu == IntPtr.Zero) item.Verb = VerbOf(mii.wID);
                        list.Add(item);
                    }
                    finally { handle.Free(); }
                }
                // No separator first, last or twice in a row (items drawn by their own code are left out).
                var clean = new List<Item>();
                foreach (var it in list)
                {
                    if (it.Separator && (clean.Count == 0 || clean[^1].Separator)) continue;
                    clean.Add(it);
                }
                while (clean.Count > 0 && clean[^1].Separator) clean.RemoveAt(clean.Count - 1);
                return clean;
            }

            private string VerbOf(uint id)
            {
                if (id < FirstId || id > LastId) return "";
                var sb = new System.Text.StringBuilder(128);
                try { return Menu.GetCommandString((UIntPtr)(id - FirstId), 0x4 /* GCS_VERBW */, IntPtr.Zero, sb, sb.Capacity) == 0 ? sb.ToString() : ""; }
                catch { return ""; }
            }

            /// <summary>Runs a command (as Windows' menu would), then lets the menu go.</summary>
            public void Run(Item item)
            {
                try
                {
                    // The desktop gets the keyboard first: "New folder" then names it right there.
                    SetForegroundWindow(GetAncestor(ViewWindow, 2 /* GA_ROOT */));
                    var info = new CMINVOKECOMMANDINFOEX
                    {
                        cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                        fMask = 0x4000 /* CMIC_MASK_UNICODE */ | 0x20000000 /* CMIC_MASK_PTINVOKE */,
                        hwnd = ViewWindow,
                        lpVerb = (IntPtr)(item.Id - FirstId), lpVerbW = (IntPtr)(item.Id - FirstId),
                        nShow = 1 /* SW_SHOWNORMAL */,
                        ptInvoke = At,
                    };
                    int hr = Menu.InvokeCommand(ref info);
                    if (hr != 0) CrashLog.Write("desktop menu", new COMException($"\"{item.Text}\" ({item.Verb})", hr));
                }
                catch (Exception ex) { CrashLog.Write("desktop menu", ex); }
                finally { End(); }
            }

            public void End()
            {
                if (_session == this) _session = null;
                if (HMenu != IntPtr.Zero) { DestroyMenu(HMenu); HMenu = IntPtr.Zero; }
                try { Marshal.FinalReleaseComObject(Menu); } catch { }
            }
        }

        internal sealed class Item
        {
            public string Text = "", Keys = "", Verb = "";
            public uint Id;
            public IntPtr Sub;
            public int Index;
            public bool Separator, Disabled, Checked, Radio, Default;
            public int SubOrder = -1;   // which submenu of the menu itself it is (0: View, 1: Sort by), or -1
        }

        /// <summary>"&amp;View" → "View" (and "&amp;&amp;" → "&amp;").</summary>
        private static string Plain(string s) => s.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&");

        private static void Show(POINT at)
        {
            _session?.End();
            var session = new Session { At = at };
            session.ViewWindow = ViewOfDesktop(out var menuObject);
            session.Menu = menuObject;
            session.Menu3 = menuObject as IContextMenu3;
            session.HMenu = CreatePopupMenu();
            int hr = session.Menu.QueryContextMenu(session.HMenu, 0, FirstId, LastId, 0 /* CMF_NORMAL */);
            if (hr < 0) { session.End(); throw new COMException("QueryContextMenu", hr); }
            var items = session.Read(session.HMenu, false, 0);
            if (items.Count == 0) { session.End(); throw new InvalidOperationException("the desktop's menu is empty"); }
            _session = session;
            DesktopMenuWindow.Open(session, items, at);
        }

        /// <summary>The desktop's view (Explorer's, through the shell windows list) and its background menu.</summary>
        private static IntPtr ViewOfDesktop(out IContextMenu menu)
        {
            var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
            try
            {
                object loc = 0 /* CSIDL_DESKTOP */; object? root = null;
                object disp = windows.FindWindowSW(ref loc, ref root, 8 /* SWC_DESKTOP */, out _, 1 /* SWFO_NEEDDISPATCH */)
                              ?? throw new InvalidOperationException("no desktop window");
                var provider = (IServiceProvider)disp;
                Guid sid = new("4C96BE40-915C-11CF-99D3-00AA004AE837") /* SID_STopLevelBrowser */, iid = typeof(IShellBrowser).GUID;
                Marshal.ThrowExceptionForHR(provider.QueryService(ref sid, ref iid, out IntPtr browserPtr));
                var browser = (IShellBrowser)Marshal.GetObjectForIUnknown(browserPtr);
                Marshal.Release(browserPtr);
                Marshal.ThrowExceptionForHR(browser.QueryActiveShellView(out IShellView view));
                Guid cm = typeof(IContextMenu).GUID;
                Marshal.ThrowExceptionForHR(view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref cm, out IntPtr menuPtr));
                menu = (IContextMenu)Marshal.GetObjectForIUnknown(menuPtr);
                Marshal.Release(menuPtr);
                view.GetWindow(out IntPtr hwnd);
                return hwnd;
            }
            finally { Marshal.FinalReleaseComObject(windows); }
        }

        // ---- COM -------------------------------------------------------------------------------------------------------

        // Dual (IDispatch, then its own calls in this order); only FindWindowSW is used, the others keep their places.
        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IShellWindows
        {
            int Count { get; }
            void Item(); void _NewEnum(); void Register(); void RegisterPending(); void Revoke(); void OnNavigate(); void OnActivated();
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object? FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object pvarLoc, [MarshalAs(UnmanagedType.Struct)] ref object? pvarLocRoot, int swClass, out int pHWND, int swfwOptions);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr obj);
        }

        // Only the calls used are real; the others keep their places in the table.
        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB(); void SetStatusTextSB();
            void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject(); void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
            [PreserveSig] int QueryActiveShellView(out IShellView view);
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            [PreserveSig] int GetWindow(out IntPtr hwnd);
            void ContextSensitiveHelp(); void TranslateAccelerator(); void EnableModeless(); void UIActivate(); void Refresh(); void CreateViewWindow();
            void DestroyViewWindow(); void GetCurrentInfo(); void AddPropertySheetPages(); void SaveViewState(); void SelectItem();
            [PreserveSig] int GetItemObject(uint item, ref Guid riid, out IntPtr obj);
        }

        [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, [MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int cch);
        }

        [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IContextMenu3
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, [MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int cch);
            [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct CMINVOKECOMMANDINFOEX
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            [MarshalAs(UnmanagedType.LPStr)] public string? lpParameters;
            [MarshalAs(UnmanagedType.LPStr)] public string? lpDirectory;
            public int nShow;
            public uint dwHotKey;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.LPStr)] public string? lpTitle;
            public IntPtr lpVerbW;
            public string? lpParametersW;
            public string? lpDirectoryW;
            public string? lpTitleW;
            public POINT ptInvoke;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MENUITEMINFO
        {
            public uint cbSize, fMask, fType, fState, wID;
            public IntPtr hSubMenu, hbmpChecked, hbmpUnchecked, dwItemData, dwTypeData;
            public uint cch;
            public IntPtr hbmpItem;
        }

        [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; }

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hmenu);
        [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr hmenu);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMenuItemInfo(IntPtr hmenu, uint item, bool byPosition, ref MENUITEMINFO info);
    }
}
