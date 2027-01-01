using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// Every right-click menu in Wibn closes with a click anywhere outside it. WPF closes a menu on an outside click
    /// only while it holds the mouse, and it can't hold it when its window isn't the one in front: the island, the
    /// widgets, the taskbar and the desktop tab never come to the front (they don't take the focus from your apps),
    /// so a click in another app left their menus open. While a menu is open, Windows tells us of every click
    /// (a low-level mouse hook, only then), and a click outside the menu and its submenus closes it.
    /// </summary>
    internal static class MenuCloser
    {
        private static readonly List<ContextMenu> Open = new();
        private static readonly OutsideClickWatcher Watcher = new();

        public static void Init()
        {
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(OnOpened), true);
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent, new RoutedEventHandler(OnClosed), true);
            Watcher.Clicked += OnClick;
        }

        private static void OnOpened(object sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu menu || e.OriginalSource != menu) return;   // (a submenu's events aren't its own)
            if (!Open.Contains(menu)) Open.Add(menu);
            Watcher.Start();
        }

        private static void OnClosed(object sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu menu || e.OriginalSource != menu) return;
            Open.Remove(menu);
            if (Open.Count == 0) Watcher.Stop();
        }

        private static void OnClick(IntPtr hwnd)
        {
            if (Open.Count == 0 || InMenu(hwnd)) return;
            foreach (var menu in Open.ToArray()) menu.IsOpen = false;
        }

        /// <summary>Whether the window clicked is a menu's own (the menu or one of its submenus).</summary>
        private static bool InMenu(IntPtr hwnd)
        {
            IntPtr root = GetAncestor(hwnd, 2 /* GA_ROOT */);
            if (HwndSource.FromHwnd(root == IntPtr.Zero ? hwnd : root) is not HwndSource source || source.RootVisual is not Visual top) return false;
            return HasMenu(top, 0);
        }

        // A menu's window holds the menu (or a submenu's items) near the top of its tree.
        private static bool HasMenu(DependencyObject d, int depth)
        {
            if (d is ContextMenu or MenuItem) return true;
            if (depth > 6) return false;
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++)
                if (HasMenu(VisualTreeHelper.GetChild(d, i), depth + 1)) return true;
            return false;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    }
}
