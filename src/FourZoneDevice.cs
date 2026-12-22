using System;
using System.Text;

namespace LegionAmbient
{
    /// <summary>
    /// 4-zone keyboards of 2020 to 2024 (many Legion 5, 5 Pro, LOQ and IdeaPad Gaming models). One 33-byte feature report
    /// sets everything: CC 16, effect, speed, brightness, then the four colours from left to right.
    /// </summary>
    internal sealed class FourZoneDevice : LightDevice
    {
        const int ReportLength = 33;
        const byte Header0 = 0xCC, Header1 = 0x16, EffectStatic = 1, BrightnessLow = 1, BrightnessHigh = 2;

        HidPort port;
        byte[] before;   // the keyboard's own lighting before we took over, if it tells us
        readonly byte[] packet = new byte[ReportLength];

        public override string Protocol { get { return "4-zone"; } }
        public override int MaxFps { get { return 30; } }

        public static FourZoneDevice Find(StringBuilder log)
        {
            foreach (HidInfo info in HidInfo.List(0x048D))
            {
                // The controllers of these keyboards are all numbered C9xx. Newer ones have a similar channel but speak LampArray.
                if ((info.ProductId & 0xFF00) != 0xC900 || info.UsagePage != 0xFF89 || info.Usage != 0x00CC || info.FeatureLength != ReportLength) continue;
                HidPort p = HidPort.Open(info.Path);
                if (p != null) return Open(p, info.VendorId, info.ProductId);
                if (log != null) log.AppendLine(string.Format("4-zone lighting on {0:X4}:{1:X4} not used: cannot open it", info.VendorId, info.ProductId));
            }
            return null;
        }

        public static FourZoneDevice Open(HidPort port, ushort vendor, ushort product)
        {
            var d = new FourZoneDevice { port = port, VendorId = vendor, ProductId = product, LampCount = 4 };
            d.X = new[] { 0.125f, 0.375f, 0.625f, 0.875f };
            d.Y = new[] { 0.5f, 0.5f, 0.5f, 0.5f };
            d.W = new[] { 0.25f, 0.25f, 0.25f, 0.25f };
            d.H = new[] { 1f, 1f, 1f, 1f };
            return d;
        }

        public override bool SetAutonomous(bool on)
        {
            if (port == null) return false;
            if (!on)
            {
                var r = new byte[ReportLength];
                r[0] = Header0;
                before = port.Get(r) && r[1] == Header1 && r[2] >= 1 && r[2] <= 6 ? r : null;
                return true; // the first colours take over by themselves
            }
            // This keyboard has no "carry on with your own lighting" command. Put back what it showed, or else a plain dim white.
            byte[] back = before;
            if (back == null)
            {
                back = Report(BrightnessLow);
                for (int i = 0; i < 12; i++) back[5 + i] = 255;
            }
            return port.Set(back);
        }

        static byte[] Report(byte brightness)
        {
            var b = new byte[ReportLength];
            b[0] = Header0; b[1] = Header1; b[2] = EffectStatic; b[3] = 1; b[4] = brightness;
            return b;
        }

        public override bool Send(byte[] rgb, byte[] prev)
        {
            if (port == null) return false;
            if (Same(rgb, prev)) return true;
            packet[0] = Header0; packet[1] = Header1; packet[2] = EffectStatic; packet[3] = 1; packet[4] = BrightnessHigh;
            Array.Copy(rgb, 0, packet, 5, 12);
            return port.Set(packet);
        }

        public override string Describe()
        {
            return string.Format("4-zone keyboard {0:X4}:{1:X4}\r\n", VendorId, ProductId);
        }

        public override void Dispose() { if (port != null) { port.Dispose(); port = null; } }
    }
}
