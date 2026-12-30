using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// Diagnostics for Wibn's taskbar (to find the cause of the short freeze when an app goes full
    /// screen). Lines go in taskbar.log with "[bar]". At most a few hundred lines per run, so it
    /// can't fill the log. To be removed once the cause is found and fixed.
    /// </summary>
    internal static class TaskbarDiag
    {
        private const int MaxLines = 400;
        private static int _lines;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static Thread? _watch;
        private static volatile bool _watching;

        public static void Log(string text)
        {
            if (Interlocked.Increment(ref _lines) > MaxLines) return;
            CrashLog.Note($"[bar {Clock.ElapsedMilliseconds,8} ms] {text}");
        }

        /// <summary>Times a call; logged only when it took long (a slow call to Explorer, for example).</summary>
        public static T Timed<T>(string what, Func<T> call, int slowMs = 15)
        {
            long start = Clock.ElapsedMilliseconds;
            T result = call();
            long took = Clock.ElapsedMilliseconds - start;
            if (took >= slowMs) Log($"SLOW {what}: {took} ms");
            return result;
        }

        /// <summary>
        /// Notes when Wibn's UI thread doesn't answer for a while. The taskbars, and the window ManagedShell
        /// makes for the icons next to the clock, run on it, so other apps can wait on it.
        /// </summary>
        public static void StartWatch(Dispatcher ui)
        {
            if (_watching) return;
            _watching = true;
            _watch = new Thread(() =>
            {
                while (_watching)
                {
                    Thread.Sleep(250);
                    long sent = Clock.ElapsedMilliseconds;
                    var op = ui.BeginInvoke(DispatcherPriority.Send, new Action(() => { }));
                    if (op.Wait(TimeSpan.FromSeconds(10)) != DispatcherOperationStatus.Completed)
                    {
                        Log("UI thread stuck 10+ s");
                        continue;
                    }
                    long late = Clock.ElapsedMilliseconds - sent;
                    if (late >= 150) Log($"UI thread busy {late} ms");
                }
            })
            { IsBackground = true, Name = "Wibn taskbar watch" };
            _watch.Start();
        }

        public static void StopWatch() => _watching = false;
    }
}
