using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Legion Ambient Keyboard")]
[assembly: System.Reflection.AssemblyProduct("Legion Ambient Keyboard")]
[assembly: System.Reflection.AssemblyVersion("1.3.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.3.0.0")]

namespace LegionAmbient
{
    internal static class App
    {
        public const string Version = "1.3.0-beta1";
    }

    internal static class AppPaths
    {
        public static string ExePath, Dir, ConfigFile, LogFile;

        public static void Init()
        {
            ExePath = Process.GetCurrentProcess().MainModule.FileName;
            Dir = Path.GetDirectoryName(ExePath);
            if (!CanWrite(Dir))
            {
                Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LegionAmbient");
                Directory.CreateDirectory(Dir);
            }
            ConfigFile = Path.Combine(Dir, "LegionAmbient.ini");
            LogFile = Path.Combine(Dir, "LegionAmbient.log");
        }

        static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }
    }

    internal static class Log
    {
        static readonly object Gate = new object();

        public static void Write(string text)
        {
            lock (Gate)
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + text + "\r\n";
                // The tray app and the showcase can write at the same moment; retry briefly on a sharing violation.
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        var fi = new FileInfo(AppPaths.LogFile);
                        if (fi.Exists && fi.Length > 256 * 1024)
                        {
                            string old = AppPaths.LogFile + ".old";
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(AppPaths.LogFile, old);
                        }
                        File.AppendAllText(AppPaths.LogFile, line);
                        return;
                    }
                    catch (IOException) { Thread.Sleep(4); }
                    catch { return; }
                }
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            AppPaths.Init();
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            if (mode == "--probe") return Diagnostics.Probe(false);
            if (mode == "--report") return Diagnostics.Probe(true);
            if (mode == "--test") return Diagnostics.Test(args.Length > 1 ? Math.Max(0, int.Parse(args[1])) : 0);
            if (mode == "--showcase") return ShowcaseEntry.Run();

            bool created;
            using (var mutex = new Mutex(true, @"Local\LegionAmbientKeyboard.SingleInstance", out created))
            {
                if (!created) return 0;
                return RunTray();
            }
        }

        static int RunTray()
        {
            GCSettings.LatencyMode = GCLatencyMode.Batch;
            OptOutOfThrottling();
            Log.Write("---- Legion Ambient Keyboard " + App.Version + " starting (" + AppPaths.ExePath + ")");

            Config cfg = Config.Load(AppPaths.ConfigFile);
            // Write the file if it is missing, or rewrite it (same values) when it predates newer options, so they show up there.
            bool outdated = false;
            try
            {
                if (File.Exists(AppPaths.ConfigFile))
                {
                    string text = File.ReadAllText(AppPaths.ConfigFile);
                    foreach (string key in new[] { "protectedVideo=", "boost=", "eachKey=" })
                        if (text.IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0) outdated = true;
                }
            }
            catch { }
            if (!File.Exists(AppPaths.ConfigFile) || outdated) { try { cfg.Save(AppPaths.ConfigFile); } catch { } }

            var engine = new Engine(cfg);
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
            {
                Log.Write("Unhandled: " + e.ExceptionObject);
                try { engine.Stop(); } catch { }
            };
            engine.Start();

            var tray = new TrayApp(engine, cfg);
            tray.Run();
            engine.Stop();
            Log.Write("---- stopped");
            return 0;
        }

        static void OptOutOfThrottling()
        {
            try
            {
                // Keep full timer precision/CPU speed even though the app has no visible window (EcoQoS opt-out).
                var st = new PROCESS_POWER_THROTTLING_STATE();
                st.Version = 1; st.ControlMask = 0x1 /*EXECUTION_SPEED*/; st.StateMask = 0;
                Native.SetProcessInformation(Native.GetCurrentProcess(), 4 /*ProcessPowerThrottling*/, ref st, Marshal.SizeOf(typeof(PROCESS_POWER_THROTTLING_STATE)));
            }
            catch { }
        }
    }

    internal static class DynamicLighting
    {
        /// <summary>
        /// The keyboard firmware only shows standard LampArray colours while Windows Dynamic Lighting is ON,
        /// and a background controller listed above Windows' own (e.g. Legion Lighting Controller) streams
        /// its effect over ours. Returns null when the setup is right, else a short explanation.
        /// </summary>
        public static string Problem(out string title)
        {
            title = null;
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting"))
                {
                    if (root == null) return null;
                    object g = root.GetValue("AmbientLightingEnabled");
                    if (g is int && (int)g == 0)
                    {
                        title = "Turn Dynamic Lighting on";
                        return "Your keyboard only accepts screen colours while Windows Dynamic Lighting is on. " +
                               "Right-click the tray icon > Dynamic Lighting settings, and turn on \"Use Dynamic Lighting on my devices\".";
                    }
                    string first = FirstProvider(root);
                    using (var devs = root.OpenSubKey("Devices"))
                        if (devs != null)
                            foreach (string name in devs.GetSubKeyNames())
                            {
                                if (name.IndexOf("VID_048D", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                using (var d = devs.OpenSubKey(name))
                                {
                                    if (d == null) continue;
                                    object v = d.GetValue("AmbientLightingEnabled");
                                    if (v is int && (int)v == 0)
                                    {
                                        title = "Turn Dynamic Lighting on for the keyboard";
                                        return "Dynamic Lighting is off for the keyboard, so it ignores screen colours. Turn it on in Settings > Personalization > Dynamic Lighting.";
                                    }
                                    string f = FirstProvider(d);
                                    if (f != null) first = f;
                                }
                            }
                    if (first != null && !string.Equals(first, "WindowsLighting", StringComparison.OrdinalIgnoreCase))
                    {
                        int us = first.IndexOf('_');
                        string app = us > 0 ? first.Substring(0, us) : first;
                        title = "Another app is driving the keyboard";
                        return app + " is first in Background light control and will fight the sync. In Dynamic Lighting settings, " +
                               "drag \"Dynamic Lighting Background Controller\" to the top.";
                    }
                }
            }
            catch { }
            return null;
        }

        static string FirstProvider(RegistryKey key)
        {
            using (var p = key.OpenSubKey("Providers"))
            {
                object v = p == null ? null : p.GetValue("1");
                return v as string;
            }
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting"))
                {
                    if (root == null) return "Dynamic Lighting: no settings found";
                    sb.AppendLine("Dynamic Lighting global AmbientLightingEnabled = " + root.GetValue("AmbientLightingEnabled"));
                    using (var devs = root.OpenSubKey("Devices"))
                        if (devs != null)
                            foreach (string name in devs.GetSubKeyNames())
                                using (var d = devs.OpenSubKey(name))
                                {
                                    sb.AppendLine("  device " + name + ": AmbientLightingEnabled = " + d.GetValue("AmbientLightingEnabled") + ", EffectType = " + d.GetValue("EffectType"));
                                    using (var p = d.OpenSubKey("Providers"))
                                        if (p != null) foreach (string v in p.GetValueNames()) sb.AppendLine("    provider " + v + " = " + p.GetValue(v));
                                }
                }
            }
            catch (Exception ex) { sb.AppendLine("Dynamic Lighting read failed: " + ex.Message); }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Older keyboards take colours from any program. Lenovo's own apps (and Legion Toolkit) set them too, and win whenever they do.
    /// </summary>
    internal static class OtherLighting
    {
        static readonly string[,] Known =
        {
            { "LenovoVantage", "Lenovo Vantage" }, { "Lenovo.Vantage", "Lenovo Vantage" }, { "LegionZone", "Legion Zone" }, { "LZTray", "Legion Zone" },
            { "LegionSpace", "Legion Space" }, { "Lenovo Legion Toolkit", "Lenovo Legion Toolkit" }
        };

        public static string Running()
        {
            var names = new List<string>();
            for (int i = 0; i < Known.GetLength(0); i++)
            {
                Process[] found = Process.GetProcessesByName(Known[i, 0]);
                if (found.Length > 0 && !names.Contains(Known[i, 1])) names.Add(Known[i, 1]);
                foreach (Process p in found) p.Dispose();
            }
            return string.Join(", ", names.ToArray());
        }

        public static string Problem(out string title)
        {
            title = null;
            string names = Running();
            if (names.Length == 0) return null;
            title = "Another app may change the keyboard";
            return names + " can set this keyboard's lighting too. If the keys flicker or stop following the screen, close it.";
        }
    }

    internal static class Diagnostics
    {
        static StringBuilder report = new StringBuilder();

        static void Out(string s)
        {
            report.AppendLine(s);
        }

        /// <summary>What a developer needs to add or fix a keyboard. No names, paths, serial numbers or screen pictures.</summary>
        static void Machine()
        {
            Out("Made with Legion Ambient Keyboard " + App.Version + " to help support more keyboards. It lists the laptop model, its keyboard");
            Out("lighting, the app's settings and its last log lines. It contains no names, file paths, serial numbers or screenshots.");
            Out("");
            using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                if (k != null) Out("Laptop: " + k.GetValue("SystemVersion") + " (" + k.GetValue("SystemProductName") + "), BIOS " + k.GetValue("BIOSVersion"));
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                if (k != null) Out("Windows " + k.GetValue("DisplayVersion") + ", build " + k.GetValue("CurrentBuildNumber") + "." + k.GetValue("UBR"));
            string others = OtherLighting.Running();
            Out("Other lighting apps running: " + (others.Length > 0 ? others : "none"));
            Out("");
            Out("Lighting controller channels:");
            foreach (HidInfo h in HidInfo.List(0x048D)) Out("  " + h);
            Out("");
        }

        static void LastLogLines()
        {
            Out("");
            Out("Last log lines:");
            try
            {
                string[] lines = File.ReadAllLines(AppPaths.LogFile);
                for (int i = Math.Max(0, lines.Length - 25); i < lines.Length; i++)
                    Out("  " + lines[i].Replace(AppPaths.ExePath, "(app)").Replace(AppPaths.Dir, "(app folder)").Replace(Environment.UserName, "(user)"));
            }
            catch (Exception ex) { Out("  not readable: " + ex.GetType().Name); }
            Out("");
            Out("Settings:");
            try { foreach (string line in File.ReadAllLines(AppPaths.ConfigFile)) if (line.IndexOf('=') > 0 && line[0] != ';') Out("  " + line.Split(';')[0].Trim()); }
            catch (Exception ex) { Out("  not readable: " + ex.GetType().Name); }
        }

        static int Finish(int code) { return Finish(code, "diagnostics.txt"); }

        static int Finish(int code, string name)
        {
            string file = Path.Combine(AppPaths.Dir, name);
            try { File.WriteAllText(file, report.ToString()); } catch { }
            if (Native.AttachConsole(-1))
            {
                try { Console.WriteLine(); Console.Write(report.ToString()); } catch { }
            }
            return code;
        }

        /// <summary>--probe and --report: devices, display, 3 seconds of screen and of sound. Changes no lighting.</summary>
        public static int Probe(bool report)
        {
            Out("Legion Ambient Keyboard " + (report ? "support report  " : "diagnostics  ") + DateTime.Now);
            if (report) Machine();
            Config user = Config.Load(AppPaths.ConfigFile); // the user's own settings, so this shows what their keys get
            Out(DynamicLighting.Describe());
            var log = new StringBuilder();
            List<LightDevice> devs = LightDevice.OpenAll(true, user.Driver, log);
            bool perKeyChecked = false;
            foreach (var d in devs) if (d is PerKeyDevice) perKeyChecked = true;
            if (report && !perKeyChecked)
            {
                // Not used here, but its key map helps to support other keyboards.
                PerKeyDevice p = PerKeyDevice.Find(log);
                if (p != null) { log.AppendLine("Also answers as: " + p.Describe()); p.Dispose(); }
            }
            if (log.Length > 0) Out(log.ToString());
            if (devs.Count == 0) Out("No keyboard lighting found that the app can drive.");
            foreach (var d in devs) Out(d.Describe());

            var cap = new ScreenCapture();
            string err;
            var sw = Stopwatch.StartNew();
            if (!cap.Init(0, 128, out err)) { Out("Capture init failed: " + err); }
            else
            {
                Out(string.Format("Capture: {0} on {1}, {2}x{3}, rotation {4}, {5}, grid {6}x{7}, init {8} ms",
                    cap.OutputName, cap.AdapterName, cap.DesktopW, cap.DesktopH, cap.Rotation,
                    cap.Hdr ? "HDR x" + (1 / cap.SdrScale).ToString("0.00") : "SDR", cap.GridW, cap.GridH, sw.ElapsedMilliseconds));
                int frames = 0, timeouts = 0, errors = 0;
                double worst = 0, total = 0;
                var run = Stopwatch.StartNew();
                while (run.Elapsed.TotalSeconds < 3)
                {
                    var t = Stopwatch.StartNew();
                    int r = cap.Acquire(100);
                    double ms = t.Elapsed.TotalMilliseconds;
                    if (r > 0) { frames++; total += ms; } else if (r == 0) timeouts++; else { errors++; Out("acquire error: " + cap.LastError); break; }
                    if (r > 0 && ms > worst) worst = ms;
                }
                Out(string.Format("3 s run: {0} new images, {1} idle waits, {2} errors", frames, timeouts, errors));
                if (frames > 0 && !report) SaveGridBmp(cap, Path.Combine(AppPaths.Dir, "diagnostics-grid.bmp"));
                if (devs.Count > 0 && frames > 0)
                {
                    var d = devs[0];
                    var ce = new ColorEngine(d);
                    var lin = new float[d.LampCount * 3];
                    var tgt = new float[d.LampCount * 3];
                    Config cfg = user;
                    ce.Compute(cap.Grid, cap.GridW, cap.GridH, cfg, 0, lin);
                    float peak = ce.SceneLevel(tgt, ColorEngine.Curve(lin, cfg, tgt), cfg);
                    var levels = new StringBuilder("Brightest zone: ");
                    string[] names = { "off", "normal", "strong" };
                    for (int b = 0; b < names.Length; b++)
                        levels.AppendFormat("{0}{1:0.0}% with boost {2}{3}", b > 0 ? ", " : "", Math.Min(1f, peak * Exposure.Wanted(peak, b)) * cfg.Brightness, names[b], b == cfg.Boost ? " (your setting)" : "");
                    Out(levels.ToString());
                    ColorEngine.Finish(tgt, cfg, Exposure.Wanted(peak, cfg.Boost), tgt);
                    var sb = new StringBuilder("Zone colours now (left->right, sent RGB): ");
                    for (int i = 0; i < d.LampCount; i++)
                        sb.AppendFormat("{0:X2}{1:X2}{2:X2} ", (int)(tgt[i * 3] * 255 + 0.5f), (int)(tgt[i * 3 + 1] * 255 + 0.5f), (int)(tgt[i * 3 + 2] * 255 + 0.5f));
                    Out(sb.ToString());
                }
                cap.Dispose();
            }

            // Sound (used for copy-protected video and sound mode): listen for 3 s.
            var meter = new AudioMeter();
            meter.Start();
            SoundLight light = devs.Count > 0 ? new SoundLight(devs[0].HorizontalFractions()) : null;
            float[] slin = devs.Count > 0 ? new float[devs[0].LampCount * 3] : null;
            float loudest = 0, maxLeft = 0, maxRight = 0;
            var listen = Stopwatch.StartNew();
            while (listen.Elapsed.TotalSeconds < 3)
            {
                Thread.Sleep(16);
                loudest = Math.Max(loudest, meter.Level); maxLeft = Math.Max(maxLeft, meter.Left); maxRight = Math.Max(maxRight, meter.Right);
                if (light != null) light.Render(listen.Elapsed.TotalSeconds, meter, slin);
            }
            Out(string.Format("Sound: {0}{1}; loudest {2:0.00} (left {3:0.00}, right {4:0.00}), {5} bass hits in 3 s, warmth {6:0.00}",
                meter.State, meter.Format.Length > 0 ? " (" + meter.Format + ")" : "", loudest, maxLeft, maxRight, meter.Beats, meter.Warmth));
            if (light != null)
            {
                var stgt = new float[slin.Length];
                ColorEngine.Shape(slin, new Config(), stgt);
                var sb = new StringBuilder("Sound-reactive colours now (left->right, sent RGB): ");
                for (int i = 0; i < stgt.Length / 3; i++)
                    sb.AppendFormat("{0:X2}{1:X2}{2:X2} ", (int)(stgt[i * 3] * 255 + 0.5f), (int)(stgt[i * 3 + 1] * 255 + 0.5f), (int)(stgt[i * 3 + 2] * 255 + 0.5f));
                Out(sb.ToString());
            }
            meter.Stop();

            foreach (var d in devs) d.Dispose();
            if (!report) return Finish(0);
            LastLogLines();
            int code = Finish(0, "support-report.txt");
            Native.ShellExecute(IntPtr.Zero, "open", "notepad.exe", "\"" + Path.Combine(AppPaths.Dir, "support-report.txt") + "\"", null, 1);
            return code;
        }

        /// <summary>Writes the sampled grid (what the keyboard "sees") as a 4x enlarged 24-bit BMP.</summary>
        static void SaveGridBmp(ScreenCapture cap, string file)
        {
            const int k = 4;
            int w = cap.GridW * k, h = cap.GridH * k;
            int stride = (w * 3 + 3) & ~3;
            var bmp = new byte[54 + stride * h];
            Action<int, int> put32 = delegate (int ofs, int v) { BitConverter.GetBytes(v).CopyTo(bmp, ofs); };
            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            put32(2, bmp.Length); put32(10, 54); put32(14, 40); put32(18, w); put32(22, h);
            bmp[26] = 1; bmp[28] = 24; put32(34, stride * h);
            for (int y = 0; y < h; y++)
            {
                int row = 54 + (h - 1 - y) * stride;
                for (int x = 0; x < w; x++)
                {
                    int g = ((y / k) * cap.GridW + (x / k)) * 4;
                    bmp[row + x * 3] = cap.Grid[g + 2];
                    bmp[row + x * 3 + 1] = cap.Grid[g + 1];
                    bmp[row + x * 3 + 2] = cap.Grid[g];
                }
            }
            File.WriteAllBytes(file, bmp);
        }

        /// <summary>--test: shows red, green, blue, white, then a light running left to right, then hands lighting back.</summary>
        public static int Test(int loopSeconds)
        {
            Out("Keyboard test  " + DateTime.Now);
            var log = new StringBuilder();
            var devs = LightDevice.OpenAll(false, Config.Load(AppPaths.ConfigFile).Driver, log);
            if (log.Length > 0) Out(log.ToString());
            if (devs.Count == 0) { Out("No keyboard lighting found that the app can drive."); return Finish(1); }
            var d = devs[0];
            for (int i = 1; i < devs.Count; i++) devs[i].Dispose();
            Out(d.Describe().Split('\n')[0]);
            int n = d.LampCount;
            var rgb = new byte[n * 3];
            var times = new List<double>();
            try
            {
                if (!d.SetAutonomous(false)) { Out("Taking control failed."); return Finish(1); }
                var total = Stopwatch.StartNew();
                do
                {
                int[][] solids = { new[] { 255, 0, 0 }, new[] { 0, 255, 0 }, new[] { 0, 0, 255 }, new[] { 255, 255, 255 } };
                string[] names = { "red", "green", "blue", "white" };
                for (int s = 0; s < solids.Length; s++)
                {
                    for (int i = 0; i < n; i++) { rgb[i * 3] = (byte)solids[s][0]; rgb[i * 3 + 1] = (byte)solids[s][1]; rgb[i * 3 + 2] = (byte)solids[s][2]; }
                    var t = Stopwatch.StartNew();
                    bool ok = d.Send(rgb, null);
                    times.Add(t.Elapsed.TotalMilliseconds);
                    Out("all " + names[s] + ": " + (ok ? "sent" : "FAILED"));
                    Thread.Sleep(1500);
                }
                // light running left -> right, twice (per-key: then back row -> front row)
                int columns = d.PerKey ? 24 : n;
                for (int pass = 0; pass < (d.PerKey ? 3 : 2); pass++)
                    for (int k = 0; k < (pass == 2 ? 8 : columns); k++)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            bool on = !d.PerKey ? i == k : pass == 2 ? (int)(d.Y[i] * 8) == k : Math.Abs(d.X[i] - (k + 0.5) / columns) <= Math.Max(d.W[i], 1f / columns) / 2;
                            rgb[i * 3] = on ? (byte)255 : (byte)0; rgb[i * 3 + 1] = on ? (byte)140 : (byte)0; rgb[i * 3 + 2] = on ? (byte)0 : (byte)20;
                        }
                        var t = Stopwatch.StartNew();
                        if (!d.Send(rgb, null)) { Out("send failed during sweep"); break; }
                        times.Add(t.Elapsed.TotalMilliseconds);
                        Thread.Sleep(pass == 2 ? 180 : 60);
                    }
                // rainbow scroll, 3 s at 60 fps
                var run = Stopwatch.StartNew();
                while (run.Elapsed.TotalSeconds < 3)
                {
                    double ph = run.Elapsed.TotalSeconds * 120;
                    for (int i = 0; i < n; i++)
                    {
                        double h = (i * 360.0 / n + ph) % 360;
                        double x = 1 - Math.Abs(h / 60 % 2 - 1);
                        double r = 0, g = 0, b = 0;
                        if (h < 60) { r = 1; g = x; } else if (h < 120) { r = x; g = 1; } else if (h < 180) { g = 1; b = x; }
                        else if (h < 240) { g = x; b = 1; } else if (h < 300) { r = x; b = 1; } else { r = 1; b = x; }
                        rgb[i * 3] = (byte)(r * 255); rgb[i * 3 + 1] = (byte)(g * 255); rgb[i * 3 + 2] = (byte)(b * 255);
                    }
                    var t = Stopwatch.StartNew();
                    if (!d.Send(rgb, null)) { Out("send failed during rainbow"); break; }
                    times.Add(t.Elapsed.TotalMilliseconds);
                    Thread.Sleep(Math.Max(16, 1000 / d.MaxFps));
                }
                } while (total.Elapsed.TotalSeconds < loopSeconds);
            }
            finally
            {
                Out("hand back to keyboard firmware: " + (d.SetAutonomous(true) ? "ok" : "FAILED"));
                d.Dispose();
            }
            times.Sort();
            if (times.Count > 0)
                Out(string.Format("full-keyboard update time: median {0:0.00} ms, worst {1:0.00} ms over {2} updates",
                    times[times.Count / 2], times[times.Count - 1], times.Count));
            return Finish(0);
        }
    }
}
