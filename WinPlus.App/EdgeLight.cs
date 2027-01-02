using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WinPlus
{
    /// <summary>
    /// A soft light on the edge of one of Wibn's themed surfaces (a widget, the island, the taskbar, a menu, the
    /// Start menu…) around the mouse while it's on it: the edge line lights up near the pointer and fades away from
    /// it. Drawn over the surface (an adorner), following the mouse by moving the light's center only, so nothing
    /// else is laid out or drawn again.
    /// </summary>
    internal sealed class EdgeLight : Adorner
    {
        private const double Reach = 90;   // how far along the edge the light goes from the mouse (DIP)

        /// <summary>On (the default), or off from the Theme page: read once, kept, written when it's changed.</summary>
        public static bool Enabled
        {
            get
            {
                if (_enabled is bool known) return known;
                try { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\WinPlus\Theme"); _enabled = k?.GetValue("EdgeLight") is not int v || v != 0; }
                catch { _enabled = true; }
                return _enabled.Value;
            }
            set
            {
                _enabled = value;
                try { using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\WinPlus\Theme"); k.SetValue("EdgeLight", value ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord); }
                catch { }
            }
        }
        private static bool? _enabled;

        private readonly FrameworkElement _on;
        private readonly double _radius, _thickness;
        private readonly Func<Geometry>? _outline;
        private readonly RadialGradientBrush _light;
        private readonly GradientStop _core = new(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF), 0);
        private readonly Pen _pen;

        /// <summary>
        /// Lights the edge of <paramref name="on"/> (a rounded box of this corner radius, or the outline given)
        /// while the mouse is on <paramref name="events"/> (the surface itself, if not given).
        /// </summary>
        public static EdgeLight? Attach(FrameworkElement on, double radius, UIElement? events = null, Func<Geometry>? outline = null, double thickness = 1.2)
        {
            var light = new EdgeLight(on, radius, outline, thickness);
            void Add()
            {
                var layer = AdornerLayer.GetAdornerLayer(on);
                if (layer == null) return;
                layer.Add(light);
            }
            if (on.IsLoaded) Add();
            else
            {
                RoutedEventHandler? once = null;
                once = (_, _) => { on.Loaded -= once; Add(); };
                on.Loaded += once;
            }
            var source = events ?? on;
            source.MouseEnter += (_, e) => light.Show(e);
            source.MouseMove += (_, e) => light.Follow(e);
            source.MouseLeave += (_, _) => light.Fade(0, 260);
            return light;
        }

        private EdgeLight(FrameworkElement on, double radius, Func<Geometry>? outline, double thickness) : base(on)
        {
            _on = on;
            _radius = radius;
            _outline = outline;
            _thickness = thickness;
            IsHitTestVisible = false;
            Opacity = 0;
            _light = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                RadiusX = Reach, RadiusY = Reach,
                GradientStops = { _core, new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 1) },
            };
            _pen = new Pen(_light, thickness);
        }

        private void Show(MouseEventArgs e)
        {
            if (!Enabled) return;
            // White light on a dark theme; on a light one a soft dark line (white wouldn't show).
            _core.Color = WidgetTheme.IsLight ? Color.FromArgb(0x70, 0, 0, 0) : Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF);
            Follow(e);
            Fade(1, 160);
        }

        private void Follow(MouseEventArgs e)
        {
            if (!Enabled) { if (Opacity > 0) Fade(0, 120); return; }   // (turned off while it showed)
            var p = e.GetPosition(_on);
            _light.Center = p;
            _light.GradientOrigin = p;
        }

        private void Fade(double to, int ms)
        {
            if (!SystemParameters.ClientAreaAnimation) { BeginAnimation(OpacityProperty, null); Opacity = to; return; }
            BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)));
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = _on.ActualWidth, h = _on.ActualHeight, t = _thickness / 2;
            if (w <= _thickness || h <= _thickness) return;
            var shape = _outline?.Invoke()
                ?? new RectangleGeometry(new Rect(t, t, w - 2 * t, h - 2 * t), Math.Max(0, _radius - t), Math.Max(0, _radius - t));
            dc.DrawGeometry(null, _pen, shape);
        }
    }
}
