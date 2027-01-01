using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinPlus
{
    /// <summary>
    /// Direct2D's Gaussian blur as an effect for Windows' composition (CreateEffectFactory). Windows reads an effect
    /// through two interfaces: IGraphicsEffect (its name) and IGraphicsEffectD2D1Interop (which Direct2D effect it is,
    /// its properties and its source). Win2D normally provides them; Wibn has no Win2D (it's for UWP/WinUI apps), so
    /// this is a small COM object of its own, made by hand: one block of memory with a pointer per interface, the
    /// functions Windows calls (UnmanagedCallersOnly), and a count of references freeing it at the last release.
    /// </summary>
    internal static unsafe class GaussianBlur
    {
        // The object's memory: three interface pointers (the object's own, IGraphicsEffectSource, the D2D1 interop),
        // the reference count, and a handle to its managed part.
        private const int SlotEffect = 0, SlotSource = 8, SlotInterop = 16, OffRefs = 24, OffState = 32, Size = 40;

        private sealed class State
        {
            public string Name = "";
            public float Amount;
            public IntPtr Source;   // IGraphicsEffectSource*, held
        }

        private static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
        private static readonly Guid IID_IInspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
        private static readonly Guid IID_IAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");
        private static readonly Guid IID_IGraphicsEffect = new("CB51C0CE-8FE6-4636-B202-861FAA07D8F3");
        private static readonly Guid IID_IGraphicsEffectSource = new("2D8F9DDC-4339-4EB9-9216-F9DEB75658A2");
        private static readonly Guid IID_IGraphicsEffectD2D1Interop = new("2FC57384-A068-44D7-A331-30982FCF7177");
        private static readonly Guid IID_IPropertyValue = new("4BD682DD-7554-40E9-9A9B-82654EDE7E62");
        private static readonly Guid CLSID_D2D1GaussianBlur = new("1FEB6D69-2FE6-4AC9-8C58-1D7F93E7A6A5");

        private const int S_OK = 0, E_NOINTERFACE = unchecked((int)0x80004002), E_INVALIDARG = unchecked((int)0x80070057), E_POINTER = unchecked((int)0x80004003);

        private static IntPtr _vtEffect, _vtSource, _vtInterop;

        /// <summary>A Gaussian blur named <paramref name="name"/>, this strong, of <paramref name="source"/>.</summary>
        public static Windows.Graphics.Effects.IGraphicsEffect Create(string name, float amount, Windows.Graphics.Effects.IGraphicsEffectSource source)
        {
            MakeVtables();
            // The source's native interface (a CompositionEffectSourceParameter is a Windows object).
            IntPtr unknown = ((WinRT.IWinRTObject)source).NativeObject.ThisPtr;
            var iid = IID_IGraphicsEffectSource;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref iid, out IntPtr src));

            var state = new State { Name = name, Amount = amount, Source = src };
            byte* obj = (byte*)NativeMemory.AllocZeroed(Size);
            *(IntPtr*)(obj + SlotEffect) = _vtEffect;
            *(IntPtr*)(obj + SlotSource) = _vtSource;
            *(IntPtr*)(obj + SlotInterop) = _vtInterop;
            *(long*)(obj + OffRefs) = 1;
            *(IntPtr*)(obj + OffState) = GCHandle.ToIntPtr(GCHandle.Alloc(state));
            try { return WinRT.MarshalInterface<Windows.Graphics.Effects.IGraphicsEffect>.FromAbi((IntPtr)(obj + SlotEffect)); }   // takes its own reference
            finally { Release(obj); }
        }

        private static void MakeVtables()
        {
            if (_vtEffect != IntPtr.Zero) return;
            // IGraphicsEffect: IUnknown, IInspectable, get_Name, put_Name.
            var e = (IntPtr*)NativeMemory.Alloc(8, (nuint)sizeof(IntPtr));
            e[0] = (IntPtr)(delegate* unmanaged<byte*, Guid*, IntPtr*, int>)&QueryEffect;
            e[1] = (IntPtr)(delegate* unmanaged<byte*, uint>)&AddRefEffect;
            e[2] = (IntPtr)(delegate* unmanaged<byte*, uint>)&ReleaseEffect;
            e[3] = (IntPtr)(delegate* unmanaged<byte*, uint*, IntPtr*, int>)&GetIids;
            e[4] = (IntPtr)(delegate* unmanaged<byte*, IntPtr*, int>)&GetRuntimeClassName;
            e[5] = (IntPtr)(delegate* unmanaged<byte*, int*, int>)&GetTrustLevel;
            e[6] = (IntPtr)(delegate* unmanaged<byte*, IntPtr*, int>)&GetName;
            e[7] = (IntPtr)(delegate* unmanaged<byte*, IntPtr, int>)&PutName;
            // IGraphicsEffectSource: IUnknown, IInspectable (nothing of its own).
            var s = (IntPtr*)NativeMemory.Alloc(6, (nuint)sizeof(IntPtr));
            s[0] = (IntPtr)(delegate* unmanaged<byte*, Guid*, IntPtr*, int>)&QuerySource;
            s[1] = (IntPtr)(delegate* unmanaged<byte*, uint>)&AddRefSource;
            s[2] = (IntPtr)(delegate* unmanaged<byte*, uint>)&ReleaseSource;
            s[3] = e[3]; s[4] = e[4]; s[5] = e[5];
            // IGraphicsEffectD2D1Interop: IUnknown, GetEffectId, GetNamedPropertyMapping, GetPropertyCount, GetProperty, GetSource, GetSourceCount.
            var d = (IntPtr*)NativeMemory.Alloc(9, (nuint)sizeof(IntPtr));
            d[0] = (IntPtr)(delegate* unmanaged<byte*, Guid*, IntPtr*, int>)&QueryInterop;
            d[1] = (IntPtr)(delegate* unmanaged<byte*, uint>)&AddRefInterop;
            d[2] = (IntPtr)(delegate* unmanaged<byte*, uint>)&ReleaseInterop;
            d[3] = (IntPtr)(delegate* unmanaged<byte*, Guid*, int>)&GetEffectId;
            d[4] = (IntPtr)(delegate* unmanaged<byte*, char*, uint*, int*, int>)&GetNamedPropertyMapping;
            d[5] = (IntPtr)(delegate* unmanaged<byte*, uint*, int>)&GetPropertyCount;
            d[6] = (IntPtr)(delegate* unmanaged<byte*, uint, IntPtr*, int>)&GetProperty;
            d[7] = (IntPtr)(delegate* unmanaged<byte*, uint, IntPtr*, int>)&GetSource;
            d[8] = (IntPtr)(delegate* unmanaged<byte*, uint*, int>)&GetSourceCount;
            _vtSource = (IntPtr)s; _vtInterop = (IntPtr)d;
            _vtEffect = (IntPtr)e;
        }

        private static State StateOf(byte* obj) => (State)GCHandle.FromIntPtr(*(IntPtr*)(obj + OffState)).Target!;

        // ---- IUnknown, for each of the three interface pointers (each finds the object from its own place in it).

        private static int Query(byte* obj, Guid* riid, IntPtr* result)
        {
            if (result == null) return E_POINTER;
            Guid id = *riid;
            byte* found = null;
            if (id == IID_IUnknown || id == IID_IInspectable || id == IID_IGraphicsEffect || id == IID_IAgileObject) found = obj + SlotEffect;
            else if (id == IID_IGraphicsEffectSource) found = obj + SlotSource;
            else if (id == IID_IGraphicsEffectD2D1Interop) found = obj + SlotInterop;
            if (found == null) { *result = IntPtr.Zero; return E_NOINTERFACE; }
            AddRef(obj);
            *result = (IntPtr)found;
            return S_OK;
        }

        private static uint AddRef(byte* obj) => (uint)Interlocked.Increment(ref *(long*)(obj + OffRefs));

        private static uint Release(byte* obj)
        {
            long left = Interlocked.Decrement(ref *(long*)(obj + OffRefs));
            if (left == 0)
            {
                var handle = GCHandle.FromIntPtr(*(IntPtr*)(obj + OffState));
                if (handle.Target is State st && st.Source != IntPtr.Zero) Marshal.Release(st.Source);
                handle.Free();
                NativeMemory.Free(obj);
            }
            return (uint)left;
        }

        [UnmanagedCallersOnly] private static int QueryEffect(byte* p, Guid* riid, IntPtr* r) => Query(p - SlotEffect, riid, r);
        [UnmanagedCallersOnly] private static uint AddRefEffect(byte* p) => AddRef(p - SlotEffect);
        [UnmanagedCallersOnly] private static uint ReleaseEffect(byte* p) => Release(p - SlotEffect);
        [UnmanagedCallersOnly] private static int QuerySource(byte* p, Guid* riid, IntPtr* r) => Query(p - SlotSource, riid, r);
        [UnmanagedCallersOnly] private static uint AddRefSource(byte* p) => AddRef(p - SlotSource);
        [UnmanagedCallersOnly] private static uint ReleaseSource(byte* p) => Release(p - SlotSource);
        [UnmanagedCallersOnly] private static int QueryInterop(byte* p, Guid* riid, IntPtr* r) => Query(p - SlotInterop, riid, r);
        [UnmanagedCallersOnly] private static uint AddRefInterop(byte* p) => AddRef(p - SlotInterop);
        [UnmanagedCallersOnly] private static uint ReleaseInterop(byte* p) => Release(p - SlotInterop);

        // ---- IInspectable

        [UnmanagedCallersOnly]
        private static int GetIids(byte* p, uint* count, IntPtr* iids)
        {
            if (count != null) *count = 0;
            if (iids != null) *iids = IntPtr.Zero;
            return S_OK;
        }

        [UnmanagedCallersOnly]
        private static int GetRuntimeClassName(byte* p, IntPtr* name)
        {
            if (name != null) *name = IntPtr.Zero;   // an empty name
            return S_OK;
        }

        [UnmanagedCallersOnly]
        private static int GetTrustLevel(byte* p, int* level)
        {
            if (level != null) *level = 0;   // BaseTrust
            return S_OK;
        }

        // ---- IGraphicsEffect

        [UnmanagedCallersOnly]
        private static int GetName(byte* p, IntPtr* name)
        {
            if (name == null) return E_POINTER;
            string n = StateOf(p - SlotEffect).Name;
            return WindowsCreateString(n, (uint)n.Length, name);
        }

        [UnmanagedCallersOnly]
        private static int PutName(byte* p, IntPtr name)
        {
            uint length;
            char* raw = WindowsGetStringRawBuffer(name, &length);
            StateOf(p - SlotEffect).Name = raw == null ? "" : new string(raw, 0, (int)length);
            return S_OK;
        }

        // ---- IGraphicsEffectD2D1Interop

        [UnmanagedCallersOnly]
        private static int GetEffectId(byte* p, Guid* id)
        {
            if (id == null) return E_POINTER;
            *id = CLSID_D2D1GaussianBlur;
            return S_OK;
        }

        /// <summary>"BlurAmount" (what the composition animates) is Direct2D's standard deviation, as it is.</summary>
        [UnmanagedCallersOnly]
        private static int GetNamedPropertyMapping(byte* p, char* name, uint* index, int* mapping)
        {
            if (name == null || index == null || mapping == null) return E_POINTER;
            if (!string.Equals(new string(name), "BlurAmount", StringComparison.OrdinalIgnoreCase)) return E_INVALIDARG;
            *index = 0;      // D2D1_GAUSSIANBLUR_PROP_STANDARD_DEVIATION
            *mapping = 1;    // GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT
            return S_OK;
        }

        [UnmanagedCallersOnly]
        private static int GetPropertyCount(byte* p, uint* count)
        {
            if (count == null) return E_POINTER;
            *count = 3;
            return S_OK;
        }

        /// <summary>The standard deviation (the strength), the optimization (balanced), the border mode (hard: the edges stay solid).</summary>
        [UnmanagedCallersOnly]
        private static int GetProperty(byte* p, uint index, IntPtr* value)
        {
            if (value == null) return E_POINTER;
            *value = IntPtr.Zero;
            try
            {
                object boxed = index switch
                {
                    0 => Windows.Foundation.PropertyValue.CreateSingle(StateOf(p - SlotInterop).Amount),
                    1 => Windows.Foundation.PropertyValue.CreateUInt32(1),   // D2D1_GAUSSIANBLUR_OPTIMIZATION_BALANCED
                    2 => Windows.Foundation.PropertyValue.CreateUInt32(1),   // D2D1_BORDER_MODE_HARD
                    _ => throw new ArgumentOutOfRangeException(nameof(index)),
                };
                IntPtr inspectable = WinRT.MarshalInspectable<object>.FromManaged(boxed);
                try
                {
                    var iid = IID_IPropertyValue;
                    return Marshal.QueryInterface(inspectable, ref iid, out *value);
                }
                finally { Marshal.Release(inspectable); }
            }
            catch (Exception ex) { CrashLog.Write("blur effect property", ex); return E_INVALIDARG; }
        }

        [UnmanagedCallersOnly]
        private static int GetSource(byte* p, uint index, IntPtr* source)
        {
            if (source == null) return E_POINTER;
            if (index != 0) { *source = IntPtr.Zero; return E_INVALIDARG; }
            IntPtr s = StateOf(p - SlotInterop).Source;
            Marshal.AddRef(s);
            *source = s;
            return S_OK;
        }

        [UnmanagedCallersOnly]
        private static int GetSourceCount(byte* p, uint* count)
        {
            if (count == null) return E_POINTER;
            *count = 1;
            return S_OK;
        }

        [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, uint length, IntPtr* hstring);
        [DllImport("combase.dll")] private static extern char* WindowsGetStringRawBuffer(IntPtr hstring, uint* length);
    }
}
