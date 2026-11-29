using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Opens apps, files and links the way the Windows desktop does: Explorer starts them, not Wibn.
    /// When Wibn started them itself they became its child processes, so Task Manager put them (Photoshop,
    /// games, browsers...) under Wibn's entry and added their memory to Wibn's total.
    /// Falls back to a normal start if Explorer can't be asked (not running, or the call failed).
    /// </summary>
    internal static class ShellLauncher
    {
        /// <summary>Opens <paramref name="target"/> (an exe, a file, a folder, a link or a shell: path).
        /// Throws like <see cref="Process.Start(ProcessStartInfo)"/> only when the fallback start fails.</summary>
        public static void Open(string target, string? args = null, string? workingDir = null)
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            // Explorer never says when it can't open something (it shows its own error box), so only what
            // is surely there goes through it. Anything else is started here, which throws when it's missing,
            // so callers' fallbacks (wt.exe → powershell, "not found" messages) still work.
            if (Resolves(target) && ViaExplorer(target, args, workingDir)) return;

            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
            if (!string.IsNullOrEmpty(workingDir)) psi.WorkingDirectory = workingDir;
            Process.Start(psi)?.Dispose();
        }

        /// <summary>Is it surely there: a link or shell: path, an existing file or folder, or an exe Windows can find by name?</summary>
        private static bool Resolves(string target)
        {
            try
            {
                string t = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
                // A link or a protocol (https:, mailto:, shell:, ms-settings:...): not a drive letter (C:\).
                int colon = t.IndexOf(':'), slash = t.IndexOfAny(new[] { '\\', '/' });
                if (colon > 1 && (slash < 0 || slash > colon)) return true;
                if (File.Exists(t) || Directory.Exists(t)) return true;
                if (t.IndexOfAny(new[] { '\\', '/' }) >= 0) return false;   // a path that isn't there
                // A bare name (wt.exe, notepad): on the PATH, or registered under App Paths.
                var buf = new StringBuilder(1024);
                if (SearchPath(null, t, Path.HasExtension(t) ? null : ".exe", buf.Capacity, buf, IntPtr.Zero) > 0) return true;
                string name = Path.HasExtension(t) ? t : t + ".exe";
                foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                {
                    using var k = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name);
                    if (k?.GetValue(null) is string p && File.Exists(Environment.ExpandEnvironmentVariables(p.Trim('"')))) return true;
                }
                return false;
            }
            catch { return false; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int SearchPath(string? path, string fileName, string? extension, int bufferLength, StringBuilder buffer, IntPtr filePart);

        /// <summary>Asks the desktop's Explorer window to run it (IShellDispatch2.ShellExecute).</summary>
        private static bool ViaExplorer(string target, string? args, string? workingDir)
        {
            object? windows = null, desktop = null, browser = null, view = null, folderView = null;
            try
            {
                var type = Type.GetTypeFromCLSID(CLSID_ShellWindows);
                if (type == null) return false;
                windows = Activator.CreateInstance(type);
                if (windows is not IShellWindows sw) return false;

                object loc = CSIDL_DESKTOP, root = Missing;
                desktop = sw.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
                if (desktop is not IServiceProvider sp) return false;

                Guid sid = SID_STopLevelBrowser, iid = typeof(IShellBrowser).GUID;
                browser = sp.QueryService(ref sid, ref iid);
                if (browser is not IShellBrowser sb) return false;

                view = sb.QueryActiveShellView();
                if (view is not IShellView shellView) return false;

                Guid idisp = IID_IDispatch;
                folderView = shellView.GetItemObject(SVGIO_BACKGROUND, ref idisp);
                if (folderView == null) return false;

                dynamic app = ((dynamic)folderView).Application;
                app.ShellExecute(target, args ?? "", workingDir ?? "", "", SW_SHOWNORMAL);
                return true;
            }
            catch (Exception ex)
            {
                CrashLog.Write("explorer launch", ex);
                return false;
            }
            finally
            {
                foreach (var o in new[] { folderView, view, browser, desktop, windows })
                    if (o != null && Marshal.IsComObject(o)) { try { Marshal.ReleaseComObject(o); } catch { } }
            }
        }

        private static readonly object Missing = Type.Missing;
        private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static readonly Guid IID_IDispatch = new("00020400-0000-0000-C000-000000000046");
        private const int CSIDL_DESKTOP = 0, SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1, SVGIO_BACKGROUND = 0, SW_SHOWNORMAL = 1;

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IShellWindows
        {
            int Count { get; }
            [return: MarshalAs(UnmanagedType.IDispatch)] object Item([In, MarshalAs(UnmanagedType.Struct)] object index);
            [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
            int Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass);
            int RegisterPending(int threadId, [In, MarshalAs(UnmanagedType.Struct)] ref object loc, [In, MarshalAs(UnmanagedType.Struct)] ref object locRoot, int swClass);
            void Revoke(int cookie);
            void OnNavigate(int cookie, [In, MarshalAs(UnmanagedType.Struct)] ref object loc);
            void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW([In, MarshalAs(UnmanagedType.Struct)] ref object loc, [In, MarshalAs(UnmanagedType.Struct)] ref object locRoot,
                                int swClass, out int hwnd, int swfwOptions);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [return: MarshalAs(UnmanagedType.IUnknown)] object QueryService(ref Guid service, ref Guid riid);
        }

        // Only QueryActiveShellView / GetItemObject are called; the methods before them hold their vtable slots.
        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB();
            void SetStatusTextSB(); void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject();
            void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
            [return: MarshalAs(UnmanagedType.Interface)] IShellView QueryActiveShellView();
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            void GetWindow(); void ContextSensitiveHelp(); void TranslateAccelerator(); void EnableModeless(); void UIActivate();
            void Refresh(); void CreateViewWindow(); void DestroyViewWindow(); void GetCurrentInfo(); void AddPropertySheetPages();
            void SaveViewState(); void SelectItem();
            [return: MarshalAs(UnmanagedType.IUnknown)] object GetItemObject(uint item, ref Guid riid);
        }
    }
}
