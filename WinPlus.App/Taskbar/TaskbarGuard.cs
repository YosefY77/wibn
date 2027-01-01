using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace WinPlus
{
    /// <summary>
    /// Brings Windows' taskbar back if Wibn closes without putting it back itself.
    ///
    /// Wibn's own error handler does that for errors it can catch, but some ways a program ends can't be
    /// caught from inside it: a crash in native code, running out of memory or stack, being ended from
    /// Task Manager. So while Wibn's taskbar is on, a small second process (WinPlus.exe --taskbar-guard)
    /// waits for Wibn's process to end. When Wibn stops its taskbar the normal way it tells the guard,
    /// which just quits; if Wibn's process ends first, the guard puts Windows' taskbar back as it was.
    /// The guard does nothing else and waits in the kernel (no checking on a timer), using almost no memory.
    /// </summary>
    internal static class TaskbarGuard
    {
        private const string StopName = @"Local\WibnTaskbarGuardStop";
        private static EventWaitHandle? _stop;

        /// <summary>Wibn's taskbar came on: start a guard for this process.</summary>
        public static void Launch()
        {
            try
            {
                _stop ??= new EventWaitHandle(false, EventResetMode.ManualReset, StopName);
                _stop.Reset();
                string? exe = Environment.ProcessPath;
                if (exe == null) return;
                Process.Start(new ProcessStartInfo(exe, $"--taskbar-guard {Environment.ProcessId}")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                })?.Dispose();
            }
            catch (Exception ex) { CrashLog.Write("taskbar guard start", ex); }
        }

        /// <summary>Wibn's taskbar went off the normal way (Windows' taskbar is back): the guard can go.</summary>
        public static void Release()
        {
            try { _stop?.Set(); } catch { }
        }

        /// <summary>The guard process: waits for Wibn to end or to say it's done.</summary>
        public static int Run(string pidText)
        {
            if (!int.TryParse(pidText, out int pid)) return 1;
            Process wibn;
            try { wibn = Process.GetProcessById(pid); }
            catch { TaskbarHost.RecoverAfterCrash(); return 0; }   // already gone

            using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, StopName);
            using var ended = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(wibn.Handle, ownsHandle: false) };

            // Nothing more to load: give back the memory start-up used.
            SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));

            int which = WaitHandle.WaitAny(new WaitHandle[] { stop, ended });
            if (which == 1)
            {
                // How it ended, from its exit code: Windows' own codes say what happened when nothing else could.
                string how;
                try { how = Ended(unchecked((uint)wibn.ExitCode)); } catch { how = "exit code unknown"; }
                CrashLog.Note($"Wibn ended without putting Windows' taskbar back ({how}): the guard puts it back");
                TaskbarHost.RecoverAfterCrash();
            }
            GC.KeepAlive(wibn);
            return 0;
        }

        private static string Ended(uint code) => code switch
        {
            0 => "exit code 0: it closed itself",
            1 => "exit code 1: ended from outside (Task Manager, a script, an installer…)",
            0xFFFFFFFF => "exit code -1: ended from outside (build.ps1 closing it before a build, or another program)",
            0xC0000005 => "0xC0000005: a crash, memory access violation (in native code)",
            0xC00000FD => "0xC00000FD: a crash, stack overflow (something called itself without end)",
            0xC0000409 => "0xC0000409: a crash, stopped on purpose by .NET or Windows (fail-fast)",
            0xE0434352 => "0xE0434352: a crash, a .NET error nothing caught",
            0xC0000374 => "0xC0000374: a crash, memory heap corrupted",
            0x80131506 => "0x80131506: a crash inside .NET itself",
            _ => $"exit code 0x{code:X8}",
        };

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);
    }
}
