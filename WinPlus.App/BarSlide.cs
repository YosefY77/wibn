using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinPlus
{
    /// <summary>
    /// The slide's own clock: it moves on by one frame's time at most each frame. A slow frame (the bar's
    /// first drawing, its icons loading as it comes up) only makes that step a little later; with the real
    /// time it jumped the bar part of the way, a small hitch at the start.
    /// </summary>
    internal sealed class SlideTimer
    {
        private const double MaxFrameMs = 20;
        private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();
        private double _last, _ms;
        public void Restart() { _watch.Restart(); _last = _ms = 0; }
        /// <summary>The real time since it started (ms).</summary>
        public double Elapsed => _watch.Elapsed.TotalMilliseconds;
        /// <summary>How far into the slide it is now (ms).</summary>
        public double Step()
        {
            double now = _watch.Elapsed.TotalMilliseconds;
            _ms += Math.Min(now - _last, MaxFrameMs);
            _last = now;
            return _ms;
        }
    }

    /// <summary>
    /// One thread that moves the sliding bars (the taskbar, the clock's bar, the extra bars), right after each
    /// screen frame (DwmFlush), so they move once every frame at the screen's own rate. Not from WPF's frames:
    /// they come about 60 times a second, so on a faster screen (144 Hz) a bar moved every 2nd or 3rd frame,
    /// unevenly. A step returns false when it's done.
    /// </summary>
    internal static class SlideDriver
    {
        private static readonly List<Func<bool>> Steps = new();
        private static readonly AutoResetEvent Wake = new(false);
        private static Thread? _thread;

        public static void Run(Func<bool> step)
        {
            lock (Steps)
            {
                Steps.Add(step);
                if (_thread == null)
                {
                    _thread = new Thread(Loop) { IsBackground = true, Name = "Wibn taskbar slide", Priority = ThreadPriority.AboveNormal };
                    _thread.Start();
                }
            }
            Wake.Set();
        }

        private static void Loop()
        {
            var now = new List<Func<bool>>();
            var watch = new System.Diagnostics.Stopwatch();
            while (true)
            {
                lock (Steps) { now.Clear(); now.AddRange(Steps); }
                if (now.Count == 0) { Wake.WaitOne(); continue; }
                foreach (var step in now)
                {
                    bool more;
                    try { more = step(); }
                    catch (Exception ex) { CrashLog.Write("taskbar slide", ex); more = false; }
                    if (!more) lock (Steps) Steps.Remove(step);
                }
                // Until the screen shows this frame. When it doesn't wait (nothing to show, no composition): a
                // short sleep instead, so it never spins.
                watch.Restart();
                if (DwmFlush() != 0 || watch.Elapsed.TotalMilliseconds < 1) Thread.Sleep(4);
            }
        }

        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    }
}
