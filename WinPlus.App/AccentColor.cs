using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// Wibn's one color (white unless the user picks another on the color wheel in General settings): the switches,
    /// the chosen page, the buttons, the island, the widgets, the taskbar's marks. Its brushes are shared and not
    /// frozen, so a new color changes everything at once; the app's styles use them as dynamic resources
    /// ("Accent", "AccentSoft", "AccentFaint", "OnAccent").
    /// </summary>
    internal static class AccentColor
    {
        private const string Key = @"Software\WinPlus";

        /// <summary>The color itself (marks, icons, filled parts).</summary>
        public static readonly SolidColorBrush Brush = new(Colors.White);
        /// <summary>A soft highlight of it, with white text over it (the chosen prayer, today on a calendar).</summary>
        public static readonly SolidColorBrush Soft = new(Colors.White);
        /// <summary>Fainter still (the chosen page in the side list).</summary>
        public static readonly SolidColorBrush Faint = new(Colors.White);
        /// <summary>Words and icons over the color itself: black on a light color, white on a dark one.</summary>
        public static readonly SolidColorBrush OnAccent = new(Colors.Black);

        public static Color Color
        {
            get => Brush.Color;
            set
            {
                Paint(value);
                try { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue("Accent", value.ToString(System.Globalization.CultureInfo.InvariantCulture), RegistryValueKind.String); }
                catch (Exception ex) { CrashLog.Write("accent color", ex); }
            }
        }

        /// <summary>The saved color, and the app's styles pointed at these brushes (before any window).</summary>
        public static void Init(Application app)
        {
            var saved = Colors.White;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key);
                if (k?.GetValue("Accent") is string s && ColorConverter.ConvertFromString(s) is Color c) saved = c;
            }
            catch { }
            Paint(saved);
            app.Resources["Accent"] = Brush;
            app.Resources["AccentSoft"] = Soft;
            app.Resources["AccentFaint"] = Faint;
            app.Resources["OnAccent"] = OnAccent;
        }

        private static void Paint(Color c)
        {
            c.A = 0xFF;
            Brush.Color = c;
            Soft.Color = Color.FromArgb(0x40, c.R, c.G, c.B);
            Faint.Color = Color.FromArgb(0x26, c.R, c.G, c.B);
            double light = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
            OnAccent.Color = light > 0.6 ? Color.FromRgb(0x10, 0x10, 0x12) : Colors.White;
        }

        // ---- The color wheel ------------------------------------------------------------------------------

        /// <summary>
        /// A round swatch of the color; pressed, the color wheel opens under it (every hue around, from white in the
        /// middle to full color at the edge): a click or a drag on it picks the color, live. "White" puts it back.
        /// </summary>
        public static FrameworkElement Picker()
        {
            var swatch = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = Brush, Cursor = Cursors.Hand,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
                ToolTip = Lang.T("اختر اللون"), VerticalAlignment = VerticalAlignment.Center,
            };
            const int size = 200;
            var wheel = new Image { Width = size, Height = size, Source = WheelPicture(size), Cursor = Cursors.Cross };
            var dot = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.Black, StrokeThickness = 2, Fill = Brush, IsHitTestVisible = false };
            var canvas = new Canvas { Width = size, Height = size };
            canvas.Children.Add(wheel);
            canvas.Children.Add(dot);
            void PlaceDot()
            {
                RgbToHs(Color, out double h, out double s);
                double r = s * size / 2, a = h * Math.PI / 180;
                Canvas.SetLeft(dot, size / 2 + r * Math.Cos(a) - 7);
                Canvas.SetTop(dot, size / 2 - r * Math.Sin(a) - 7);
            }
            void PickAt(Point p)
            {
                double dx = p.X - size / 2.0, dy = size / 2.0 - p.Y;
                double s = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / (size / 2.0));
                double h = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
                Color = HsToRgb(h, s);
                PlaceDot();
            }
            wheel.MouseLeftButtonDown += (_, e) => { wheel.CaptureMouse(); PickAt(e.GetPosition(wheel)); e.Handled = true; };
            wheel.MouseMove += (_, e) => { if (wheel.IsMouseCaptured) PickAt(e.GetPosition(wheel)); };
            wheel.MouseLeftButtonUp += (_, _) => wheel.ReleaseMouseCapture();

            var white = new Button { Style = (Style)Application.Current.FindResource("FlatButton"), Content = Lang.T("أبيض"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            white.Click += (_, _) => { Color = Colors.White; PlaceDot(); };
            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(canvas);
            panel.Children.Add(white);
            var popup = new Popup
            {
                PlacementTarget = swatch, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
                Child = new Border { Background = new SolidColorBrush(Color.FromRgb(0x24, 0x25, 0x29)), CornerRadius = new CornerRadius(14), BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1), Child = panel },
            };
            swatch.MouseLeftButtonUp += (_, e) => { e.Handled = true; PlaceDot(); popup.IsOpen = !popup.IsOpen; };
            var holder = new Grid { VerticalAlignment = VerticalAlignment.Center };
            holder.Children.Add(swatch);
            holder.Children.Add(popup);
            return holder;
        }

        /// <summary>The wheel: hue around (red at the right, going up through yellow, green…), white in the middle.</summary>
        private static BitmapSource WheelPicture(int size)
        {
            int px = size * 2;   // sharp on high-DPI screens
            var bmp = new WriteableBitmap(px, px, 192, 192, PixelFormats.Bgra32, null);
            var pixels = new int[px * px];
            double c = px / 2.0;
            for (int y = 0; y < px; y++)
                for (int x = 0; x < px; x++)
                {
                    double dx = x + 0.5 - c, dy = c - (y + 0.5), d = Math.Sqrt(dx * dx + dy * dy) / c;
                    if (d > 1) continue;
                    double h = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
                    var col = HsToRgb(h, d);
                    byte alpha = (byte)(d > 0.985 ? Math.Clamp((1 - d) / 0.015 * 255, 0, 255) : 255);   // a smooth edge
                    pixels[y * px + x] = (alpha << 24) | (col.R << 16) | (col.G << 8) | col.B;
                }
            bmp.WritePixels(new Int32Rect(0, 0, px, px), pixels, px * 4, 0);
            bmp.Freeze();
            return bmp;
        }

        private static Color HsToRgb(double h, double s)
        {
            double c = s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = 1 - c;
            (double r, double g, double b) = h switch
            {
                < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x),
            };
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        private static void RgbToHs(Color col, out double h, out double s)
        {
            double r = col.R / 255.0, g = col.G / 255.0, b = col.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            s = max <= 0 ? 0 : d / max;
            if (d == 0) { h = 0; return; }
            if (max == r) h = 60 * (((g - b) / d + 6) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
    }
}
