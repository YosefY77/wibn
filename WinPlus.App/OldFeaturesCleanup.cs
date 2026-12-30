using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Wibn's own taskbar, the taskbar add-on (TaskbarTap, inside explorer), the info bars, the widgets and the
    /// liquid glass were taken out. Once, on the first start after that, Windows is put back the way it is without
    /// them: Windows' taskbars showing, the screens' work areas as they were, and the add-on (still loaded in
    /// explorer until it restarts) switched off, so the taskbar's own color and look come back right away.
    /// </summary>
    internal static class OldFeaturesCleanup
    {
        private const string DoneKey = @"Software\WinPlus\Cleanup";
        private const string DoneValue = "TaskbarWidgetsGlassRemoved";

        public static void RunOnce()
        {
            try
            {
                using (var done = Registry.CurrentUser.OpenSubKey(DoneKey))
                    if (done?.GetValue(DoneValue) is int v && v == 1) return;

                // The add-on in explorer watches this key: "app not running" makes it undo all it changed.
                using (var tap = Registry.CurrentUser.CreateSubKey(@"Software\WinPlus\TaskbarScroll"))
                {
                    tap.SetValue("AppActive", 0, RegistryValueKind.DWord);
                    tap.SetValue("Realign", Environment.TickCount & 0x7FFFFFFF, RegistryValueKind.DWord);
                }

                RestoreWorkAreas();
                ShowWindowsTaskbars();

                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\WinPlus\CustomTaskbar"))
                    k.SetValue("Active", 0, RegistryValueKind.DWord);
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\WinPlus\TaskbarScroll"))
                    k.SetValue("AutoHideActive", 0, RegistryValueKind.DWord);
                using (var done = Registry.CurrentUser.CreateSubKey(DoneKey))
                    done.SetValue(DoneValue, 1, RegistryValueKind.DWord);
                CrashLog.Note("old taskbar / widgets / glass: Windows put back as it was");
            }
            catch (Exception ex) { CrashLog.Write("old features cleanup", ex); }
        }

        /// <summary>The work areas Wibn's taskbar had changed (kept under CustomTaskbar\WorkAreas) set back.</summary>
        private static void RestoreWorkAreas()
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\WinPlus\CustomTaskbar", writable: true);
            if (k?.GetValue("WorkAreas") is not string[] saved || saved.Length == 0) return;
            foreach (var v in saved)
            {
                var p = v.Split(',');
                if (p.Length == 4 && int.TryParse(p[0], out int l) && int.TryParse(p[1], out int t) && int.TryParse(p[2], out int r) && int.TryParse(p[3], out int b))
                {
                    var rect = new RECT { Left = l, Top = t, Right = r, Bottom = b };
                    SystemParametersInfo(SPI_SETWORKAREA, 0, ref rect, SPIF_SENDCHANGE);
                }
            }
            k.SetValue("WorkAreas", Array.Empty<string>(), RegistryValueKind.MultiString);
        }

        /// <summary>Windows' taskbars (hidden by Wibn's taskbar or by "hide in full screen") showing again.</summary>
        private static void ShowWindowsTaskbars()
        {
            IntPtr main = FindWindow("Shell_TrayWnd", null);
            if (main != IntPtr.Zero) ShowWindow(main, SW_SHOWNA);
            IntPtr h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) ShowWindow(h, SW_SHOWNA);
            // Explorer works the work areas out again once its taskbars show.
            SendMessageTimeout((IntPtr)0xFFFF, 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "TraySettings", 0x0002 /* ABORTIFHUNG */, 1000, out _);
        }

        private const int SW_SHOWNA = 8;
        private const uint SPI_SETWORKAREA = 0x002F, SPIF_SENDCHANGE = 0x02;

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref RECT rect, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
    }
}
