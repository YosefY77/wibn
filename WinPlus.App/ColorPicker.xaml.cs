using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinPlus
{
    /// <summary>
    /// Inline color wheel: hue around the wheel and saturation from its middle (white) to its edge, a brightness
    /// bar under it, a hex box and an eyedropper. Raises ColorChanged (0xFFRRGGBB) while the user picks.
    /// </summary>
    public partial class ColorPicker : UserControl
    {
        private double _h, _s = 0, _v = 0.13;   // hue 0..360, saturation/value 0..1
        private bool _updatingHex;

        public event Action<uint>? ColorChanged;

        public ColorPicker()
        {
            InitializeComponent();
            DropperButton.ToolTip = Lang.T("التقط لون من الشاشة");
            Wheel.Source = _wheelPicture ??= WheelPicture((int)WheelArea.Width);
            UpdateVisuals();
        }

        /// <summary>The current color as 0xFFRRGGBB. Setting it doesn't raise ColorChanged.</summary>
        public uint Color
        {
            get => ToArgb(HsvToRgb(_h, _s, _v));
            set
            {
                var c = System.Windows.Media.Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
                RgbToHsv(c, out double h, out _s, out _v);
                // Keep the hue for grays/black so the hue bar doesn't jump.
                if (_s > 0 && _v > 0) _h = h;
                UpdateVisuals();
            }
        }

        // ---- Mouse --------------------------------------------------------

        private static BitmapSource? _wheelPicture;   // the same for every picker

        private void OnWheelDown(object sender, MouseButtonEventArgs e)
        {
            WheelArea.CaptureMouse();
            PickWheel(e.GetPosition(WheelArea));
        }

        private void OnWheelMove(object sender, MouseEventArgs e)
        {
            if (WheelArea.IsMouseCaptured) PickWheel(e.GetPosition(WheelArea));
        }

        private void OnWheelUp(object sender, MouseButtonEventArgs e) => WheelArea.ReleaseMouseCapture();

        private void OnValueDown(object sender, MouseButtonEventArgs e)
        {
            ValueArea.CaptureMouse();
            PickValue(e.GetPosition(ValueArea));
        }

        private void OnValueMove(object sender, MouseEventArgs e)
        {
            if (ValueArea.IsMouseCaptured) PickValue(e.GetPosition(ValueArea));
        }

        private void OnValueUp(object sender, MouseButtonEventArgs e) => ValueArea.ReleaseMouseCapture();

        private void PickWheel(Point p)
        {
            double r = WheelArea.ActualWidth / 2;
            double dx = p.X - r, dy = r - p.Y;
            _s = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / Math.Max(1, r));
            _h = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
            // At black a hue shows nothing: picking on the wheel then gives the color at full brightness.
            if (_v < 0.02) _v = 1;
            UpdateVisuals();
            ColorChanged?.Invoke(Color);
        }

        private void PickValue(Point p)
        {
            _v = Math.Clamp(p.X / Math.Max(1, ValueArea.ActualWidth), 0, 1);
            UpdateVisuals();
            ColorChanged?.Invoke(Color);
        }

        /// <summary>The wheel at full brightness (red at the right, going up through yellow, green…); the brightness darkens it over the top.</summary>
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
                    var col = HsvToRgb(h, d, 1);
                    int alpha = d > 0.985 ? (int)Math.Clamp((1 - d) / 0.015 * 255, 0, 255) : 255;   // a smooth edge
                    pixels[y * px + x] = (alpha << 24) | (col.R << 16) | (col.G << 8) | col.B;
                }
            bmp.WritePixels(new Int32Rect(0, 0, px, px), pixels, px * 4, 0);
            bmp.Freeze();
            return bmp;
        }

        private void OnAreaSizeChanged(object sender, SizeChangedEventArgs e) => UpdateVisuals();

        // ---- Hex ----------------------------------------------------------

        private void OnHexKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) ApplyHex();
        }

        private void OnHexLostFocus(object sender, RoutedEventArgs e) => ApplyHex();

        private void ApplyHex()
        {
            if (_updatingHex) return;
            string text = HexBox.Text.Trim().TrimStart('#');
            if (text.Length == 6 &&
                uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                uint argb = 0xFF000000 | rgb;
                if (argb != Color)
                {
                    Color = argb;
                    ColorChanged?.Invoke(Color);
                }
            }
            UpdateVisuals();  // also puts back a valid value if the text was wrong
        }

        // ---- Eyedropper ---------------------------------------------------

        private static readonly Brush DropperBack = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1E, 0x1F, 0x22));
        private static readonly Brush DropperHover = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2E, 0x30, 0x35));

        private void OnDropperEnter(object sender, MouseEventArgs e) => DropperButton.Background = DropperHover;
        private void OnDropperLeave(object sender, MouseEventArgs e) => DropperButton.Background = DropperBack;

        private void OnDropperClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            EyeDropper.Pick(picked =>
            {
                if (picked is not uint argb || argb == Color) return;
                Color = argb;
                ColorChanged?.Invoke(Color);
            });
        }

        // ---- Drawing ------------------------------------------------------

        private void UpdateVisuals()
        {
            var color = HsvToRgb(_h, _s, _v);
            var full = HsvToRgb(_h, _s, 1);
            Shade.Opacity = 1 - _v;   // the wheel as dark as the color
            ValueBar.Background = new LinearGradientBrush(Colors.Black, full, 0);
            ValueThumb.Fill = new SolidColorBrush(color);
            WheelThumb.Fill = new SolidColorBrush(color);
            WheelThumb.Stroke = _v > 0.6 && _s < 0.35 ? Brushes.Black : Brushes.White;   // seen on the white middle too
            Preview.Background = new SolidColorBrush(color);

            double radius = WheelArea.Width / 2, angle = _h * Math.PI / 180;
            Canvas.SetLeft(WheelThumb, radius + _s * radius * Math.Cos(angle) - WheelThumb.Width / 2);
            Canvas.SetTop(WheelThumb, radius - _s * radius * Math.Sin(angle) - WheelThumb.Height / 2);
            Canvas.SetLeft(ValueThumb, _v * ValueArea.ActualWidth - ValueThumb.Width / 2);

            if (!HexBox.IsKeyboardFocused)
            {
                _updatingHex = true;
                HexBox.Text = $"{color.R:X2}{color.G:X2}{color.B:X2}";
                _updatingHex = false;
            }
        }

        private static uint ToArgb(System.Windows.Media.Color c) =>
            0xFF000000 | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

        private static System.Windows.Media.Color HsvToRgb(double h, double s, double v)
        {
            double c = v * s;
            double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
            double m = v - c;
            (double r, double g, double b) = (h / 60) switch
            {
                < 1 => (c, x, 0.0),
                < 2 => (x, c, 0.0),
                < 3 => (0.0, c, x),
                < 4 => (0.0, x, c),
                < 5 => (x, 0.0, c),
                _ => (c, 0.0, x),
            };
            return System.Windows.Media.Color.FromRgb(
                (byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        private static void RgbToHsv(System.Windows.Media.Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            v = max;
            s = max == 0 ? 0 : d / max;
            if (d == 0) h = 0;
            else if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }
    }
}
