using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Settings of Wibn's own taskbar (HKCU\Software\WinPlus\WibnTaskbar). The taskbar itself is
    /// switched on by the page's main switch (and the "wibnbar" feature, which shows the page); every part of it has its own switch here.
    /// </summary>
    internal static class TaskbarSettings
    {
        private const string KeyPath = @"Software\WinPlus\WibnTaskbar";

        /// <summary>Any setting changed: the taskbars are laid out again.</summary>
        public static event Action? Changed;

        /// <summary>0 = like Windows (a flat bar across the screen), 1 = like a Mac (a floating dock in the middle).</summary>
        /// <summary>The page's main switch (off at first, so nobody's taskbar changes by itself).</summary>
        public static bool Enabled { get => Get("Enabled", 0) != 0; set => Set("Enabled", value ? 1 : 0, notify: false); }

        /// <summary>The taskbars' and icons' size together: 0 small, 1 medium, 2 large.</summary>
        public static int Size { get => Math.Clamp(Get("Size", 1), 0, 2); set => Set("Size", Math.Clamp(value, 0, 2)); }

        public static int Style { get => Math.Clamp(Get("Style", 0), 0, 1); set => Set("Style", Math.Clamp(value, 0, 1)); }

        /// <summary>Icons grow under the mouse.</summary>
        public static bool MagnifyOn { get => Get("MagnifyOn", 1) != 0; set => Set("MagnifyOn", value ? 1 : 0); }

        /// <summary>How much they grow, 1–100.</summary>
        public static int Magnify { get => Math.Clamp(Get("Magnify", 45), 1, 100); set => Set("Magnify", Math.Clamp(value, 1, 100)); }

        /// <summary>The dock's width (Mac style), in device-independent pixels. 0 = as narrow as its icons allow.</summary>
        /// <summary>Mac style: how much wider than its content the dock is (DIP), as dragged. It keeps this as apps come and go.</summary>
        public static int DockExtra { get => Math.Max(0, Get("DockExtra", 0)); set => Set("DockExtra", Math.Max(0, value), notify: false); }

        /// <summary>The keyboard language (ENG / ARA…) next to the clock.</summary>
        public static bool ShowLanguage { get => Get("ShowLanguage", 1) != 0; set => Set("ShowLanguage", value ? 1 : 0); }

        public static int DockWidth { get => Math.Max(0, Get("DockWidth", 0)); set => Set("DockWidth", Math.Max(0, value), notify: false); }

        /// <summary>The clock, the icons next to it and the language shown on the taskbar (off: the floating island has them).</summary>
        public static bool ShowClock { get => Get("ShowClock", 1) != 0; set => Set("ShowClock", value ? 1 : 0); }

        /// <summary>Lays the taskbars out again (a setting outside this file changed how they look, the glass).</summary>
        public static void Notify() => Changed?.Invoke();

        /// <summary>The clock in a taskbar of its own, beside the main one.</summary>
        public static bool SeparateClock { get => Get("SeparateClock", 0) != 0; set => Set("SeparateClock", value ? 1 : 0); }

        /// <summary>All taskbars go away while a window is maximized (the mouse at the screen's edge shows them).</summary>
        public static bool HideOnMaximize { get => Get("HideOnMaximize", 0) != 0; set => Set("HideOnMaximize", value ? 1 : 0); }

        /// <summary>A taskbar on every screen (otherwise only the main one).</summary>
        public static bool AllScreens { get => Get("AllScreens", 1) != 0; set => Set("AllScreens", value ? 1 : 0); }

        /// <summary>Pinned apps, in order: "aumid:&lt;AppUserModelID&gt;" or "exe:&lt;full path&gt;".</summary>
        public static List<string> Pins
        {
            get => GetList("Pins");
            set => SetList("Pins", value, notify: false);
        }

        /// <summary>Windows' own taskbar pins as they were the last time Wibn looked (to see what changed there since).</summary>
        public static List<string> WindowsPinsSeen
        {
            get => GetList("WindowsPinsSeen");
            set => SetList("WindowsPinsSeen", value, notify: false);
        }

        /// <summary>How long the mouse stays at the screen's edge before hidden taskbars come up (ms, 0–10 s).</summary>
        public static int PeekDelay { get => Math.Clamp(Get("PeekDelay", 3000), 0, 10000); set => Set("PeekDelay", Math.Clamp(value, 0, 10000), notify: false); }

        /// <summary>How far magnifying reaches from the mouse (1–100: from the icon under it alone to a few on each side).</summary>
        public static int MagnifyRange { get => Math.Clamp(Get("MagnifyRange", 25), 1, 100); set => Set("MagnifyRange", Math.Clamp(value, 1, 100)); }

        /// <summary>The Start button shows.</summary>
        public static bool ShowStart { get => Get("ShowStart", 1) != 0; set => Set("ShowStart", value ? 1 : 0); }

        /// <summary>The Start button's picture: an image file the user chose, or empty for Wibn's logo.</summary>
        public static string StartIcon
        {
            get
            {
                try { using var key = Registry.CurrentUser.OpenSubKey(KeyPath); return key?.GetValue("StartIcon") as string ?? ""; }
                catch { return ""; }
            }
            set
            {
                using (var key = Registry.CurrentUser.CreateSubKey(KeyPath)) key.SetValue("StartIcon", value ?? "", RegistryValueKind.String);
                Changed?.Invoke();
            }
        }

        /// <summary>Were Windows' own taskbar pins brought over (done once)?</summary>
        /// <summary>Were the pins of Store/MSIX apps (no shortcut file) brought over from Windows' taskbar (done once)?</summary>
        public static bool TaskbandPinsImported { get => Get("TaskbandPinsImported", 0) != 0; set => Set("TaskbandPinsImported", value ? 1 : 0, notify: false); }

        public static bool StorePinsImported { get => Get("StorePinsImported", 0) != 0; set => Set("StorePinsImported", value ? 1 : 0, notify: false); }

        public static bool PinsImported { get => Get("PinsImported", 0) != 0; set => Set("PinsImported", value ? 1 : 0, notify: false); }

        // ---- Storage --------------------------------------------------------------------------

        private static int Get(string name, int fallback)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
                return key?.GetValue(name) is int v ? v : fallback;
            }
            catch { return fallback; }
        }

        private static void Set(string name, int value, bool notify = true)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
                key.SetValue(name, value, RegistryValueKind.DWord);
            if (notify) Changed?.Invoke();
        }

        private static List<string> GetList(string name)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
                return key?.GetValue(name) is string[] items ? items.Where(i => !string.IsNullOrWhiteSpace(i)).ToList() : new List<string>();
            }
            catch { return new List<string>(); }
        }

        private static void SetList(string name, List<string> items, bool notify = true)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
                key.SetValue(name, items.ToArray(), RegistryValueKind.MultiString);
            if (notify) Changed?.Invoke();
        }
    }
}
