using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// A small window with Wibn's color wheel (and its eyedropper), in place of Windows' old color dialog and of
    /// lists of colors: used wherever a color is picked (menus, swatches on pages).
    /// </summary>
    internal static class ColorPickerWindow
    {
        /// <summary>
        /// Asks for a color; null if cancelled. With <paramref name="live"/>, every move on the wheel is shown
        /// right away, and cancelling puts the color it had back.
        /// </summary>
        public static Color? Ask(Color now, IntPtr owner = default, Action<Color>? live = null)
        {
            var picker = new ColorPicker { Width = 300, Color = 0xFF000000u | ((uint)now.R << 16) | ((uint)now.G << 8) | now.B };
            if (live != null) picker.ColorChanged += c => live(Of(c));

            Color? result = null;
            var ok = Button(Lang.T("تمام"), primary: true);
            var cancel = Button(Lang.T("إلغاء"), primary: false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);

            var body = new StackPanel { Margin = new Thickness(18) };
            body.Children.Add(picker);
            body.Children.Add(buttons);

            var win = new Window
            {
                Title = Lang.T("اختر لون"), SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner == IntPtr.Zero ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2D, 0x31)), Topmost = true, ShowInTaskbar = false,
                Content = body,
            };
            if (owner != IntPtr.Zero) new WindowInteropHelper(win).Owner = owner;
            win.SourceInitialized += (_, _) => DarkTitle(win);

            ok.MouseLeftButtonUp += (_, _) =>
            {
                uint c = picker.Color;
                result = Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
                win.Close();
            };
            cancel.MouseLeftButtonUp += (_, _) => win.Close();
            win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };

            win.ShowDialog();
            if (result == null && live != null) live(now);   // cancelled: back to the color it had
            return result;
        }

        /// <summary>
        /// A round swatch of a color for a settings row: pressed, the color wheel opens right under it (not in a
        /// window of its own) and the color changes live.
        /// </summary>
        public static FrameworkElement Swatch(Func<Color> get, Action<Color> set)
        {
            var dot = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
                ToolTip = Lang.T("اختر اللون"),
            };
            void Paint() { var c = get(); dot.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)); }
            Paint();
            var holder = new Grid { VerticalAlignment = VerticalAlignment.Center };
            holder.Children.Add(dot);
            Popup? popup = null;
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (popup?.IsOpen == true) { popup.IsOpen = false; return; }
                popup = PopupFor(dot, get(), c => { set(c); Paint(); }, null);
                holder.Children.Add(popup);
                popup.Closed += (_, _) => holder.Children.Remove(popup);
                popup.IsOpen = true;
            };
            return holder;
        }

        /// <summary>
        /// The color wheel in a box under <paramref name="target"/>, live with <paramref name="live"/>; with
        /// <paramref name="done"/>, an "OK" button under it gives the color picked (for a color applied once, not live).
        /// </summary>
        public static Popup PopupFor(FrameworkElement target, Color now, Action<Color>? live, Action<Color>? done)
        {
            var picker = Picker(now, live);
            var body = new StackPanel { Margin = new Thickness(16) };
            body.Children.Add(picker);
            var popup = new Popup
            {
                PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
                Child = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1F)), CornerRadius = new CornerRadius(14),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1), Child = body,
                },
            };
            if (done != null)
            {
                var ok = Button(Lang.T("تمام"), primary: true);
                ok.HorizontalAlignment = HorizontalAlignment.Right;
                ok.Margin = new Thickness(0, 14, 0, 0);
                ok.MouseLeftButtonUp += (_, _) => { popup.IsOpen = false; done(Of(picker.Color)); };
                body.Children.Add(ok);
            }
            return popup;
        }

        /// <summary>
        /// A menu item with the color wheel in it (its submenu), for right-click menus: the color changes live while
        /// picking, and the menu stays open.
        /// </summary>
        public static MenuItem WheelItem(string header, Color now, Action<Color> live)
        {
            var item = new MenuItem { Header = header };
            var picker = Picker(now, live);
            picker.Margin = new Thickness(4, 6, 4, 6);
            item.Items.Add(new MenuItem { Header = picker, StaysOpenOnClick = true, Focusable = false, Background = Brushes.Transparent, Tag = "element" });   // (a row of its own in Wibn's menu)
            return item;
        }

        private static ColorPicker Picker(Color now, Action<Color>? live)
        {
            var picker = new ColorPicker { Width = 260, Color = 0xFF000000u | ((uint)now.R << 16) | ((uint)now.G << 8) | now.B };
            if (live != null) picker.ColorChanged += c => live(Of(c));
            return picker;
        }

        private static Color Of(uint c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);

        private static Border Button(string text, bool primary)
        {
            var back = primary ? Color.FromRgb(0x58, 0x65, 0xF2) : Color.FromRgb(0x3A, 0x3C, 0x42);
            var hover = primary ? Color.FromRgb(0x6A, 0x76, 0xF5) : Color.FromRgb(0x46, 0x48, 0x4F);
            var b = new Border
            {
                Background = new SolidColorBrush(back), CornerRadius = new CornerRadius(6), Padding = new Thickness(18, 7, 18, 7),
                Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 13 },
            };
            b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(hover);
            b.MouseLeave += (_, _) => b.Background = new SolidColorBrush(back);
            return b;
        }

        private static void DarkTitle(Window w)
        {
            try
            {
                int on = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    }
}
