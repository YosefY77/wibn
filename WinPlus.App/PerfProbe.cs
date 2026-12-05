using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// TEMPORARY: why Start stutters over a maximized window. For 1.2 s after Start opens, taskbar.log gets every
    /// late frame and every piece of window-thread work over 4 ms, by name.
    /// </summary>
    internal static class PerfProbe
    {
        private static Stopwatch? _since;
        private static long _last;
        private static readonly System.Collections.Generic.Dictionary<object, long> _ops = new();

        public static void Start(string what)
        {
            _since = Stopwatch.StartNew();
            _last = 0;
            _ops.Clear();
            CrashLog.Note("PERF " + what);
            CompositionTarget.Rendering -= Frame;
            CompositionTarget.Rendering += Frame;
            var hooks = Dispatcher.CurrentDispatcher.Hooks;
            hooks.OperationStarted -= OpStarted; hooks.OperationCompleted -= OpDone;
            hooks.OperationStarted += OpStarted; hooks.OperationCompleted += OpDone;
        }

        public static void Note(string what)
        {
            if (_since != null) CrashLog.Note($"PERF +{_since.ElapsedMilliseconds}: {what}");
        }

        private static void Frame(object? sender, EventArgs e)
        {
            if (_since == null) return;
            long now = _since.ElapsedMilliseconds;
            if (now - _last > 22) CrashLog.Note($"PERF +{now}: frame gap {now - _last}");
            _last = now;
            if (now > 1200)
            {
                CompositionTarget.Rendering -= Frame;
                var hooks = Dispatcher.CurrentDispatcher.Hooks;
                hooks.OperationStarted -= OpStarted; hooks.OperationCompleted -= OpDone;
                CrashLog.Note("PERF done");
                _since = null;
            }
        }

        private static void OpStarted(object? s, DispatcherHookEventArgs e)
        {
            if (_since != null) _ops[e.Operation] = _since.ElapsedTicks;
        }

        private static void OpDone(object? s, DispatcherHookEventArgs e)
        {
            if (_since == null || !_ops.Remove(e.Operation, out long t0)) return;
            double ms = (_since.ElapsedTicks - t0) * 1000.0 / Stopwatch.Frequency;
            if (ms < 4) return;
            string name = e.Operation.Priority.ToString();
            try
            {
                const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Instance;
                if (typeof(DispatcherOperation).GetField("_method", F)?.GetValue(e.Operation) is Delegate d)
                    name += " " + (d.Method.DeclaringType?.DeclaringType?.Name ?? d.Method.DeclaringType?.Name) + "." + d.Method.Name;
                if (typeof(DispatcherOperation).GetField("_args", F)?.GetValue(e.Operation) is DispatcherTimer t)
                {
                    name += $" timer {t.Interval.TotalMilliseconds}";
                    if (typeof(DispatcherTimer).GetField("Tick", F)?.GetValue(t) is Delegate tick)
                        foreach (var h in tick.GetInvocationList())
                            name += " -> " + (h.Method.DeclaringType?.DeclaringType?.Name ?? h.Method.DeclaringType?.Name) + "." + h.Method.Name;
                }
            }
            catch { }
            CrashLog.Note($"PERF +{_since.ElapsedMilliseconds}: work {ms:0} ms {name}");
        }
    }
}
