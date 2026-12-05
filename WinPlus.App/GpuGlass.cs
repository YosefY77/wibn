using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace WinPlus
{
    /// <summary>
    /// The live glass (the taskbar's, the info bars', the desktop panel's) drawn by the graphics card, at the
    /// screen's own frame rate: WibnGlass.dll. It gets what's behind from Windows straight on the card (only when
    /// something changed) and shows each glass in a little window of its own right under its Wibn window, so no
    /// screen copies go through the processor. When it can't work on a PC (or for one glass), the glass is drawn
    /// the old way (<see cref="LiquidGlass"/>).
    /// </summary>
    internal static unsafe class GpuGlass
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Look
        {
            public float Radius, Bezel, Bend, Dispersion, Sigma, TintR, TintG, TintB, TintA, Rim, Scale;
            public float Spot;   // the light under the mouse: its size in pixels (0 = from the glass's size)
            public float RimSpot;   // the edge's light near the mouse, 0–1 (as strong as the taskbar's everywhere)
            public float FaceLight;   // the light on the glass itself under the mouse (not the edges'), 0–1
            public float Reach;   // how far out the edge shows what's beside it, pixels
        }

        private static bool _tried, _off;
        private static int _failures;
        private static IntPtr _lib;
        private static delegate* unmanaged<int> _available;
        private static delegate* unmanaged<IntPtr, int, int, int, int, Look*, IntPtr> _create;
        private static delegate* unmanaged<IntPtr, void> _destroy;
        private static delegate* unmanaged<IntPtr, float, void> _setOpacity;
        private static delegate* unmanaged<IntPtr, int> _state;
        private static delegate* unmanaged<IntPtr, float> _light;
        private static delegate* unmanaged<IntPtr, IntPtr> _hwnd;
        private static delegate* unmanaged<int, void> _pause;
        private static delegate* unmanaged<IntPtr, float, float, int, void> _setPointer;
        private static delegate* unmanaged<char*, int, int> _lastError;
        private static delegate* unmanaged<IntPtr, int, int, int, int, int, void> _slide;
        private static delegate* unmanaged<IntPtr, int, int, int, int, void> _resize;

        /// <summary>Can a glass take a new size without being made again (see <see cref="Resize"/>)?</summary>
        public static bool CanResize => _lib != IntPtr.Zero && _resize != null;

        /// <summary>A new size and place in its window (pixels); it stays on the screen meanwhile.</summary>
        public static void Resize(IntPtr g, int offX, int offY, int w, int h) { if (CanResize && g != IntPtr.Zero) _resize(g, offX, offY, w, h); }

        /// <summary>Can it slide a window with its glass (see <see cref="Slide"/>)?</summary>
        public static bool CanSlide => _lib != IntPtr.Zero && _slide != null;

        /// <summary>
        /// The window slides from (x0, y0) to (x1, y1) (screen pixels) in ms, moved by the glass's own thread in
        /// the same screen frame as its glass (moved from Wibn's thread, the glass was a frame behind now and then
        /// and shook). ms 0: it stops where it is.
        /// </summary>
        public static void Slide(IntPtr owner, int x0, int y0, int x1, int y1, int ms) { if (CanSlide) _slide(owner, x0, y0, x1, y1, ms); }

        /// <summary>Can the live glass be drawn by the graphics card on this PC?</summary>
        public static bool Usable
        {
            get
            {
                if (_off) return false;
                if (!_tried) Load();
                return _lib != IntPtr.Zero && _available() == 1;
            }
        }

        public static IntPtr Create(IntPtr owner, int offX, int offY, int w, int h, Look look) =>
            _lib == IntPtr.Zero ? IntPtr.Zero : _create(owner, offX, offY, w, h, &look);

        public static void Destroy(IntPtr g) { if (_lib != IntPtr.Zero && g != IntPtr.Zero) _destroy(g); }
        public static void SetOpacity(IntPtr g, double a) { if (_lib != IntPtr.Zero && g != IntPtr.Zero) _setOpacity(g, (float)a); }

        /// <summary>The mouse on the glass at (x, y) pixels, or gone from it: the light follows it.</summary>
        public static void SetPointer(IntPtr g, float x, float y, bool inside) { if (_lib != IntPtr.Zero && g != IntPtr.Zero) _setPointer(g, x, y, inside ? 1 : 0); }

        /// <summary>0 starting, 1 on, -1 it can't (the glass is then drawn the old way).</summary>
        public static int State(IntPtr g) => _lib == IntPtr.Zero || g == IntPtr.Zero ? -1 : _state(g);

        /// <summary>How light it is behind (0–1), below 0 not known yet.</summary>
        public static float Light(IntPtr g) => _lib == IntPtr.Zero || g == IntPtr.Zero ? -1 : _light(g);

        /// <summary>The glass's own little window (out of screen copies, like its Wibn window).</summary>
        public static IntPtr Hwnd(IntPtr g) => _lib == IntPtr.Zero || g == IntPtr.Zero ? IntPtr.Zero : _hwnd(g);

        /// <summary>For ms, no new pictures (a screenshot is being taken with the glass in it).</summary>
        public static void Pause(int ms) { if (_lib != IntPtr.Zero) _pause(ms); }

        public static string LastError()
        {
            if (_lib == IntPtr.Zero) return "";
            var buffer = stackalloc char[512];
            int n = _lastError(buffer, 512);
            return new string(buffer, 0, Math.Clamp(n, 0, 511));
        }

        private static string _noted = "";

        /// <summary>A line in the log when what it does changes (not for every glass).</summary>
        public static void NoteOnce(string what)
        {
            if (what == _noted) return;
            _noted = what;
            CrashLog.Note("gpu glass: " + what);
        }

        /// <summary>A glass couldn't be drawn by the card: after a few of those, the card isn't used any more (until Wibn restarts).</summary>
        public static void Failed()
        {
            string why = LastError();
            CrashLog.Note("gpu glass: one glass drawn the old way" + (why.Length > 0 ? ": " + why : ""));
            if (++_failures >= 4) { _off = true; CrashLog.Note("gpu glass: off for now"); }
        }

        private static void Load()
        {
            _tried = true;
            // Version 3.4 wrote a timing log on every slide of the taskbar (left in by mistake): it goes.
            try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "slide-log.txt")); } catch { }
            try
            {
                // A way to turn it off by hand, should a graphics driver misbehave with it.
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\WinPlus\Glass"))
                    if (key?.GetValue("Gpu") is int on && on == 0) { _off = true; return; }
                if (Environment.OSVersion.Version.Build < 19041) return;   // windows left out of screen copies: 2004 and later
                string? path = DllPath();
                if (path == null || !NativeLibrary.TryLoad(path, out var lib)) return;
                IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
                _available = (delegate* unmanaged<int>)F("wg_available");
                _create = (delegate* unmanaged<IntPtr, int, int, int, int, Look*, IntPtr>)F("wg_create");
                _destroy = (delegate* unmanaged<IntPtr, void>)F("wg_destroy");
                _setOpacity = (delegate* unmanaged<IntPtr, float, void>)F("wg_set_opacity");
                _state = (delegate* unmanaged<IntPtr, int>)F("wg_state");
                _light = (delegate* unmanaged<IntPtr, float>)F("wg_light");
                _hwnd = (delegate* unmanaged<IntPtr, IntPtr>)F("wg_hwnd");
                _pause = (delegate* unmanaged<int, void>)F("wg_pause");
                _setPointer = (delegate* unmanaged<IntPtr, float, float, int, void>)F("wg_set_pointer");
                _lastError = (delegate* unmanaged<char*, int, int>)F("wg_last_error");
                if (NativeLibrary.TryGetExport(lib, "wg_slide", out var slide)) _slide = (delegate* unmanaged<IntPtr, int, int, int, int, int, void>)slide;
                if (NativeLibrary.TryGetExport(lib, "wg_resize", out var resize)) _resize = (delegate* unmanaged<IntPtr, int, int, int, int, void>)resize;
                _lib = lib;
            }
            catch (Exception ex)
            {
                _lib = IntPtr.Zero;
                CrashLog.Write("gpu glass load", ex);
            }
        }

        /// <summary>
        /// Next to WinPlus.exe when built normally; in the one-file version it's inside the exe and written out to
        /// %LOCALAPPDATA%\WinPlus\bin, named after its contents (a running Wibn keeps its copy locked).
        /// </summary>
        private static string? DllPath()
        {
            string beside = Path.Combine(AppContext.BaseDirectory, "WibnGlass.dll");
            if (File.Exists(beside)) return beside;
            using var res = typeof(GpuGlass).Assembly.GetManifestResourceStream("WinPlus.WibnGlass.dll");
            if (res == null) return null;
            using var ms = new MemoryStream();
            res.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(bytes), 0, 6);
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus", "bin");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"WibnGlass-{hash}.dll");
            if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length) File.WriteAllBytes(path, bytes);
            // Older copies (from earlier versions) go, if nothing has them open.
            foreach (var old in Directory.GetFiles(dir, "WibnGlass-*.dll"))
                if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) { try { File.Delete(old); } catch { } }
            return path;
        }
    }
}
