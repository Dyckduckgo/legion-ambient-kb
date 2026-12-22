using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LegionAmbient
{
    /// <summary>
    /// A keyboard (or other device) whose lamps the app can colour. Every kind of Legion keyboard sits behind this:
    /// LampArray (2025 and newer), Lenovo's own per-key protocol, and the 4-zone protocol (both up to 2024).
    /// </summary>
    internal abstract class LightDevice : IDisposable
    {
        public ushort VendorId, ProductId;
        public int LampCount;

        /// <summary>Centre and size of each lamp as fractions of the keyboard: X left to right, Y back row to front row.</summary>
        public float[] X, Y, W, H;
        /// <summary>The lamps form rows as well as columns, so each one can match its own spot on screen.</summary>
        public bool PerKey;

        /// <summary>Short name of the protocol, for the log and the showcase.</summary>
        public abstract string Protocol { get; }
        /// <summary>The most frames per second this device should be sent.</summary>
        public virtual int MaxFps { get { return 240; } }
        /// <summary>The keyboard only listens to us while Windows Dynamic Lighting is on and set up for it.</summary>
        public virtual bool UsesDynamicLighting { get { return false; } }

        /// <summary>false = we drive the lamps, true = the keyboard goes back to its own lighting.</summary>
        public abstract bool SetAutonomous(bool on);
        /// <summary>Sends RGB (3 bytes per lamp). prev = what the device shows already, or null to refresh everything.</summary>
        public abstract bool Send(byte[] rgb, byte[] prev);
        /// <summary>First line: one-line summary. Further lines: details for diagnostics.</summary>
        public abstract string Describe();
        public abstract void Dispose();

        /// <summary>Horizontal position of each lamp as a 0..1 fraction of the keyboard width.</summary>
        public float[] HorizontalFractions() { return (float[])X.Clone(); }

        protected static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>
        /// Finds the devices to light, the laptop's own keyboard first. A keyboard that speaks LampArray is always driven that
        /// way; Lenovo's older protocols are only tried when the laptop has none (or when the settings file asks for one).
        /// </summary>
        public static List<LightDevice> OpenAll(bool includeOthers, int driver, StringBuilder log)
        {
            var found = new List<LightDevice>();
            bool builtIn = false;
            if (driver == Config.DriverAuto || driver == Config.DriverLampArray)
                foreach (LampArrayDevice d in LampArrayDevice.OpenAll(includeOthers, log))
                {
                    found.Add(d);
                    if (d.Kind == 1 && d.VendorId == 0x048D) builtIn = true;
                }

            LightDevice older = null;
            if (driver == Config.DriverPerKey || (driver == Config.DriverAuto && !builtIn)) older = PerKeyDevice.Find(log);
            if (older == null && (driver == Config.DriverFourZone || (driver == Config.DriverAuto && !builtIn))) older = FourZoneDevice.Find(log);
            if (older != null) found.Insert(0, older);
            return found;
        }
    }

    /// <summary>One HID collection (a device can have several) and what it is for.</summary>
    internal sealed class HidInfo
    {
        public string Path;
        public ushort VendorId, ProductId, UsagePage, Usage;
        public int FeatureLength;

        [StructLayout(LayoutKind.Sequential)]
        struct ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }

        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref ATTRIBUTES a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, [Out] ushort[] caps);

        /// <summary>All collections of one vendor. Opens without read/write access, so it disturbs nothing.</summary>
        public static List<HidInfo> List(ushort vendor)
        {
            var list = new List<HidInfo>();
            foreach (string path in LampArrayDevice.EnumerateHidPaths())
                using (var h = Native.CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) continue;
                    var a = new ATTRIBUTES(); a.Size = Marshal.SizeOf(typeof(ATTRIBUTES));
                    IntPtr pp;
                    if (!HidD_GetAttributes(h, ref a) || a.VendorID != vendor || !HidD_GetPreparsedData(h, out pp)) continue;
                    try
                    {
                        var caps = new ushort[32]; // HIDP_CAPS: Usage, UsagePage, input, output and feature report lengths, ...
                        if (HidP_GetCaps(pp, caps) != 0x00110000) continue;
                        list.Add(new HidInfo { Path = path, VendorId = a.VendorID, ProductId = a.ProductID, Usage = caps[0], UsagePage = caps[1], FeatureLength = caps[4] });
                    }
                    finally { HidD_FreePreparsedData(pp); }
                }
            return list;
        }

        public override string ToString()
        {
            return string.Format("{0:X4}:{1:X4}  usage {2:X4}/{3:X4}  feature report {4} bytes", VendorId, ProductId, UsagePage, Usage, FeatureLength);
        }
    }

    /// <summary>Feature reports to and from one HID collection.</summary>
    internal class HidPort : IDisposable
    {
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);

        SafeFileHandle handle;

        protected HidPort() { }

        public static HidPort Open(string path)
        {
            var h = Native.CreateFile(path, 0xC0000000 /*read + write*/, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
            return new HidPort { handle = h };
        }

        public virtual bool Set(byte[] report) { return handle != null && HidD_SetFeature(handle, report, report.Length); }
        public virtual bool Get(byte[] report) { return handle != null && HidD_GetFeature(handle, report, report.Length); }
        public virtual void Dispose() { if (handle != null) { handle.Dispose(); handle = null; } }
    }
}
