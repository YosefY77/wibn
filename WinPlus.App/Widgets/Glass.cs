using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// The look of the widgets, the taskbar and the floating island (its switch is on the widgets page): matte black,
    /// nothing shining; the island takes the colors of what it shows (the song's picture, the Discord avatars).
    /// Nothing is captured from the screen, so it shows in streams too.
    /// </summary>
    internal static class Glass
    {
        private const string Key = @"Software\WinPlus\DeskWidgets";

        public static bool On
        {
            get { try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("Glass") is not int v || v != 0; } catch { return true; } }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Glass", value ? 1 : 0, RegistryValueKind.DWord);
                // Everything made again with (or without) it.
                DeskWidgets.Stop(); DeskWidgets.Apply();
                Island.Stop(); Island.Apply();
                TaskbarSettings.Notify();
                StartMenu.LookChanged();
            }
        }

        /// <summary>How see-through the black is, 0 (solid) to 100 (clear). Changes everything at once, as the slider moves.</summary>
        public static int Clear
        {
            get { try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("GlassClear") is int v ? Math.Clamp(v, 0, 100) : 0; } catch { return 0; } }
            set
            {
                value = Math.Clamp(value, 0, 100);
                using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("GlassClear", value, RegistryValueKind.DWord);
                Black.Color = BlackAt(value);
            }
        }

        /// <summary>What's behind blurred (Windows' own blur, so it shows in streams). Its strength is Windows' own.</summary>
        public static bool Blur
        {
            get { try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("GlassBlur") is int v && v != 0; } catch { return false; } }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("GlassBlur", value ? 1 : 0, RegistryValueKind.DWord);
                DeskWidgets.Stop(); DeskWidgets.Apply();
                Island.Stop(); Island.Apply();
                TaskbarSettings.Notify();
                StartMenu.LookChanged();
            }
        }

        // Never fully clear (alpha 1 at least): a fully clear pixel lets the mouse through, and a click there would miss the widget.
        /// <summary>How much more it blurs than Windows' own blur, 0 to 100. Changes everything at once, as the slider moves.</summary>
        public static int BlurMore
        {
            get { try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("GlassBlurMore") is int v ? Math.Clamp(v, 0, 100) : 40; } catch { return 40; } }
            set
            {
                value = Math.Clamp(value, 0, 100);
                using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("GlassBlurMore", value, RegistryValueKind.DWord);
                BlurMoreChanged?.Invoke();
            }
        }
        public static event Action? BlurMoreChanged;

        /// <summary>The slider's value as the blur's strength (Direct2D's standard deviation, in DIP).</summary>
        public static float BlurAmount => BlurMore * 0.4f;

        // In the widgets' color (matte black until one is picked), as see-through as the slider says.
        private static Color BlackAt(int clear)
        {
            var c = WidgetTheme.Shade;
            return Color.FromArgb((byte)Math.Max(1, Math.Round(255 * (1 - clear / 100.0))), c.R, c.G, c.B);
        }

        /// <summary>The widgets' color changed: the matte look takes it, live.</summary>
        public static void ColorChanged() => Black.Color = BlackAt(Clear);

        /// <summary>Matte black, the same everywhere (one brush, not frozen: the transparency slider changes it live).</summary>
        public static readonly SolidColorBrush Black = new(BlackAt(Clear));

        /// <summary>A bar's own color, or matte black with this look on.</summary>
        public static Brush Tint(Brush solid) => On ? Black : solid;

        /// <summary>A border's line (as it is: the edges aren't lit any more).</summary>
        public static Brush Line(Brush line) => line;

        /// <summary>The content as it is (the lit edge is gone; kept for the places that call it).</summary>
        public static UIElement Under(FrameworkElement content, double radius) => content;

        /// <summary>Nothing to do any more (no lit edge).</summary>
        public static void Refresh(object? under) { }
    }

    /// <summary>
    /// Windows' own blur behind a window, only where its shapes are (a widget's rounded frame, the taskbar's bars,
    /// the island), with smooth rounded edges. It's a second, empty window kept right behind the first: same place,
    /// same size, one step below it, shown and hidden with it. In it, Windows' composition draws the blur of what's
    /// behind (its "host backdrop", the same blur as Windows' acrylic) in rounded boxes at the shapes' places.
    ///
    /// Why this way: the first try (Windows' blur on the whole window, cut with a window region) blurred the whole
    /// box of the window (squares), because Windows' blur keeps to the window's box and not to its region. The
    /// composition draws only the boxes given, clipped with smooth edges. And it's a window of its own, not in the
    /// first window, because that one draws outside its shapes (the taskbar's icons grow above the bar).
    /// Everything follows from the window's own messages (moved, shown, hidden) and its layout, nothing is checked
    /// on a timer.
    /// </summary>
    internal sealed class Backdrop
    {
        /// <summary>
        /// A rounded box in the window, in DIP. With <paramref name="Hollow"/>: the box less a circle around that point
        /// (its radius the box's height): the inside of a curve, as the island's two "ears" where it meets the screen's edge.
        /// </summary>
        public readonly record struct Shape(Rect Box, double Radius, Point? Hollow = null);

        private readonly Window _front;
        private readonly Func<IEnumerable<Shape?>> _shapes;
        private IntPtr _frontHwnd, _backHwnd;
        private bool _backShown;
        private RECT _frontRect;                 // the front window, in screen pixels
        private Int32Rect _area = Int32Rect.Empty;   // where the shapes are in it (pixels): the blur window covers only that
        private Windows.UI.Composition.Desktop.DesktopWindowTarget? _target;
        private Windows.UI.Composition.ContainerVisual? _root;
        private readonly List<(Windows.UI.Composition.SpriteVisual sprite, Windows.UI.Composition.CompositionRoundedRectangleGeometry geometry)> _boxes = new();
        private readonly List<(Windows.UI.Composition.SpriteVisual sprite, Windows.UI.Composition.CompositionRadialGradientBrush cut)> _hollows = new();
        private string _last = "";

        /// <summary>A blur behind <paramref name="front"/> where <paramref name="shapes"/> are, if blur is on (else none).</summary>
        public static Backdrop? For(Window front, Func<IEnumerable<Shape?>> shapes) => Glass.On && Glass.Blur ? new Backdrop(front, shapes) : null;

        /// <summary>An element's rounded box in its window (none while it's hidden or empty).</summary>
        public static Shape? Box(FrameworkElement e, double radius) => Box(e, new Rect(0, 0, e.ActualWidth, e.ActualHeight), radius);

        /// <summary>A box drawn in an element, placed in its window.</summary>
        public static Shape? Box(FrameworkElement e, Rect inElement, double radius)
        {
            if (!e.IsVisible || inElement.Width < 1 || inElement.Height < 1 || Window.GetWindow(e) is not Window w) return null;
            try { return new Shape(e.TransformToAncestor(w).TransformBounds(inElement), radius); }
            catch { return null; }
        }

        private Backdrop(Window front, Func<IEnumerable<Shape?>> shapes)
        {
            _front = front;
            _shapes = shapes;
            if (new WindowInteropHelper(front).Handle != IntPtr.Zero) Start();
            else front.SourceInitialized += (_, _) => Start();
            front.LayoutUpdated += (_, _) => Update();
            Glass.BlurMoreChanged += OnBlurMore;
            front.Closed += (_, _) =>
            {
                Glass.BlurMoreChanged -= OnBlurMore;
                try { _target?.Dispose(); } catch { }
                _target = null;
                if (_backHwnd != IntPtr.Zero) DestroyWindow(_backHwnd);
                _backHwnd = IntPtr.Zero;
            };
        }

        /// <summary>The blur's strength changed (the slider): every box of this window blurs that much now.</summary>
        private void OnBlurMore()
        {
            float amount = Glass.BlurAmount;
            foreach (var (sprite, _) in _boxes)
                if (sprite.Brush is Windows.UI.Composition.CompositionEffectBrush e) e.Properties.InsertScalar("Blur.BlurAmount", amount);
        }

        /// <summary>Something in the window moves without a layout (a slide, an animation): the shapes again.</summary>
        public void Watch(Freezable moving) => moving.Changed += (_, _) => Update();

        /// <summary>
        /// The front window moved in the order of windows (over them, or back under them) with its blur, in one step:
        /// moved alone, the blur followed a moment later, and for that moment the front window showed without it (or
        /// the blur over the windows without it): it blinked.
        /// </summary>
        public void Stack(IntPtr after)
        {
            const uint flags = SWP_NOACTIVATE | 0x0001 /* NOSIZE */ | 0x0002 /* NOMOVE */;
            if (_backHwnd == IntPtr.Zero || !_backShown) { SetWindowPos(_frontHwnd, after, 0, 0, 0, 0, flags); return; }
            IntPtr batch = BeginDeferWindowPos(2);
            if (batch != IntPtr.Zero) batch = DeferWindowPos(batch, _frontHwnd, after, 0, 0, 0, 0, flags);
            if (batch != IntPtr.Zero) batch = DeferWindowPos(batch, _backHwnd, _frontHwnd, 0, 0, 0, 0, flags | SWP_NOOWNERZORDER);
            if (batch == IntPtr.Zero || !EndDeferWindowPos(batch))
            {
                SetWindowPos(_frontHwnd, after, 0, 0, 0, 0, flags);   // (Follow puts the blur right behind it)
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr BeginDeferWindowPos(int count);
        [DllImport("user32.dll")] private static extern IntPtr DeferWindowPos(IntPtr batch, IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool EndDeferWindowPos(IntPtr batch);

        private UIElement? _fadeWith;

        /// <summary>
        /// The blur as see-through as that element, all along its fade: the blur came at once while the menu faded
        /// in over it, so the blurred box showed first and the menu after, two layers one after the other.
        /// </summary>
        public Backdrop FadeWith(UIElement e)
        {
            _fadeWith = e;
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, e.GetType())
                .AddValueChanged(e, (_, _) => Dim());
            Dim();
            return this;
        }

        private void Dim()
        {
            if (_root != null && _fadeWith != null) _root.Opacity = (float)Math.Clamp(_fadeWith.Opacity, 0, 1);
        }

        private void Start()
        {
            try
            {
                _frontHwnd = new WindowInteropHelper(_front).Handle;
                // No picture of its own (NOREDIRECTIONBITMAP): only what the composition draws in it.
                _backHwnd = CreateWindowEx(WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, ClassName(), "Wibn blur", WS_POPUP,
                    0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
                if (_backHwnd == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
                // A plain (non-UWP) window gets the real host backdrop only when it asks for it; without this Windows
                // draws the host backdrop brush as a flat fill, which is why it wasn't see-through.
                int yes = 1;
                int hr = DwmSetWindowAttribute(_backHwnd, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, ref yes, sizeof(int));
                if (hr != 0) CrashLog.Write("backdrop", new System.ComponentModel.Win32Exception(hr, $"DWMWA_USE_HOSTBACKDROPBRUSH failed 0x{hr:X8}"));
                var compositor = Composition.Compositor;
                _target = Composition.TargetFor(compositor, _backHwnd);
                _root = compositor.CreateContainerVisual();
                Dim();
                _target.Root = _root;
                HwndSource.FromHwnd(_frontHwnd)?.AddHook(Hook);
                Follow();
            }
            catch (Exception ex) { CrashLog.Write("backdrop", ex); }
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_WINDOWPOSCHANGED) Follow();
            return IntPtr.Zero;
        }

        /// <summary>Right behind the window, where it is, shown when it's shown.</summary>
        private void Follow()
        {
            if (_backHwnd == IntPtr.Zero) return;
            if (!IsWindowVisible(_frontHwnd) || IsIconic(_frontHwnd))
            {
                if (_backShown) { ShowWindow(_backHwnd, 0 /* SW_HIDE */); _backShown = false; }
                return;
            }
            GetWindowRect(_frontHwnd, out _frontRect);
            KeepOwner();
            Place();
            Update();
        }

        /// <summary>
        /// The blur window has the same owner as the front window (the desktop, for the widgets and the island), so
        /// Windows keeps it in the same place among the windows: right under the front one. Without an owner it was
        /// a window of its own that Windows restacks by itself, and it could end up over your apps' windows while
        /// its front window stayed under them: an invisible window there that caught your clicks.
        /// (Checked each time the front window moves: its owner can be set after the blur starts.)
        /// </summary>
        private void KeepOwner()
        {
            IntPtr owner = GetWindow(_frontHwnd, 4 /* GW_OWNER */);
            if (GetWindow(_backHwnd, 4) != owner) SetWindowLongPtr(_backHwnd, -8 /* GWLP_HWNDPARENT */, owner);
        }

        /// <summary>
        /// The blur window over the shapes only, not the whole front window. It can't let clicks through to other apps'
        /// windows (HTTRANSPARENT passes them on only to windows of its own thread), so as big as the front window
        /// (the island's room to grow, the taskbar's room for its icons to grow) it caught the clicks there whenever it
        /// was over another window: a window's title bar next to the island couldn't be dragged.
        /// </summary>
        private void Place()
        {
            // Only while the front window shows: the shapes change (and call this) also while it's hidden, and the
            // blur window came back by itself then, a box the size of the taskbar left on the screen.
            if (!IsWindowVisible(_frontHwnd) || IsIconic(_frontHwnd))
            {
                if (_backShown) { ShowWindow(_backHwnd, 0 /* SW_HIDE */); _backShown = false; }
                return;
            }
            var a = _area;
            SetWindowPos(_backHwnd, _frontHwnd, _frontRect.Left + a.X, _frontRect.Top + a.Y, a.Width, a.Height,
                SWP_NOACTIVATE | SWP_NOOWNERZORDER | (_backShown ? 0 : SWP_SHOWWINDOW));
            _backShown = true;
            if (_root != null) _root.Offset = new System.Numerics.Vector3(-a.X, -a.Y, 0);   // the boxes stay where they are on the screen
        }

        /// <summary>The blurred boxes where the shapes are now (in pixels), if they changed.</summary>
        public void Update()
        {
            if (_root == null || PresentationSource.FromVisual(_front) is not { CompositionTarget: { } ct }) return;
            var m = ct.TransformToDevice;
            var now = new List<(Rect box, double radius)>();
            var hollow = new List<(Rect box, Point center)>();
            foreach (var shape in _shapes())
                if (shape is { } s)
                {
                    var b = s.Box;
                    var px = new Rect(b.X * m.M11, b.Y * m.M22, b.Width * m.M11, b.Height * m.M22);
                    if (s.Hollow is Point c) hollow.Add((px, new Point(c.X * m.M11, c.Y * m.M22)));
                    else now.Add((px, s.Radius * m.M11));
                }
            // Just around the shapes (whole pixels, inside the front window).
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (var (box, _) in now) { x0 = Math.Min(x0, box.Left); y0 = Math.Min(y0, box.Top); x1 = Math.Max(x1, box.Right); y1 = Math.Max(y1, box.Bottom); }
            foreach (var (box, _) in hollow) { x0 = Math.Min(x0, box.Left); y0 = Math.Min(y0, box.Top); x1 = Math.Max(x1, box.Right); y1 = Math.Max(y1, box.Bottom); }
            var area = Int32Rect.Empty;
            if (x1 > x0 && y1 > y0)
            {
                int w = _frontRect.Right - _frontRect.Left, h = _frontRect.Bottom - _frontRect.Top;
                int l = Math.Clamp((int)Math.Floor(x0), 0, w), t = Math.Clamp((int)Math.Floor(y0), 0, h);
                int r = Math.Clamp((int)Math.Ceiling(x1), 0, w), b = Math.Clamp((int)Math.Ceiling(y1), 0, h);
                area = new Int32Rect(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
            }
            if (!area.Equals(_area)) { _area = area; Place(); }

            var key = string.Join(";", now.ConvertAll(x => $"{x.box.X:0.#},{x.box.Y:0.#},{x.box.Width:0.#},{x.box.Height:0.#},{x.radius:0.#}"))
                      + "|" + string.Join(";", hollow.ConvertAll(x => $"{x.box.X:0.#},{x.box.Y:0.#},{x.box.Width:0.#},{x.box.Height:0.#},{x.center.X:0.#},{x.center.Y:0.#}"));
            if (key == _last) return;
            _last = key;
            var compositor = Composition.Compositor;
            while (_boxes.Count < now.Count)
            {
                var geometry = compositor.CreateRoundedRectangleGeometry();
                var sprite = compositor.CreateSpriteVisual();
                sprite.Brush = Composition.BlurBrush(compositor);   // the blur of what's behind the window, blurred more
                sprite.Clip = compositor.CreateGeometricClip(geometry);   // rounded, with smooth edges
                _root.Children.InsertAtTop(sprite);
                _boxes.Add((sprite, geometry));
            }
            for (int i = 0; i < _boxes.Count; i++)
            {
                var (sprite, geometry) = _boxes[i];
                if (i >= now.Count) { sprite.IsVisible = false; continue; }
                var (box, radius) = now[i];
                sprite.IsVisible = true;
                sprite.Offset = new System.Numerics.Vector3((float)box.X, (float)box.Y, 0);
                sprite.Size = new System.Numerics.Vector2((float)box.Width, (float)box.Height);
                geometry.Size = sprite.Size;
                geometry.CornerRadius = new System.Numerics.Vector2((float)radius, (float)radius);
            }
            UpdateHollows(compositor, hollow);
        }

        private bool _noHollows;   // the composition couldn't make them (logged once): the plain boxes still blur

        /// <summary>
        /// The inside of a curve: the blur masked by a round gradient, clear inside the circle and solid outside it (with
        /// a one-pixel soft edge), so it ends exactly on the curve. Rounded boxes can't make that shape.
        /// </summary>
        private void UpdateHollows(Windows.UI.Composition.Compositor compositor, List<(Rect box, Point center)> hollow)
        {
            if (_noHollows || _root == null) return;
            try
            {
                while (_hollows.Count < hollow.Count)
                {
                    var cut = compositor.CreateRadialGradientBrush();
                    cut.MappingMode = Windows.UI.Composition.CompositionMappingMode.Absolute;
                    cut.ExtendMode = Windows.UI.Composition.CompositionGradientExtendMode.Clamp;
                    var mask = compositor.CreateMaskBrush();
                    mask.Source = Composition.BlurBrush(compositor);
                    mask.Mask = cut;
                    var sprite = compositor.CreateSpriteVisual();
                    sprite.Brush = mask;
                    _root.Children.InsertAtTop(sprite);
                    _hollows.Add((sprite, cut));
                }
                for (int i = 0; i < _hollows.Count; i++)
                {
                    var (sprite, cut) = _hollows[i];
                    if (i >= hollow.Count) { sprite.IsVisible = false; continue; }
                    var (box, center) = hollow[i];
                    float r = (float)box.Height;   // the curve's radius: the box is as tall as it (it may be a pixel wider, into the body)
                    sprite.IsVisible = true;
                    sprite.Offset = new System.Numerics.Vector3((float)box.X, (float)box.Y, 0);
                    sprite.Size = new System.Numerics.Vector2((float)box.Width, (float)box.Height);
                    cut.EllipseCenter = new System.Numerics.Vector2((float)(center.X - box.X), (float)(center.Y - box.Y));
                    cut.EllipseRadius = new System.Numerics.Vector2(r, r);
                    float edge = r <= 1 ? 0 : Math.Max(0, 1 - 1.2f / r);   // the last pixel inside the circle fades, for a smooth curve
                    cut.ColorStops.Clear();
                    cut.ColorStops.Add(compositor.CreateColorGradientStop(0, new Windows.UI.Color { A = 0, R = 255, G = 255, B = 255 }));
                    cut.ColorStops.Add(compositor.CreateColorGradientStop(edge, new Windows.UI.Color { A = 0, R = 255, G = 255, B = 255 }));
                    cut.ColorStops.Add(compositor.CreateColorGradientStop(1, new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 }));
                }
            }
            catch (Exception ex)
            {
                _noHollows = true;
                CrashLog.Write("backdrop curve", ex);
            }
        }

        // ---- The plain window's class: the mouse goes through it.

        private static WndProc? _proc;   // kept alive: Windows calls it
        private static string? _class;

        private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static string ClassName()
        {
            if (_class != null) return _class;
            _proc = (h, m, w, l) => m == 0x0084 /* WM_NCHITTEST */ ? (IntPtr)(-1) /* HTTRANSPARENT */ : DefWindowProc(h, m, w, l);
            var wc = new WNDCLASS { lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = GetModuleHandle(null), lpszClassName = "WibnBlurBehind" };
            RegisterClass(ref wc);
            return _class = wc.lpszClassName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASS
        {
            public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName; public string lpszClassName;
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const uint WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        private const uint WS_POPUP = 0x80000000, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200, SWP_SHOWWINDOW = 0x0040;

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WNDCLASS wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    }

    /// <summary>Windows' composition for plain windows (one compositor, on the UI thread).</summary>
    internal static class Composition
    {
        private static Windows.UI.Composition.Compositor? _compositor;
        private static IntPtr _queue;   // the thread's dispatcher queue controller, kept for the app's life

        public static Windows.UI.Composition.Compositor Compositor
        {
            get
            {
                if (_compositor != null) return _compositor;
                // The composition needs a dispatcher queue on this thread (WPF's thread has none of its own).
                if (Windows.System.DispatcherQueue.GetForCurrentThread() == null)
                {
                    var options = new DispatcherQueueOptions { dwSize = Marshal.SizeOf<DispatcherQueueOptions>(), threadType = 2 /* DQTYPE_THREAD_CURRENT */, apartmentType = 2 /* DQTAT_COM_STA */ };
                    Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out _queue));
                }
                return _compositor = new Windows.UI.Composition.Compositor();
            }
        }

        /// <summary>The composition's drawing in a plain window (over its own content).</summary>
        public static unsafe Windows.UI.Composition.Desktop.DesktopWindowTarget TargetFor(Windows.UI.Composition.Compositor compositor, IntPtr hwnd)
        {
            IntPtr unknown = ((WinRT.IWinRTObject)compositor).NativeObject.ThisPtr;
            var iid = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807");   // ICompositorDesktopInterop
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref iid, out IntPtr interop));
            try
            {
                // ICompositorDesktopInterop::CreateDesktopWindowTarget, right after IUnknown's three.
                var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)(*(IntPtr**)interop)[3];
                IntPtr target;
                Marshal.ThrowExceptionForHR(create(interop, hwnd, 1, &target));
                try { return Windows.UI.Composition.Desktop.DesktopWindowTarget.FromAbi(target); }
                finally { Marshal.Release(target); }
            }
            finally { Marshal.Release(interop); }
        }

        private static Windows.UI.Composition.CompositionEffectFactory? _blur;
        private static bool _blurFailed;

        /// <summary>
        /// What's behind the window blurred by Windows (its host backdrop), then blurred more by a Gaussian blur as
        /// strong as the slider says. If this Windows can't make the Gaussian blur, Windows' own blur alone (noted in the log).
        /// </summary>
        public static Windows.UI.Composition.CompositionBrush BlurBrush(Windows.UI.Composition.Compositor compositor)
        {
            if (_blur == null && !_blurFailed)
            {
                try
                {
                    var effect = GaussianBlur.Create("Blur", Glass.BlurAmount, new Windows.UI.Composition.CompositionEffectSourceParameter("backdrop"));
                    _blur = compositor.CreateEffectFactory(effect, new[] { "Blur.BlurAmount" });
                }
                catch (Exception ex) { _blurFailed = true; CrashLog.Write("backdrop blur effect", ex); }
            }
            if (_blur == null) return compositor.CreateHostBackdropBrush();
            var brush = _blur.CreateBrush();
            brush.SetSourceParameter("backdrop", compositor.CreateHostBackdropBrush());
            brush.Properties.InsertScalar("Blur.BlurAmount", Glass.BlurAmount);
            return brush;
        }

        [StructLayout(LayoutKind.Sequential)] private struct DispatcherQueueOptions { public int dwSize, threadType, apartmentType; }
        [DllImport("CoreMessaging.dll")] private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);
    }

    /// <summary>The lively colors in a picture or on the screen in an element, and where they are.</summary>
    internal static class ColorPick
    {
        public static readonly Brush Neutral = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)));
        private static Brush Frozen(Brush b) { b.Freeze(); return b; }

        /// <summary>The lively colors in an element (a small picture of it), each with where it is across (0..1), left to right.</summary>
        public static List<(double at, Color color)> AlongX(FrameworkElement e)
        {
            try
            {
                int w = Math.Max(8, (int)(e.ActualWidth / 4)), h = Math.Max(4, (int)(e.ActualHeight / 4));
                var rtb = new RenderTargetBitmap(w, h, 24, 24, PixelFormats.Pbgra32);   // a quarter of its size
                rtb.Render(e);
                return Pick(rtb, byX: true);
            }
            catch { return new(); }
        }

        /// <summary>The lively colors in a picture (an album cover, an avatar), the strongest first.</summary>
        public static List<Color> Of(ImageSource? img)
        {
            if (img is not BitmapSource b || b.PixelWidth == 0) return new();
            try
            {
                double k = 32.0 / Math.Max(b.PixelWidth, b.PixelHeight);
                BitmapSource small = k < 1 ? new TransformedBitmap(b, new ScaleTransform(k, k)) : b;
                var list = Pick(new FormatConvertedBitmap(small, PixelFormats.Pbgra32, null, 0), byX: false);
                return list.ConvertAll(x => x.color);
            }
            catch { return new(); }
        }

        /// <summary>
        /// The lively colors: pixels colorful and bright enough, grouped by hue (12 groups), the groups with a real
        /// share kept (up to 4), each as the average of its pixels made bright and vivid.
        /// </summary>
        private static List<(double at, Color color)> Pick(BitmapSource src, bool byX)
        {
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new int[w * h];
            src.CopyPixels(px, w * 4, 0);
            var weight = new double[12]; var sx = new double[12]; var sr = new double[12]; var sg = new double[12]; var sb = new double[12];
            double total = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int v = px[y * w + x];
                    int a = (v >> 24) & 0xFF;
                    if (a < 128) continue;
                    double r = ((v >> 16) & 0xFF) / (double)a, g = ((v >> 8) & 0xFF) / (double)a, bl = (v & 0xFF) / (double)a;   // un-premultiplied
                    double max = Math.Max(r, Math.Max(g, bl)), min = Math.Min(r, Math.Min(g, bl));
                    double sat = max <= 0 ? 0 : (max - min) / max;
                    if (sat < 0.28 || max < 0.3) continue;
                    double hue;
                    if (max == r) hue = ((g - bl) / (max - min) + 6) % 6;
                    else if (max == g) hue = (bl - r) / (max - min) + 2;
                    else hue = (r - g) / (max - min) + 4;
                    int bin = Math.Clamp((int)(hue * 2), 0, 11);
                    double wt = sat * max;
                    weight[bin] += wt; sx[bin] += wt * (x + 0.5) / w;
                    sr[bin] += wt * r; sg[bin] += wt * g; sb[bin] += wt * bl;
                    total += wt;
                }
            var result = new List<(double at, Color color, double weight)>();
            if (total <= 0) return new();
            for (int i = 0; i < 12; i++)
            {
                if (weight[i] < total * 0.06) continue;
                result.Add((sx[i] / weight[i], Vivid(sr[i] / weight[i], sg[i] / weight[i], sb[i] / weight[i]), weight[i]));
            }
            result.Sort((p, q) => q.weight.CompareTo(p.weight));
            if (result.Count > 4) result.RemoveRange(4, result.Count - 4);
            if (byX) result.Sort((p, q) => p.at.CompareTo(q.at));
            return result.ConvertAll(x => (x.at, x.color));
        }

        /// <summary>A color made bright and vivid (its hue kept): for light.</summary>
        private static Color Vivid(double r, double g, double b)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            if (max <= 0) return Colors.White;
            double sat = Math.Max((max - min) / max, 0.6);
            // Same hue, brightness 1, the saturation at least 0.6.
            double Chan(double c) => 1 - sat * (1 - (max - min <= 0 ? 1 : (c - min) / (max - min)));
            return Color.FromRgb((byte)(255 * Chan(r)), (byte)(255 * Chan(g)), (byte)(255 * Chan(b)));
        }

        /// <summary>Left to right through the colors where they are (one color: all of it; none: a faint white).</summary>
        public static Brush Gradient(List<(double at, Color color)> colors)
        {
            if (colors.Count == 0) return Neutral;
            if (colors.Count == 1) { var one = new SolidColorBrush(colors[0].color); one.Freeze(); return one; }
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            foreach (var (at, color) in colors) brush.GradientStops.Add(new GradientStop(color, at));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// Live glass behind an element: what's on the screen behind its window (its window left out of the capture),
    /// blurred lightly and bent at the edges like a lens, with a light rim (Glass effect 2). It follows the
    /// element wherever it is, as big as it is (a widget, the dock, the island as it grows).
    /// </summary>
    internal sealed class GlassLayer : Grid
    {
        private const double Room = 34;   // around it (DIP): what its edges bend in comes from there
        private readonly double _radius;
        private readonly Image _image = new() { Stretch = Stretch.Fill };
        private readonly BlurEffect _blur = new() { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality, Radius = 14 };
        private readonly MatteGlassEffect _effect = new();
        private WriteableBitmap? _bitmap;
        private GlassCapture? _capture;
        private Window? _window;
        private IntPtr _hwnd;
        private int _x, _y, _w, _h;

        public GlassLayer(double radius)
        {
            _radius = radius;
            IsHitTestVisible = false;
            ClipToBounds = true;
            _image.Effect = _blur;
            var holder = new Border { Child = _image, Margin = new Thickness(-Room) };
            if (MatteGlassEffect.Ready) holder.Effect = _effect;
            Children.Add(holder);
            Loaded += (_, _) => Attach();
            Unloaded += (_, _) => Detach();
        }

        private void Attach()
        {
            _window = Window.GetWindow(this);
            if (_window == null) return;
            _hwnd = new WindowInteropHelper(_window).Handle;
            if (_hwnd == IntPtr.Zero) return;
            // Left out of every screen capture (once per window): the capture shows what's behind it, not itself.
            SetWindowDisplayAffinity(_hwnd, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);
            _capture ??= new GlassCapture(Dispatcher, OnFrame);
            LayoutUpdated += OnLayout;
            _window.LocationChanged += OnMoved;
            OnLayout(null, EventArgs.Empty);
        }

        private void Detach()
        {
            LayoutUpdated -= OnLayout;
            if (_window != null) _window.LocationChanged -= OnMoved;
            _capture?.Dispose();
            _capture = null;
        }

        private void OnMoved(object? sender, EventArgs e) => OnLayout(sender, e);

        /// <summary>Where it is on the screen now (with the room around it), told to the capture when it changed.</summary>
        private void OnLayout(object? sender, EventArgs e)
        {
            if (_capture == null || _hwnd == IntPtr.Zero || !IsVisible || ActualWidth <= 0) return;
            try
            {
                var a = PointToScreen(new Point(-Room, -Room));
                var b = PointToScreen(new Point(ActualWidth + Room, ActualHeight + Room));
                int x = (int)Math.Round(Math.Min(a.X, b.X)), y = (int)Math.Round(Math.Min(a.Y, b.Y));
                int w = (int)Math.Round(Math.Abs(b.X - a.X)), h = (int)Math.Round(Math.Abs(b.Y - a.Y));
                if (x == _x && y == _y && w == _w && h == _h) return;
                _x = x; _y = y; _w = w; _h = h;
                _capture.SetRegion(x, y, w, h, MonitorFromWindow(_hwnd, 2 /* NEAREST */));
            }
            catch { }   // not on the screen yet
        }

        private void OnFrame(byte[] pixels, int w, int h)
        {
            if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                _bitmap = new WriteableBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Bgr32, null);
                _image.Source = _bitmap;
            }
            _bitmap.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
            MatteGlassEffect.Set(_effect, _blur, w, h, Room, _radius, VisualTreeHelper.GetDpi(this).DpiScaleX, Math.Min(ActualWidth, ActualHeight));
        }

        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    }

    /// <summary>
    /// Matte black glass: what's behind comes in heavily blurred and is darkened almost to black (a hint of its
    /// colors stays, as frosted smoked glass), and the edges glow with the colors just outside them (what's
    /// around it lights its rim: a bright thin line, and a soft glow fading inward), brighter at the top.
    /// </summary>
    internal sealed class MatteGlassEffect : ShaderEffect
    {
        private const string Hlsl = @"
sampler2D input : register(s0);
float4 shape : register(c0);   // picture width, height (px), margin (px), corner radius (px)
float4 look  : register(c1);   // darkness (0..1), rim width (px), glow width (px), rim strength
float4 more  : register(c2);   // how far outside the colors are taken (px), color boost

float box(float2 p, float2 b, float r)
{
    float2 q = abs(p) - b + r;
    float2 m = max(q, 0);
    float l = pow(pow(m.x, 4) + pow(m.y, 4), 0.25);   // squircle corners
    return l + min(max(q.x, q.y), 0) - r;
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 size = shape.xy;
    float2 px = uv * size;
    float2 c = size * 0.5;
    float2 halfBox = c - shape.z;
    float2 p = px - c;
    float d = box(p, halfBox, shape.w);                 // < 0 inside

    float e = 1.0;
    float2 g = float2(box(p + float2(e, 0), halfBox, shape.w) - box(p - float2(e, 0), halfBox, shape.w),
                      box(p + float2(0, e), halfBox, shape.w) - box(p - float2(0, e), halfBox, shape.w));
    float2 n = g / max(length(g), 0.0001);
    float2 t = float2(-n.y, n.x);

    // The body: smoked, matte black, a hint of what's behind.
    float3 behind = tex2D(input, uv).rgb;
    float3 body = lerp(behind, float3(0.035, 0.035, 0.04), look.x);

    // The colors around it: taken a little outside the edge (three points along it), made livelier.
    float inside = max(-d, 0);
    float2 outP = px + n * (inside + more.x);
    float3 amb = tex2D(input, outP / size).rgb
               + tex2D(input, (outP + t * 16) / size).rgb
               + tex2D(input, (outP - t * 16) / size).rgb;
    amb /= 3;
    float al = dot(amb, float3(0.299, 0.587, 0.114));
    amb = saturate(lerp(al.xxx, amb, more.y) * 1.3 + 0.06);

    // The rim: a bright thin line, and a soft glow fading inward; a little brighter along the top.
    float rim = exp(-pow(inside / look.y, 2));
    float glow = exp(-inside / look.z);
    float top = 0.75 + 0.25 * saturate(-n.y);
    float3 col = body + amb * (rim * look.w + glow * 0.28) * top;
    col = saturate(col);

    float a = saturate(0.5 - d);
    return float4(col * a, a);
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
                    ps.SetStreamSource(new System.IO.MemoryStream(bytes));
                    ps.Freeze();
                    _shader = ps;
                    return true;
                }
                catch (Exception ex) { Error = ex.Message; CrashLog.Write("matte glass shader", ex); return false; }
            }
        }

        /// <summary>Its settings for a picture of w×h pixels with this room around it (DIP) and corner radius (DIP).</summary>
        public static void Set(MatteGlassEffect fx, BlurEffect blur, int w, int h, double room, double radius, double scale, double smallSide)
        {
            blur.Radius = 14 * scale;
            fx.Shape = new Point4D(w, h, room * scale, Math.Max(0, radius) * scale);
            double rim = 1.6 * scale, glow = Math.Clamp(smallSide * 0.18, 6, 16) * scale;
            fx.Look = new Point4D(0.86, rim, glow, 1.15);
            fx.More = new Point4D(10 * scale, 1.7, 0, 0);
        }

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(MatteGlassEffect), 0);
        public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(nameof(Shape), typeof(Point4D), typeof(MatteGlassEffect),
            new UIPropertyMetadata(new Point4D(100, 100, 10, 10), PixelShaderConstantCallback(0)));
        public static readonly DependencyProperty LookProperty = DependencyProperty.Register(nameof(Look), typeof(Point4D), typeof(MatteGlassEffect),
            new UIPropertyMetadata(new Point4D(0.86, 1.6, 10, 1.15), PixelShaderConstantCallback(1)));
        public static readonly DependencyProperty MoreProperty = DependencyProperty.Register(nameof(More), typeof(Point4D), typeof(MatteGlassEffect),
            new UIPropertyMetadata(new Point4D(10, 1.7, 0, 0), PixelShaderConstantCallback(2)));

        public Brush Input { get => (Brush)GetValue(InputProperty); set => SetValue(InputProperty, value); }
        public Point4D Shape { get => (Point4D)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
        public Point4D Look { get => (Point4D)GetValue(LookProperty); set => SetValue(LookProperty, value); }
        public Point4D More { get => (Point4D)GetValue(MoreProperty); set => SetValue(MoreProperty, value); }

        public MatteGlassEffect()
        {
            if (Ready) PixelShader = _shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(ShapeProperty);
            UpdateShaderValue(LookProperty);
            UpdateShaderValue(MoreProperty);
        }
    }
}
