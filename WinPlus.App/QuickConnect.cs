using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using Windows.Security.Credentials;

namespace WinPlus
{
    /// <summary>
    /// What the quick settings' little menus do, without opening Windows' Settings: the Wi-Fi networks
    /// (connect, with a password when one is needed, and disconnect), the Bluetooth audio devices (connect
    /// and disconnect, as Windows' own panel does), the speakers to play on, and the mobile hotspot.
    /// </summary>
    internal static class QuickConnect
    {
        // ---- Wi-Fi --------------------------------------------------------------------------------------

        public sealed record Network(string Ssid, int Bars, bool Secured, bool Connected, WiFiAvailableNetwork Raw);

        /// <summary>The networks around (strongest first, the connected one on top). Null + why when it can't look.</summary>
        public static async Task<(List<Network>? List, string? Why)> Networks(bool scan)
        {
            try
            {
                if (await WiFiAdapter.RequestAccessAsync() != WiFiAccessStatus.Allowed) return (null, "access");
                var adapter = (await WiFiAdapter.FindAllAdaptersAsync()).FirstOrDefault();
                if (adapter == null) return (null, "none");
                if (scan) { try { await adapter.ScanAsync(); } catch { } }
                string? now = null;
                try
                {
                    var profile = await adapter.NetworkAdapter.GetConnectedProfileAsync();
                    if (profile?.IsWlanConnectionProfile == true) now = profile.WlanConnectionProfileDetails.GetConnectedSsid();
                }
                catch { }
                var list = adapter.NetworkReport.AvailableNetworks
                    .Where(n => !string.IsNullOrEmpty(n.Ssid))
                    .GroupBy(n => n.Ssid)
                    .Select(g => g.OrderByDescending(n => n.SignalBars).First())
                    .Select(n => new Network(n.Ssid, n.SignalBars,
                        n.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None),
                        n.Ssid == now, n))
                    .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Bars).ThenBy(n => n.Ssid)
                    .ToList();
                return (list, list.Count == 0 ? "empty" : null);
            }
            catch (Exception ex) { CrashLog.Write("quick wifi", ex); return (null, "error"); }
        }

        /// <summary>Connects (with the saved password, or the one given). "password" back: it needs one (or it was wrong).</summary>
        public static async Task<string> Connect(Network n, string? password)
        {
            try
            {
                var adapter = (await WiFiAdapter.FindAllAdaptersAsync()).FirstOrDefault();
                if (adapter == null) return "error";
                var result = password == null
                    ? await adapter.ConnectAsync(n.Raw, WiFiReconnectionKind.Automatic)
                    : await adapter.ConnectAsync(n.Raw, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
                return result.ConnectionStatus switch
                {
                    WiFiConnectionStatus.Success => "ok",
                    WiFiConnectionStatus.InvalidCredential => "password",
                    _ => "error",
                };
            }
            catch (Exception ex) { CrashLog.Write("quick wifi connect", ex); return "error"; }
        }

        public static async Task Disconnect()
        {
            try { (await WiFiAdapter.FindAllAdaptersAsync()).FirstOrDefault()?.Disconnect(); }
            catch (Exception ex) { CrashLog.Write("quick wifi disconnect", ex); }
        }

        // ---- Speakers -------------------------------------------------------------------------------------

        public sealed record Speaker(string Id, string Name, bool Default);

        public static List<Speaker> Speakers()
        {
            var list = new List<Speaker>();
            try
            {
                using var e = new MMDeviceEnumerator();
                string def = "";
                try { using var d = e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); def = d.ID; } catch { }
                foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    using (d) list.Add(new Speaker(d.ID, d.FriendlyName, d.ID == def));
            }
            catch (Exception ex) { CrashLog.Write("quick speakers", ex); }
            return list;
        }

        /// <summary>Plays everything on this one from now on (as picking it in Windows' panel does).</summary>
        public static void SetSpeaker(string id)
        {
            try
            {
                var policy = (IPolicyConfig)new PolicyConfigClient();
                for (int role = 0; role < 3; role++) policy.SetDefaultEndpoint(id, role);
                Marshal.ReleaseComObject(policy);
            }
            catch (Exception ex) { CrashLog.Write("quick speaker set", ex); }
        }

        // ---- Bluetooth audio ------------------------------------------------------------------------------

        /// <summary>A paired Bluetooth headset / speaker: its sound parts (music, calls) and whether it's connected.</summary>
        public sealed record Headset(string Name, bool Connected, List<string> EndpointIds);

        public static List<Headset> Headsets()
        {
            var byName = new Dictionary<string, (bool On, List<string> Ids)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var e = new MMDeviceEnumerator();
                foreach (var d in e.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active | DeviceState.Unplugged))
                {
                    using (d)
                    {
                        try   // one odd device (no name…) doesn't hide the others
                        {
                            string? filter = FilterOf(d);
                            if (filter == null || !(filter.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase) || filter.Contains("BTHHFENUM", StringComparison.OrdinalIgnoreCase))) continue;
                            string name = "";
                            try { name = d.DeviceFriendlyName; } catch { }
                            if (string.IsNullOrWhiteSpace(name)) try { name = d.FriendlyName; } catch { }
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            if (!byName.TryGetValue(name, out var v)) v = (false, new List<string>());
                            v.Ids.Add(d.ID);
                            if (d.State == DeviceState.Active) v.On = true;
                            byName[name] = v;
                        }
                        catch (Exception ex) { CrashLog.Write("quick headset " + d.ID, ex); }
                    }
                }
            }
            catch (Exception ex) { CrashLog.Write("quick headsets", ex); }
            return byName.Select(p => new Headset(p.Key, p.Value.On, p.Value.Ids)).OrderByDescending(h => h.Connected).ThenBy(h => h.Name).ToList();
        }

        /// <summary>Connects or disconnects it (each of its sound parts, as Windows' own "Connect" does).</summary>
        public static bool SetHeadset(Headset h, bool connect)
        {
            bool any = false;
            foreach (var id in h.EndpointIds)
            {
                try { if (KsOneShot(id, connect)) any = true; }
                catch (Exception ex) { CrashLog.Write("quick headset", ex); }
            }
            return any;
        }

        /// <summary>The driver (Bluetooth or not) under a sound endpoint: its device path.</summary>
        private static string? FilterOf(MMDevice d)
        {
            try { return d.DeviceTopology.GetConnector(0).ConnectedToDeviceId; }
            catch { return null; }
        }

        // NAudio's own (internal) handle on a device: through it, the Bluetooth driver's control (IKsControl).
        // (Asking the endpoint's connected part for it gives E_NOINTERFACE: the driver itself, opened as a device
        // by its id, is what gives it.)
        private static readonly System.Reflection.FieldInfo? DeviceField =
            typeof(MMDevice).GetField("deviceInterface", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        private static unsafe bool KsOneShot(string endpointId, bool connect)
        {
            using var e = new MMDeviceEnumerator();
            string filterId;
            using (var d = e.GetDevice(endpointId)) filterId = d.DeviceTopology.GetConnector(0).ConnectedToDeviceId;
            if (string.IsNullOrEmpty(filterId)) return false;
            using var filter = e.GetDevice(filterId);
            object? raw = DeviceField?.GetValue(filter);
            if (raw == null) return false;
            IntPtr unk = Marshal.GetIUnknownForObject(raw), idev = IntPtr.Zero, ks = IntPtr.Zero;
            try
            {
                Guid iidDevice = new("D666063F-1587-4E43-81F1-B948E807363F"), iidKs = new("28F54685-06FD-11D2-B27A-00A0C9223196");
                if (Marshal.QueryInterface(unk, ref iidDevice, out idev) < 0) return false;
                // IMMDevice::Activate (the 4th slot), then IKsControl::KsProperty (the 4th).
                var activate = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)(*(*(IntPtr**)idev + 3));
                IntPtr got;
                int hr = activate(idev, &iidKs, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, &got);
                if (hr < 0 || got == IntPtr.Zero) { CrashLog.Note($"quick headset: no control (0x{hr:X8})"); return false; }
                ks = got;
                var prop = new KSPROPERTY { Set = BtAudio, Id = connect ? 0u /* ONESHOT_RECONNECT */ : 1u /* ONESHOT_DISCONNECT */, Flags = 1 /* GET */ };
                var ksProperty = (delegate* unmanaged[Stdcall]<IntPtr, KSPROPERTY*, uint, IntPtr, uint, uint*, int>)(*(*(IntPtr**)ks + 3));
                uint returned;
                hr = ksProperty(ks, &prop, (uint)sizeof(KSPROPERTY), IntPtr.Zero, 0, &returned);
                if (hr < 0) CrashLog.Note($"quick headset: {(connect ? "connect" : "disconnect")} 0x{hr:X8}");
                return hr >= 0;
            }
            finally
            {
                if (ks != IntPtr.Zero) Marshal.Release(ks);
                if (idev != IntPtr.Zero) Marshal.Release(idev);
                Marshal.Release(unk);
            }
        }

        private static readonly Guid BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");

        // ---- Mobile hotspot -------------------------------------------------------------------------------

        /// <summary>On, off, or null when there's no hotspot here (no internet to share, or no Wi-Fi).</summary>
        public static bool? Hotspot()
        {
            try
            {
                var m = Tethering();
                return m == null ? null : m.TetheringOperationalState == TetheringOperationalState.On;
            }
            catch { return null; }
        }

        public static async Task<bool> SetHotspot(bool on)
        {
            try
            {
                var m = Tethering();
                if (m == null) return false;
                var r = on ? await m.StartTetheringAsync() : await m.StopTetheringAsync();
                return r.Status == TetheringOperationStatus.Success;
            }
            catch (Exception ex) { CrashLog.Write("quick hotspot", ex); return false; }
        }

        private static NetworkOperatorTetheringManager? Tethering()
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile == null) return null;
            return NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(profile) == TetheringCapability.Enabled
                ? NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile) : null;
        }

        // ---- COM -----------------------------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct KSPROPERTY { public Guid Set; public uint Id; public uint Flags; }

        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] private class PolicyConfigClient { }

        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(string id, IntPtr format);
            [PreserveSig] int GetDeviceFormat(string id, bool isDefault, IntPtr format);
            [PreserveSig] int ResetDeviceFormat(string id);
            [PreserveSig] int SetDeviceFormat(string id, IntPtr endpointFormat, IntPtr mixFormat);
            [PreserveSig] int GetProcessingPeriod(string id, bool isDefault, IntPtr defaultPeriod, IntPtr minimumPeriod);
            [PreserveSig] int SetProcessingPeriod(string id, IntPtr period);
            [PreserveSig] int GetShareMode(string id, IntPtr mode);
            [PreserveSig] int SetShareMode(string id, IntPtr mode);
            [PreserveSig] int GetPropertyValue(string id, IntPtr key, IntPtr value);
            [PreserveSig] int SetPropertyValue(string id, IntPtr key, IntPtr value);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
            [PreserveSig] int SetEndpointVisibility(string id, bool visible);
        }
    }
}
