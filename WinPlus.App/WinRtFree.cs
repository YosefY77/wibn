using System;

namespace WinPlus
{
    /// <summary>
    /// Lets go of a Windows (WinRT) object now, on the thread that used it, instead of leaving it to the
    /// garbage collector's finalizer thread. Wibn crashed (AccessViolation in WinRT.IObjectReference.Finalize)
    /// when the finalizer let go of thousands of these (the media widget made several every second, the
    /// battery widget hundreds every 30 s). Only for objects made for one use and not kept anywhere.
    /// </summary>
    internal static class WinRtFree
    {
        public static void Free(object? o)
        {
            if (o is WinRT.IWinRTObject w)
            {
                try { w.NativeObject.Dispose(); } catch { }
            }
        }
    }
}
