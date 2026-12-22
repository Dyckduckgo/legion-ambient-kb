using System;

namespace LegionAmbient
{
    /// <summary>
    /// Turns the downscaled screen grid into one colour per lamp.
    /// Zone keyboards: each lamp owns the vertical screen slice that lines up with its physical position on the keyboard.
    /// Per-key keyboards: the keyboard is laid over the screen and each key takes the colour of its own spot.
    /// </summary>
    internal sealed class ColorEngine
    {
        static readonly float[] Lin = BuildLinearTable();

        readonly int lamps;
        readonly float[] fStart, fEnd;   // horizontal slice of each lamp, 0..1
        readonly int[] sortedOrder;      // lamps sorted left -> right (for spread)
        readonly bool singleRow;
        readonly bool perKey;
        readonly float[] left2, right2, top2, bottom2;   // per-key: each lamp's own screen area, 0..1
        readonly float[] tmp;

        int[] rowMax = new int[0], colMax = new int[0];
        float[] levels;

        // black bar detection state
        int barTop, barLeft, pendTop = -1, pendLeft = -1;
        double pendTopSince, pendLeftSince;

        public ColorEngine(LightDevice d) : this(d.X, d.PerKey)
        {
            if (!perKey) return;
            left2 = new float[lamps]; right2 = new float[lamps]; top2 = new float[lamps]; bottom2 = new float[lamps];
            for (int i = 0; i < lamps; i++)
            {
                // Never sample too small a spot, or single pixels of text and noise make keys sparkle.
                float hw = Math.Max(d.W[i], 0.05f) / 2, hh = Math.Max(d.H[i], 0.125f) / 2;
                left2[i] = Math.Max(0f, d.X[i] - hw); right2[i] = Math.Min(1f, d.X[i] + hw);
                top2[i] = Math.Max(0f, d.Y[i] - hh); bottom2[i] = Math.Min(1f, d.Y[i] + hh);
            }
        }

        public ColorEngine(float[] fractions) : this(fractions, false) { }

        ColorEngine(float[] fractions, bool perKey)
        {
            this.perKey = perKey;
            lamps = fractions.Length;
            fStart = new float[lamps]; fEnd = new float[lamps];
            tmp = new float[lamps * 3];

            // unique sorted x positions -> slice boundaries halfway between neighbours
            var uniq = (float[])fractions.Clone();
            Array.Sort(uniq);
            int u = 0;
            for (int i = 0; i < uniq.Length; i++) if (u == 0 || uniq[i] - uniq[u - 1] > 1e-4f) uniq[u++] = uniq[i];
            singleRow = u == lamps;
            for (int i = 0; i < lamps; i++)
            {
                int k = 0;
                for (int j = 0; j < u; j++) if (Math.Abs(uniq[j] - fractions[i]) <= 1e-4f) { k = j; break; }
                fStart[i] = k == 0 ? 0f : (uniq[k - 1] + uniq[k]) * 0.5f;
                fEnd[i] = k == u - 1 ? 1f : (uniq[k] + uniq[k + 1]) * 0.5f;
                if (perKey)
                {
                    // Staggered key rows give many nearly equal positions, so neighbour borders would be hair-thin slices.
                    fStart[i] = Math.Max(0f, fractions[i] - 1f / 48); fEnd[i] = Math.Min(1f, fractions[i] + 1f / 48);
                }
            }
            sortedOrder = new int[lamps];
            for (int i = 0; i < lamps; i++) sortedOrder[i] = i;
            Array.Sort((float[])fractions.Clone(), sortedOrder);
        }

