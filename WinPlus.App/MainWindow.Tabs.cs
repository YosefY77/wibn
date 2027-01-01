using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Pages that are one thing in the side menu but a few pages inside: "المساحة" (the biggest files, the
    /// duplicates), "أداة الملفات" (convert, resize, compress), "قائمة ابدأ" (its settings, its speed) and
    /// "معدّل المقاطع" (the editor, a picture on a sound). The side menu has the group's key; its parts keep their
    /// own keys and pages (so a favorite, a search result or a home tile still opens the exact part), and show as
    /// tabs above the page. The group opens on the part that was open last.
    /// Cleaning is one page (the temp files and the recycle bin together, TempCleanView): "temp" and "bin" open it.
    /// </summary>
    public partial class MainWindow
    {
        private static readonly (string Group, (string Key, string Name)[] Parts)[] PageGroups =
        {
            ("storage", new[] { ("big", "أكبر الملفات"), ("dup", "الملفات المكررة") }),
            ("filetool", new[] { ("convert", "تحويل الصيغ"), ("resize", "تغيير الأبعاد"), ("compress", "ضغط الملفات") }),
            ("startmenu", new[] { ("startmenu", "قائمة ابدأ"), ("anim", "الحركات") }),
            ("videoedit", new[] { ("videoedit", "معدّل المقاطع"), ("audiovideo", "صورة على صوت") }),
        };

        /// <summary>Old keys of pages that are now part of another one.</summary>
        private static string Alias(string key) => key switch
        {
            "temp" or "bin" => "clean",
            _ => key,
        };

        private readonly Dictionary<string, string> _lastPart = new();

        private static (string Key, string Name)[]? PartsOf(string group) =>
            PageGroups.FirstOrDefault(g => g.Group == group).Parts;

        /// <summary>The side-menu key a page is under: its group's, or its own.</summary>
        private static string NavKey(string key)
        {
            key = Alias(key);
            foreach (var (group, parts) in PageGroups)
                if (parts.Any(p => p.Key == key)) return group;
            return key;
        }

        private static bool PartShown(string key) => Features.IsNavOn(key) && !SidePrefs.IsHidden(key);

        /// <summary>A side-menu page is there if it's on, or (a group) any of its parts is.</summary>
        private static bool NavOn(string navKey)
        {
            if (PartsOf(navKey) is { } parts) return parts.Any(p => Features.IsNavOn(p.Key));
            if (navKey == "clean") return Features.IsNavOn("temp");
            return Features.IsNavOn(navKey);
        }

        /// <summary>The page a side-menu key opens: a group opens its last part (or its first one that's on).</summary>
        private string PartToShow(string key)
        {
            key = Alias(key);
            if (PartsOf(key) is not { } parts) return key;
            if (_lastPart.TryGetValue(key, out var last) && PartShown(last)) return last;
            return parts.Select(p => p.Key).FirstOrDefault(PartShown) ?? parts[0].Key;
        }

        /// <summary>A key to a page: a group that isn't a page itself ("storage") opens its part.</summary>
        private string PageFor(string key)
        {
            key = Alias(key);
            return PartsOf(key) is { } parts && !parts.Any(p => p.Key == key) ? PartToShow(key) : key;
        }

        /// <summary>The tabs above the page: shown for a part of a group that has more than one part on.</summary>
        private void ShowTabs(string key)
        {
            string group = NavKey(key);
            var parts = PartsOf(group)?.Where(p => PartShown(p.Key)).ToList();
            PageTabs.Children.Clear();
            if (parts == null || parts.Count < 2 || !parts.Any(p => p.Key == key))
            {
                PageTabsBar.Visibility = Visibility.Collapsed;
                return;
            }
            _lastPart[group] = key;
            var style = (Style)FindResource("NavButton");
            foreach (var (part, name) in parts)
            {
                var tab = new RadioButton { Style = style, Content = Lang.T(name), GroupName = "PageTabs", IsChecked = part == key, Margin = new Thickness(0, 0, 2, 0) };
                string k = part;
                // After the click is done: showing the page builds these tabs again.
                tab.Checked += (_, _) => Dispatcher.BeginInvoke(new Action(() => ShowPage(k)));
                PageTabs.Children.Add(tab);
            }
            PageTabsBar.Visibility = Visibility.Visible;
        }

        // ---- What you open most (for the home page) ------------------------------------------------------

        private const string UseKey = @"Software\WinPlus\PageUse";

        /// <summary>One more time this page (by its side-menu key) was opened.</summary>
        private static void CountUse(string navKey)
        {
            if (navKey is "home" or "general") return;
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(UseKey);
                int n = k.GetValue(navKey) is int v ? v : 0;
                k.SetValue(navKey, n + 1, RegistryValueKind.DWord);
            }
            catch { }
        }

        /// <summary>The side-menu pages opened most, the most first.</summary>
        internal static List<string> MostUsed()
        {
            var list = new List<(string Key, int Count)>();
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(UseKey);
                if (k != null)
                    foreach (var name in k.GetValueNames())
                        if (k.GetValue(name) is int v && v > 0) list.Add((name, v));
            }
            catch { }
            return list.OrderByDescending(x => x.Count).Select(x => x.Key).ToList();
        }
    }
}
