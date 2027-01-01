using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using static WinPlus.TaskbarNative;

namespace WinPlus
{
    /// <summary>
    /// A small square of liquid glass to try the look before it goes on the widgets, taskbar and island: drag it
    /// anywhere, over a video or a moving window, and what's behind it shows through live, bent at its edges,
    /// softened, with a light rim. Right-click: how strong, how soft, its size, close.
    ///
    /// How: Windows leaves this window out of screen captures (SetWindowDisplayAffinity), so a capture of the
    /// screen (DXGI desktop duplication, on the graphics card) is what's behind it. Windows hands over a new
    /// picture only when something on the screen changed; the part under the window is copied out and drawn with
    /// a pixel shader that makes the glass (as ybouane/liquidglass does in a browser: refraction, blur,
    /// chromatic aberration, rim light).
    /// </summary>
    internal sealed class GlassTestWindow : Window
    {
        private const double Room = 40;   // around the glass (DIP): what its edges bend in comes from there
        private double _glassW = 300, _glassH = 190;
        private readonly Image _image = new() { Stretch = Stretch.Fill };
        private readonly LiquidGlassEffect _effect = new();
        // Glass effect 2: a real Gaussian blur first (WPF's own, on the graphics card), then the glass over it.
        private readonly int _version;
        private readonly LiquidGlassEffect2 _effect2 = new();
        private readonly BlurEffect _blurFirst = new() { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
        private double _shine = 1, _shadow = 1;
        // Glass effect 3: the same idea as 2, finer (light bent as through real glass, a light that shines on its curve).
        private readonly LiquidGlassEffect3 _effect3 = new();
        // The one used: matte black, edges lit by what's around (as on the widgets, taskbar and island).
        private readonly MatteGlassEffect _matte = new();
        private WriteableBitmap? _bitmap;
        private GlassCapture? _capture;
        private IntPtr _hwnd;
        private double _refraction = 22, _blur = 3, _chroma = 2.5;

        /// <param name="version">1: Glass effect 1 (the first); 2: Glass effect 2.</param>
        public GlassTestWindow(int version = 1)
        {
            _version = Math.Clamp(version, 1, 4);
            if (_version == 2) { _refraction = 30; _blur = 2.5; _chroma = 3; }   // the one chosen: a light frost
            if (_version == 3) { _refraction = 34; _blur = 4; _chroma = 2.5; }
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Title = "Wibn glass effect " + _version;
            Width = _glassW + 2 * Room;
            Height = _glassH + 2 * Room;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (_version == 1)
            {
                Content = _image;
                if (LiquidGlassEffect.Ready) _image.Effect = _effect;
            }
            else
            {
                // The picture blurred (its own effect), and the glass drawn over the blurred picture (the holder's).
                _image.Effect = _blurFirst;
                var holder = new Border { Child = _image };
                if (_version == 2 && LiquidGlassEffect2.Ready) holder.Effect = _effect2;
                if (_version == 3 && LiquidGlassEffect3.Ready) holder.Effect = _effect3;
                if (_version == 4 && MatteGlassEffect.Ready) holder.Effect = _matte;
                Content = holder;
            }

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ExStyle(_hwnd) | WS_EX_TOOLWINDOW));
                // Left out of every screen capture: the capture shows what's behind it, not itself.
                bool ok = SetWindowDisplayAffinity(_hwnd, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);
                TaskbarDiag.Log($"glass test: left out of captures {(ok ? "yes" : "NO (error " + Marshal.GetLastWin32Error() + ")")}, glass effect {_version} shader {(_version == 1 ? (LiquidGlassEffect.Ready ? "ready" : "failed: " + LiquidGlassEffect.Error) : _version == 2 ? (LiquidGlassEffect2.Ready ? "ready" : "failed: " + LiquidGlassEffect2.Error) : (LiquidGlassEffect3.Ready ? "ready" : "failed: " + LiquidGlassEffect3.Error))}");
                _capture = new GlassCapture(Dispatcher, OnFrame);
                UpdateRegion();
            };
            LocationChanged += (_, _) => UpdateRegion();
            SizeChanged += (_, _) => UpdateRegion();
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };
            MouseRightButtonUp += (_, e) => { e.Handled = true; Menu(); };
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            Closed += (_, _) => _capture?.Dispose();
        }

        /// <summary>Tells the capture where the window is now (screen pixels) and on which screen.</summary>
        private void UpdateRegion()
        {
            if (_hwnd == IntPtr.Zero || _capture == null) return;
            if (!GetWindowRect(_hwnd, out var r)) return;
            _capture.SetRegion(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, MonitorFromWindow(_hwnd, 2 /* NEAREST */));
        }

        /// <summary>A picture of what's under the window (on the UI thread): shown, and the glass drawn over it.</summary>
        private void OnFrame(byte[] pixels, int w, int h)
        {
            if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                _bitmap = new WriteableBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Bgr32, null);
                _image.Source = _bitmap;
            }
            _bitmap.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
            double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (_version == 1)
            {
                _effect.Shape = new Point4D(w, h, Room * s, 34 * s);
                _effect.Optics = new Point4D(_refraction * s, 26 * s, _blur * s, _chroma * s);
                _effect.Tint = new Point4D(1, 1, 1, 0.06);
            }
            else if (_version == 4)
            {
                MatteGlassEffect.Set(_matte, _blurFirst, w, h, Room, 30, s, Math.Min(_glassW, _glassH));
            }
            else if (_version == 3)
            {
                _blurFirst.Radius = _blur * s;
                _effect3.Shape = new Point4D(w, h, Room * s, 38 * s);
                _effect3.Optics = new Point4D(_refraction * s, 32 * s, _chroma / 2.5, 1.12);
                _effect3.Light = new Point4D(-0.55, -0.85, _shine, _shadow);
                _effect3.Tint = new Point4D(1, 1, 1, 0.04);
            }
            else
            {
                _blurFirst.Radius = _blur * s;
                _effect2.Shape = new Point4D(w, h, Room * s, 36 * s);
                _effect2.Optics = new Point4D(_refraction * s, 30 * s, _chroma * s, 1.15);
                _effect2.Light = new Point4D(-0.55, -0.85, _shine, _shadow);
                _effect2.Tint = new Point4D(1, 1, 1, 0.05);
            }
        }

        private void Resize(double w, double h)
        {
            _glassW = w; _glassH = h;
            double cx = Left + Width / 2, cy = Top + Height / 2;
            Width = w + 2 * Room; Height = h + 2 * Room;
            Left = cx - Width / 2; Top = cy - Height / 2;
        }

        private void Menu()
        {
            var menu = new ContextMenu { PlacementTarget = this };
            MenuItem Pick(string name, double value, double now, Action<double> set)
            {
                var i = new MenuItem { Header = name, IsCheckable = true, IsChecked = Math.Abs(value - now) < 0.01 };
                i.Click += (_, _) => { set(value); UpdateRegion(); };
                return i;
            }
            var bend = new MenuItem { Header = Lang.T("الانكسار") };
            bend.Items.Add(Pick(Lang.T("بدون"), 0, _refraction, v => _refraction = v));
            bend.Items.Add(Pick(Lang.T("خفيف"), 12, _refraction, v => _refraction = v));
            bend.Items.Add(Pick(Lang.T("وسط"), 22, _refraction, v => _refraction = v));
            bend.Items.Add(Pick(Lang.T("قوي"), 40, _refraction, v => _refraction = v));
            var blur = new MenuItem { Header = Lang.T("التغبيش") };
            blur.Items.Add(Pick(Lang.T("بدون"), 0, _blur, v => _blur = v));
            blur.Items.Add(Pick(Lang.T("خفيف"), _version == 2 ? 2.5 : 3, _blur, v => _blur = v));
            blur.Items.Add(Pick(Lang.T("وسط"), 7, _blur, v => _blur = v));
            blur.Items.Add(Pick(Lang.T("قوي"), 14, _blur, v => _blur = v));
            var chroma = new MenuItem { Header = Lang.T("تفريق الألوان") };
            chroma.Items.Add(Pick(Lang.T("بدون"), 0, _chroma, v => _chroma = v));
            chroma.Items.Add(Pick(Lang.T("خفيف"), 2.5, _chroma, v => _chroma = v));
            chroma.Items.Add(Pick(Lang.T("قوي"), 6, _chroma, v => _chroma = v));
            var size = new MenuItem { Header = Lang.T("الحجم") };
            foreach (var (name, w, h) in new[] { (Lang.T("صغير"), 200.0, 120.0), (Lang.T("وسط"), 300.0, 190.0), (Lang.T("كبير"), 480.0, 300.0) })
            {
                double ww = w, hh = h;
                var i = new MenuItem { Header = name, IsCheckable = true, IsChecked = Math.Abs(_glassW - w) < 1 };
                i.Click += (_, _) => Resize(ww, hh);
                size.Items.Add(i);
            }
            menu.Items.Add(bend);
            menu.Items.Add(blur);
            menu.Items.Add(chroma);
            menu.Items.Add(size);
            if (_version >= 2)
            {
                var shine = new MenuItem { Header = Lang.T("اللمعة") };
                shine.Items.Add(Pick(Lang.T("بدون"), 0, _shine, v => _shine = v));
                shine.Items.Add(Pick(Lang.T("خفيف"), 0.5, _shine, v => _shine = v));
                shine.Items.Add(Pick(Lang.T("وسط"), 1, _shine, v => _shine = v));
                shine.Items.Add(Pick(Lang.T("قوي"), 1.8, _shine, v => _shine = v));
                menu.Items.Insert(3, shine);
                var shadow = new MenuItem { Header = Lang.T("الظل"), IsCheckable = true, IsChecked = _shadow > 0 };
                shadow.Click += (_, _) => { _shadow = _shadow > 0 ? 0 : 1; UpdateRegion(); };
                menu.Items.Insert(4, shadow);
            }
            menu.Items.Add(new Separator());
            var close = new MenuItem { Header = Lang.T("اقفل") };
            close.Click += (_, _) => Close();
            menu.Items.Add(close);
            GlassMenu.OpenMenu(menu);
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    }

    // ==== The glass itself: a pixel shader ===============================================================

    /// <summary>
    /// Draws liquid glass over a picture of what's behind: a rounded rectangle (inside the margin) whose edges
    /// bend the picture outward like a thick lens, a soft blur, colors split a little at the edges, a light rim
    /// (brighter from the top left) and a faint tint. Outside the rectangle: nothing (clicks go through).
    /// The shader is compiled once, when first needed, by Windows' own compiler (d3dcompiler_47).
    /// </summary>
    internal sealed class LiquidGlassEffect : ShaderEffect
    {
        private const string Hlsl = @"
sampler2D input : register(s0);
float4 shape  : register(c0);   // picture width, height (px), margin (px), corner radius (px)
float4 optics : register(c1);   // refraction (px), bevel width (px), blur (px), color split (px)
float4 tint   : register(c2);   // r, g, b, amount

float box(float2 p, float2 b, float r)
{
    float2 q = abs(p) - b + r;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
}

static const float2 taps[12] = {
    float2(-0.326, -0.406), float2(-0.840, -0.074), float2(-0.696, 0.457), float2(-0.203, 0.621),
    float2(0.962, -0.195), float2(0.473, -0.480), float2(0.519, 0.767), float2(0.185, -0.893),
    float2(0.507, 0.064), float2(0.896, 0.412), float2(-0.322, -0.933), float2(-0.792, -0.598) };

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 size = shape.xy;
    float2 px = uv * size;
    float2 c = size * 0.5;
    float2 halfBox = c - shape.z;
    float d = box(px - c, halfBox, shape.w);          // < 0 inside the glass (outside: see-through, by the alpha at the end)

    // Which way the edge faces (the shape's slope), and how far into the bevel this point is.
    float e = 1.0;
    float2 g = float2(box(px - c + float2(e, 0), halfBox, shape.w) - box(px - c - float2(e, 0), halfBox, shape.w),
                      box(px - c + float2(0, e), halfBox, shape.w) - box(px - c - float2(0, e), halfBox, shape.w));
    float2 n = g / max(length(g), 0.0001);
    float t = saturate(-d / optics.y);                 // 0 at the edge, 1 past the bevel
    float lens = 1 - sqrt(saturate(1 - (1 - t) * (1 - t)));   // round lens: strongest at the edge

    // Bent: the picture comes from further out toward the edge (a thick lens), each color a little apart.
    float2 at = px + n * lens * optics.x;
    float2 split = n * lens * optics.w;
    float3 col = 0;
    [unroll] for (int i = 0; i < 12; i++)
    {
        float2 q = at + taps[i] * optics.z;
        col.r += tex2D(input, (q + split) / size).r;
        col.g += tex2D(input, q / size).g;
        col.b += tex2D(input, (q - split) / size).b;
    }
    col /= 12;

    col = lerp(col, tint.rgb, tint.a);
    // The rim: a thin bright line at the edge, brighter where the light comes from (top left), and a faint glow inside it.
    float light = saturate(dot(n, normalize(float2(-0.6, -1))) * 0.5 + 0.5);
    float rim = saturate(1 - abs(d + 1.0) / 1.5);
    col += rim * (0.10 + 0.45 * light);
    col += (1 - t) * 0.05 * light;
    float a = saturate(0.5 - d);
    return float4(col * a, a);
}";

        private static PixelShader? _shader;
        public static string Error { get; private set; } = "";

        /// <summary>The shader compiled (once); false: the plain picture shows, without glass.</summary>
        public static bool Ready
        {
            get
            {
                if (_shader != null) return true;
                if (Error.Length > 0) return false;
                try
                {
                    var bytes = ShaderCompiler.Compile(Hlsl, "main", "ps_3_0", out string error);
                    if (bytes == null) { Error = error.Length > 0 ? error : "compile failed"; return false; }
                    var ps = new PixelShader();
                    ps.SetStreamSource(new MemoryStream(bytes));
                    ps.Freeze();
                    _shader = ps;
                    return true;
                }
                catch (Exception ex) { Error = ex.Message; CrashLog.Write("glass shader", ex); return false; }
            }
        }

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(LiquidGlassEffect), 0);
        public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(nameof(Shape), typeof(Point4D), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point4D(100, 100, 10, 10), PixelShaderConstantCallback(0)));
        public static readonly DependencyProperty OpticsProperty = DependencyProperty.Register(nameof(Optics), typeof(Point4D), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point4D(20, 24, 3, 2), PixelShaderConstantCallback(1)));
        public static readonly DependencyProperty TintProperty = DependencyProperty.Register(nameof(Tint), typeof(Point4D), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point4D(1, 1, 1, 0.06), PixelShaderConstantCallback(2)));

        public Brush Input { get => (Brush)GetValue(InputProperty); set => SetValue(InputProperty, value); }
        public Point4D Shape { get => (Point4D)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
        public Point4D Optics { get => (Point4D)GetValue(OpticsProperty); set => SetValue(OpticsProperty, value); }
        public Point4D Tint { get => (Point4D)GetValue(TintProperty); set => SetValue(TintProperty, value); }

        public LiquidGlassEffect()
        {
            if (Ready) PixelShader = _shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(ShapeProperty);
            UpdateShaderValue(OpticsProperty);
            UpdateShaderValue(TintProperty);
        }
    }

    /// <summary>
    /// Glass effect 2, closer to Apple's liquid glass: the picture comes in already blurred (a real Gaussian blur);
    /// the glass is a slab with a round bevel whose slope bends the light (the bend follows the curve, strongest
    /// near the edge, and the middle magnifies a little); each color bends a little differently at the edges;
    /// colors a little livelier; a bright thin rim facing the light, a softer one opposite, a soft gloss at the top,
    /// a faint inner shade on the far side, and a soft shadow around it.
    /// </summary>
    internal sealed class LiquidGlassEffect2 : ShaderEffect
    {
        private const string Hlsl = @"
sampler2D input : register(s0);
float4 shape  : register(c0);   // picture width, height (px), margin (px), corner radius (px)
float4 optics : register(c1);   // thickness (px of bend), bevel width (px), color split (px), saturation
float4 light  : register(c2);   // light direction x, y, shine, shadow
float4 tint   : register(c3);   // r, g, b, amount

float box(float2 p, float2 b, float r)
{
    float2 q = abs(p) - b + r;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 size = shape.xy;
    float2 px = uv * size;
    float2 c = size * 0.5;
    float2 halfBox = c - shape.z;
    float2 p = px - c;
    float d = box(p, halfBox, shape.w);               // < 0 inside

    float e = 1.0;
    float2 g = float2(box(p + float2(e, 0), halfBox, shape.w) - box(p - float2(e, 0), halfBox, shape.w),
                      box(p + float2(0, e), halfBox, shape.w) - box(p - float2(0, e), halfBox, shape.w));
    float2 n = g / max(length(g), 0.0001);            // the edge's outward direction

    // The bevel: a quarter circle from the edge (height 0) to the flat top (height 1). Its slope bends the light.
    float t = saturate(-d / optics.y);
    float u = 1 - t;
    float slope = u / sqrt(max(1 - u * u, 0.02));     // steep at the edge, flat inside
    float bend = optics.x * saturate(slope * 0.35) * u;
    float2 mag = c + p * 0.985;                        // the middle magnifies a little
    float2 at = mag + n * bend;
    float2 split = n * optics.z * u * u;

    float3 col;
    col.r = tex2D(input, (at + split) / size).r;
    col.g = tex2D(input, at / size).g;
    col.b = tex2D(input, (at - split) / size).b;

    float lum = dot(col, float3(0.299, 0.587, 0.114));
    col = lerp(lum.xxx, col, optics.w);                // a little livelier
    col = lerp(col, tint.rgb, tint.a);

    float2 L = normalize(light.xy);
    float facing = dot(n, L);                          // 1: the edge faces the light
    float rimLine = exp(-abs(d + 0.8) * 1.4);          // a thin line just inside the edge
    col += rimLine * light.z * (0.08 + 0.55 * saturate(facing) + 0.18 * saturate(-facing));
    col += pow(u, 3) * light.z * 0.10 * saturate(facing * 0.5 + 0.5);   // the bevel catches the light
    col -= pow(u, 2) * 0.10 * saturate(-facing);                         // and shades on the far side
    float top = saturate(1 - (px.y - shape.z) / (halfBox.y * 1.2));
    col += top * top * light.z * 0.05;                                   // soft gloss toward the top
    col = saturate(col);

    float a = saturate(0.5 - d);
    // Around it: a soft shadow under the glass.
    float sd = box(p - float2(0, 4), halfBox, shape.w);
    float shade = light.w * 0.22 * pow(saturate(1 - sd / 16), 2) * (1 - a);
    return float4(col * a, a + shade);
}";

        private static PixelShader? _shader;
        public static string Error { get; private set; } = "";

        public static bool Ready
        {
            get
            {
                if (_shader != null) return true;
                if (Error.Length > 0) return false;
                try
                {
                    var bytes = ShaderCompiler.Compile(Hlsl, "main", "ps_3_0", out string error);
                    if (bytes == null) { Error = error.Length > 0 ? error : "compile failed"; return false; }
                    var ps = new PixelShader();
                    ps.SetStreamSource(new MemoryStream(bytes));
                    ps.Freeze();
                    _shader = ps;
                    return true;
                }
                catch (Exception ex) { Error = ex.Message; CrashLog.Write("glass shader 2", ex); return false; }
            }
        }

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(LiquidGlassEffect2), 0);
        public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(nameof(Shape), typeof(Point4D), typeof(LiquidGlassEffect2),
            new UIPropertyMetadata(new Point4D(100, 100, 10, 10), PixelShaderConstantCallback(0)));
        public static readonly DependencyProperty OpticsProperty = DependencyProperty.Register(nameof(Optics), typeof(Point4D), typeof(LiquidGlassEffect2),
            new UIPropertyMetadata(new Point4D(30, 30, 3, 1.15), PixelShaderConstantCallback(1)));
        public static readonly DependencyProperty LightProperty = DependencyProperty.Register(nameof(Light), typeof(Point4D), typeof(LiquidGlassEffect2),
            new UIPropertyMetadata(new Point4D(-0.55, -0.85, 1, 1), PixelShaderConstantCallback(2)));
        public static readonly DependencyProperty TintProperty = DependencyProperty.Register(nameof(Tint), typeof(Point4D), typeof(LiquidGlassEffect2),
            new UIPropertyMetadata(new Point4D(1, 1, 1, 0.05), PixelShaderConstantCallback(3)));

        public Brush Input { get => (Brush)GetValue(InputProperty); set => SetValue(InputProperty, value); }
        public Point4D Shape { get => (Point4D)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
        public Point4D Optics { get => (Point4D)GetValue(OpticsProperty); set => SetValue(OpticsProperty, value); }
        public Point4D Light { get => (Point4D)GetValue(LightProperty); set => SetValue(LightProperty, value); }
        public Point4D Tint { get => (Point4D)GetValue(TintProperty); set => SetValue(TintProperty, value); }

        public LiquidGlassEffect2()
        {
            if (Ready) PixelShader = _shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(ShapeProperty);
            UpdateShaderValue(OpticsProperty);
            UpdateShaderValue(LightProperty);
            UpdateShaderValue(TintProperty);
        }
    }

    /// <summary>
    /// Glass effect 3: the same idea as 2, finer. The corners are smooth curves (a squircle, as Apple draws them,
    /// not a circle joined to straight sides). The bevel's surface bends the light as real glass does (Snell's
    /// law, refract() with glass's index), each color by its own index (so the colors split as in a prism, only
    /// where it bends); the light shines on the curve (a highlight where the surface faces it, a softer one
    /// opposite), the edges brighten where you look at them at a grazing angle (Fresnel), and a soft shadow.
    /// </summary>
    internal sealed class LiquidGlassEffect3 : ShaderEffect
    {
        private const string Hlsl = @"
sampler2D input : register(s0);
float4 shape  : register(c0);   // picture width, height (px), margin (px), corner radius (px)
float4 optics : register(c1);   // thickness (px), bevel width (px), color split (x), saturation
float4 light  : register(c2);   // light direction x, y, shine, shadow
float4 tint   : register(c3);   // r, g, b, amount

// A rounded rectangle with squircle corners (power 4: the curve eases into the sides).
float box(float2 p, float2 b, float r)
{
    float2 q = abs(p) - b + r;
    float2 m = max(q, 0);
    float l = pow(pow(m.x, 4) + pow(m.y, 4), 0.25);
    return l + min(max(q.x, q.y), 0) - r;
}

float2 bent(float3 N, float eta, float thickness)
{
    float3 R = refract(float3(0, 0, -1), N, eta);
    return -R.xy / max(-R.z, 0.25) * thickness;      // the picture comes from further out, as through the curve
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 size = shape.xy;
    float2 px = uv * size;
    float2 c = size * 0.5;
    float2 halfBox = c - shape.z;
    float2 p = px - c;
    float d = box(p, halfBox, shape.w);

    float e = 1.0;
    float2 g = float2(box(p + float2(e, 0), halfBox, shape.w) - box(p - float2(e, 0), halfBox, shape.w),
                      box(p + float2(0, e), halfBox, shape.w) - box(p - float2(0, e), halfBox, shape.w));
    float2 n = g / max(length(g), 0.0001);

    // The surface: a round bevel from the edge to the flat top; its normal tilts outward on the bevel.
    float t = saturate(-d / optics.y);
    float u = 1 - t;
    float h = sqrt(saturate(1 - u * u));
    float slope = u / max(h, 0.2);
    float3 N = normalize(float3(n * slope, 1));

    // Bent by glass (index 1.5), each color a little differently.
    float k = 0.025 * optics.z;
    float3 col;
    col.r = tex2D(input, (px + bent(N, 1 / (1.5 - k), optics.x)) / size).r;
    col.g = tex2D(input, (px + bent(N, 1 / 1.5, optics.x)) / size).g;
    col.b = tex2D(input, (px + bent(N, 1 / (1.5 + k), optics.x)) / size).b;

    float lum = dot(col, float3(0.299, 0.587, 0.114));
    col = lerp(lum.xxx, col, optics.w);
    col = lerp(col, tint.rgb, tint.a);

    // Light on the curve: a highlight where the surface faces the light, a softer one opposite.
    float3 L = normalize(float3(light.xy, 0.55));
    float3 Lb = normalize(float3(-light.xy, 0.9));
    float3 H = normalize(L + float3(0, 0, 1));
    float3 Hb = normalize(Lb + float3(0, 0, 1));
    float spec = pow(saturate(dot(N, H)), 48) * 0.85 + pow(saturate(dot(N, Hb)), 24) * 0.25;
    float fresnel = 0.04 + 0.96 * pow(1 - N.z, 5);
    col += (spec * (1 - t) + fresnel * 0.35) * light.z;
    float rimLine = exp(-abs(d + 0.7) * 1.6);
    col += rimLine * light.z * 0.12;
    col = saturate(col);

    float a = saturate(0.5 - d);
    float sd = box(p - float2(0, 5), halfBox, shape.w);
    float shade = light.w * 0.22 * pow(saturate(1 - sd / 18), 2) * (1 - a);
    return float4(col * a, a + shade);
}";

        private static PixelShader? _shader;
        public static string Error { get; private set; } = "";

        public static bool Ready
        {
            get
            {
                if (_shader != null) return true;
                if (Error.Length > 0) return false;
                try
                {
                    var bytes = ShaderCompiler.Compile(Hlsl, "main", "ps_3_0", out string error);
                    if (bytes == null) { Error = error.Length > 0 ? error : "compile failed"; return false; }
                    var ps = new PixelShader();
                    ps.SetStreamSource(new MemoryStream(bytes));
                    ps.Freeze();
                    _shader = ps;
                    return true;
                }
                catch (Exception ex) { Error = ex.Message; CrashLog.Write("glass shader 3", ex); return false; }
            }
        }

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(LiquidGlassEffect3), 0);
        public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(nameof(Shape), typeof(Point4D), typeof(LiquidGlassEffect3),
            new UIPropertyMetadata(new Point4D(100, 100, 10, 10), PixelShaderConstantCallback(0)));
        public static readonly DependencyProperty OpticsProperty = DependencyProperty.Register(nameof(Optics), typeof(Point4D), typeof(LiquidGlassEffect3),
            new UIPropertyMetadata(new Point4D(34, 32, 1, 1.12), PixelShaderConstantCallback(1)));
        public static readonly DependencyProperty LightProperty = DependencyProperty.Register(nameof(Light), typeof(Point4D), typeof(LiquidGlassEffect3),
            new UIPropertyMetadata(new Point4D(-0.55, -0.85, 1, 1), PixelShaderConstantCallback(2)));
        public static readonly DependencyProperty TintProperty = DependencyProperty.Register(nameof(Tint), typeof(Point4D), typeof(LiquidGlassEffect3),
            new UIPropertyMetadata(new Point4D(1, 1, 1, 0.04), PixelShaderConstantCallback(3)));

        public Brush Input { get => (Brush)GetValue(InputProperty); set => SetValue(InputProperty, value); }
        public Point4D Shape { get => (Point4D)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
        public Point4D Optics { get => (Point4D)GetValue(OpticsProperty); set => SetValue(OpticsProperty, value); }
        public Point4D Light { get => (Point4D)GetValue(LightProperty); set => SetValue(LightProperty, value); }
        public Point4D Tint { get => (Point4D)GetValue(TintProperty); set => SetValue(TintProperty, value); }

        public LiquidGlassEffect3()
        {
            if (Ready) PixelShader = _shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(ShapeProperty);
            UpdateShaderValue(OpticsProperty);
            UpdateShaderValue(LightProperty);
            UpdateShaderValue(TintProperty);
        }
    }

    /// <summary>Windows' shader compiler (d3dcompiler_47.dll, part of Windows).</summary>
    internal static unsafe class ShaderCompiler
    {
        public static byte[]? Compile(string source, string entry, string target, out string error)
        {
            error = "";
            var src = Encoding.ASCII.GetBytes(source);
            int hr = D3DCompile(src, (IntPtr)src.Length, "glass", IntPtr.Zero, IntPtr.Zero, entry, target, 1u << 15 /* OPTIMIZATION_LEVEL3 */, 0, out var code, out var errors);
            if (errors != IntPtr.Zero)
            {
                error = Marshal.PtrToStringAnsi(BlobPointer(errors), (int)BlobSize(errors)) ?? "";
                Release(errors);
            }
            if (hr < 0 || code == IntPtr.Zero) return null;
            var bytes = new byte[(int)BlobSize(code)];
            Marshal.Copy(BlobPointer(code), bytes, 0, bytes.Length);
            Release(code);
            return bytes;
        }

        private static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];
        private static IntPtr BlobPointer(IntPtr blob) => ((delegate* unmanaged<IntPtr, IntPtr>)Slot(blob, 3))(blob);    // ID3DBlob::GetBufferPointer
        private static nuint BlobSize(IntPtr blob) => ((delegate* unmanaged<IntPtr, nuint>)Slot(blob, 4))(blob);         // ID3DBlob::GetBufferSize
        private static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged<IntPtr, uint>)Slot(obj, 2))(obj); }

        [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
        private static extern int D3DCompile(byte[] src, IntPtr size, string? name, IntPtr defines, IntPtr include,
            string entry, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
    }

    // ==== What's behind: the screen, from the graphics card =============================================

    /// <summary>
    /// What's under one glass window, live. All the glass windows share one capture of each screen (Windows
    /// allows only a few duplications at once, so each window having its own made the second one fail).
    /// </summary>
    internal sealed class GlassCapture : IDisposable
    {
        internal readonly Dispatcher Ui;
        internal readonly Action<byte[], int, int> Deliver;
        internal readonly object Lock = new();
        internal int X, Y, W, H;                 // the window on the screen (pixels)
        internal IntPtr Monitor;
        internal bool RegionChanged = true, Pending;
        internal volatile bool Busy, Gone;
        // On the capture thread only: the window's own copy off the graphics card.
        internal IntPtr Staging;
        internal int StageW, StageH;
        internal byte[] Buffer = Array.Empty<byte>();
        internal IntPtr StagingDevice;

        public GlassCapture(Dispatcher ui, Action<byte[], int, int> deliver)
        {
            Ui = ui;
            Deliver = deliver;
            GlassScreens.Add(this);
        }

        public void SetRegion(int x, int y, int w, int h, IntPtr monitor)
        {
            lock (Lock) { X = x; Y = y; W = w; H = h; Monitor = monitor; RegionChanged = true; }
        }

        public void Dispose() { Gone = true; GlassScreens.Remove(this); }
    }

    /// <summary>
    /// The screens behind the glass windows, live, on one thread. DXGI desktop duplication hands over a screen each
    /// time something on it changes (it waits in Windows otherwise); it's kept on the graphics card, and for each
    /// glass window on that screen the part under it is copied out (a small copy) and given to its UI thread. The
    /// glass windows are left out of the capture by Windows (display affinity), so this is what's behind them.
    /// </summary>
    internal static unsafe class GlassScreens
    {
        private sealed class Screen
        {
            public IntPtr Monitor, Device, Context, Dup, Copy;
            public int OutX, OutY, OutW, OutH;
        }

        private static readonly object _lock = new();
        private static readonly List<GlassCapture> _windows = new();
        private static readonly Dictionary<IntPtr, Screen> _screens = new();   // capture thread only
        private static Thread? _thread;

        public static void Add(GlassCapture w)
        {
            lock (_lock)
            {
                _windows.Add(w);
                if (_thread == null)
                {
                    _thread = new Thread(Run) { IsBackground = true, Name = "Wibn glass capture" };
                    _thread.Start();
                }
            }
        }

        public static void Remove(GlassCapture w) { lock (_lock) _windows.Remove(w); }

        private static void Run()
        {
            int failures = 0;
            while (true)
            {
                List<GlassCapture> windows;
                lock (_lock)
                {
                    windows = new List<GlassCapture>(_windows);
                    if (windows.Count == 0) { _thread = null; break; }   // the last one closed: the thread ends
                }
                // Closed windows' copies let go.
                foreach (var gone in _windowsSeen.FindAll(x => !windows.Contains(x))) { FreeWindow(gone); _windowsSeen.Remove(gone); }
                try
                {
                    // The screens the windows are on (set up as needed); the others let go.
                    var wanted = new HashSet<IntPtr>();
                    foreach (var w in windows) lock (w.Lock) if (w.Monitor != IntPtr.Zero) wanted.Add(w.Monitor);
                    foreach (var m in new List<IntPtr>(_screens.Keys)) if (!wanted.Contains(m)) { Free(_screens[m]); _screens.Remove(m); }
                    foreach (var m in wanted)
                        if (!_screens.ContainsKey(m))
                        {
                            var s = Open(m);
                            if (s != null) { _screens[m] = s; failures = 0; }
                            else if (failures++ < 3) TaskbarDiag.Log("glass test: screen capture didn't start, trying again");
                        }
                    if (_screens.Count == 0) { Thread.Sleep(wanted.Count == 0 ? 50 : 500); continue; }

                    // Each screen: wait (in Windows) for it to change, a short while at most, so a moved window is followed at once.
                    uint wait = (uint)Math.Max(1, 16 / _screens.Count);
                    foreach (var s in new List<Screen>(_screens.Values))
                    {
                        bool fresh = NextFrame(s, wait, out bool lost);
                        if (lost) { Free(s); _screens.Remove(s.Monitor); continue; }
                        if (s.Copy == IntPtr.Zero) continue;
                        foreach (var w in windows)
                        {
                            bool moved, here;
                            lock (w.Lock) { here = w.Monitor == s.Monitor; moved = w.RegionChanged; if (here) w.RegionChanged = false; }
                            if (here && (fresh || moved || w.Pending)) CopyOut(s, w);
                        }
                    }
                }
                catch (Exception ex) { CrashLog.Write("glass capture", ex); foreach (var s in _screens.Values) Free(s); _screens.Clear(); Thread.Sleep(500); }
            }
            foreach (var s in _screens.Values) Free(s);
            _screens.Clear();
            foreach (var w in new List<GlassCapture>(_windowsSeen)) FreeWindow(w);
        }

        private static readonly List<GlassCapture> _windowsSeen = new();

        // ---- Setting up: the graphics card and screen of a monitor -------------------------------------

        private static Screen? Open(IntPtr monitor)
        {
            var iidFactory = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");   // IDXGIFactory1
            if (CreateDXGIFactory1(&iidFactory, out var factory) < 0) return null;
            var s = new Screen { Monitor = monitor };
            IntPtr adapter = IntPtr.Zero, output = IntPtr.Zero;
            byte* desc = stackalloc byte[96];   // DXGI_OUTPUT_DESC
            try
            {
                for (uint a = 0; adapter == IntPtr.Zero; a++)
                {
                    IntPtr ad;
                    if (((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(factory, 7))(factory, a, &ad) < 0) break;   // EnumAdapters
                    for (uint o = 0; ; o++)
                    {
                        IntPtr op;
                        if (((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(ad, 7))(ad, o, &op) < 0) break;   // EnumOutputs
                        ((delegate* unmanaged<IntPtr, byte*, int>)Slot(op, 7))(op, desc);   // IDXGIOutput::GetDesc
                        if (*(IntPtr*)(desc + 88) == monitor)
                        {
                            s.OutX = *(int*)(desc + 64); s.OutY = *(int*)(desc + 68);
                            s.OutW = *(int*)(desc + 72) - s.OutX; s.OutH = *(int*)(desc + 76) - s.OutY;
                            adapter = ad; output = op;
                            break;
                        }
                        Release(op);
                    }
                    if (adapter == IntPtr.Zero) Release(ad);
                }
            }
            finally { Release(factory); }
            if (adapter == IntPtr.Zero) return null;
            try
            {
                if (D3D11CreateDevice(adapter, 0 /* UNKNOWN: this adapter */, IntPtr.Zero, 0x20 /* BGRA */, IntPtr.Zero, 0, 7, out s.Device, out _, out s.Context) < 0) { Free(s); return null; }
                var iidOutput1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
                IntPtr output1;
                if (((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Slot(output, 0))(output, &iidOutput1, &output1) < 0) { Free(s); return null; }
                IntPtr dup;
                int hr = ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(output1, 22))(output1, s.Device, &dup);   // DuplicateOutput
                Release(output1);
                if (hr < 0) { TaskbarDiag.Log($"glass test: DuplicateOutput failed 0x{hr:X8}"); Free(s); return null; }
                s.Dup = dup;
                TaskbarDiag.Log($"glass test: capturing the screen at {s.OutX},{s.OutY} {s.OutW}x{s.OutH}");
                return s;
            }
            finally { Release(output); Release(adapter); }
        }

        // ---- Each change on a screen ---------------------------------------------------------------

        /// <summary>A new picture of the screen, kept on the graphics card (false: nothing changed in that time).</summary>
        private static bool NextFrame(Screen s, uint waitMs, out bool lost)
        {
            lost = false;
            byte* info = stackalloc byte[64];
            IntPtr resource;
            int hr = ((delegate* unmanaged<IntPtr, uint, byte*, IntPtr*, int>)Slot(s.Dup, 8))(s.Dup, waitMs, info, &resource);   // AcquireNextFrame
            if (hr == unchecked((int)0x887A0027)) return false;    // DXGI_ERROR_WAIT_TIMEOUT: nothing new
            if (hr < 0) { lost = true; return false; }               // access lost (screen mode, secure desktop…): set up again
            try
            {
                var iidTexture = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");   // ID3D11Texture2D
                IntPtr texture;
                if (((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Slot(resource, 0))(resource, &iidTexture, &texture) < 0) return false;
                try
                {
                    if (s.Copy == IntPtr.Zero)
                    {
                        uint* desc = stackalloc uint[11];
                        ((delegate* unmanaged<IntPtr, uint*, void>)Slot(texture, 10))(texture, desc);   // ID3D11Texture2D::GetDesc
                        desc[2] = 1; desc[3] = 1;
                        desc[6] = 0; desc[7] = 0; desc[8] = 0; desc[9] = 0; desc[10] = 0;   // default use, no binding, no CPU access
                        IntPtr copy;
                        if (((delegate* unmanaged<IntPtr, uint*, IntPtr, IntPtr*, int>)Slot(s.Device, 5))(s.Device, desc, IntPtr.Zero, &copy) < 0) return false;   // CreateTexture2D
                        s.Copy = copy;
                    }
                    ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Slot(s.Context, 47))(s.Context, s.Copy, texture);   // CopyResource
                }
                finally { Release(texture); }
                return true;
            }
            finally
            {
                Release(resource);
                ((delegate* unmanaged<IntPtr, int>)Slot(s.Dup, 14))(s.Dup);   // ReleaseFrame
            }
        }

        /// <summary>The part under a window, copied off the graphics card and given to its UI (if it took the last one).</summary>
        private static void CopyOut(Screen s, GlassCapture w)
        {
            if (w.Gone) return;
            if (w.Busy) { w.Pending = true; return; }   // its UI is still drawing the last one: the newest goes after
            w.Pending = false;
            if (!_windowsSeen.Contains(w)) _windowsSeen.Add(w);
            int x, y, cw, ch;
            lock (w.Lock) { x = w.X - s.OutX; y = w.Y - s.OutY; cw = w.W; ch = w.H; }
            if (cw <= 0 || ch <= 0) return;
            // The window's staging copy belongs to a device: made again on another screen's device.
            if (w.Staging == IntPtr.Zero || w.StageW != cw || w.StageH != ch || w.StagingDevice != s.Device)
            {
                Release(w.Staging); w.Staging = IntPtr.Zero;
                uint* desc = stackalloc uint[11];
                desc[0] = (uint)cw; desc[1] = (uint)ch; desc[2] = 1; desc[3] = 1;
                desc[4] = 87;                    // DXGI_FORMAT_B8G8R8A8_UNORM
                desc[5] = 1; desc[6] = 0;
                desc[7] = 3;                     // D3D11_USAGE_STAGING
                desc[8] = 0; desc[9] = 0x20000;  // read by the CPU
                desc[10] = 0;
                IntPtr staging;
                if (((delegate* unmanaged<IntPtr, uint*, IntPtr, IntPtr*, int>)Slot(s.Device, 5))(s.Device, desc, IntPtr.Zero, &staging) < 0) return;
                w.Staging = staging; w.StageW = cw; w.StageH = ch; w.StagingDevice = s.Device;
            }
            if (w.Buffer.Length != cw * ch * 4) w.Buffer = new byte[cw * ch * 4];
            else Array.Clear(w.Buffer);

            int left = Math.Max(0, x), top = Math.Max(0, y), right = Math.Min(s.OutW, x + cw), bottom = Math.Min(s.OutH, y + ch);
            if (right > left && bottom > top)
            {
                uint* box = stackalloc uint[6];
                box[0] = (uint)left; box[1] = (uint)top; box[2] = 0; box[3] = (uint)right; box[4] = (uint)bottom; box[5] = 1;
                ((delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, uint*, void>)Slot(s.Context, 46))(
                    s.Context, w.Staging, 0, (uint)(left - x), (uint)(top - y), 0, s.Copy, 0, box);   // CopySubresourceRegion
                byte* mapped = stackalloc byte[16];
                if (((delegate* unmanaged<IntPtr, IntPtr, uint, int, uint, byte*, int>)Slot(s.Context, 14))(s.Context, w.Staging, 0, 1 /* READ */, 0, mapped) >= 0)   // Map
                {
                    byte* data = *(byte**)mapped;
                    int pitch = *(int*)(mapped + 8);
                    int rowBytes = (right - left) * 4;
                    fixed (byte* dst = w.Buffer)
                        for (int row = top - y; row < bottom - y; row++)
                            System.Buffer.MemoryCopy(data + row * pitch + (left - x) * 4, dst + row * cw * 4 + (left - x) * 4, rowBytes, rowBytes);
                    ((delegate* unmanaged<IntPtr, IntPtr, uint, void>)Slot(s.Context, 15))(s.Context, w.Staging, 0);   // Unmap
                }
            }
            // The same buffer each time: nothing is copied into it while its UI hasn't drawn it yet (Busy).
            w.Busy = true;
            var pixels = w.Buffer;
            w.Ui.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                try { if (!w.Gone) w.Deliver(pixels, cw, ch); }
                finally { w.Busy = false; }
            }));
        }

        private static void FreeWindow(GlassCapture w)
        {
            Release(w.Staging); w.Staging = IntPtr.Zero; w.StagingDevice = IntPtr.Zero;
        }

        private static void Free(Screen s)
        {
            // The windows' copies made on this screen's device go with it.
            foreach (var w in _windowsSeen) if (w.StagingDevice == s.Device && s.Device != IntPtr.Zero) FreeWindow(w);
            Release(s.Copy); s.Copy = IntPtr.Zero;
            Release(s.Dup); s.Dup = IntPtr.Zero;
            Release(s.Context); s.Context = IntPtr.Zero;
            Release(s.Device); s.Device = IntPtr.Zero;
        }

        private static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];
        private static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged<IntPtr, uint>)Slot(obj, 2))(obj); }

        [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(Guid* riid, out IntPtr factory);
        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint count,
            uint sdk, out IntPtr device, out int level, out IntPtr context);
    }
}
