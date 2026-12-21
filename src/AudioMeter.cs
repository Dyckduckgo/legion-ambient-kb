using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace LegionAmbient
{
    /// <summary>
    /// Listens to what the PC is playing (WASAPI loopback on the default output device) and keeps smoothed,
    /// auto-levelled loudness values for the light effects. Runs on its own thread, only while something needs it.
    /// </summary>
    internal sealed class AudioMeter
    {
        // All 0..1 and auto-levelled, so quiet films and loud music both use the full range.
        public volatile float Left, Right, Level, Bass, Treble;
        public volatile float Warmth = 0.5f;  // 1 = bass-heavy (explosions, drums), 0 = bright/sharp, measured before levelling
        public volatile int Beats;            // goes up by one on every detected bass hit
        public volatile float BeatStrength;   // 0..1, strength of the latest hit
        public volatile bool Listening;
        public volatile string State = "off";
        public volatile string Format = "";

        Thread thread;
        volatile bool stopping;

        public void Start()
        {
            if (thread != null) return;
            stopping = false;
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "audio-meter";
            thread.Start();
        }

        public void Stop()
        {
            if (thread == null) return;
            stopping = true;
            if (!thread.Join(2000)) Log.Write("audio meter did not stop in time");
            thread = null;
            Left = Right = Level = Bass = Treble = 0;
            Listening = false;
            State = "off";
        }

        // ------------------------------------------------------------------ WASAPI (raw COM, like ScreenCapture)

        static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static readonly Guid IID_IMMDeviceEnumerator = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
        static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
        static readonly Guid SubtypeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");
        static readonly Guid SubtypePcm = new Guid("00000001-0000-0010-8000-00aa00389b71");

        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint coinit);
        [DllImport("ole32.dll")] static extern void CoUninitialize();
        [DllImport("ole32.dll")] static extern int CoCreateInstance([In] ref Guid clsid, IntPtr outer, uint context, [In] ref Guid iid, out IntPtr obj);
        [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDefaultEndpointFn(IntPtr self, int dataFlow, int role, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ActivateFn(IntPtr self, [In] ref Guid iid, uint context, IntPtr parameters, out IntPtr iface);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetIdFn(IntPtr self, out IntPtr id);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetMixFormatFn(IntPtr self, out IntPtr format);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int InitializeFn(IntPtr self, int shareMode, uint flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetServiceFn(IntPtr self, [In] ref Guid iid, out IntPtr service);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CallFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetNextPacketSizeFn(IntPtr self, out uint frames);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetBufferFn(IntPtr self, out IntPtr data, out uint frames, out uint flags, IntPtr devicePosition, IntPtr qpcPosition);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ReleaseBufferFn(IntPtr self, uint frames);

        void Run()
        {
            int coinit = CoInitializeEx(IntPtr.Zero, 0 /*COINIT_MULTITHREADED*/);
            try
            {
                while (!stopping)
                {
                    string error;
                    if (Capture(out error)) continue;          // device changed or lost: start again right away
                    if (State != "unavailable: " + error) Log.Write("Sound capture unavailable: " + error);
                    State = "unavailable: " + error;
                    Silence(2.0);
                    for (int i = 0; i < 20 && !stopping; i++) Thread.Sleep(100);
                }
            }
            catch (Exception ex) { Log.Write("audio meter crashed: " + ex); }
            finally
            {
                Listening = false;
                if (coinit >= 0) CoUninitialize();
            }
        }

        /// <summary>Captures until asked to stop (returns true), the output device changes or is lost (true), or setup fails (false).</summary>
        bool Capture(out string error)
        {
            error = null;
            IntPtr enumerator = IntPtr.Zero, device = IntPtr.Zero, client = IntPtr.Zero, capture = IntPtr.Zero, format = IntPtr.Zero;
            bool started = false;
            try
            {
                Guid clsid = CLSID_MMDeviceEnumerator, iid = IID_IMMDeviceEnumerator;
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 0x17 /*CLSCTX_ALL*/, ref iid, out enumerator);
                if (hr < 0) { error = "audio system not available (0x" + hr.ToString("X8") + ")"; return false; }
                hr = Com.Fn<GetDefaultEndpointFn>(enumerator, 4)(enumerator, 0 /*eRender*/, 0 /*eConsole*/, out device);
                if (hr < 0) { error = "no speakers or headphones (0x" + hr.ToString("X8") + ")"; return false; }
                string deviceId = IdOf(device);

                Guid iac = IID_IAudioClient;
                hr = Com.Fn<ActivateFn>(device, 3)(device, ref iac, 0x17, IntPtr.Zero, out client);
                if (hr < 0) { error = "could not open the output device (0x" + hr.ToString("X8") + ")"; return false; }
                hr = Com.Fn<GetMixFormatFn>(client, 8)(client, out format);
                if (hr < 0) { error = "no mix format (0x" + hr.ToString("X8") + ")"; return false; }

                int tag = Marshal.ReadInt16(format, 0) & 0xFFFF;
                int channels = Marshal.ReadInt16(format, 2) & 0xFFFF;
                int rate = Marshal.ReadInt32(format, 4);
                int blockAlign = Marshal.ReadInt16(format, 12) & 0xFFFF;
                int bits = Marshal.ReadInt16(format, 14) & 0xFFFF;
                Guid sub = Guid.Empty;
                if (tag == 0xFFFE)
                {
                    var g = new byte[16];
                    Marshal.Copy(new IntPtr(format.ToInt64() + 24), g, 0, 16);
                    sub = new Guid(g);
                }
                bool isFloat = bits == 32 && (tag == 3 || sub == SubtypeFloat);
                bool isPcm16 = bits == 16 && (tag == 1 || sub == SubtypePcm);
                if ((!isFloat && !isPcm16) || channels < 1 || rate < 8000 || blockAlign != channels * bits / 8)
                {
                    error = string.Format("unsupported sound format (tag {0:X}, {1} bit, {2} ch)", tag, bits, channels);
                    return false;
                }

                hr = Com.Fn<InitializeFn>(client, 3)(client, 0 /*shared*/, 0x00020000 /*AUDCLNT_STREAMFLAGS_LOOPBACK*/, 1000000 /*100 ms*/, 0, format, IntPtr.Zero);
                if (hr < 0) { error = "loopback capture refused (0x" + hr.ToString("X8") + ")"; return false; }
                Guid icc = IID_IAudioCaptureClient;
                hr = Com.Fn<GetServiceFn>(client, 14)(client, ref icc, out capture);
                if (hr < 0) { error = "no capture service (0x" + hr.ToString("X8") + ")"; return false; }
                hr = Com.Fn<CallFn>(client, 10)(client); // Start
                if (hr < 0) { error = "could not start capture (0x" + hr.ToString("X8") + ")"; return false; }
                started = true;

                var nextSize = Com.Fn<GetNextPacketSizeFn>(capture, 5);
                var getBuffer = Com.Fn<GetBufferFn>(capture, 3);
                var releaseBuffer = Com.Fn<ReleaseBufferFn>(capture, 4);

                Format = string.Format("{0} Hz, {1} ch, {2}", rate, channels, isFloat ? "float" : "16-bit");
                State = "listening";
                Listening = true;
                SetRate(rate);
                var sw = Stopwatch.StartNew();
                double lastData = 0, lastDeviceCheck = 0;
                float[] fbuf = new float[0];
                short[] sbuf = new short[0];

                while (!stopping)
                {
                    uint frames;
                    hr = nextSize(capture, out frames);
                    if (hr < 0) { State = "output device lost"; return true; }
                    double now = sw.Elapsed.TotalSeconds;
                    if (frames == 0)
                    {
                        // Nothing playing: Windows sends no data at all, so let the levels fall.
                        if (now - lastData > 0.03) { Silence(now - lastData); lastData = now; }
                        if (now - lastDeviceCheck > 3)
                        {
                            lastDeviceCheck = now;
                            if (DefaultDeviceId(enumerator) != deviceId) { State = "output device changed"; Log.Write("Sound output device changed; listening to the new one"); return true; }
                        }
                        Thread.Sleep(8);
                        continue;
                    }

                    IntPtr data;
                    uint got, flags;
                    hr = getBuffer(capture, out data, out got, out flags, IntPtr.Zero, IntPtr.Zero);
                    if (hr < 0) { State = "output device lost"; return true; }
                    int count = (int)got * channels;
                    bool silent = (flags & 0x2 /*AUDCLNT_BUFFERFLAGS_SILENT*/) != 0;
                    if (isFloat)
                    {
                        if (fbuf.Length < count) fbuf = new float[count];
                        if (silent) Array.Clear(fbuf, 0, count); else Marshal.Copy(data, fbuf, 0, count);
                        Analyse(fbuf, null, (int)got, channels);
                    }
                    else
                    {
                        if (sbuf.Length < count) sbuf = new short[count];
                        if (silent) Array.Clear(sbuf, 0, count); else Marshal.Copy(data, sbuf, 0, count);
                        Analyse(null, sbuf, (int)got, channels);
                    }
                    releaseBuffer(capture, got);
                    lastData = sw.Elapsed.TotalSeconds;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
            finally
            {
                Listening = false;
                if (started) { try { Com.Fn<CallFn>(client, 11)(client); } catch { } } // Stop
                Com.Release(ref capture);
                if (format != IntPtr.Zero) CoTaskMemFree(format);
                Com.Release(ref client);
                Com.Release(ref device);
                Com.Release(ref enumerator);
            }
        }

        static string IdOf(IntPtr device)
        {
            IntPtr p;
            if (Com.Fn<GetIdFn>(device, 5)(device, out p) < 0 || p == IntPtr.Zero) return "";
            string id = Marshal.PtrToStringUni(p);
            CoTaskMemFree(p);
            return id;
        }

        static string DefaultDeviceId(IntPtr enumerator)
        {
            IntPtr device;
            if (Com.Fn<GetDefaultEndpointFn>(enumerator, 4)(enumerator, 0, 0, out device) < 0) return "";
            try { return IdOf(device); }
            finally { Com.Release(ref device); }
        }

        // ------------------------------------------------------------------ analysis

        double rate = 48000, aBass, aTreble;
        double lp1, lp2, lpT;                       // filter states
        double envL, envR, envM, envB, envT;        // smoothed RMS per channel / band
        double peak = 0.02, peakB = 0.02, peakT = 0.01;
        double beatFast, beatSlow, sinceBeat = 1;
        bool beatArmed = true;

        void SetRate(int r)
        {
            rate = r;
            aBass = 1 - Math.Exp(-2 * Math.PI * 150 / rate);     // below ~150 Hz: kick drums, explosions
            aTreble = 1 - Math.Exp(-2 * Math.PI * 2500 / rate);  // above ~2.5 kHz: cymbals, hiss, sharp sounds
        }

        void Analyse(float[] f, short[] s, int frames, int channels)
        {
            if (frames <= 0) return;
            double sumL = 0, sumR = 0, sumM = 0, sumB = 0, sumT = 0;
            for (int i = 0; i < frames; i++)
            {
                int o = i * channels;
                double l = f != null ? f[o] : s[o] / 32768.0;
                double r = channels > 1 ? (f != null ? f[o + 1] : s[o + 1] / 32768.0) : l;
                double m = 0.5 * (l + r);
                lp1 += aBass * (m - lp1);
                lp2 += aBass * (lp1 - lp2);          // two poles for a cleaner bass band
                lpT += aTreble * (m - lpT);
                double treble = m - lpT;
                sumL += l * l; sumR += r * r; sumM += m * m; sumB += lp2 * lp2; sumT += treble * treble;
            }
            Update(Math.Sqrt(sumL / frames), Math.Sqrt(sumR / frames), Math.Sqrt(sumM / frames),
                   Math.Sqrt(sumB / frames), Math.Sqrt(sumT / frames), frames / rate);
        }

        void Silence(double seconds)
        {
            if (seconds > 0) Update(0, 0, 0, 0, 0, Math.Min(seconds, 1.0));
        }

        static double Follow(double env, double x, double dt, double attack, double release)
        {
            double tau = x > env ? attack : release;
            return env + (x - env) * (1 - Math.Exp(-dt / tau));
        }

        void Update(double l, double r, double m, double b, double t, double dt)
        {
            envL = Follow(envL, l, dt, 0.015, 0.18);
            envR = Follow(envR, r, dt, 0.015, 0.18);
            envM = Follow(envM, m, dt, 0.015, 0.18);
            envB = Follow(envB, b, dt, 0.010, 0.15);
            envT = Follow(envT, t, dt, 0.010, 0.15);

            // Automatic levelling: compare against the loudest recent sound, which fades over several seconds.
            double fall = Math.Exp(-dt / 6.0);
            peak = Math.Max(Math.Max(envL, envR), Math.Max(peak * fall, 0.004));
            peakB = Math.Max(envB, Math.Max(peakB * fall, 0.003));
            peakT = Math.Max(envT, Math.Max(peakT * fall, 0.002));
            bool audible = envM > 0.0015; // about -56 dBFS
            Left = audible ? Clamp(envL / peak) : 0;
            Right = audible ? Clamp(envR / peak) : 0;
            Level = audible ? Clamp(envM / peak) : 0;
            Bass = audible ? Clamp(envB / peakB) : 0;
            Treble = audible ? Clamp(envT / peakT) : 0;
            // Treble carries much less energy than bass in normal sound, hence the weight of 3.
            Warmth = audible ? (float)(envB / (envB + 3 * envT + 1e-9)) : 0.5f;

            // Bass hits: a quick rise well above the recent average. After a hit, wait until the bass has
            // fallen back before another can count, so one long boom isn't counted twice.
            beatFast = Follow(beatFast, b, dt, 0.008, 0.08);
            beatSlow = Follow(beatSlow, b, dt, 0.6, 0.6);
            sinceBeat += dt;
            if (!beatArmed && beatFast < 1.15 * beatSlow) beatArmed = true;
            if (audible && beatArmed && sinceBeat > 0.15 && beatFast > 1.6 * beatSlow && beatFast > 0.35 * peakB)
            {
                beatArmed = false;
                sinceBeat = 0;
                BeatStrength = Clamp(beatFast / Math.Max(1e-6, peakB));
                Beats = Beats + 1;
            }
        }

        static float Clamp(double v) { return v <= 0 ? 0f : (v >= 1 ? 1f : (float)v); }
    }
}
