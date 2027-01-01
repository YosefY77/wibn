using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinPlus
{
    /// <summary>
    /// Tells when the keyboard language changes, in any app.
    ///
    /// With one input language for all apps (Windows' default), Windows sends nothing a program outside
    /// the app can hear when you switch (Alt+Shift, Win+Space): no shell message, no WinEvent, and Wibn's
    /// own windows aren't told either (seen in the log). What does hear it is Windows' language bar service
    /// (Text Services Framework, the part that keeps the language of every app): its language bar manager
    /// tells a listener when an app's language bar items change (the language is one of them) and when the
    /// keyboard goes to another app. That's what this listens to.
    /// </summary>
    internal static class TaskbarLanguage
    {
        /// <summary>The language may have changed (in this thread, or 0 when not known). On the UI thread.</summary>
        public static event Action<uint>? Changed;

        /// <summary>The language the taskbar shows now ("ARA", "ENG"…) and its name; told when it changes (the island shows it too).</summary>
        public static string Shown { get; private set; } = "";
        public static string ShownName { get; private set; } = "";
        public static event Action? ShownChanged;

        public static void SetShown(string text, string name)
        {
            if (text == Shown && name == ShownName) return;
            Shown = text; ShownName = name;
            ShownChanged?.Invoke();
        }

        private static ITfLangBarMgr? _manager;
        private static LanguageBarSink? _sink;
        private static uint _cookie;
        private static int _users, _told;

        public static void Start()
        {
            if (_users++ > 0) return;
            try
            {
                _manager = (ITfLangBarMgr)new LangBarMgr();
                _sink = new LanguageBarSink();
                int hr = _manager.AdviseEventSink(_sink, IntPtr.Zero, 0, out _cookie);
                TaskbarDiag.Log(hr == 0 ? "language: listening to Windows' language bar service" : $"language: language bar service refused ({hr:X8})");
            }
            catch (Exception ex)
            {
                CrashLog.Write("taskbar language", ex);
                _manager = null;
            }
            StartShortcutWatch();
        }

        public static void Stop()
        {
            if (--_users > 0) return;
            _users = 0;
            StopShortcutWatch();
            try { if (_manager != null && _cookie != 0) _manager.UnadviseEventSink(_cookie); } catch { }
            if (_manager != null) Marshal.ReleaseComObject(_manager);
            _manager = null;
            _sink = null;
            _cookie = 0;
        }

        /// <summary>The language the service says this thread types in (0 if it doesn't know).</summary>
        public static ushort LanguageOf(uint thread)
        {
            if (_manager == null || thread == 0) return 0;
            try
            {
                if (_manager.GetInputProcessorProfiles(thread, out var profiles, out _) != 0 || profiles == null) return 0;
                try { return profiles.GetCurrentLanguage(out ushort lang) == 0 ? lang : (ushort)0; }
                finally { Marshal.ReleaseComObject(profiles); }
            }
            catch { return 0; }
        }

        // ---- The language shortcuts ---------------------------------------------------------------------
        // Windows doesn't tell other programs when the language changes (see above), so Wibn looks when you
        // press a language shortcut: Alt+Shift, Ctrl+Shift or Win+Space. It listens only for those keys going
        // up (Shift, Alt, Ctrl, the Windows key, Space): which keys, nothing typed is kept or looked at.
        // The listening runs on a thread of its own, so typing never waits on Wibn's windows.

        private static Thread? _hookThread;
        private static uint _hookThreadId;
        private static bool _alt, _ctrl, _shift, _win, _combo;
        private static LowLevelKeyboardProc? _hookProc;   // kept alive while Windows calls it

        private static void StartShortcutWatch()
        {
            if (_hookThread != null) return;
            _hookThread = new Thread(() =>
            {
                _hookThreadId = GetCurrentThreadId();
                _hookProc = OnKey;
                IntPtr hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _hookProc, GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) { TaskbarDiag.Log("language: couldn't listen for its shortcuts"); return; }
                TaskbarDiag.Log("language: listening for its shortcuts");
                while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0) { }   // Windows calls OnKey from this loop
                UnhookWindowsHookEx(hook);
            })
            { IsBackground = true, Name = "Wibn language shortcuts" };
            _hookThread.Start();
        }

        private static void StopShortcutWatch()
        {
            if (_hookThread == null) return;
            if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            _hookThread = null;
            _hookThreadId = 0;
        }

        private static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int msg = wParam.ToInt32();
                bool down = msg is 0x0100 or 0x0104;   // WM_KEYDOWN, WM_SYSKEYDOWN
                bool up = msg is 0x0101 or 0x0105;     // WM_KEYUP, WM_SYSKEYUP
                int vk = Marshal.ReadInt32(lParam);    // KBDLLHOOKSTRUCT.vkCode
                switch (vk)
                {
                    case 0x10 or 0xA0 or 0xA1: if (down) { if (_alt || _ctrl) _combo = true; _shift = true; } else if (up) _shift = false; break;
                    case 0x12 or 0xA4 or 0xA5: if (down) { if (_shift) _combo = true; _alt = true; } else if (up) _alt = false; break;
                    case 0x11 or 0xA2 or 0xA3: if (down) { if (_shift) _combo = true; _ctrl = true; } else if (up) _ctrl = false; break;
                    case 0x5B or 0x5C: if (down) _win = true; else if (up) _win = false; break;
                    case 0x20: if (down && _win) _combo = true; break;
                }
                // The language switches when the shortcut's keys are let go: then look.
                if (up && _combo && !_alt && !_ctrl && !_shift && !_win)
                {
                    _combo = false;
                    Raise(0, "language shortcut");
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

        internal static void Raise(uint thread, string why)
        {
            if (_told++ < 40) TaskbarDiag.Log($"language: told by the language bar service ({why}, thread {thread})");
            var ui = System.Windows.Application.Current?.Dispatcher;
            if (ui == null) return;
            ui.BeginInvoke(new Action(() => Changed?.Invoke(thread)));
        }
    }

    /// <summary>Hears Windows' language bar service (public so COM can call it).</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class LanguageBarSink : ITfLangBarEventSink
    {
        public int OnSetFocus(uint threadId) { TaskbarLanguage.Raise(threadId, "keyboard went to another app"); return 0; }
        public int OnThreadTerminate(uint threadId) => 0;
        public int OnThreadItemChange(uint threadId) { TaskbarLanguage.Raise(threadId, "an app's language items changed"); return 0; }
        public int OnModalInput(uint threadId, uint msg, IntPtr wParam, IntPtr lParam) => 0;
        public int ShowFloating(uint flags) => 0;
        public int GetItemFloatingRect(uint threadId, ref Guid item, out LanguageBarRect rect) { rect = default; return unchecked((int)0x80004001); /* E_NOTIMPL */ }
    }


    // ---- Text Services Framework (msctf) -------------------------------------------------------------

    [ComImport, Guid("ebb08c45-6c4a-4fdc-ae53-4eb8c4c7db8e")]
    public class LangBarMgr { }

    [ComVisible(true), ComImport, Guid("87955690-e627-11d2-8ddb-00105a2799b5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ITfLangBarMgr
    {
        [PreserveSig] int AdviseEventSink(ITfLangBarEventSink sink, IntPtr hwnd, uint flags, out uint cookie);
        [PreserveSig] int UnadviseEventSink(uint cookie);
        [PreserveSig] int GetThreadMarshalInterface(uint threadId, uint type, ref Guid riid, out IntPtr unk);
        [PreserveSig] int GetThreadLangBarItemMgr(uint threadId, out IntPtr itemMgr, out uint threadIdOut);
        [PreserveSig] int GetInputProcessorProfiles(uint threadId, out ITfInputProcessorProfiles profiles, out uint threadIdOut);
        [PreserveSig] int RestoreLastFocus(out uint threadId, [MarshalAs(UnmanagedType.Bool)] bool prev);
        [PreserveSig] int SetModalInput(ITfLangBarEventSink sink, uint threadId, uint flags);
        [PreserveSig] int ShowFloating(uint flags);
        [PreserveSig] int GetShowFloatingStatus(out uint flags);
    }

    [ComVisible(true), ComImport, Guid("18a4e900-e0ae-11d2-afdd-00105a2799b5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ITfLangBarEventSink
    {
        [PreserveSig] int OnSetFocus(uint threadId);
        [PreserveSig] int OnThreadTerminate(uint threadId);
        [PreserveSig] int OnThreadItemChange(uint threadId);
        [PreserveSig] int OnModalInput(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int ShowFloating(uint flags);
        [PreserveSig] int GetItemFloatingRect(uint threadId, ref Guid item, out LanguageBarRect rect);
    }

    [ComVisible(true), ComImport, Guid("1f02b6c5-7842-4ee6-8a0b-9a24183a95ca"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ITfInputProcessorProfiles
    {
        [PreserveSig] int Register(ref Guid clsid);
        [PreserveSig] int Unregister(ref Guid clsid);
        [PreserveSig] int AddLanguageProfile(ref Guid clsid, ushort langid, ref Guid profile, IntPtr desc, uint cchDesc, IntPtr iconFile, uint cchFile, uint iconIndex);
        [PreserveSig] int RemoveLanguageProfile(ref Guid clsid, ushort langid, ref Guid profile);
        [PreserveSig] int EnumInputProcessorInfo(out IntPtr enumGuid);
        [PreserveSig] int GetDefaultLanguageProfile(ushort langid, ref Guid catid, out Guid clsid, out Guid profile);
        [PreserveSig] int SetDefaultLanguageProfile(ushort langid, ref Guid clsid, ref Guid profile);
        [PreserveSig] int ActivateLanguageProfile(ref Guid clsid, ushort langid, ref Guid profile);
        [PreserveSig] int GetActiveLanguageProfile(ref Guid clsid, out ushort langid, out Guid profile);
        [PreserveSig] int GetLanguageProfileDescription(ref Guid clsid, ushort langid, ref Guid profile, out IntPtr desc);
        [PreserveSig] int GetCurrentLanguage(out ushort langid);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LanguageBarRect { public int Left, Top, Right, Bottom; }
}
