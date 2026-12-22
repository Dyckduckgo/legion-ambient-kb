using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace LegionAmbient
{
    /// <summary>Capture -> colour -> keyboard loop, on its own thread.</summary>
    internal sealed class Engine
    {
        volatile Config cfg;
        volatile bool paused, stopping, resetAll, resetCapture;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        Thread thread;

        public volatile string Status = "Starting";
        public volatile int MeasuredFps;
        public volatile bool KeyboardFound;
        /// <summary>The keyboard found has individually lit keys.</summary>
        public volatile bool PerKey;
        /// <summary>The keyboard found needs Windows Dynamic Lighting to be on.</summary>
        public volatile bool UsesDynamicLighting;
        public volatile bool ProtectedContent;

        public const int SourceScreen = 0, SourceSound = 1, SourceGlow = 2;
        /// <summary>Where the colours come from right now: the screen, the PC's sound, or the ambient glow.</summary>
        public volatile int LightSource;
        /// <summary>Copy-protected video is on screen right now (Windows shows it to us as black).</summary>
        public volatile bool ProtectedNow;
        AudioMeter audio;

        public Engine(Config c) { cfg = c; paused = c.Paused; }

        public void Start()
        {
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "ambient-engine";
            thread.Priority = ThreadPriority.AboveNormal;
            thread.Start();
        }

        public void Stop()
        {
            stopping = true;
            wake.Set();
            if (thread != null && !thread.Join(4000)) Log.Write("engine did not stop in time");
        }

        public void SetConfig(Config c) { cfg = c; wake.Set(); }
        public void SetPaused(bool p) { paused = p; wake.Set(); }

        int releaseSerial;
        /// <summary>Set to the serial of the last RequestRelease once the keyboard has actually been handed back.</summary>
        public volatile int ReleasedSerial;

        /// <summary>Pauses and returns a serial; ReleasedSerial reaches it once the engine has let go of the keyboard.</summary>
        public int RequestRelease()
        {
            int s = Interlocked.Increment(ref releaseSerial);
            paused = true;
            wake.Set();
            return s;
        }
        public void ResetAll() { resetAll = true; wake.Set(); }
        public void ResetCapture() { resetCapture = true; wake.Set(); }

        sealed class Output
        {
            public LightDevice Dev;
            public ColorEngine Colors;
            public SoundLight Sound;
            public readonly Exposure Exposure = new Exposure();
            public float[] Shaped;   // colours after the LED curve, before boost and brightness
            public float Peak;       // brightest channel in Shaped
            public float[] Lin, Target, Current;
            public byte[] Bytes, LastSent;
            public bool Controlled;
        }

        void Run()
        {
            var outputs = new List<Output>();
            ScreenCapture cap = null;
            var timer = new PreciseTimer();
            var clock = Stopwatch.StartNew();
            double nextDevTry = 0, nextCapTry = 0, lastCapOk = 0, lastFrame = 0, lastStep = 0, lastSend = -10, fpsStart = 0, trimAt = 0;
            double lastProtectedAt = -100, audioIdleSince = -1, lastExposure = 0;
            int fpsCount = 0, capFailures = 0;
            bool haveTarget = false, converged = true, protectedOn = false, exposureSettling = false;
            bool gridReady = false;          // cap.Grid holds a real image
            Config lastCfg = null;
            int lastSource = SourceScreen;
            string capError = "", lastScan = "";
            bool lastAllLamps = cfg.AllLampArrays;
            int lastDriver = cfg.Driver, maxFps = 240;

            try
            {
                while (!stopping)
                {
                    Config c = cfg;
                    double now = clock.Elapsed.TotalSeconds;

                    if (resetAll || c.AllLampArrays != lastAllLamps || c.Driver != lastDriver)
                    {
                        // A different protocol takes over: let the old one hand the keyboard back first.
                        if (c.Driver != lastDriver) foreach (var o in outputs) Release(o);
                        lastDriver = c.Driver;
                        resetAll = false; resetCapture = false;
                        lastAllLamps = c.AllLampArrays;
                        CloseOutputs(outputs, false);
                        if (cap != null) { cap.Dispose(); cap = null; }
                        nextDevTry = nextCapTry = now;
                        haveTarget = false;
                    }
                    if (resetCapture)
                    {
                        resetCapture = false;
                        if (cap != null) { cap.Dispose(); cap = null; }
                        nextCapTry = now;
                    }

                    // ---------------- paused: hand the keyboard back to its own lighting
                    if (paused)
                    {
                        if (outputs.Count > 0) CloseOutputs(outputs, true);
                        if (cap != null) { cap.Dispose(); cap = null; }
                        StopAudio();
                        protectedOn = false; ProtectedNow = false; LightSource = SourceScreen;
                        haveTarget = false;
                        Status = "Paused";
                        MeasuredFps = 0;
                        ReleasedSerial = Volatile.Read(ref releaseSerial);
                        wake.WaitOne(1000);
                        continue;
                    }

                    // ---------------- keyboard(s)
                    if (outputs.Count == 0)
                    {
                        if (now < nextDevTry) { wake.WaitOne(TimeSpan.FromSeconds(Math.Min(2, nextDevTry - now))); continue; }
                        nextDevTry = now + 3;
                        var log = new StringBuilder();
                        List<LightDevice> devs;
                        try { devs = LightDevice.OpenAll(c.AllLampArrays, c.Driver, log); }
                        catch (Exception ex) { devs = new List<LightDevice>(); log.AppendLine("device scan failed: " + ex.Message); }
                        string scan = log.ToString().TrimEnd();
                        if (scan.Length > 0 && scan != lastScan) Log.Write(scan); // retried every few seconds: say it once
                        lastScan = scan;
                        if (devs.Count == 0)
                        {
                            KeyboardFound = false;
                            Status = "Keyboard lighting not found, retrying";
                            continue;
                        }
                        if (!c.AllLampArrays && devs.Count > 1) { for (int i = 1; i < devs.Count; i++) devs[i].Dispose(); devs.RemoveRange(1, devs.Count - 1); }
                        maxFps = 240;
                        foreach (var d in devs)
                        {
                            maxFps = Math.Min(maxFps, d.MaxFps);
                            var o = new Output();
                            o.Dev = d;
                            o.Colors = new ColorEngine(d);
                            o.Sound = new SoundLight(d.HorizontalFractions());
                            o.Lin = new float[d.LampCount * 3];
                            o.Shaped = new float[d.LampCount * 3];
                            o.Target = new float[d.LampCount * 3];
                            o.Current = new float[d.LampCount * 3];
                            o.Bytes = new byte[d.LampCount * 3];
                            outputs.Add(o);
                            Log.Write("Using " + d.Describe().Split('\n')[0].Trim());
                        }
                        PerKey = devs[0].PerKey;
                        UsesDynamicLighting = devs[0].UsesDynamicLighting;
                        KeyboardFound = true;
                        haveTarget = false;
                    }

                    // ---------------- screen capture
                    if (cap == null && now >= nextCapTry)
                    {
                        cap = new ScreenCapture();
                        string err;
                        bool ok;
                        try { ok = cap.Init(c.Monitor, c.GridWidth, out err); }
                        catch (Exception ex) { ok = false; err = ex.GetType().Name + ": " + ex.Message; }
                        if (!ok)
                        {
                            cap.Dispose(); cap = null;
                            capFailures++;
                            nextCapTry = now + (capFailures < 3 ? 0.2 : 1.0);
                            if (err != capError) Log.Write("Screen capture unavailable: " + err);
                            capError = err;
                        }
                        else
                        {
                            capFailures = 0; capError = "";
                            gridReady = false;
                            lastCapOk = now;
                            trimAt = now + 4; // once the new capture has settled, give start-up memory back
                            Log.Write(string.Format("Capturing {0} on {1}: {2}x{3}{4}, grid {5}x{6}",
                                cap.OutputName, cap.AdapterName, cap.DesktopW, cap.DesktopH,
                                cap.Hdr ? " HDR (SDR white x" + (1 / cap.SdrScale).ToString("0.00") + ")" : " SDR", cap.GridW, cap.GridH));
                        }
                    }
                    if (cap == null)
                    {
                        // Can't see the screen (lock screen, UAC, display off): after a moment let the keyboard run its own lighting.
                        if (now - lastCapOk > 3) foreach (var o in outputs) Release(o);
                        Status = "Waiting for screen: " + capError;
                        MeasuredFps = 0;
                        wake.WaitOne(250);
                        continue;
                    }

                    // ---------------- take control of the keyboard
                    bool deviceLost = false;
                    foreach (var o in outputs)
                    {
                        if (o.Controlled) continue;
                        if (o.Dev.SetAutonomous(false)) { o.Controlled = true; o.LastSent = null; }
                        else deviceLost = true;
                    }
                    if (deviceLost) { Log.Write("Keyboard stopped responding; reconnecting"); CloseOutputs(outputs, false); nextDevTry = now + 1; continue; }

                    // ---------------- pacing
                    double interval = 1.0 / Math.Min(c.Fps, maxFps);
                    double wait = lastFrame + interval - now;
                    if (wait > 0.0005) { timer.Sleep(wait); now = clock.Elapsed.TotalSeconds; }

                    double keepAlive = c.KeepAliveMs / 1000.0;
                    uint timeout = 0;
                    if (LightSource != SourceScreen || exposureSettling) timeout = 0;   // sound/glow or boost adjusting: animate every frame
                    else if (!haveTarget) timeout = 100;   // block until the first image arrives
                    else if (converged) timeout = (uint)Math.Max(0, Math.Min(250, (lastSend + keepAlive - now) * 1000));

                    int r;
                    try { r = cap.Acquire(timeout); }
                    catch (Exception ex) { r = -1; cap.LastError = ex.GetType().Name + ": " + ex.Message; }
                    now = clock.Elapsed.TotalSeconds;
                    if (r < 0)
                    {
                        Log.Write("Capture reset: " + cap.LastError);
                        cap.Dispose(); cap = null;
                        nextCapTry = now;
                        continue;
                    }
                    lastCapOk = now;
                    if (r > 0) gridReady = true;
                    if (cap.ProtectedContentSeen && !ProtectedContent) { ProtectedContent = true; Log.Write("Copy-protected (DRM) video seen on screen; Windows blacks it out for every screen capture."); }

                    // ---------------- copy-protected video: Windows hands us black where it plays
                    if (r > 0)
                    {
                        if (cap.LastFrameProtected)
                        {
                            lastProtectedAt = now;
                            if (!protectedOn) { protectedOn = true; Log.Write("Copy-protected video on screen: using " + (c.SoundOnly ? "sound" : ProtectedChoice(c))); }
                        }
                        else if (protectedOn && now - lastProtectedAt > 1.5)
                        {
                            protectedOn = false;
                            Log.Write("Copy-protected video gone: back to screen colours");
                        }
                    }
                    ProtectedNow = protectedOn;

                    // ---------------- where the colours come from
                    int source = SourceScreen;
                    if (c.SoundOnly) source = SourceSound;
                    else if (protectedOn && c.ProtectedVideo == Config.ProtectedSound) source = SourceSound;
                    else if (protectedOn && c.ProtectedVideo == Config.ProtectedGlow) source = SourceGlow;
                    LightSource = source;
                    if (source == SourceSound)
                    {
                        if (audio == null) { audio = new AudioMeter(); audio.Start(); Log.Write("Listening to the PC's sound"); }
                        audioIdleSince = -1;
                    }
                    else if (audio != null)
                    {
                        // keep listening a little while, in case the protected video comes straight back
                        if (audioIdleSince < 0) audioIdleSince = now;
                        else if (now - audioIdleSince > 15) StopAudio();
                    }

                    bool animated = (haveTarget && !converged) || source != SourceScreen || exposureSettling;
                    bool fresh = false;
                    if (source != SourceScreen)
                    {
                        foreach (var o in outputs)
                        {
                            o.Sound.Render(now, source == SourceSound ? audio : null, o.Lin);
                            ColorEngine.Shape(o.Lin, c, o.Target);
                        }
                        exposureSettling = false;
                        fresh = true;
                    }
                    else
                    {
                        // A new image, or the last one again when a setting changed or the screen takes over from sound.
                        bool recompute = gridReady && (r > 0 || c != lastCfg || lastSource != SourceScreen);
                        if (recompute)
                            foreach (var o in outputs)
                            {
                                o.Colors.Compute(cap.Grid, cap.GridW, cap.GridH, c, now, o.Lin);
                                o.Peak = o.Colors.SceneLevel(o.Shaped, ColorEngine.Curve(o.Lin, c, o.Shaped), c);
                            }
                        // Brightness boost: re-applied on every new image, and every frame while it is still settling.
                        if (recompute || (haveTarget && exposureSettling))
                        {
                            double dtExposure = Math.Min(0.5, Math.Max(0, now - lastExposure));
                            lastExposure = now;
                            exposureSettling = false;
                            foreach (var o in outputs)
                            {
                                float gain = o.Exposure.Update(o.Peak, dtExposure, c.Boost);
                                if (o.Exposure.Settling) exposureSettling = true;
                                ColorEngine.Finish(o.Shaped, c, gain, o.Target);
                            }
                            fresh = true;
                        }
                    }
                    lastCfg = c;
                    lastSource = source;
                    if (fresh)
                    {
                        if (!haveTarget)
                        {
                            foreach (var o in outputs) Array.Copy(o.Target, o.Current, o.Target.Length);
                            lastStep = now;
                        }
                        haveTarget = true;
                        if (r > 0 || source != SourceScreen) fpsCount++;
                    }
                    if (r > 0 || animated) lastFrame = now;
                    if (!haveTarget) continue;

                    // ---------------- smoothing (a little snappier for sound, so hits read as hits)
                    double dt = Math.Min(0.25, Math.Max(0, now - lastStep));
                    lastStep = now;
                    double smoothMs = source == SourceScreen ? c.SmoothingMs : Math.Min(c.SmoothingMs, 50);
                    float a = smoothMs <= 0 ? 1f : (float)(1.0 - Math.Exp(-dt * 1000.0 / smoothMs));
                    converged = true;
                    foreach (var o in outputs)
                    {
                        float[] cur = o.Current, tgt = o.Target;
                        for (int i = 0; i < cur.Length; i++)
                        {
                            float d = tgt[i] - cur[i];
                            if (d > 0.0015f || d < -0.0015f) { cur[i] += d * a; converged = false; }
                            else cur[i] = tgt[i];
                            float v = cur[i] * 255f + 0.5f;
                            o.Bytes[i] = v <= 0f ? (byte)0 : (v >= 255f ? (byte)255 : (byte)v);
                        }
                    }

                    // ---------------- send
                    bool due = now - lastSend >= keepAlive;
                    bool sent = false;
                    foreach (var o in outputs)
                    {
                        bool changed = o.LastSent == null;
                        if (!changed) for (int i = 0; i < o.Bytes.Length; i++) if (o.Bytes[i] != o.LastSent[i]) { changed = true; break; }
                        if (!changed && !due) continue;
                        if (!o.Dev.Send(o.Bytes, due ? null : o.LastSent)) { deviceLost = true; break; }
                        if (o.LastSent == null) o.LastSent = new byte[o.Bytes.Length];
                        Array.Copy(o.Bytes, o.LastSent, o.Bytes.Length);
                        sent = true;
                    }
                    if (deviceLost) { Log.Write("Keyboard write failed; reconnecting"); CloseOutputs(outputs, false); nextDevTry = now + 1; continue; }
                    if (sent && due) lastSend = now;

                    if (trimAt > 0 && now >= trimAt)
                    {
                        trimAt = 0;
                        TrimMemory();
                    }

                    if (now - fpsStart >= 1.0)
                    {
                        MeasuredFps = (int)Math.Round(fpsCount / (now - fpsStart));
                        fpsCount = 0; fpsStart = now;
                        if (source == SourceSound) Status = protectedOn && !c.SoundOnly ? "Copy-protected video: reacting to sound" : "Reacting to sound";
                        else if (source == SourceGlow) Status = "Copy-protected video: ambient glow";
                        else if (protectedOn) Status = "Copy-protected video is black to capture";
                        else Status = "Syncing " + cap.OutputName.Replace("\\\\.\\", "") + (cap.Hdr ? " (HDR)" : "");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("Engine crashed: " + ex);
                Status = "Error: " + ex.Message;
            }
            finally
            {
                CloseOutputs(outputs, true);
                if (cap != null) cap.Dispose();
                StopAudio();
                timer.Dispose();
            }
        }

        void StopAudio()
        {
            if (audio == null) return;
            audio.Stop();
            audio = null;
            Log.Write("Stopped listening to sound");
        }

        static string ProtectedChoice(Config c)
        {
            return c.ProtectedVideo == Config.ProtectedSound ? "sound" : (c.ProtectedVideo == Config.ProtectedGlow ? "ambient glow" : "dark (as captured)");
        }

        /// <summary>Live sound levels for diagnostics, or null when not listening.</summary>
        public AudioMeter Audio { get { return audio; } }

        static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }

        static void Release(Output o)
        {
            if (!o.Controlled) return;
            o.Dev.SetAutonomous(true);
            o.Controlled = false;
            o.LastSent = null;
        }

        static void CloseOutputs(List<Output> outputs, bool handBack)
        {
            foreach (var o in outputs)
            {
                try { if (handBack) Release(o); } catch { }
                o.Dev.Dispose();
            }
            outputs.Clear();
        }
    }
}
