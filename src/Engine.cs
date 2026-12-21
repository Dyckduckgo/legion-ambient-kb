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
        public volatile bool ProtectedContent;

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
            public LampArrayDevice Dev;
            public ColorEngine Colors;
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
            int fpsCount = 0, capFailures = 0;
            bool haveTarget = false, converged = true;
            string capError = "";
            bool lastAllLamps = cfg.AllLampArrays;

            try
            {
                while (!stopping)
                {
                    Config c = cfg;
                    double now = clock.Elapsed.TotalSeconds;

                    if (resetAll || c.AllLampArrays != lastAllLamps)
                    {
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
                        List<LampArrayDevice> devs;
                        try { devs = LampArrayDevice.OpenAll(c.AllLampArrays, log); }
                        catch (Exception ex) { devs = new List<LampArrayDevice>(); log.AppendLine("device scan failed: " + ex.Message); }
                        if (log.Length > 0) Log.Write(log.ToString().TrimEnd());
                        if (devs.Count == 0)
                        {
                            KeyboardFound = false;
                            Status = "Keyboard lighting not found, retrying";
                            continue;
                        }
                        if (!c.AllLampArrays && devs.Count > 1) { for (int i = 1; i < devs.Count; i++) devs[i].Dispose(); devs.RemoveRange(1, devs.Count - 1); }
                        foreach (var d in devs)
                        {
                            var o = new Output();
                            o.Dev = d;
                            o.Colors = new ColorEngine(d.HorizontalFractions());
                            o.Lin = new float[d.LampCount * 3];
                            o.Target = new float[d.LampCount * 3];
                            o.Current = new float[d.LampCount * 3];
                            o.Bytes = new byte[d.LampCount * 3];
                            outputs.Add(o);
                            Log.Write("Using " + d.Describe().Split('\n')[0].Trim());
                        }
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
                    double interval = 1.0 / c.Fps;
                    double wait = lastFrame + interval - now;
                    if (wait > 0.0005) { timer.Sleep(wait); now = clock.Elapsed.TotalSeconds; }

                    double keepAlive = c.KeepAliveMs / 1000.0;
                    uint timeout = 0;
                    if (!haveTarget) timeout = 100;   // block until the first image arrives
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
                    if (cap.ProtectedContentSeen && !ProtectedContent) { ProtectedContent = true; Log.Write("Some on-screen content is DRM protected and appears black to capture."); }

                    bool animated = haveTarget && !converged;
                    if (r > 0)
                    {
                        foreach (var o in outputs)
                        {
                            o.Colors.Compute(cap.Grid, cap.GridW, cap.GridH, c, now, o.Lin);
                            ColorEngine.Shape(o.Lin, c, o.Target);
                        }
                        if (!haveTarget)
                        {
                            foreach (var o in outputs) Array.Copy(o.Target, o.Current, o.Target.Length);
                            lastStep = now;
                        }
                        haveTarget = true;
                        fpsCount++;
                    }
                    if (r > 0 || animated) lastFrame = now;
                    if (!haveTarget) continue;

                    // ---------------- smoothing
                    double dt = Math.Min(0.25, Math.Max(0, now - lastStep));
                    lastStep = now;
                    float a = c.SmoothingMs <= 0 ? 1f : (float)(1.0 - Math.Exp(-dt * 1000.0 / c.SmoothingMs));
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
                        Status = "Syncing " + cap.OutputName.Replace("\\\\.\\", "") + (cap.Hdr ? " (HDR)" : "");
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
                timer.Dispose();
            }
        }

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
