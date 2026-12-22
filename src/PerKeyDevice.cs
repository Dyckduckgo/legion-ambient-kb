using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace LegionAmbient
{
    /// <summary>
    /// Per-key Legion keyboards up to 2024 (Lenovo calls them Spectrum). They speak Lenovo's own protocol in 960-byte
    /// feature reports: 07, command, C0, 03, then the data. The keyboard tells us which light sits where; while its
    /// "aurora" mode is on it shows the colours we send, and when it is switched off it returns to its own profile.
    /// Nothing is ever written to the profiles stored in the keyboard.
    /// </summary>
    internal sealed class PerKeyDevice : LightDevice
    {
        const int ReportLength = 960, MaxLights = (ReportLength - 4) / 5, FewestKeys = 40;
        const byte AskCompatible = 0xD1, AskMapSize = 0xC4, AskMapRow = 0xC5, AskProfile = 0xCA, Aurora = 0xD0, AuroraColors = 0xA1;

        HidPort port;
        int rows, cols, onKeyboard;
        ushort[] codes;            // the keyboard's own number for each light
        byte profile;
        readonly byte[] packet = new byte[ReportLength];
        readonly StringBuilder map = new StringBuilder();

        public override string Protocol { get { return "per-key"; } }
        public override int MaxFps { get { return 30; } }

        PerKeyDevice() { }

        public static PerKeyDevice Find(StringBuilder log)
        {
            foreach (HidInfo info in HidInfo.List(0x048D))
            {
                if (info.FeatureLength != ReportLength) continue;
                HidPort p = HidPort.Open(info.Path);
                if (p == null) { Note(log, info, "cannot open it"); continue; }
                string error;
                PerKeyDevice d = Open(p, info.VendorId, info.ProductId, out error);
                if (d != null) return d;
                Note(log, info, error);
                p.Dispose();
            }
            return null;
        }

        static void Note(StringBuilder log, HidInfo info, string error)
        {
            if (log != null) log.AppendLine(string.Format("Per-key lighting on {0:X4}:{1:X4} not used: {2}", info.VendorId, info.ProductId, error));
        }

        /// <summary>Asks the keyboard who it is and where its lights are. Changes no lighting.</summary>
        public static PerKeyDevice Open(HidPort port, ushort vendor, ushort product, out string error)
        {
            var d = new PerKeyDevice { port = port, VendorId = vendor, ProductId = product };
            error = d.Identify();
            return error == null ? d : null;
        }

        string Identify()
        {
            byte[] r = Ask(AskCompatible);
            if (r == null) return "it does not answer";
            if (r[4] != 0) return "it does not speak the per-key protocol";
            r = Ask(AskMapSize, 7);
            if (r == null) return "it does not report its key map";
            rows = r[5]; cols = r[6];
            if (rows < 1 || rows > 32 || cols < 1 || cols > 64) return "implausible key map (" + rows + " x " + cols + ")";

            // A light can cover several cells (wide keys, light bars): collect the cells of each.
            var box = new Dictionary<ushort, int[]>(); // code -> left, right, top, bottom
            var order = new List<ushort>();
            for (int y = 0; y < rows; y++)
            {
                r = Ask(AskMapRow, 7, (byte)y);
                if (r == null) return "it did not report row " + y + " of its key map";
                map.AppendFormat("  row {0}:", y);
                for (int x = 0; x < cols; x++)
                {
                    ushort code = CodeAt(r, x);
                    map.AppendFormat(" {0:X3}", code);
                    if (code == 0) continue;
                    int[] b;
                    if (!box.TryGetValue(code, out b)) { box[code] = new[] { x, x, y, y }; order.Add(code); continue; }
                    if (x < b[0]) b[0] = x; if (x > b[1]) b[1] = x;
                    if (y < b[2]) b[2] = y; if (y > b[3]) b[3] = y;
                }
                map.AppendLine();
            }
            onKeyboard = order.Count;
            if (onKeyboard < FewestKeys) return "only " + onKeyboard + " lights in its key map";

            // Lights that are not on the grid (such as a logo): they get the average of the whole screen.
            r = Ask(AskMapRow, 8, 0);
            if (r != null)
            {
                map.Append("  other:");
                for (int x = 0; x < cols; x++)
                {
                    ushort code = CodeAt(r, x);
                    map.AppendFormat(" {0:X3}", code);
                    if (code != 0 && !box.ContainsKey(code)) { box[code] = new[] { 0, cols - 1, 0, rows - 1 }; order.Add(code); }
                }
                map.AppendLine();
            }
            if (order.Count > MaxLights) { map.AppendLine("  (" + order.Count + " lights, only the first " + MaxLights + " fit)"); order.RemoveRange(MaxLights, order.Count - MaxLights); }

            LampCount = order.Count;
            codes = order.ToArray();
            X = new float[LampCount]; Y = new float[LampCount]; W = new float[LampCount]; H = new float[LampCount];
            for (int i = 0; i < LampCount; i++)
            {
                int[] b = box[codes[i]];
                X[i] = (b[0] + b[1] + 1) / (2f * cols); W[i] = (b[1] - b[0] + 1) / (float)cols;
                Y[i] = (b[2] + b[3] + 1) / (2f * rows); H[i] = (b[3] - b[2] + 1) / (float)rows;
            }
            PerKey = true;
            return null;
        }

        static ushort CodeAt(byte[] reply, int column)
        {
            int o = 6 + column * 3; // column number, then the light's code (low byte first)
            return (ushort)(reply[o + 1] | reply[o + 2] << 8);
        }

        /// <summary>Sends a question and returns the answer. Another program may be talking to the keyboard too, so check and retry.</summary>
        byte[] Ask(byte command, params byte[] data)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) Thread.Sleep(25);
                if (!Command(command, data)) continue;
                var reply = new byte[ReportLength];
                reply[0] = 7;
                if (port.Get(reply) && reply[1] == command) return reply;
            }
            return null;
        }

        bool Command(byte command, params byte[] data)
        {
            var b = new byte[ReportLength];
            b[0] = 7; b[1] = command; b[2] = 0xC0; b[3] = 3;
            Array.Copy(data, 0, b, 4, data.Length);
            return port.Set(b);
        }

        public override bool SetAutonomous(bool on)
        {
            if (port == null) return false;
            byte[] r = Ask(AskProfile);
            if (r != null) profile = r[4];
            return Command(Aurora, on ? (byte)2 : (byte)1, profile);
        }

        public override bool Send(byte[] rgb, byte[] prev)
        {
            if (port == null) return false;
            if (Same(rgb, prev)) return true;
            packet[0] = 7; packet[1] = AuroraColors; packet[2] = 0xC0; packet[3] = 3;
            for (int i = 0, o = 4; i < LampCount; i++, o += 5)
            {
                packet[o] = (byte)codes[i]; packet[o + 1] = (byte)(codes[i] >> 8);
                packet[o + 2] = rgb[i * 3]; packet[o + 3] = rgb[i * 3 + 1]; packet[o + 4] = rgb[i * 3 + 2];
            }
            return port.Set(packet);
        }

        public override string Describe()
        {
            return string.Format("Per-key keyboard {0:X4}:{1:X4}, {2} lights ({3} on a {4} x {5} grid)\r\n", VendorId, ProductId, LampCount, onKeyboard, cols, rows) + map;
        }

        public override void Dispose() { if (port != null) { port.Dispose(); port = null; } }
    }
}
