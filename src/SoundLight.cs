using System;

namespace LegionAmbient
{
    /// <summary>
    /// Light for when the screen can't be used (copy-protected video) or the user picks sound mode:
    /// a slow ambient glow that reacts to what the PC is playing. Left/right audio lights the left/right
    /// of the keyboard, bass warms the colours, treble cools them, and bass hits send a wave out from the centre.
    /// With no meter it is just the ambient glow.
    /// </summary>
    internal sealed class SoundLight
    {
        const int MaxPulses = 6;
        readonly float[] xs;
        readonly int n;
        readonly double[] pulseAt = new double[MaxPulses];
        readonly float[] pulseStrength = new float[MaxPulses];
        int nextPulse, seenBeats = -1;
        double warmth = 0.5, energy;

        public SoundLight(float[] fractions)
        {
            n = fractions.Length;
            xs = new float[n];
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (float f in fractions) { if (f < lo) lo = f; if (f > hi) hi = f; }
            for (int i = 0; i < n; i++) xs[i] = hi > lo ? (fractions[i] - lo) / (hi - lo) : (i + 0.5f) / n;
            for (int k = 0; k < MaxPulses; k++) pulseAt[k] = -100;
        }

        /// <summary>Fills lin (3 floats per lamp, linear light) for time now. meter may be null (glow only).</summary>
        public void Render(double now, AudioMeter meter, float[] lin)
        {
            double left = 0, right = 0, level = 0, w = 0.5;
            if (meter != null)
            {
                left = meter.Left; right = meter.Right; level = meter.Level; w = meter.Warmth;
                int beats = meter.Beats;
                if (seenBeats >= 0 && beats != seenBeats)
                {
                    pulseAt[nextPulse] = now;
                    pulseStrength[nextPulse] = Math.Max(0.35f, meter.BeatStrength);
                    nextPulse = (nextPulse + 1) % MaxPulses;
                }
                seenBeats = beats;
            }

            // Colour temperature follows the sound: bass-heavy (explosions, drums) -> warmer, bright/sharp -> cooler.
            warmth += (w - warmth) * 0.04;
            energy += (level - energy) * 0.08;
            double baseHue = 225 + 30 * Math.Sin(now * 0.05) + now * 2.0;         // slow drift for the ambient glow
            double pull = Math.Min(1.0, Math.Abs(warmth - 0.5) * 2) * Math.Min(1.0, energy * 1.6) * 0.75;
            double towards = warmth > 0.5 ? 18 : 195;                             // orange-red for bass, cyan for treble

            for (int i = 0; i < n; i++)
            {
                double x = xs[i];
                double stereo = left + (right - left) * x;
                double lvl = 0.6 * stereo + 0.4 * level;
                double glow = 0.40 + 0.05 * Math.Sin(2 * Math.PI * now / 6.0 + x * 2.5); // gentle breathing
                double v = glow + (1 - glow) * Math.Pow(lvl, 0.85);
                double s = 0.92 - 0.25 * lvl;

                for (int k = 0; k < MaxPulses; k++)
                {
                    double a = now - pulseAt[k];
                    if (a < 0 || a > 1.2) continue;
                    double d = Math.Abs(x - 0.5) * 2;                                  // 0 at the centre, 1 at the edges
                    double ring = Math.Exp(-Sq((d - a * 2.2) / 0.25)) * Math.Exp(-a / 0.35) * pulseStrength[k];
                    v += ring * 0.9;
                    s -= ring * 0.35;
                }
                if (v > 1) v = 1;
                if (s < 0.2) s = 0.2;

                double r, g, b;
                ShowEffects.Hsv(MixHue(baseHue + 70 * (x - 0.5), towards, pull), s, v, out r, out g, out b);
                lin[i * 3] = (float)Math.Pow(r, 2.2);       // to linear light, like a screen colour
                lin[i * 3 + 1] = (float)Math.Pow(g, 2.2);
                lin[i * 3 + 2] = (float)Math.Pow(b, 2.2);
            }
        }

        static double Sq(double v) { return v * v; }

        /// <summary>Moves hue h a fraction k of the way to target, along the short way round the colour wheel.</summary>
        static double MixHue(double h, double target, double k)
        {
            double d = ((target - h) % 360 + 540) % 360 - 180;
            return h + d * k;
        }
    }
}