        static float[] BuildLinearTable()
        {
            var t = new float[256];
            for (int i = 0; i < 256; i++)
            {
                double c = i / 255.0;
                t[i] = (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
            }
            return t;
        }

        /// <summary>Weighted average colour (linear light) for every lamp. outLin = 3 floats per lamp.</summary>
        public void Compute(byte[] grid, int gw, int gh, Config cfg, double now, float[] outLin)
        {
            if (rowMax.Length != gh) rowMax = new int[gh];
            if (colMax.Length != gw) colMax = new int[gw];

            DetectBars(grid, gw, gh, cfg.BlackBars, now);

            int top = barTop, left = barLeft;
            int contentH = gh - 2 * top, contentW = gw - 2 * left;
            if (contentH < 2 || contentW < 2) { top = 0; left = 0; contentH = gh; contentW = gw; }

            int rTop = cfg.RegionTop, rBot = cfg.RegionBottom;
            int y0 = top + (int)Math.Floor(contentH * rTop / 100.0);
            int y1 = top + (int)Math.Ceiling(contentH * rBot / 100.0);
            if (y1 <= y0) y1 = y0 + 1;
            if (y1 > top + contentH) y1 = top + contentH;
            if (y0 >= y1) y0 = Math.Max(top, y1 - 1);

            float vivid = (float)cfg.VividWeight;
            const float inv255 = 1f / 255f;
            bool spots = perKey && cfg.EachKey;
            float[] from = spots ? left2 : fStart, to = spots ? right2 : fEnd;
            int r0 = y0, r1 = y1;

            for (int l = 0; l < lamps; l++)
            {
                if (spots)
                {
                    y0 = r0 + (int)Math.Floor(top2[l] * (r1 - r0) + 0.5f);
                    y1 = r0 + (int)Math.Floor(bottom2[l] * (r1 - r0) + 0.5f);
                    if (y1 <= y0) { y1 = Math.Min(r1, y0 + 1); y0 = y1 - 1; }
                }
                float fs = cfg.Mirror ? 1f - to[l] : from[l];
                float fe = cfg.Mirror ? 1f - from[l] : to[l];
                int c0 = left + (int)Math.Floor(fs * contentW + 0.5f);
                int c1 = left + (int)Math.Floor(fe * contentW + 0.5f);
                if (c0 < left) c0 = left;
                if (c1 > left + contentW) c1 = left + contentW;
                if (c1 <= c0) { c1 = Math.Min(left + contentW, c0 + 1); c0 = c1 - 1; }

                float sr = 0, sg = 0, sb = 0, sw = 0;
                for (int y = y0; y < y1; y++)
                {
                    int i = (y * gw + c0) * 4;
                    for (int x = c0; x < c1; x++, i += 4)
                    {
                        int r = grid[i], g = grid[i + 1], b = grid[i + 2];
                        float w = 1f;
                        if (vivid > 0f)
                        {
                            int mx = r > g ? (r > b ? r : b) : (g > b ? g : b);
                            if (mx > 0)
                            {
                                int mn = r < g ? (r < b ? r : b) : (g < b ? g : b);
                                float s = (mx - mn) / (float)mx;
                                w += vivid * s * s * (mx * inv255);
                            }
                        }
                        sr += Lin[r] * w; sg += Lin[g] * w; sb += Lin[b] * w; sw += w;
                    }
                }
                if (sw <= 0f) sw = 1f;
                outLin[l * 3] = sr / sw; outLin[l * 3 + 1] = sg / sw; outLin[l * 3 + 2] = sb / sw;
            }

            float spread = (float)cfg.Spread;
            if (spread > 0f && singleRow && lamps > 2)
            {
                Array.Copy(outLin, tmp, tmp.Length);
                for (int k = 0; k < lamps; k++)
                {
                    int c = sortedOrder[k];
                    int p = sortedOrder[k > 0 ? k - 1 : k];
                    int n = sortedOrder[k < lamps - 1 ? k + 1 : k];
                    for (int ch = 0; ch < 3; ch++)
                        outLin[c * 3 + ch] = tmp[c * 3 + ch] * (1f - spread) + (tmp[p * 3 + ch] + tmp[n * 3 + ch]) * (spread * 0.5f);
                }
            }
        }

        void DetectBars(byte[] grid, int gw, int gh, bool enabled, double now)
        {
            if (!enabled) { barTop = barLeft = 0; pendTop = pendLeft = -1; return; }
            const int Black = 14;  // max channel (0..255) still counted as a black bar

            Array.Clear(rowMax, 0, gh);
            Array.Clear(colMax, 0, gw);
            for (int y = 0; y < gh; y++)
            {
                int i = y * gw * 4, rm = 0;
                for (int x = 0; x < gw; x++, i += 4)
                {
                    int m = grid[i];
                    if (grid[i + 1] > m) m = grid[i + 1];
                    if (grid[i + 2] > m) m = grid[i + 2];
                    if (m > rm) rm = m;
                    if (m > colMax[x]) colMax[x] = m;
                }
                rowMax[y] = rm;
            }

            int t = 0;
            while (t < gh && rowMax[t] <= Black) t++;
            if (t >= gh) return; // whole frame black (fade/scene cut): keep current state

            int candTop = 0;
            if (t >= 1 && t <= gh * 2 / 5 && MostlyDarkRows(grid, gw, gh - t, gh, Black)) candTop = t;

            int l = 0;
            while (l < gw && colMax[l] <= Black) l++;
            int candLeft = 0;
            if (l >= 1 && l <= gw / 3 && MostlyDarkCols(grid, gw, gh, gw - l, gw, Black)) candLeft = l;

            Settle(candTop, ref barTop, ref pendTop, ref pendTopSince, now);
            Settle(candLeft, ref barLeft, ref pendLeft, ref pendLeftSince, now);
        }

        static void Settle(int cand, ref int current, ref int pending, ref double since, double now)
        {
            if (cand == current) { pending = -1; return; }
            if (pending < 0 || Math.Abs(cand - pending) > 1) { pending = cand; since = now; return; }
            if (now - since >= 1.0) { current = cand; pending = -1; }
        }

        // Opposite bar may hold subtitles: accept it when at most 20% of its cells are lit.
        static bool MostlyDarkRows(byte[] grid, int gw, int yFrom, int yTo, int black)
        {
            int lit = 0, total = 0;
            for (int y = yFrom; y < yTo; y++)
                for (int x = 0, i = y * gw * 4; x < gw; x++, i += 4, total++)
                    if (grid[i] > black || grid[i + 1] > black || grid[i + 2] > black) lit++;
            return total > 0 && lit * 5 <= total;
        }

        static bool MostlyDarkCols(byte[] grid, int gw, int gh, int xFrom, int xTo, int black)
        {
            int lit = 0, total = 0;
            for (int y = 0; y < gh; y++)
                for (int x = xFrom; x < xTo; x++, total++)
                {
                    int i = (y * gw + x) * 4;
                    if (grid[i] > black || grid[i + 1] > black || grid[i + 2] > black) lit++;
                }
            return total > 0 && lit * 10 <= total;
        }

        /// <summary>Saturation, LED response curve, brightness, white balance. Output 0..1 per channel. No exposure boost.</summary>
        public static void Shape(float[] lin, Config cfg, float[] target)
        {
            Curve(lin, cfg, target);
            Finish(target, cfg, 1f, target);
        }

        /// <summary>Saturation and LED response curve (output 0..1 per channel). Returns the brightest channel of any lamp.</summary>
        public static float Curve(float[] lin, Config cfg, float[] outv)
        {
            float sat = (float)cfg.Saturation;
            float expo = (float)(cfg.Gamma / 2.2);
            float peak = 0f;
            int n = lin.Length / 3;
            for (int l = 0; l < n; l++)
            {
                float r = lin[l * 3], g = lin[l * 3 + 1], b = lin[l * 3 + 2];
                if (sat != 1f)
                {
                    float y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    r = y + (r - y) * sat; g = y + (g - y) * sat; b = y + (b - y) * sat;
                    if (r < 0f) r = 0f; if (g < 0f) g = 0f; if (b < 0f) b = 0f;
                }
                float m = Math.Max(r, Math.Max(g, b));
                if (m > 1f) { r /= m; g /= m; b /= m; }
                if (expo != 1f)
                {
                    r = (float)Math.Pow(r, expo); g = (float)Math.Pow(g, expo); b = (float)Math.Pow(b, expo);
                }
                outv[l * 3] = r; outv[l * 3 + 1] = g; outv[l * 3 + 2] = b;
                m = Math.Max(r, Math.Max(g, b));
                if (m > peak) peak = m;
            }
            return peak;
        }

        /// <summary>
        /// How bright the scene is for the brightness boost: the brightest zone. With every key on its own spot, one small bright
        /// thing would hold the whole keyboard back, so there it is the level that only the brightest 15% of the lights exceed.
        /// </summary>
        public float SceneLevel(float[] shaped, float brightest, Config cfg)
        {
            if (!perKey || !cfg.EachKey) return brightest;
            if (levels == null) levels = new float[lamps];
            for (int l = 0; l < lamps; l++) levels[l] = Math.Max(shaped[l * 3], Math.Max(shaped[l * 3 + 1], shaped[l * 3 + 2]));
            Array.Sort(levels);
            return levels[(int)(0.85 * (lamps - 1))];
        }

        /// <summary>Exposure gain (keeping each colour's hue when it would clip), brightness, minimum brightness, white balance.</summary>
        public static void Finish(float[] v, Config cfg, float gain, float[] target)
        {
            float bright = cfg.Brightness / 100f;
            float floor = cfg.MinBrightness / 100f;
            float wr = cfg.WhiteR / 255f, wg = cfg.WhiteG / 255f, wb = cfg.WhiteB / 255f;
            int n = v.Length / 3;
            for (int l = 0; l < n; l++)
            {
                float r = v[l * 3] * gain, g = v[l * 3 + 1] * gain, b = v[l * 3 + 2] * gain;
                float m = Math.Max(r, Math.Max(g, b));
                if (m > 1f) { r /= m; g /= m; b /= m; }
                r *= bright; g *= bright; b *= bright;
                if (floor > 0f) { r = floor + r * (1f - floor); g = floor + g * (1f - floor); b = floor + b * (1f - floor); }
                target[l * 3] = r * wr; target[l * 3 + 1] = g * wg; target[l * 3 + 2] = b * wb;
            }
        }
    }

