using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace LegionAmbient
{
    /// <summary>Notification-area icon and menu, built on raw Win32 (no WinForms) to keep memory low.</summary>
    internal sealed class TrayApp
    {
        const uint WM_TRAY = Native.WM_APP + 1;
        const int ID_PAUSE = 100, ID_EXIT = 101, ID_SETTINGS = 102, ID_AUTOSTART = 103, ID_DYNLIGHT = 104, ID_RECONNECT = 105, ID_LOG = 106, ID_SHOWCASE = 107, ID_SOUNDONLY = 108, ID_EACHKEY = 109, ID_REPORT = 110;
        const int ID_BRIGHT = 200, ID_SMOOTH = 300, ID_REGION = 400, ID_STYLE = 500, ID_FPS = 600, ID_PROTECTED = 700, ID_BOOST = 800;
        static readonly string[] ProtectedNames = { "React to sound", "Ambient glow", "Go dark" };
        static readonly string[] BoostNames = { "Off", "Normal", "Strong" };
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "LegionAmbientKeyboard";

        static readonly int[] Brightness = { 100, 75, 50, 25, 10 };
        static readonly int[] Smoothing = { 40, 80, 180 };
        static readonly string[] SmoothingNames = { "Fast", "Normal", "Smooth" };
        static readonly int[,] Regions = { { 0, 100 }, { 0, 50 }, { 25, 75 }, { 50, 100 } };
        static readonly string[] RegionNames = { "Whole screen", "Top half", "Middle band", "Bottom half" };
        static readonly int[] FpsChoices = { 30, 60, 120 };

        readonly Engine engine;
        Config cfg;
        WndProcFn wndProc;
        IntPtr hwnd, iconOn, iconOff;
        uint taskbarCreated;
        bool iconAdded;
        string lastTip = "";
        DateTime cfgStamp;
        int ticks;
        string lastProblem = "";
        bool showcaseActive;      // the showcase window owns the keyboard; live sync is held paused
        Process showcaseProc;
        bool protectedNoticeShown, notFoundNoticeShown;
        int notFoundChecks;

        public TrayApp(Engine engine, Config cfg)
        {
            this.engine = engine;
            this.cfg = cfg;
            cfgStamp = StampOf(AppPaths.ConfigFile);
        }

        public void Run()
        {
            wndProc = WndProc;
            IntPtr inst = Native.GetModuleHandle(IntPtr.Zero);
            var wc = new WNDCLASSEX();
            wc.cbSize = Marshal.SizeOf(typeof(WNDCLASSEX));
            wc.lpfnWndProc = wndProc;
            wc.hInstance = inst;
            wc.lpszClassName = "LegionAmbientTray";
            Native.RegisterClassEx(ref wc);
            hwnd = Native.CreateWindowEx(0, wc.lpszClassName, "Legion Ambient Keyboard", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());

            taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
            int size = Native.GetSystemMetrics(49 /*SM_CXSMICON*/);
            if (size < 16) size = 16;
            iconOn = IconFactory.Create(size, false);
            iconOff = IconFactory.Create(size, true);
            AddIcon();
            Native.SetTimer(hwnd, new IntPtr(1), 1000, IntPtr.Zero);

            MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }
            RemoveIcon();
            Native.DestroyIcon(iconOn);
            Native.DestroyIcon(iconOff);
        }

        // ------------------------------------------------------------------ icon

        NOTIFYICONDATA BaseData()
        {
            var d = new NOTIFYICONDATA();
            d.cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA));
            d.hWnd = hwnd;
            d.uID = 1;
            d.szTip = ""; d.szInfo = ""; d.szInfoTitle = "";
            return d;
        }

        void AddIcon()
        {
            var d = BaseData();
            d.uFlags = Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP;
            d.uCallbackMessage = WM_TRAY;
            d.hIcon = cfg.Paused ? iconOff : iconOn;
            d.szTip = lastTip = TipText();
            iconAdded = Native.Shell_NotifyIcon(Native.NIM_ADD, ref d);
        }

        void RemoveIcon()
        {
            if (!iconAdded) return;
            var d = BaseData();
            Native.Shell_NotifyIcon(Native.NIM_DELETE, ref d);
            iconAdded = false;
        }

        void RefreshIcon(bool force)
        {
            if (!iconAdded) { AddIcon(); return; }
            string tip = TipText();
            if (!force && tip == lastTip) return;
            var d = BaseData();
            d.uFlags = Native.NIF_ICON | Native.NIF_TIP;
            d.hIcon = cfg.Paused ? iconOff : iconOn;
            d.szTip = lastTip = tip;
            Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref d);
        }

        public void Balloon(string title, string text, bool warning)
        {
            if (!iconAdded) return;
            var d = BaseData();
            d.uFlags = Native.NIF_INFO;
            d.szInfoTitle = title;
            d.szInfo = text;
            d.dwInfoFlags = warning ? Native.NIIF_WARNING : Native.NIIF_INFO;
            Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref d);
        }

        string StatusText() { return showcaseActive ? "Showcase running" : engine.Status; }

        string TipText()
        {
            string s = "Legion Ambient Keyboard\n" + StatusText();
            if (!cfg.Paused && !showcaseActive && engine.KeyboardFound) s += "\n" + engine.MeasuredFps + " fps, brightness " + cfg.Brightness + "%";
            return s.Length > 127 ? s.Substring(0, 127) : s;
        }

        // ------------------------------------------------------------------ messages

        IntPtr WndProc(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (msg == WM_TRAY)
                {
                    uint ev = (uint)lParam.ToInt64() & 0xFFFF;
                    if (ev == Native.WM_RBUTTONUP || ev == Native.WM_LBUTTONUP) ShowMenu();
                    return IntPtr.Zero;
                }
                if (msg == taskbarCreated && taskbarCreated != 0) { iconAdded = false; AddIcon(); return IntPtr.Zero; }
                switch (msg)
                {
                    case ShowcaseEntry.WM_SHOWCASE:
                        if (wParam != IntPtr.Zero) BeginShowcase((int)lParam.ToInt64());
                        else EndShowcase();
                        return new IntPtr(1);
                    case Native.WM_TIMER:
                        CheckShowcase();
                        CheckProtectedVideo();
                        CheckConfigFile();
                        if (++ticks % 5 == 3) CheckLightingSetup();
                        RefreshIcon(false);
                        return IntPtr.Zero;
                    case Native.WM_POWERBROADCAST:
                        {
                            long ev = wParam.ToInt64();
                            if (ev == 0x7 /*PBT_APMRESUMESUSPEND*/ || ev == 0x12 /*PBT_APMRESUMEAUTOMATIC*/) engine.ResetAll();
                            return new IntPtr(1);
                        }
                    case Native.WM_DISPLAYCHANGE:
                        engine.ResetCapture();
                        break;
                    case Native.WM_QUERYENDSESSION:
                        return new IntPtr(1);
                    case Native.WM_ENDSESSION:
                        if (wParam != IntPtr.Zero) { engine.Stop(); RemoveIcon(); }
                        return IntPtr.Zero;
                    case Native.WM_CLOSE:
                        Native.DestroyWindow(h);
                        return IntPtr.Zero;
                    case Native.WM_DESTROY:
                        Native.PostQuitMessage(0);
                        return IntPtr.Zero;
                }
            }
            catch (Exception ex) { Log.Write("tray error: " + ex); }
            return Native.DefWindowProc(h, msg, wParam, lParam);
        }

        static void Item(IntPtr menu, int id, string text, bool check, bool radio)
        {
            uint f = Native.MF_STRING;
            if (check) f |= Native.MF_CHECKED;
            if (radio) f |= Native.MF_RADIOCHECK;
            Native.AppendMenu(menu, f, new IntPtr(id), text);
        }

        void ShowMenu()
        {
            IntPtr menu = Native.CreatePopupMenu();
            IntPtr mBright = Native.CreatePopupMenu(), mSmooth = Native.CreatePopupMenu(), mRegion = Native.CreatePopupMenu(),
                mStyle = Native.CreatePopupMenu(), mFps = Native.CreatePopupMenu(), mProtected = Native.CreatePopupMenu(), mBoost = Native.CreatePopupMenu();
            try
            {
                Native.AppendMenu(menu, Native.MF_STRING | Native.MF_GRAYED, IntPtr.Zero, StatusText());
                Native.AppendMenu(menu, Native.MF_SEPARATOR, IntPtr.Zero, null);
                Item(menu, ID_PAUSE, cfg.Paused ? "Resume sync" : "Pause sync", false, false);
                Native.AppendMenu(menu, showcaseActive ? Native.MF_STRING | Native.MF_GRAYED : Native.MF_STRING, new IntPtr(ID_SHOWCASE), "Keyboard showcase");
                Item(menu, ID_SOUNDONLY, "React to sound instead of screen", cfg.SoundOnly, false);
                for (int i = 0; i < ProtectedNames.Length; i++) Item(mProtected, ID_PROTECTED + i, ProtectedNames[i], cfg.ProtectedVideo == i, true);
                Native.AppendMenu(menu, Native.MF_POPUP, mProtected, "Copy-protected video (Netflix...)");
                Native.AppendMenu(menu, Native.MF_SEPARATOR, IntPtr.Zero, null);

                for (int i = 0; i < Brightness.Length; i++) Item(mBright, ID_BRIGHT + i, Brightness[i] + "%", cfg.Brightness == Brightness[i], true);
                Native.AppendMenu(menu, Native.MF_POPUP, mBright, "Brightness");

                for (int i = 0; i < BoostNames.Length; i++) Item(mBoost, ID_BOOST + i, BoostNames[i], cfg.Boost == i, true);
                Native.AppendMenu(menu, Native.MF_POPUP, mBoost, "Boost dark scenes");

                for (int i = 0; i < Smoothing.Length; i++) Item(mSmooth, ID_SMOOTH + i, SmoothingNames[i], cfg.SmoothingMs == Smoothing[i], true);
                Native.AppendMenu(menu, Native.MF_POPUP, mSmooth, "Smoothing");

                for (int i = 0; i < RegionNames.Length; i++)
                    Item(mRegion, ID_REGION + i, RegionNames[i], cfg.RegionTop == Regions[i, 0] && cfg.RegionBottom == Regions[i, 1], true);
                Native.AppendMenu(menu, Native.MF_POPUP, mRegion, "Screen area");

                bool vivid = cfg.VividWeight > 0.01 || cfg.Saturation > 1.01;
                Item(mStyle, ID_STYLE + 0, "Vivid", vivid, true);
                Item(mStyle, ID_STYLE + 1, "Natural (exact average)", !vivid, true);
                Native.AppendMenu(menu, Native.MF_POPUP, mStyle, "Colour style");
                if (engine.PerKey) Item(menu, ID_EACHKEY, "Each key shows its own spot on screen", cfg.EachKey, false);

                for (int i = 0; i < FpsChoices.Length; i++) Item(mFps, ID_FPS + i, FpsChoices[i] + " fps", cfg.Fps == FpsChoices[i], true);
                Native.AppendMenu(menu, Native.MF_POPUP, mFps, "Update rate");

                Native.AppendMenu(menu, Native.MF_SEPARATOR, IntPtr.Zero, null);
                Item(menu, ID_AUTOSTART, "Start with Windows", IsAutostart(), false);
                Item(menu, ID_RECONNECT, "Reconnect keyboard", false, false);
                Item(menu, ID_SETTINGS, "Edit settings file", false, false);
                Item(menu, ID_LOG, "Open log", false, false);
                Item(menu, ID_REPORT, "Create support report", false, false);
                Item(menu, ID_DYNLIGHT, "Windows Dynamic Lighting settings", false, false);
                Native.AppendMenu(menu, Native.MF_SEPARATOR, IntPtr.Zero, null);
                Item(menu, ID_EXIT, "Exit", false, false);

                POINT pt;
                Native.GetCursorPos(out pt);
                Native.SetForegroundWindow(hwnd);
                uint cmd = Native.TrackPopupMenuEx(menu, Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON | Native.TPM_NONOTIFY | Native.TPM_BOTTOMALIGN, pt.X, pt.Y, hwnd, IntPtr.Zero);
                Native.PostMessage(hwnd, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);
                if (cmd != 0) OnCommand((int)cmd);
            }
            finally
            {
                Native.DestroyMenu(menu); // destroys the attached submenus too
            }
        }

        void OnCommand(int id)
        {
            Config c = cfg.Clone();
            switch (id)
            {
                case ID_EXIT:
                    Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    return;
                case ID_PAUSE:
                    c.Paused = !c.Paused; // Apply() passes it on to the engine
                    break;
                case ID_SHOWCASE:
                    StartShowcase();
                    return;
                case ID_SOUNDONLY:
                    c.SoundOnly = !c.SoundOnly;
                    break;
                case ID_EACHKEY:
                    c.EachKey = !c.EachKey;
                    break;
                case ID_REPORT:
                    if (RunSelf("--report")) Balloon("Creating a support report", "This takes about 10 seconds. The report then opens in Notepad.", false);
                    return;
                case ID_AUTOSTART:
                    SetAutostart(!IsAutostart());
                    return;
                case ID_RECONNECT:
                    engine.ResetAll();
                    return;
                case ID_SETTINGS:
                    if (!File.Exists(AppPaths.ConfigFile)) cfg.Save(AppPaths.ConfigFile);
                    Native.ShellExecute(IntPtr.Zero, "open", "notepad.exe", "\"" + AppPaths.ConfigFile + "\"", null, 1);
                    return;
                case ID_LOG:
                    if (File.Exists(AppPaths.LogFile)) Native.ShellExecute(IntPtr.Zero, "open", "notepad.exe", "\"" + AppPaths.LogFile + "\"", null, 1);
                    return;
                case ID_DYNLIGHT:
                    Native.ShellExecute(IntPtr.Zero, "open", "ms-settings:personalization-lighting", null, null, 1);
                    return;
                default:
                    if (id >= ID_BRIGHT && id < ID_BRIGHT + Brightness.Length) c.Brightness = Brightness[id - ID_BRIGHT];
                    else if (id >= ID_SMOOTH && id < ID_SMOOTH + Smoothing.Length) c.SmoothingMs = Smoothing[id - ID_SMOOTH];
                    else if (id >= ID_REGION && id < ID_REGION + RegionNames.Length) { c.RegionTop = Regions[id - ID_REGION, 0]; c.RegionBottom = Regions[id - ID_REGION, 1]; }
                    else if (id == ID_STYLE) { c.Saturation = 1.25; c.VividWeight = 6; }
                    else if (id == ID_STYLE + 1) { c.Saturation = 1.0; c.VividWeight = 0; }
                    else if (id >= ID_FPS && id < ID_FPS + FpsChoices.Length) c.Fps = FpsChoices[id - ID_FPS];
                    else if (id >= ID_PROTECTED && id < ID_PROTECTED + ProtectedNames.Length) c.ProtectedVideo = id - ID_PROTECTED;
                    else if (id >= ID_BOOST && id < ID_BOOST + BoostNames.Length) c.Boost = id - ID_BOOST;
                    else return;
                    break;
            }
            Apply(c, true);
        }

        public void Apply(Config c, bool save)
        {
            c.Normalize();
            cfg = c;
            engine.SetConfig(c);
            engine.SetPaused(c.Paused || showcaseActive);
            if (save)
            {
                try { c.Save(AppPaths.ConfigFile); cfgStamp = StampOf(AppPaths.ConfigFile); }
                catch (Exception ex) { Log.Write("could not save settings: " + ex.Message); }
            }
            RefreshIcon(true);
        }

        void CheckLightingSetup()
        {
            if (cfg.Paused || showcaseActive) return;
            if (!engine.KeyboardFound)
            {
                // Checked every 5 s: say something once it is clear that this is not just a slow start.
                if (++notFoundChecks < 4 || notFoundNoticeShown) return;
                notFoundNoticeShown = true;
                Balloon("Keyboard lighting not found", "The app doesn't recognise this keyboard's lighting. Right-click the tray icon > Create support report, and send it to the developer.", true);
                return;
            }
            notFoundChecks = 0;
            string title;
            string problem = (engine.UsesDynamicLighting ? DynamicLighting.Problem(out title) : OtherLighting.Problem(out title)) ?? "";
            if (problem == lastProblem) return;
            lastProblem = problem;
            if (problem.Length == 0) { Log.Write("Lighting setup OK"); return; }
            Log.Write("Lighting setup problem: " + problem);
            if (!cfg.Paused) Balloon(title, problem, true);
        }

        void CheckConfigFile()
        {
            DateTime st = StampOf(AppPaths.ConfigFile);
            if (st == cfgStamp || st == DateTime.MinValue) return;
            cfgStamp = st;
            try
            {
                Config c = Config.Load(AppPaths.ConfigFile);
                Log.Write("settings file changed, reloaded");
                Apply(c, false);
            }
            catch (Exception ex) { Log.Write("settings reload failed: " + ex.Message); }
        }

        static DateTime StampOf(string path)
        {
            try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
            catch { return DateTime.MinValue; }
        }

        // ------------------------------------------------------------------ showcase

        void StartShowcase()
        {
            if (!showcaseActive) RunSelf("--showcase");
        }

        /// <summary>Starts a second copy of the app for a one-off job.</summary>
        static bool RunSelf(string option)
        {
            try
            {
                var psi = new ProcessStartInfo(AppPaths.ExePath, option);
                psi.UseShellExecute = false;
                psi.WorkingDirectory = AppPaths.Dir;
                using (Process.Start(psi)) { }
                return true;
            }
            catch (Exception ex) { Log.Write("could not start " + option + ": " + ex.Message); return false; }
        }

        /// <summary>The showcase process asks for the keyboard: pause live sync and wait until the engine has let go.</summary>
        void BeginShowcase(int pid)
        {
            if (!showcaseActive) Log.Write("showcase started; live sync paused");
            showcaseActive = true;
            if (showcaseProc != null) { showcaseProc.Dispose(); showcaseProc = null; }
            try { showcaseProc = Process.GetProcessById(pid); } catch { showcaseProc = null; }
            int serial = engine.RequestRelease();
            var wait = Stopwatch.StartNew();
            while (engine.ReleasedSerial < serial && wait.ElapsedMilliseconds < 2500) Thread.Sleep(10);
            if (engine.ReleasedSerial < serial) Log.Write("live sync did not release the keyboard in time");
            RefreshIcon(true);
        }

        void EndShowcase()
        {
            if (!showcaseActive) return;
            showcaseActive = false;
            if (showcaseProc != null) { showcaseProc.Dispose(); showcaseProc = null; }
            engine.SetPaused(cfg.Paused);
            Log.Write("showcase ended; live sync " + (cfg.Paused ? "stays paused" : "resumed"));
            RefreshIcon(true);
        }

        /// <summary>The first time copy-protected video shows up, explain once why the keyboard isn't following the picture.</summary>
        void CheckProtectedVideo()
        {
            if (protectedNoticeShown || !engine.ProtectedNow || cfg.Paused || showcaseActive) return;
            protectedNoticeShown = true;
            if (cfg.SoundOnly) return; // already reacting to sound by choice
            string what = cfg.ProtectedVideo == Config.ProtectedSound ? "so the keyboard is reacting to its sound instead."
                        : cfg.ProtectedVideo == Config.ProtectedGlow ? "so the keyboard shows a soft ambient glow instead."
                        : "so the keyboard goes dark while it plays.";
            Balloon("Copy-protected video", "Windows hides copy-protected video (Netflix, Prime Video...) from screen capture, " + what +
                    " Change this under Copy-protected video in the tray menu.", false);
        }

        /// <summary>Safety net: if the showcase process dies without saying goodbye, take the keyboard back.</summary>
        void CheckShowcase()
        {
            if (!showcaseActive || showcaseProc == null) return;
            bool exited;
            try { exited = showcaseProc.HasExited; } catch { exited = true; }
            if (exited) EndShowcase();
        }

        // ------------------------------------------------------------------ autostart

        static string AutostartCommand() { return "\"" + AppPaths.ExePath + "\""; }

        public static bool IsAutostart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, false))
            {
                object v = k == null ? null : k.GetValue(RunName);
                return v is string && string.Equals((string)v, AutostartCommand(), StringComparison.OrdinalIgnoreCase);
            }
        }

        static void SetAutostart(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, AutostartCommand());
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName, false);
            }
            Log.Write("start with Windows: " + (on ? "on" : "off"));
        }
    }

    /// <summary>Draws the tray icon: a small keyboard with a rainbow backlight (grey when paused).</summary>
    internal static class IconFactory
    {
        public static IntPtr Create(int size, bool grey)
        {
            var bi = new BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bi.biWidth = size; bi.biHeight = -size; bi.biPlanes = 1; bi.biBitCount = 32;
            IntPtr bits;
            IntPtr color = Native.CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
            IntPtr mask = Native.CreateBitmap(size, size, 1, 1, new byte[((size + 15) / 16) * 2 * size]);
            var px = new int[size * size];
            int x0 = 0, x1 = size - 1;
            int y0 = (int)Math.Round(size * 0.22), y1 = (int)Math.Round(size * 0.78);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    bool corner = (x == x0 || x == x1) && (y == y0 || y == y1);
                    if (corner) continue;
                    bool border = x == x0 || x == x1 || y == y0 || y == y1;
                    int argb;
                    if (border) argb = unchecked((int)0xFF2A2A2A);
                    else
                    {
                        double hue = (x - x0) / (double)(x1 - x0) * 300.0;
                        int r, g, b;
                        Hsv(hue, grey ? 0.0 : 0.85, (y - y0) % 3 == 0 ? 0.55 : 1.0, out r, out g, out b);
                        argb = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
                    }
                    px[y * size + x] = argb;
                }
            Marshal.Copy(px, 0, bits, px.Length);
            var ii = new ICONINFO(); ii.fIcon = 1; ii.hbmColor = color; ii.hbmMask = mask;
            IntPtr icon = Native.CreateIconIndirect(ref ii);
            Native.DeleteObject(color);
            Native.DeleteObject(mask);
            return icon;
        }

        static void Hsv(double h, double s, double v, out int r, out int g, out int b)
        {
            double c = v * s, hp = h / 60.0, x = c * (1 - Math.Abs(hp % 2 - 1)), m = v - c;
            double rr = 0, gg = 0, bb = 0;
            if (hp < 1) { rr = c; gg = x; } else if (hp < 2) { rr = x; gg = c; } else if (hp < 3) { gg = c; bb = x; }
            else if (hp < 4) { gg = x; bb = c; } else if (hp < 5) { rr = x; bb = c; } else { rr = c; bb = x; }
            r = (int)Math.Round((rr + m) * 255); g = (int)Math.Round((gg + m) * 255); b = (int)Math.Round((bb + m) * 255);
        }
    }
}
