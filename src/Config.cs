using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace LegionAmbient
{
    /// <summary>Settings, stored as a plain INI file next to the exe. Instances are treated as immutable snapshots.</summary>
    internal sealed class Config
    {
        public int Fps = 60;
        public int Brightness = 100;
        public int SmoothingMs = 80;
        public double Saturation = 1.25;
        public double VividWeight = 6.0;
        public double Gamma = 1.8;
        public int RegionTop = 0;
        public int RegionBottom = 100;
        public bool BlackBars = true;
        public double Spread = 0.0;
        public int MinBrightness = 0;
        public int Monitor = 0;
        public int WhiteR = 255, WhiteG = 255, WhiteB = 255;
        public int KeepAliveMs = 500;
        public int GridWidth = 128;
        public bool Mirror = false;
        public bool AllLampArrays = false;
        public bool Paused = false;
        /// <summary>What to show while copy-protected video is blacked out on screen.</summary>
        public int ProtectedVideo = ProtectedSound;
        /// <summary>React to sound all the time, ignoring the screen.</summary>
        public bool SoundOnly = false;

        public const int ProtectedSound = 0, ProtectedGlow = 1, ProtectedDark = 2;
        static readonly string[] ProtectedNames = { "sound", "glow", "dark" };

        /// <summary>Automatic brightness boost for dark scenes.</summary>
        public int Boost = BoostNormal;
        public const int BoostOff = 0, BoostNormal = 1, BoostStrong = 2;
        static readonly string[] BoostNames = { "off", "normal", "strong" };

        /// <summary>Per-key keyboards: every key shows its own spot on screen (false = whole columns, like zone keyboards).</summary>
        public bool EachKey = true;

        /// <summary>How to talk to the keyboard. Auto is right unless a keyboard is detected wrongly.</summary>
        public int Driver = DriverAuto;
        public const int DriverAuto = 0, DriverLampArray = 1, DriverPerKey = 2, DriverFourZone = 3;
        static readonly string[] DriverNames = { "auto", "lamparray", "perkey", "4zone" };

        public Config Clone() { return (Config)MemberwiseClone(); }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static Config Load(string path)
        {
            var c = new Config();
            if (!File.Exists(path)) return c;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string val = line.Substring(eq + 1);
                int sc = val.IndexOf(';'); if (sc >= 0) val = val.Substring(0, sc);
                val = val.Trim();
                try { c.Apply(key, val); }
                catch (Exception) { /* ignore malformed values, keep default */ }
            }
            c.Normalize();
            return c;
        }

        void Apply(string key, string v)
        {
            switch (key)
            {
                case "fps": Fps = I(v); break;
                case "brightness": Brightness = I(v); break;
                case "smoothingms": SmoothingMs = I(v); break;
                case "saturation": Saturation = D(v); break;
                case "vividweight": VividWeight = D(v); break;
                case "gamma": Gamma = D(v); break;
                case "regiontop": RegionTop = I(v); break;
                case "regionbottom": RegionBottom = I(v); break;
                case "blackbars": BlackBars = B(v); break;
                case "spread": Spread = D(v); break;
                case "minbrightness": MinBrightness = I(v); break;
                case "monitor": Monitor = I(v); break;
                case "whitebalance":
                    {
                        string[] p = v.Split(',');
                        if (p.Length == 3) { WhiteR = I(p[0]); WhiteG = I(p[1]); WhiteB = I(p[2]); }
                        break;
                    }
                case "keepalivems": KeepAliveMs = I(v); break;
                case "gridwidth": GridWidth = I(v); break;
                case "mirror": Mirror = B(v); break;
                case "alllamparrays": AllLampArrays = B(v); break;
                case "paused": Paused = B(v); break;
                case "soundonly": SoundOnly = B(v); break;
                case "eachkey": EachKey = B(v); break;
                case "keyboard": Driver = Math.Max(0, Array.IndexOf(DriverNames, v.Trim().ToLowerInvariant())); break;
                case "boost":
                    {
                        int k = Array.IndexOf(BoostNames, v.Trim().ToLowerInvariant());
                        Boost = k >= 0 ? k : I(v);
                        break;
                    }
                case "protectedvideo":
                    {
                        int k = Array.IndexOf(ProtectedNames, v.Trim().ToLowerInvariant());
                        ProtectedVideo = k >= 0 ? k : I(v);
                        break;
                    }
            }
        }

        static int I(string s) { return int.Parse(s.Trim(), NumberStyles.Integer, Inv); }
        static double D(string s) { return double.Parse(s.Trim(), NumberStyles.Float, Inv); }
        static bool B(string s)
        {
            s = s.Trim().ToLowerInvariant();
            return s == "1" || s == "true" || s == "yes" || s == "on";
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
        static double Clamp(double v, double lo, double hi) { return double.IsNaN(v) ? lo : (v < lo ? lo : (v > hi ? hi : v)); }

        public void Normalize()
        {
            Fps = Clamp(Fps, 5, 240);
            Brightness = Clamp(Brightness, 0, 100);
            SmoothingMs = Clamp(SmoothingMs, 0, 2000);
            Saturation = Clamp(Saturation, 0.0, 3.0);
            VividWeight = Clamp(VividWeight, 0.0, 50.0);
            Gamma = Clamp(Gamma, 0.5, 4.0);
            RegionTop = Clamp(RegionTop, 0, 99);
            RegionBottom = Clamp(RegionBottom, RegionTop + 1, 100);
            Spread = Clamp(Spread, 0.0, 0.66);
            MinBrightness = Clamp(MinBrightness, 0, 50);
            Monitor = Clamp(Monitor, 0, 16);
            WhiteR = Clamp(WhiteR, 0, 255); WhiteG = Clamp(WhiteG, 0, 255); WhiteB = Clamp(WhiteB, 0, 255);
            KeepAliveMs = Clamp(KeepAliveMs, 100, 5000);
            GridWidth = Clamp(GridWidth, 32, 256);
            ProtectedVideo = Clamp(ProtectedVideo, ProtectedSound, ProtectedDark);
            Boost = Clamp(Boost, BoostOff, BoostStrong);
            Driver = Clamp(Driver, DriverAuto, DriverFourZone);
        }

        public void Save(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("; Legion Ambient Keyboard settings. Saved automatically by the tray menu;");
            sb.AppendLine("; you can also edit this file while the app runs (changes apply within ~2 seconds).");
            sb.AppendLine();
            sb.AppendLine("[sync]");
            sb.AppendLine("fps=" + Fps + "                 ; screen samples per second (5-240). 30 saves power, 60 is smooth");
            sb.AppendLine("brightness=" + Brightness + "         ; 0-100 %");
            sb.AppendLine("boost=" + BoostNames[Boost] + "         ; lifts dark scenes so the keys stay visible: off, normal, strong");
            sb.AppendLine("smoothingMs=" + SmoothingMs + "         ; fade time constant in ms. 0 = instant, 40 fast, 80 normal, 180 smooth");
            sb.AppendLine("monitor=" + Monitor + "              ; 0 = primary display, 1..n = specific display");
            sb.AppendLine("regionTop=" + RegionTop + "            ; part of the screen to sample, in % from the top");
            sb.AppendLine("regionBottom=" + RegionBottom + "       ;   (0 / 100 = whole screen, 50 / 100 = bottom half)");
            sb.AppendLine("blackBars=" + (BlackBars ? "true" : "false") + "       ; ignore movie letterbox / pillarbox bars");
            sb.AppendLine("mirror=" + (Mirror ? "true" : "false") + "         ; swap left and right");
            sb.AppendLine("eachKey=" + (EachKey ? "true" : "false") + "        ; per-key keyboards: true = every key shows its own spot on screen, false = whole columns");
            sb.AppendLine("protectedVideo=" + ProtectedNames[ProtectedVideo] + "  ; copy-protected video (Netflix, Prime...) is hidden from capture: sound = react to the audio, glow = soft ambient light, dark = show the black");
            sb.AppendLine("soundOnly=" + (SoundOnly ? "true" : "false") + "      ; true = always react to sound instead of the screen");
            sb.AppendLine();
            sb.AppendLine("[color]");
            sb.AppendLine("saturation=" + Saturation.ToString("0.###", Inv) + "      ; 1.0 = as on screen, >1 more vivid");
            sb.AppendLine("vividWeight=" + VividWeight.ToString("0.###", Inv) + "       ; how much colourful pixels outweigh grey ones (0 = plain average)");
            sb.AppendLine("gamma=" + Gamma.ToString("0.###", Inv) + "            ; LED response. 1.0 = raw sRGB values, 2.2 = linear light. Higher = deeper colours, darker darks");
            sb.AppendLine("spread=" + Spread.ToString("0.###", Inv) + "             ; 0-0.66, blend each zone with its neighbours");
            sb.AppendLine("minBrightness=" + MinBrightness + "      ; 0-50 %, keeps keys faintly lit on black screens");
            sb.AppendLine("whiteBalance=" + WhiteR + "," + WhiteG + "," + WhiteB + "  ; per-channel maximum (R,G,B) to correct LED tint");
            sb.AppendLine();
            sb.AppendLine("[advanced]");
            sb.AppendLine("keepAliveMs=" + KeepAliveMs + "      ; re-send colours this often when the screen is static");
            sb.AppendLine("gridWidth=" + GridWidth + "        ; internal sampling resolution (32-256)");
            sb.AppendLine("keyboard=" + DriverNames[Driver] + "        ; how to talk to the keyboard: auto, lamparray (2025 and newer), perkey or 4zone (older). Leave on auto unless it is detected wrongly");
            sb.AppendLine("allLampArrays=" + (AllLampArrays ? "true" : "false") + "  ; also drive other Dynamic Lighting devices (mouse, strips)");
            sb.AppendLine("paused=" + (Paused ? "true" : "false"));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }
}
