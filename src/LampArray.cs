using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LegionAmbient
{
    /// <summary>
    /// Talks to a HID LampArray (usage page 0x59) directly: the standard protocol Windows Dynamic Lighting uses.
    /// Report IDs and byte offsets are discovered from the device's own HID descriptor, then cross-checked.
    /// </summary>
    internal sealed class LampArrayDevice : LightDevice
    {
        public string Path;
        public uint Kind, MinUpdateIntervalUs, BoxWidth, BoxHeight, BoxDepth;
        public int[] PosX, PosY, PosZ;
        public byte[] RedLevels, GreenLevels, BlueLevels, IntensityLevels;
        public int LampsPerReport;

        public override string Protocol { get { return "HID LampArray"; } }
        public override bool UsesDynamicLighting { get { return true; } }
        /// <summary>A packet carries only a few lamps, so a full update of a hundred of them takes about 35 ms.</summary>
        public override int MaxFps { get { return LampCount > 64 ? 25 : 240; } }

        SafeFileHandle handle;
        IntPtr preparsed;
        int featureLen;
        byte ridMulti, ridControl;
        int ofsCount, ofsFlags, ofsIds, ofsRgbi, ofsAutonomous;
        byte[] report;
        bool[] groupDirty;

        // ------------------------------------------------------------------ HID interop
        const int HidP_Feature = 2;
        const int HIDP_STATUS_SUCCESS = 0x00110000;
        const ushort PAGE = 0x59;

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Explicit, Size = 72)]
        struct HIDP_VALUE_CAPS
        {
            [FieldOffset(0)] public ushort UsagePage;
            [FieldOffset(2)] public byte ReportID;
            [FieldOffset(6)] public ushort LinkCollection;
            [FieldOffset(8)] public ushort LinkUsage;
            [FieldOffset(10)] public ushort LinkUsagePage;
            [FieldOffset(12)] public byte IsRange;
            [FieldOffset(18)] public ushort BitSize;
            [FieldOffset(20)] public ushort ReportCount;
            [FieldOffset(56)] public ushort Usage; // UsageMin when IsRange
            [FieldOffset(58)] public ushort UsageMax;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES attr);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, ref HIDP_CAPS caps);
        [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, [Out] HIDP_VALUE_CAPS[] caps, ref ushort len, IntPtr pp);
        [DllImport("hid.dll")] static extern int HidP_InitializeReportForID(int type, byte id, IntPtr pp, byte[] rep, int len);
        [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr pp, byte[] rep, int len);
        [DllImport("hid.dll")] static extern int HidP_SetUsageValue(int type, ushort page, ushort link, ushort usage, uint value, IntPtr pp, byte[] rep, int len);
        [DllImport("hid.dll")] static extern int HidP_SetUsageValueArray(int type, ushort page, ushort link, ushort usage, byte[] values, ushort valuesLen, IntPtr pp, byte[] rep, int len);

        [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, SHARE_RW = 3, OPEN_EXISTING = 3;

        // ------------------------------------------------------------------ discovery

        public static List<string> EnumerateHidPaths()
        {
            var list = new List<string>();
            Guid g; HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
            try
            {
                var d = new SP_DEVICE_INTERFACE_DATA(); d.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d); i++)
                {
                    int req;
                    SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    if (req <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero))
                            list.Add(Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4)));
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        static bool IsLampArray(string path)
        {
            using (var h = Native.CreateFile(path, 0, SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                IntPtr pp;
                if (!HidD_GetPreparsedData(h, out pp)) return false;
                try
                {
                    var caps = new HIDP_CAPS();
                    if (HidP_GetCaps(pp, ref caps) != HIDP_STATUS_SUCCESS) return false;
                    return caps.UsagePage == PAGE && caps.Usage == 0x01;
                }
                finally { HidD_FreePreparsedData(pp); }
            }
        }

        /// <summary>Opens every LampArray found. Keyboards first, Lenovo/ITE first among those.</summary>
        public static List<LampArrayDevice> OpenAll(bool includeNonKeyboards, StringBuilder log)
        {
            var found = new List<LampArrayDevice>();
            foreach (string p in EnumerateHidPaths())
            {
                if (!IsLampArray(p)) continue;
                var dev = new LampArrayDevice();
                string err;
                if (!dev.Open(p, out err))
                {
                    if (log != null) log.AppendLine("LampArray " + p + " unusable: " + err);
                    dev.Dispose();
                    continue;
                }
                if (dev.Kind != 1 && !includeNonKeyboards)
                {
                    if (log != null) log.AppendLine("Skipping non-keyboard LampArray (kind " + dev.Kind + "): " + p);
                    dev.Dispose();
                    continue;
                }
                found.Add(dev);
            }
            found.Sort(delegate (LampArrayDevice a, LampArrayDevice b)
            {
                int ka = (a.Kind == 1 ? 0 : 2) + (a.VendorId == 0x048D || a.VendorId == 0x17EF ? 0 : 1);
                int kb = (b.Kind == 1 ? 0 : 2) + (b.VendorId == 0x048D || b.VendorId == 0x17EF ? 0 : 1);
                return ka.CompareTo(kb);
            });
            return found;
        }

        // ------------------------------------------------------------------ open & parse

        bool Open(string path, out string error)
        {
            Path = path;
            error = null;
            handle = Native.CreateFile(path, GENERIC_READ | GENERIC_WRITE, SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) { error = "cannot open for writing (error " + Marshal.GetLastWin32Error() + ")"; return false; }

            var attr = new HIDD_ATTRIBUTES(); attr.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
            if (HidD_GetAttributes(handle, ref attr)) { VendorId = attr.VendorID; ProductId = attr.ProductID; }

            if (!HidD_GetPreparsedData(handle, out preparsed)) { error = "no preparsed data"; return false; }
            var caps = new HIDP_CAPS();
            if (HidP_GetCaps(preparsed, ref caps) != HIDP_STATUS_SUCCESS) { error = "HidP_GetCaps failed"; return false; }
            featureLen = caps.FeatureReportByteLength;
            if (featureLen < 2) { error = "no feature reports"; return false; }

            ushort n = caps.NumberFeatureValueCaps;
            var vc = new HIDP_VALUE_CAPS[n];
            if (n == 0 || HidP_GetValueCaps(HidP_Feature, vc, ref n, preparsed) != HIDP_STATUS_SUCCESS) { error = "no feature value caps"; return false; }

            // Each LampArray report lives in its own logical collection; identify them by the collection usage.
            byte ridAttr = 0, ridReq = 0, ridResp = 0;
            ushort linkAttr = 0, linkReq = 0, linkResp = 0, linkMulti = 0, linkControl = 0;
            bool hAttr = false, hReq = false, hResp = false, hMulti = false, hCtrl = false;
            int idArrayCount = 0;
            for (int i = 0; i < n; i++)
            {
                var c = vc[i];
                if (c.LinkUsagePage != PAGE) continue;
                switch (c.LinkUsage)
                {
                    case 0x02: ridAttr = c.ReportID; linkAttr = c.LinkCollection; hAttr = true; break;
                    case 0x20: ridReq = c.ReportID; linkReq = c.LinkCollection; hReq = true; break;
                    case 0x22: ridResp = c.ReportID; linkResp = c.LinkCollection; hResp = true; break;
                    case 0x50:
                        ridMulti = c.ReportID; linkMulti = c.LinkCollection; hMulti = true;
                        if (c.UsagePage == PAGE && c.IsRange == 0 && c.Usage == 0x21) idArrayCount = c.ReportCount;
                        break;
                    case 0x70: ridControl = c.ReportID; linkControl = c.LinkCollection; hCtrl = true; break;
                }
            }
            if (!hAttr || !hReq || !hResp || !hMulti || !hCtrl) { error = "descriptor is missing a required LampArray report"; return false; }
            if (idArrayCount < 1) { error = "multi-update report has no LampId array"; return false; }
            LampsPerReport = idArrayCount;

            // ---- LampArrayAttributesReport
            byte[] buf = new byte[featureLen];
            buf[0] = ridAttr;
            if (!HidD_GetFeature(handle, buf, featureLen)) { error = "reading LampArray attributes failed (error " + Marshal.GetLastWin32Error() + ")"; return false; }
            uint v;
            LampCount = Get(buf, linkAttr, 0x03, out v) ? (int)v : 0;
            BoxWidth = Get(buf, linkAttr, 0x04, out v) ? v : 0;
            BoxHeight = Get(buf, linkAttr, 0x05, out v) ? v : 0;
            BoxDepth = Get(buf, linkAttr, 0x06, out v) ? v : 0;
            Kind = Get(buf, linkAttr, 0x07, out v) ? v : 0;
            MinUpdateIntervalUs = Get(buf, linkAttr, 0x08, out v) ? v : 0;
            if (LampCount < 1 || LampCount > 4096) { error = "implausible lamp count " + LampCount; return false; }

            // ---- per-lamp attributes (explicitly request each lamp id, verify the echoed id)
            PosX = new int[LampCount]; PosY = new int[LampCount]; PosZ = new int[LampCount];
            RedLevels = new byte[LampCount]; GreenLevels = new byte[LampCount]; BlueLevels = new byte[LampCount]; IntensityLevels = new byte[LampCount];
            byte[] req = new byte[featureLen];
            for (int lamp = 0; lamp < LampCount; lamp++)
            {
                Array.Clear(req, 0, req.Length);
                HidP_InitializeReportForID(HidP_Feature, ridReq, preparsed, req, featureLen);
                if (HidP_SetUsageValue(HidP_Feature, PAGE, linkReq, 0x21, (uint)lamp, preparsed, req, featureLen) != HIDP_STATUS_SUCCESS ||
                    !HidD_SetFeature(handle, req, featureLen))
                { error = "requesting lamp " + lamp + " attributes failed"; return false; }

                Array.Clear(buf, 0, buf.Length);
                buf[0] = ridResp;
                if (!HidD_GetFeature(handle, buf, featureLen)) { error = "reading lamp " + lamp + " attributes failed"; return false; }
                uint id;
                if (!Get(buf, linkResp, 0x21, out id) || id != lamp) { error = "lamp attribute id mismatch (asked " + lamp + ", got " + id + ")"; return false; }
                PosX[lamp] = Get(buf, linkResp, 0x23, out v) ? (int)v : 0;
                PosY[lamp] = Get(buf, linkResp, 0x24, out v) ? (int)v : 0;
                PosZ[lamp] = Get(buf, linkResp, 0x25, out v) ? (int)v : 0;
                RedLevels[lamp] = (byte)(Get(buf, linkResp, 0x28, out v) ? Math.Min(v, 255u) : 255u);
                GreenLevels[lamp] = (byte)(Get(buf, linkResp, 0x29, out v) ? Math.Min(v, 255u) : 255u);
                BlueLevels[lamp] = (byte)(Get(buf, linkResp, 0x2A, out v) ? Math.Min(v, 255u) : 255u);
                IntensityLevels[lamp] = (byte)(Get(buf, linkResp, 0x2B, out v) ? Math.Min(v, 255u) : 1u);
            }

            // ---- discover byte layout of the multi-update and control reports, then verify it
            if (!DiscoverLayout(linkMulti, linkControl, out error)) return false;

            report = new byte[featureLen];
            groupDirty = new bool[(LampCount + LampsPerReport - 1) / LampsPerReport];
            Arrange();
            return true;
        }

        /// <summary>Turns the reported lamp positions (micrometres) into keyboard fractions and finds out if there are key rows.</summary>
        void Arrange()
        {
            X = LeftToRight();
            Y = new float[LampCount]; W = new float[LampCount]; H = new float[LampCount];
            int rows;
            PerKey = RowsOf(PosY, out rows, Y) && LampCount >= 40;
            for (int i = 0; i < LampCount; i++) { W[i] = PerKey ? 0.05f : 1f / LampCount; H[i] = 1f / rows; }
        }

        /// <summary>Groups lamps into rows (more than 5 mm apart). y = centre of the lamp's place, back row 0 to front row 1. False for a single row or two.</summary>
        internal static bool RowsOf(int[] pos, out int rows, float[] y)
        {
            var sorted = (int[])pos.Clone();
            Array.Sort(sorted);
            rows = 1;
            for (int i = 1; i < sorted.Length; i++) if (sorted[i] - sorted[i - 1] > 5000) rows++;
            double span = sorted[sorted.Length - 1] - sorted[0], half = 0.5 / rows;
            for (int i = 0; i < pos.Length; i++) y[i] = (float)(rows == 1 ? 0.5 : half + (pos[i] - sorted[0]) / span * (1 - 2 * half));
            return rows >= 3;
        }

        bool Get(byte[] rep, ushort link, ushort usage, out uint value)
        {
            return HidP_GetUsageValue(HidP_Feature, PAGE, link, usage, out value, preparsed, rep, featureLen) == HIDP_STATUS_SUCCESS;
        }

        int Probe(byte rid, ushort link, ushort usage, uint marker)
        {
            byte[] t = new byte[featureLen];
            HidP_InitializeReportForID(HidP_Feature, rid, preparsed, t, featureLen);
            byte[] before = (byte[])t.Clone();
            if (HidP_SetUsageValue(HidP_Feature, PAGE, link, usage, marker, preparsed, t, featureLen) != HIDP_STATUS_SUCCESS) return -1;
            for (int i = 1; i < featureLen; i++) if (t[i] != before[i]) return t[i] == (byte)marker ? i : -1;
            return -1;
        }

        bool DiscoverLayout(ushort linkMulti, ushort linkControl, out string error)
        {
            error = null;
            int N = LampsPerReport;
            ofsCount = Probe(ridMulti, linkMulti, 0x03, 0x05);
            ofsFlags = Probe(ridMulti, linkMulti, 0x55, 0x01);

            // LampId array: write distinct ids, find the first, check spacing.
            byte[] t = new byte[featureLen];
            HidP_InitializeReportForID(HidP_Feature, ridMulti, preparsed, t, featureLen);
            byte[] ids = new byte[N * 2];
            for (int k = 0; k < N; k++) { ids[2 * k] = (byte)(0xA0 + k); ids[2 * k + 1] = 0x00; }
            ofsIds = -1;
            if (HidP_SetUsageValueArray(HidP_Feature, PAGE, linkMulti, 0x21, ids, (ushort)ids.Length, preparsed, t, featureLen) == HIDP_STATUS_SUCCESS)
            {
                for (int i = 1; i < featureLen; i++) if (t[i] == 0xA0) { ofsIds = i; break; }
                if (ofsIds > 0)
                    for (int k = 0; k < N; k++)
                        if (ofsIds + 2 * k + 1 >= featureLen || t[ofsIds + 2 * k] != (byte)(0xA0 + k)) { ofsIds = -1; break; }
            }

            // RGBI channels repeat per lamp, so HidP reaches only one instance; derive the stride from it.
            int oR = Probe(ridMulti, linkMulti, 0x51, 0xC1);
            int oG = Probe(ridMulti, linkMulti, 0x52, 0xC2);
            int oB = Probe(ridMulti, linkMulti, 0x53, 0xC3);
            int oI = Probe(ridMulti, linkMulti, 0x54, 0xC4);
            ofsAutonomous = Probe(ridControl, linkControl, 0x71, 0x01);

            if (ofsCount < 1 || ofsFlags < 1 || ofsIds < 1 || ofsAutonomous < 1 || oR < 1)
            { error = "could not locate LampArray report fields"; return false; }
            if (oG != oR + 1 || oB != oR + 2 || oI != oR + 3)
            { error = "unexpected RGBI channel order"; return false; }

            int first = ofsIds + 2 * N;
            if (oR == first || oR == first + 4 * (N - 1)) ofsRgbi = first;
            else { error = "unexpected multi-update layout (R at " + oR + ")"; return false; }
            if (ofsRgbi + 4 * N > featureLen) { error = "multi-update report too short"; return false; }
            return true;
        }

        // ------------------------------------------------------------------ output

        public override bool SetAutonomous(bool on)
        {
            if (handle == null || handle.IsInvalid) return false;
            Array.Clear(report, 0, report.Length);
            report[0] = ridControl;
            report[ofsAutonomous] = on ? (byte)1 : (byte)0;
            return HidD_SetFeature(handle, report, featureLen);
        }

        static byte Scale(byte value, byte levels)
        {
            if (levels == 255) return value;
            return (byte)((value * levels + 127) / 255);
        }

        /// <summary>Sends RGB (3 bytes per lamp). If prev is given, only packets whose lamps changed are sent.</summary>
        public override bool Send(byte[] rgb, byte[] prev)
        {
            if (handle == null || handle.IsInvalid) return false;
            int groups = groupDirty.Length;
            int last = -1;
            for (int g = 0; g < groups; g++)
            {
                bool dirty = prev == null;
                if (!dirty)
                {
                    int a = g * LampsPerReport * 3, b = Math.Min(LampCount, (g + 1) * LampsPerReport) * 3;
                    for (int i = a; i < b; i++) if (rgb[i] != prev[i]) { dirty = true; break; }
                }
                groupDirty[g] = dirty;
                if (dirty) last = g;
            }
            for (int g = 0; g <= last; g++)
            {
                if (!groupDirty[g]) continue;
                int start = g * LampsPerReport;
                int count = Math.Min(LampsPerReport, LampCount - start);
                Array.Clear(report, 0, report.Length);
                report[0] = ridMulti;
                report[ofsCount] = (byte)count;
                report[ofsFlags] = (byte)(g == last ? 1 : 0); // LampUpdateComplete on the final packet of this frame
                for (int k = 0; k < count; k++)
                {
                    int lamp = start + k;
                    report[ofsIds + 2 * k] = (byte)(lamp & 0xFF);
                    report[ofsIds + 2 * k + 1] = (byte)(lamp >> 8);
                    int o = ofsRgbi + 4 * k;
                    report[o] = Scale(rgb[lamp * 3], RedLevels[lamp]);
                    report[o + 1] = Scale(rgb[lamp * 3 + 1], GreenLevels[lamp]);
                    report[o + 2] = Scale(rgb[lamp * 3 + 2], BlueLevels[lamp]);
                    report[o + 3] = IntensityLevels[lamp] == 0 ? (byte)1 : IntensityLevels[lamp];
                }
                if (!HidD_SetFeature(handle, report, featureLen)) return false;
            }
            return true;
        }

        float[] LeftToRight()
        {
            var f = new float[LampCount];
            int min = int.MaxValue, max = int.MinValue;
            for (int i = 0; i < LampCount; i++) { if (PosX[i] < min) min = PosX[i]; if (PosX[i] > max) max = PosX[i]; }
            for (int i = 0; i < LampCount; i++)
            {
                double x;
                if (BoxWidth > 0 && max <= BoxWidth) x = PosX[i] / (double)BoxWidth;
                else if (max > min) x = (PosX[i] - min) / (double)(max - min);
                else x = (i + 0.5) / LampCount;
                f[i] = (float)Math.Max(0, Math.Min(1, x));
            }
            return f;
        }

        public override string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendFormat("LampArray VID {0:X4} PID {1:X4}, kind {2}, {3} lamps, box {4:0.0} x {5:0.0} mm, min update {6} us, {7} lamps/packet\r\n",
                VendorId, ProductId, Kind, LampCount, BoxWidth / 1000.0, BoxHeight / 1000.0, MinUpdateIntervalUs, LampsPerReport);
            for (int i = 0; i < LampCount; i++)
                sb.AppendFormat("  lamp {0,2}: x={1,6:0.0} mm y={2,6:0.0} mm  levels R{3} G{4} B{5} I{6}\r\n",
                    i, PosX[i] / 1000.0, PosY[i] / 1000.0, RedLevels[i], GreenLevels[i], BlueLevels[i], IntensityLevels[i]);
            return sb.ToString();
        }

        public override void Dispose()
        {
            if (preparsed != IntPtr.Zero) { HidD_FreePreparsedData(preparsed); preparsed = IntPtr.Zero; }
            if (handle != null) { handle.Dispose(); handle = null; }
        }
    }
}
