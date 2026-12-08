using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// TEMPORARY: how long Wibn takes to start, stage by stage, before anything is changed to make it faster.
    /// Kept in memory while starting (no disk work in the way) and written to boot.log (AppData\Local\WinPlus)
    /// 30 s after start: how long after explorer (the sign-in) Windows started Wibn, .NET's own start, every step
    /// of OnStartup and ApplyFeatures, the first frame, and every piece of window-thread work over 25 ms.
    /// </summary>
    internal static class BootProbe
    {
        private static readonly Stopwatch Since = Stopwatch.StartNew();
        private static readonly StringBuilder Lines = new();
        private static long _lastMark;
        private static bool _done, _firstFrame;
        private static readonly System.Collections.Generic.Dictionary<object, long> Ops = new();

        /// <summary>Called first thing in OnStartup (normal start only, not the helper processes).</summary>
        public static void Begin(bool withWindows)
        {
            try
            {
                var me = Process.GetCurrentProcess();
                DateTime procStart = me.StartTime;
                double uptime = Environment.TickCount64 / 1000.0;
                Add($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss}  Wibn {UpdateChecker.Current}  " +
                    (withWindows ? "started with Windows" : "started by hand"));
                Add($"Windows was up {uptime - (DateTime.Now - procStart).TotalSeconds:0.0} s when Wibn's process started");
                var explorer = Process.GetProcessesByName("explorer")
                    .Select(p => { try { return p.StartTime; } catch { return DateTime.MaxValue; } })
                    .Where(t => t != DateTime.MaxValue).DefaultIfEmpty(DateTime.MaxValue).Min();
                if (explorer != DateTime.MaxValue)
                    Add($"explorer (sign-in) -> Wibn's process: {(procStart - explorer).TotalSeconds:0.0} s");
                Add($"process start -> OnStartup (.NET loading): {(DateTime.Now - procStart).TotalMilliseconds:0} ms");
            }
            catch (Exception ex) { Add("begin: " + ex.Message); }

            CompositionTarget.Rendering += Frame;
            var hooks = Dispatcher.CurrentDispatcher.Hooks;
            hooks.OperationStarted += OpStarted;
            hooks.OperationCompleted += OpDone;
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => Mark("window thread idle for the first time")),
                                                     DispatcherPriority.ApplicationIdle);
            _ = System.Threading.Tasks.Task.Delay(30000).ContinueWith(_ => Finish());
        }

        /// <summary>A step is done: its own time and the time since OnStartup.</summary>
        public static void Mark(string what)
        {
            if (_done) return;
            long now = Since.ElapsedMilliseconds;
            Add($"+{now,6} ms  ({now - _lastMark,5} ms)  {what}");
            _lastMark = now;
        }

        private static void Add(string line) { lock (Lines) Lines.Append(line).Append("\r\n"); }

        private static void Frame(object? s, EventArgs e)
        {
            if (_firstFrame) return;
            _firstFrame = true;
            CompositionTarget.Rendering -= Frame;
            Mark("first frame drawn");
        }

        private static void OpStarted(object? s, DispatcherHookEventArgs e)
        {
            if (!_done) Ops[e.Operation] = Stopwatch.GetTimestamp();
        }

        private static void OpDone(object? s, DispatcherHookEventArgs e)
        {
            if (_done || !Ops.Remove(e.Operation, out long t0)) return;
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (ms < 25) return;
            string name = e.Operation.Priority.ToString();
            try
            {
                const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Instance;
                if (typeof(DispatcherOperation).GetField("_method", F)?.GetValue(e.Operation) is Delegate d)
                    name += " " + (d.Method.DeclaringType?.DeclaringType?.Name ?? d.Method.DeclaringType?.Name) + "." + d.Method.Name;
                if (typeof(DispatcherOperation).GetField("_args", F)?.GetValue(e.Operation) is DispatcherTimer t &&
                    typeof(DispatcherTimer).GetField("Tick", F)?.GetValue(t) is Delegate tick)
                    foreach (var h in tick.GetInvocationList())
                        name += " -> " + (h.Method.DeclaringType?.DeclaringType?.Name ?? h.Method.DeclaringType?.Name) + "." + h.Method.Name;
            }
            catch { }
            Add($"+{Since.ElapsedMilliseconds,6} ms  window thread busy {ms:0} ms: {name}");
        }

        private static void Finish()
        {
            try
            {
                var me = Process.GetCurrentProcess();
                Add($"after 30 s: CPU used {me.TotalProcessorTime.TotalMilliseconds:0} ms, memory {me.WorkingSet64 / 1048576} MB, " +
                    $"threads {me.Threads.Count}");
            }
            catch { }
            _done = true;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPlus");
                Directory.CreateDirectory(dir);
                string text;
                lock (Lines) text = Lines.Append("\r\n").ToString();
                File.AppendAllText(Path.Combine(dir, "boot.log"), text);
            }
            catch { }
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                var hooks = Dispatcher.CurrentDispatcher.Hooks;
                hooks.OperationStarted -= OpStarted;
                hooks.OperationCompleted -= OpDone;
                CompositionTarget.Rendering -= Frame;
                Ops.Clear();
            }));
        }
    }
}