    /// <summary>
    /// Automatic brightness boost, like a camera's auto-exposure: when the whole screen is dark, every zone is lifted by
    /// the same factor, so colours and the differences between zones stay the same. The lift follows a curve of the
    /// brightest zone: the darker the scene the bigger the lift, but a darker scene still ends up darker than a bright one.
    /// Black stays black and full brightness is unchanged. Lifts slowly and backs off quickly, so it doesn't pump.
    /// </summary>
    internal sealed class Exposure
    {
        float gain = 1f;

        public float Gain { get { return gain; } }
        /// <summary>True while the gain is still moving towards where the current scene wants it.</summary>
        public bool Settling { get; private set; }

        public static float MaxGain(int boost)
        {
            return boost == Config.BoostStrong ? 12f : (boost == Config.BoostNormal ? 6f : 1f);
        }

        /// <summary>The gain a scene with this peak settles at.</summary>
        public static float Wanted(float peak, int boost)
        {
            float max = MaxGain(boost);
            if (boost == Config.BoostOff) return 1f;
            if (peak <= 0.0005f) return max;   // black: nothing to lift
            double power = boost == Config.BoostStrong ? 0.3 : 0.5;   // brightest zone p becomes p^power
            return (float)Math.Max(1.0, Math.Min(max, Math.Pow(peak, power - 1)));
        }

        public float Update(float peak, double dt, int boost)
        {
            float want = Wanted(peak, boost), max = MaxGain(boost);
            double tau = want < gain ? 0.12 : 0.9;
            gain += (float)((want - gain) * (1 - Math.Exp(-Math.Max(0, dt) / tau)));
            if (gain > max) gain = max;
            if (gain < 1f) gain = 1f;
            Settling = Math.Abs(want - gain) > 0.01f * want;
            return gain;
        }
    }
}
