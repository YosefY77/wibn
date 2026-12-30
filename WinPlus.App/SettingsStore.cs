using System;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// A few general settings (start with Windows, the X button, Discord's memory). They stay under the key
    /// the taskbar add-on used to read, so nobody's choices are lost.
    /// </summary>
    internal static class SettingsStore
    {
        private const string KeyPath = @"Software\WinPlus\TaskbarScroll";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "WinPlus";

        private static int Get(string name, int fallback)
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(name) is int v ? v : fallback;
        }

        private static void Set(string name, int value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }

        /// <summary>Discord gives back the memory they don't use while they're not in front (DiscordTrim).</summary>
        public static bool DiscordTrim { get => Get("DiscordTrim", 1) != 0; set => Set("DiscordTrim", value ? 1 : 0); }

        private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        /// <summary>
        /// Start with Windows. On by default. Besides the Run entry, Windows keeps a
        /// separate on/off switch (Task Manager / Settings → Startup apps) in
        /// StartupApproved; if that one is off, the app silently doesn't start, so
        /// both are checked and fixed.
        /// </summary>
        public static bool StartWithWindows
        {
            get => GetInt("StartWithWindows", 1) != 0;
            set
            {
                SetInt("StartWithWindows", value ? 1 : 0);
                EnsureStartup();
            }
        }

        /// <summary>Makes the startup entry match the setting and point at this exe.
        /// Called on every start, so moving the app folder doesn't break it.</summary>
        public static void EnsureStartup()
        {
            try
            {
                using var run = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                using var approved = Registry.CurrentUser.CreateSubKey(ApprovedPath);
                if (GetInt("StartWithWindows", 1) != 0)
                {
                    string exe = Environment.ProcessPath ?? "";
                    string command = $"\"{exe}\" --tray";
                    if (run.GetValue(RunValueName) as string != command) run.SetValue(RunValueName, command);
                    // First byte 2 = enabled, 3 = disabled by the user in Task Manager.
                    if (approved.GetValue(RunValueName) is byte[] state && state.Length > 0 && state[0] != 2)
                    {
                        approved.SetValue(RunValueName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
                                          RegistryValueKind.Binary);
                    }
                }
                else
                {
                    run.DeleteValue(RunValueName, false);
                    approved.DeleteValue(RunValueName, false);
                }
            }
            catch { }
        }

        /// <summary>What the main window's X does: 0 = ask each time (the default), 1 = keep Wibn running in the background, 2 = close Wibn.</summary>
        public static int CloseButton { get => Math.Clamp(GetInt("CloseButton", 0), 0, 2); set => SetInt("CloseButton", Math.Clamp(value, 0, 2)); }

        private static int GetInt(string name, int fallback)
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(name) is int v ? v : fallback;
        }

        private static void SetInt(string name, int value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }
    }
}
