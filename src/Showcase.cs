using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace LegionAmbient
{
    /// <summary>
    /// "--showcase": a full-screen presentation of the keyboard lighting. It runs in its own process, so the
    /// tray app never loads WPF and stays small. Nothing in this file touches WPF types (see ShowcaseWindow.cs).
    /// </summary>
    internal static class ShowcaseEntry
    {
        /// <summary>Sent to the tray window. wParam 1 = the showcase takes the keyboard, 0 = it gave it back. lParam = showcase pid.</summary>
        public const uint WM_SHOWCASE = Native.WM_APP + 2;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Run()
        {
            bool created;
            using (var mutex = new Mutex(true, @"Local\LegionAmbientKeyboard.Showcase", out created))
            {
                if (!created) return 0; // already on screen
                Log.Write("showcase starting");
                int pid = Process.GetCurrentProcess().Id;

                // Ask the tray app (if running) to stop live sync and let go of the keyboard first.
                IntPtr tray = Native.FindWindow("LegionAmbientTray", null);
                if (tray != IntPtr.Zero)
                {
                    IntPtr answer;
                    if (Native.SendMessageTimeout(tray, WM_SHOWCASE, new IntPtr(1), new IntPtr(pid), 0x2 /*SMTO_ABORTIFHUNG*/, 5000, out answer) == IntPtr.Zero)
                        Log.Write("showcase: tray app did not answer");
                }

                ShowDirector director = null;
                try
                {
                    var log = new StringBuilder();
                    Config user = Config.Load(AppPaths.ConfigFile);
                    List<LightDevice> devs = LightDevice.OpenAll(false, user.Driver, log);
                    if (log.Length > 0) Log.Write(log.ToString().TrimEnd());
                    if (devs.Count == 0)
                    {
                        Native.MessageBox(IntPtr.Zero, "The keyboard's lighting controller was not found, so the showcase can't run.",
                            "Legion Ambient Keyboard", 0x30 /*MB_ICONWARNING*/);
                        return 1;
                    }
                    for (int i = 1; i < devs.Count; i++) devs[i].Dispose();

                    var clock = new ShowClock();
                    director = new ShowDirector(devs[0], clock, ShowDirector.LiveConfig(user));
                    director.Start();
                    ShowcaseUi.Run(director, clock);
                    return 0;
                }
                catch (Exception ex)
                {
                    Log.Write("showcase failed: " + ex);
                    return 1;
                }
                finally
                {
                    if (director != null) director.Stop(); // hands the keyboard back to its own lighting
                    if (tray != IntPtr.Zero) Native.PostMessage(tray, WM_SHOWCASE, IntPtr.Zero, new IntPtr(pid));
                    Log.Write("showcase finished");
                }
            }
        }
    }

    /// <summary>Show time in seconds, shared by the window and the light thread. Can pause and jump.</summary>
    internal sealed class ShowClock
    {
        readonly object gate = new object();
        readonly Stopwatch sw = Stopwatch.StartNew();
        double offset, pausedAt;
        bool paused = true;

        public double Now { get { lock (gate) return paused ? pausedAt : sw.Elapsed.TotalSeconds + offset; } }
        public bool Paused { get { lock (gate) return paused; } }

        public void Start()
        {
            lock (gate)
            {
                if (!paused) return;
                offset = pausedAt - sw.Elapsed.TotalSeconds;
                paused = false;
            }
        }

        public void Pause()
        {
            lock (gate)
            {
                if (paused) return;
                pausedAt = sw.Elapsed.TotalSeconds + offset;
                paused = true;
            }
        }

        public void Seek(double t)
        {
            if (t < 0) t = 0;
            lock (gate)
            {
                if (paused) pausedAt = t;
                else offset = t - sw.Elapsed.TotalSeconds;
            }
        }
    }

    internal sealed class ShowAct
    {
        public readonly string Label, Title, Subtitle;
        public readonly double Duration;
        public readonly bool Live;
        public double Start;

        public ShowAct(string label, string title, string subtitle, double duration, bool live)
        {
            Label = label; Title = title; Subtitle = subtitle; Duration = duration; Live = live;
        }
    }

    /// <summary>The running order of the show, and the window layout the live part depends on.</summary>
    internal static class ShowTimeline
    {
        public const int Intro = 0, Zones = 1, Colour = 2, Motion = 3, Wave = 4, Breathe = 5, Ripple = 6, LiveSync = 7, Finish = 8;

        public const double SceneLength = 6.0;
        public static readonly string[] SceneNames = { "Split screen", "Moving light", "Rainbow flow", "Ambient scene" };

        // Window rows as % of its height. The live scenes fill the stage row, and only that band is sampled.
        public const int HeaderPct = 9, StagePct = 42, KeyboardPct = 38, FooterPct = 11;

        public static readonly ShowAct[] Acts =
        {
            new ShowAct("Intro", "Legion Ambient Keyboard", "Real-time screen colours on a 24-zone RGB keyboard", 4.5, false),
            new ShowAct("Zones", "24 independent zones", "Every zone is driven on its own through the standard HID LampArray protocol", 4.5, false),
            new ShowAct("Colour", "Full RGB colour", "8-bit red, green and blue for every zone", 6.0, false),
            new ShowAct("Motion", "Fluid motion", "Up to 60 complete keyboard updates every second", 5.4, false),
            new ShowAct("Wave", "Rainbow wave", "Each frame is calculated live, zone by zone", 5.0, false),
            new ShowAct("Breathe", "Breathing", "Smooth, eased brightness ramps", 5.0, false),
            new ShowAct("Ripple", "Ripples", "Layered effects blended in real time", 5.5, false),
            new ShowAct("Screen sync", "Live screen sync", "The keyboard is reading the area above, right now", SceneLength * 4, true),
            new ShowAct("Finish", "Your screen, on your keyboard", "Games, movies, Wallpaper Engine, the desktop \u2014 running in the background in about 2 MB of memory", 5.0, false),
        };

        public static readonly double Total;
        static readonly double[] Stops;

        static ShowTimeline()
        {
            double t = 0;
            var stops = new List<double>();
            foreach (ShowAct a in Acts)
            {
                a.Start = t;
                stops.Add(t);
                if (a.Live) for (int s = 1; s < SceneNames.Length; s++) stops.Add(t + s * SceneLength);
                t += a.Duration;
            }
            Total = t;
            Stops = stops.ToArray();
        }

        public static int ActAt(double t, out double local)
        {
            if (t < 0) t = 0;
            for (int i = Acts.Length - 1; i >= 0; i--)
            {
                if (t >= Acts[i].Start || i == 0)
                {
                    local = Math.Min(Acts[i].Duration, t - Acts[i].Start);
                    return i;
                }
            }
            local = 0;
            return 0;
        }

        /// <summary>Start of the next act or live scene.</summary>
        public static double NextStop(double t)
        {
            foreach (double s in Stops) if (s > t + 0.05) return s;
            return Total;
        }

        /// <summary>Start of the current act/scene, or the previous one when we are less than a second into it.</summary>
        public static double PrevStop(double t)
        {
            double best = 0;
            foreach (double s in Stops) if (s < t - 1.0) best = s;
            return best;
        }
    }

    /// <summary>The scripted lighting effects. Each lamp is computed from its physical position (0 = left, 1 = right).</summary>
    internal sealed class ShowEffects
    {
        public const double ZoneStart = 0.2;
        /// <summary>Seconds between one zone switching on and the next; however many there are, they take 2.6 s together.</summary>
        static double ZoneStep(int lamps) { return 2.64 / Math.Max(1, lamps); }
        static readonly double[,] Primaries = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 }, { 1, 1, 1 } };
        static readonly string[] PrimaryNames =
        {
            "Red  \u00B7  R 255   G 0   B 0", "Green  \u00B7  R 0   G 255   B 0", "Blue  \u00B7  R 0   G 0   B 255", "White  \u00B7  R 255   G 255   B 255"
        };
        static readonly double[] RippleT = { 0.05, 0.55, 1.0, 1.45, 1.9, 2.3, 2.7, 3.1, 3.5, 3.9, 4.3 };
        static readonly double[] RippleX = { 0.50, 0.18, 0.82, 0.35, 0.66, 0.08, 0.92, 0.50, 0.27, 0.73, 0.50 };
        static readonly double[] RippleH = { 190, 300, 40, 140, 260, 0, 200, 320, 55, 165, 280 };

        readonly float[] xs;
        readonly int[] rank;
        readonly int n;

        public ShowEffects(float[] positions)
        {
            xs = positions;
            n = xs.Length;
            rank = new int[n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    if (xs[j] < xs[i] || (xs[j] == xs[i] && j < i)) rank[i]++;
        }

        /// <summary>Fills rgb (3 floats per lamp, 0..1) for the given act at local time t.</summary>
        public void Render(int act, double t, float[] rgb)
        {
            for (int i = 0; i < n; i++)
            {
                double x = xs[i], r = 0, g = 0, b = 0;
                switch (act)
                {
                    case ShowTimeline.Intro: Intro(x, t, out r, out g, out b); break;
                    case ShowTimeline.Zones: Zone(i, x, t, out r, out g, out b); break;
                    case ShowTimeline.Colour: Colour(x, t, out r, out g, out b); break;
                    case ShowTimeline.Motion: Comet(x, t, out r, out g, out b); break;
                    case ShowTimeline.Wave: Hsv(x * 360 - t * 150, 1, 0.78 + 0.22 * Math.Sin(2 * Math.PI * (x * 2 - t * 0.9)), out r, out g, out b); break;
                    case ShowTimeline.Breathe:
                        {
                            double breath = 0.5 - 0.5 * Math.Cos(2 * Math.PI * t / 2.5);
                            Hsv(205 + 24 * t + 40 * (x - 0.5), 0.85, 0.05 + 0.95 * Math.Pow(breath, 1.6), out r, out g, out b);
                            break;
                        }
                    case ShowTimeline.Ripple: Ripple(x, t, out r, out g, out b); break;
                    case ShowTimeline.Finish: Hsv(x * 300 + t * 60, 0.85, 1 - Smooth(3.2, 4.5, t), out r, out g, out b); break;
                    default: Hsv(x * 360 + t * 40, 1, 0.5, out r, out g, out b); break; // live part without a picture
                }
                rgb[i * 3] = (float)Clamp(r);
                rgb[i * 3 + 1] = (float)Clamp(g);
                rgb[i * 3 + 2] = (float)Clamp(b);
            }
        }

        /// <summary>A small live caption under the act title.</summary>
        public static string Detail(int act, double t, int lamps, string noun)
        {
            if (act == ShowTimeline.Zones)
            {
                int k = (int)Math.Floor((t - ZoneStart) / ZoneStep(lamps)) + 1;
                if (k <= 0) return "";
                if (k < lamps) return noun + " " + k.ToString("00") + " / " + lamps;
                return "all " + lamps + " " + noun + "s lit";
            }
            if (act == ShowTimeline.Colour) return PrimaryNames[Math.Min(3, (int)(t / 1.5))];
            return "";
        }

        // ---------------------------------------------------------------- effects

        static void Intro(double x, double t, out double r, out double g, out double b)
        {
            // light opens from the centre outwards with a white front, then settles into a cyan -> violet glow
            double front = EaseOut(Clamp(t / 1.8)) * 0.62;
            double d = Math.Abs(x - 0.5);
            double inside = Smooth(front, front - 0.07, d);
            double hr, hg, hb;
            Hsv(185 + 100 * x, 0.85, 1, out hr, out hg, out hb);
            double shimmer = 0.8 + 0.2 * Math.Sin(2 * Math.PI * (t * 0.6 - x * 1.2));
            double edge = Math.Exp(-Sq((d - front) / 0.035)) * Smooth(0, 0.15, t) * (1 - Smooth(1.2, 2.4, t));
            r = hr * inside * shimmer + edge * 0.9;
            g = hg * inside * shimmer + edge * 0.9;
            b = hb * inside * shimmer + edge * 0.9;
        }

        void Zone(int i, double x, double t, out double r, out double g, out double b)
        {
            // zones switch on one at a time, left to right, each with its own hue and a white flash
            double a = t - (ZoneStart + rank[i] * ZoneStep(n));
            if (a < 0) { r = g = b = 0.015; return; }
            double hr, hg, hb;
            Hsv(330.0 * rank[i] / Math.Max(1, n - 1), 1, 1, out hr, out hg, out hb);
            double flash = Math.Exp(-a / 0.12) * 0.75;
            double on = Clamp(a / 0.05);
            double allOn = ZoneStart + n * ZoneStep(n) + 0.3;
            double amp = 0.15 * Smooth(allOn, allOn + 0.6, t);
            double level = on * (1 - amp * (0.5 + 0.5 * Math.Sin(2 * Math.PI * ((t - allOn) * 0.7 - x))));
            r = (hr + (1 - hr) * flash) * level;
            g = (hg + (1 - hg) * flash) * level;
            b = (hb + (1 - hb) * flash) * level;
        }

        static void Colour(double x, double t, out double r, out double g, out double b)
        {
            // red, green, blue, white; each new colour wipes in from the left with a bright edge
            int k = Math.Min(3, (int)(t / 1.5));
            double ph = t - k * 1.5;
            double p = EaseInOut(Clamp(ph / 0.45)) * 1.3 - 0.15;
            double m = Clamp((p - x) / 0.12 + 0.5);
            double pr = k == 0 ? 0 : Primaries[k - 1, 0], pg = k == 0 ? 0 : Primaries[k - 1, 1], pb = k == 0 ? 0 : Primaries[k - 1, 2];
            double edge = Math.Exp(-Sq((x - p) / 0.05)) * (1 - Smooth(0.3, 0.6, ph)) * 0.7;
            r = pr + (Primaries[k, 0] - pr) * m + edge;
            g = pg + (Primaries[k, 1] - pg) * m + edge;
            b = pb + (Primaries[k, 2] - pb) * m + edge;
        }

        static void Comet(double x, double t, out double r, out double g, out double b)
        {
            // a comet bouncing between the edges (right, left, right); its tail stretches with speed
            const double Pass = 1.8;
            double phase = Math.PI * t / Pass;
            double head = 0.5 - 0.5 * Math.Cos(phase);
            double speed = Math.Sin(phase);                 // > 0 moving right, < 0 moving left
            int dir = speed >= 0 ? 1 : -1;
            double tail = 0.03 + 0.2 * Math.Abs(speed);
            double dx = (x - head) * dir; // > 0 means ahead of the head
            double level = dx > 0 ? Math.Exp(-dx / 0.025) : Math.Exp(dx / tail);
            double hr, hg, hb;
            Hsv(195 + t * 65 + dx * 120, 0.95, 1, out hr, out hg, out hb);
            double white = Math.Exp(-Sq(dx / 0.03)) * 0.55;
            double lit = 0.04 + 0.96 * level;
            r = hr * lit + white; g = hg * lit + white; b = hb * lit + white;
        }

        static void Ripple(double x, double t, out double r, out double g, out double b)
        {
            r = g = b = 0.02;
            for (int k = 0; k < RippleT.Length; k++)
            {
                double a = t - RippleT[k];
                if (a < 0) continue;
                double d = Math.Abs(x - RippleX[k]);
                double ring = Math.Exp(-Sq((d - a * 0.6) / 0.05)) * Math.Exp(-a / 1.1);
                double core = Math.Exp(-Sq(d / 0.05)) * Math.Exp(-a / 0.18);
                double hr, hg, hb;
                Hsv(RippleH[k], 0.9, 1, out hr, out hg, out hb);
                r += hr * (ring + core); g += hg * (ring + core); b += hb * (ring + core);
            }
        }

        // ---------------------------------------------------------------- maths

        public static double Clamp(double v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }
        static double Sq(double v) { return v * v; }
        public static double EaseOut(double v) { v = 1 - v; return 1 - v * v * v; }
        public static double EaseInOut(double v) { return v < 0.5 ? 4 * v * v * v : 1 - Math.Pow(-2 * v + 2, 3) / 2; }

        /// <summary>Smoothstep from e0 to e1 (e1 may be below e0).</summary>
        public static double Smooth(double e0, double e1, double v)
        {
            if (e1 == e0) return v < e0 ? 0 : 1;
            double k = Clamp((v - e0) / (e1 - e0));
            return k * k * (3 - 2 * k);
        }

        public static void Hsv(double h, double s, double v, out double r, out double g, out double b)
        {
            h %= 360; if (h < 0) h += 360;
            double c = v * s, hp = h / 60.0, x = c * (1 - Math.Abs(hp % 2 - 1)), m = v - c;
            double rr = 0, gg = 0, bb = 0;
            if (hp < 1) { rr = c; gg = x; } else if (hp < 2) { rr = x; gg = c; } else if (hp < 3) { gg = c; bb = x; }
            else if (hp < 4) { gg = x; bb = c; } else if (hp < 5) { rr = x; bb = c; } else { rr = c; bb = x; }
            r = rr + m; g = gg + m; b = bb + m;
        }
    }

    /// <summary>
    /// Owns the keyboard during the showcase: renders the scripted effects at 60 Hz, and in the live part runs the
    /// real pipeline (DXGI capture -> GPU downscale -> ColorEngine) exactly like the tray app does.
    /// </summary>
    internal sealed class ShowDirector
    {
        readonly LightDevice dev;
        readonly ShowClock clock;
        readonly Config cfg;
        readonly int n;
        readonly float[] fractions;
        readonly ShowEffects effects;
        readonly object gate = new object();
        readonly byte[] shared;
        Thread thread;
        volatile bool stopping;

        public volatile int Rate;               // keyboard updates per second
        public volatile float HidMs;            // average time of one full HID update
        public volatile float LatencyMs;        // screen frame presented -> keyboard update written
        public volatile bool CaptureLive;
        public volatile bool DeviceOk = true;
        public readonly string DeviceText;
        public volatile string Phase = "starting";  // what the light thread is doing right now (for stall reports)
        long heartbeat;                              // Stopwatch ticks of the light thread's last completed frame

        /// <summary>Seconds since the light thread last completed a frame.</summary>
        public double SecondsSinceHeartbeat
        {
            get { long hb = Interlocked.Read(ref heartbeat); return hb == 0 ? 0 : (Stopwatch.GetTimestamp() - hb) / (double)Stopwatch.Frequency; }
        }

        double Timed(string phase, Stopwatch sw)
        {
            Phase = phase;
            return sw.Elapsed.TotalSeconds;
        }

        void Slow(string what, double since, Stopwatch sw)
        {
            double ms = (sw.Elapsed.TotalSeconds - since) * 1000;
            if (ms > 60) Log.Write(string.Format("showcase: {0} took {1:0} ms", what, ms));
        }

        public int LampCount { get { return n; } }
        public float[] Fractions { get { return (float[])fractions.Clone(); } }

        public bool PerKey { get { return dev.PerKey; } }
        public float[] Rows { get { return (float[])dev.Y.Clone(); } }
        int FrameRate { get { return Math.Min(60, dev.MaxFps); } }

        /// <summary>The script is written for a 24-zone LampArray keyboard; this fits a line to the one we have.</summary>
        public string Fit(string line)
        {
            line = line.Replace("24 independent zones", n + (PerKey ? " independent lights" : " independent zones"))
                       .Replace("24-zone", PerKey ? "per-key" : n + "-zone")
                       .Replace("Up to 60", "Up to " + FrameRate);
            if (!dev.UsesDynamicLighting) line = line.Replace(" through the standard HID LampArray protocol", "");
            if (PerKey) line = line.Replace("Every zone", "Every key").Replace("every zone", "every key").Replace("zone by zone", "key by key");
            return line;
        }

        public ShowDirector(LightDevice device, ShowClock clock, Config liveConfig)
        {
            dev = device;
            this.clock = clock;
            cfg = liveConfig;
            n = dev.LampCount;
            fractions = dev.HorizontalFractions();
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (float f in fractions) { if (f < lo) lo = f; if (f > hi) hi = f; }
            var xs = new float[n];
            for (int i = 0; i < n; i++) xs[i] = hi > lo ? (fractions[i] - lo) / (hi - lo) : (i + 0.5f) / n;
            effects = new ShowEffects(xs);
            shared = new byte[n * 3];
            DeviceText = string.Format("Keyboard {0:X4}:{1:X4}  \u00B7  {2}  \u00B7  {3} {4}", dev.VendorId, dev.ProductId, dev.Protocol, n, PerKey ? "lights" : "zones");
        }

        /// <summary>The user's colour settings, but sampling only the showcase stage and at full brightness.</summary>
        public static Config LiveConfig(Config user)
        {
            Config c = user.Clone();
            c.RegionTop = ShowTimeline.HeaderPct + 1;
            c.RegionBottom = ShowTimeline.HeaderPct + ShowTimeline.StagePct - 1;
            c.BlackBars = false;
            c.Brightness = 100;
            c.MinBrightness = 0;
            c.Mirror = false;
            c.Monitor = 0;
            if (c.SmoothingMs > 120) c.SmoothingMs = 120;
            c.Normalize();
            return c;
        }

        public void CopyColors(byte[] dst)
        {
            lock (gate) Buffer.BlockCopy(shared, 0, dst, 0, shared.Length);
        }

        public void Start()
        {
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "showcase-lights";
            thread.Priority = ThreadPriority.AboveNormal;
            thread.Start();
        }

        public void Stop()
        {
            stopping = true;
            if (thread != null && !thread.Join(3000)) Log.Write("showcase light thread did not stop in time (stuck in: " + Phase + ")");
        }

        void Run()
        {
            double Frame = 1.0 / FrameRate;
            var timer = new PreciseTimer();
            var sw = Stopwatch.StartNew();
            int len = n * 3;
            float[] cur = new float[len], fx = new float[len], from = new float[len], lin = new float[len], tgt = new float[len], shaped = new float[len];
            var exposure = new Exposure();
            float peak = 0;
            byte[] bytes = new byte[len];
            ScreenCapture cap = null;
            ColorEngine colors = null;
            double next = 0, nextCapTry = 0, lastStep = 0, statStart = 0, fadeStart = -10, hidSum = 0, latSum = 0;
            int prevAct = -1, sends = 0, latN = 0;
            bool haveTarget = false, controlled = false;
            long framePresent = 0;
            try
            {
                controlled = dev.SetAutonomous(false);
                if (!controlled) { DeviceOk = false; Log.Write("showcase: could not take control of the keyboard"); }
                while (!stopping)
                {
                    // Fixed 60 Hz frame slots. Never wait more than one frame, whatever the clock did.
                    double now = sw.Elapsed.TotalSeconds;
                    if (next > now + Frame) next = now + Frame;
                    if (next - now > 0.0005) { Phase = "waiting for the next frame"; timer.Sleep(next - now); }
                    now = sw.Elapsed.TotalSeconds;
                    next += Frame;
                    if (next < now - 0.1) next = now + Frame;

                    double local;
                    int act = ShowTimeline.ActAt(clock.Now, out local);
                    bool live = ShowTimeline.Acts[act].Live;

                    // The capture stays open once started (releasing it takes ~100 ms, a visible hitch mid-show);
                    // it is closed after the keyboard has been handed back, when the show ends.
                    if (live && cap == null && now >= nextCapTry)
                    {
                        double t0 = Timed("starting screen capture", sw);
                        cap = new ScreenCapture();
                        string err;
                        bool ok;
                        try { ok = cap.Init(cfg.Monitor, cfg.GridWidth, out err); }
                        catch (Exception ex) { ok = false; err = ex.Message; }
                        Slow("starting screen capture", t0, sw);
                        if (ok) { colors = new ColorEngine(dev); CaptureLive = true; }
                        else { cap.Dispose(); cap = null; CaptureLive = false; nextCapTry = now + 0.5; Log.Write("showcase capture unavailable: " + err); }
                        now = sw.Elapsed.TotalSeconds;
                    }

                    // Live part: take the newest screen image, if one arrived since the last frame (same as the tray app).
                    int got = 0;
                    if (live && cap != null)
                    {
                        double t0 = Timed("reading the screen", sw);
                        try { got = cap.Acquire(0); }
                        catch (Exception) { got = -1; }
                        Slow("reading the screen", t0, sw);
                        if (got < 0) { cap.Dispose(); cap = null; CaptureLive = false; nextCapTry = sw.Elapsed.TotalSeconds + 0.2; }
                    }
                    now = sw.Elapsed.TotalSeconds;

                    if (act != prevAct)
                    {
                        Array.Copy(cur, from, len); // cross-fade from whatever the keyboard shows now
                        fadeStart = now;
                        prevAct = act;
                        haveTarget = false;
                    }
                    double dt = Math.Min(0.25, Math.Max(0, now - lastStep));
                    lastStep = now;

                    if (live)
                    {
                        if (got > 0 && cap != null)
                        {
                            colors.Compute(cap.Grid, cap.GridW, cap.GridH, cfg, now, lin);
                            peak = colors.SceneLevel(shaped, ColorEngine.Curve(lin, cfg, shaped), cfg);
                            haveTarget = true;
                            framePresent = cap.LastPresentQpc;
                        }
                        if (haveTarget)
                        {
                            ColorEngine.Finish(shaped, cfg, exposure.Update(peak, dt, cfg.Boost), tgt);
                            float a = cfg.SmoothingMs <= 0 ? 1f : (float)(1.0 - Math.Exp(-dt * 1000.0 / cfg.SmoothingMs));
                            for (int i = 0; i < len; i++) cur[i] += (tgt[i] - cur[i]) * a;
                        }
                    }
                    else
                    {
                        effects.Render(act, local, fx);
                        double k = (now - fadeStart) / 0.4;
                        if (k < 1)
                        {
                            float m = (float)(k * k * (3 - 2 * k));
                            for (int i = 0; i < len; i++) cur[i] = from[i] + (fx[i] - from[i]) * m;
                        }
                        else Array.Copy(fx, cur, len);
                    }

                    for (int i = 0; i < len; i++)
                    {
                        float v = cur[i] * 255f + 0.5f;
                        bytes[i] = v <= 0f ? (byte)0 : (v >= 255f ? (byte)255 : (byte)v);
                    }

                    // A complete keyboard frame every slot: a steady 60 Hz signal, like video.
                    if (DeviceOk)
                    {
                        Phase = "writing to the keyboard";
                        long t0 = Stopwatch.GetTimestamp();
                        if (!controlled) controlled = dev.SetAutonomous(false);
                        bool ok = dev.Send(bytes, null);
                        long t1 = Stopwatch.GetTimestamp();
                        if ((t1 - t0) * 1000.0 / Stopwatch.Frequency > 60) Log.Write(string.Format("showcase: keyboard write took {0:0} ms", (t1 - t0) * 1000.0 / Stopwatch.Frequency));
                        if (!ok) { DeviceOk = false; Log.Write("showcase: keyboard write failed"); }
                        else
                        {
                            sends++;
                            hidSum += (t1 - t0) * 1000.0 / Stopwatch.Frequency;
                            if (framePresent != 0 && live)
                            {
                                double ms = (t1 - framePresent) * 1000.0 / Stopwatch.Frequency;
                                if (ms > 0 && ms < 1000) { latSum += ms; latN++; }
                                framePresent = 0;
                            }
                        }
                    }
                    lock (gate) Buffer.BlockCopy(bytes, 0, shared, 0, len);
                    Phase = "idle";
                    Interlocked.Exchange(ref heartbeat, Stopwatch.GetTimestamp());

                    if (now - statStart >= 0.5)
                    {
                        double span = now - statStart;
                        Rate = (int)Math.Round(sends / span);
                        if (sends > 0) HidMs = (float)(hidSum / sends);
                        if (latN > 0) LatencyMs = (float)(latSum / latN);
                        sends = 0; latN = 0; hidSum = 0; latSum = 0;
                        statStart = now;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("showcase light thread crashed: " + ex);
                DeviceOk = false;
            }
            finally
            {
                Phase = "handing the keyboard back";
                try { dev.SetAutonomous(true); } catch { }
                dev.Dispose();
                Phase = "releasing screen capture";
                if (cap != null) cap.Dispose();
                timer.Dispose();
                Phase = "stopped";
            }
        }
    }
}
