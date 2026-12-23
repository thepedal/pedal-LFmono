// The DSP of Pedal LFmono v1.0 (LFMono.cs at c0661c9), LF/HF Level fixed at 100 %,
// kept to check that v2.0 Mode 0 / 24 dB reproduces it.
using System;
using Buzz.MachineInterface;

static class V1Reference
{
    public sealed class V1
    {
        double[,] lpx1 = new double[2,2], lpx2 = new double[2,2], lpy1 = new double[2,2], lpy2 = new double[2,2];
        double[,] hpx1 = new double[2,2], hpx2 = new double[2,2], hpy1 = new double[2,2], hpy2 = new double[2,2];
        double b0lp, b1lp, b2lp, a1lp, a2lp, b0hp, b1hp, b2hp, a1hp, a2hp;
        public V1(double fc, int sr)
        {
            fc = Math.Clamp(fc, 10.0, sr * 0.45);
            double w0 = 2.0 * Math.PI * fc / sr, c = Math.Cos(w0), s = Math.Sin(w0);
            double alpha = s / (2.0 * 0.7071067811865476), a0 = 1.0 + alpha;
            b0lp = (1.0 - c) * 0.5 / a0; b1lp = (1.0 - c) / a0; b2lp = b0lp;
            a1lp = -2.0 * c / a0; a2lp = (1.0 - alpha) / a0;
            b0hp = (1.0 + c) * 0.5 / a0; b1hp = -(1.0 + c) / a0; b2hp = b0hp;
            a1hp = a1lp; a2hp = a2lp;
        }
        double LP(int st, int ch, double x)
        {
            double y = b0lp*x + b1lp*lpx1[st,ch] + b2lp*lpx2[st,ch] - a1lp*lpy1[st,ch] - a2lp*lpy2[st,ch];
            lpx2[st,ch] = lpx1[st,ch]; lpx1[st,ch] = x; lpy2[st,ch] = lpy1[st,ch]; lpy1[st,ch] = y; return y;
        }
        double HP(int st, int ch, double x)
        {
            double y = b0hp*x + b1hp*hpx1[st,ch] + b2hp*hpx2[st,ch] - a1hp*hpy1[st,ch] - a2hp*hpy2[st,ch];
            hpx2[st,ch] = hpx1[st,ch]; hpx1[st,ch] = x; hpy2[st,ch] = hpy1[st,ch]; hpy1[st,ch] = y; return y;
        }
        public void Clear()
        {
            foreach (var a in new[] { lpx1, lpx2, lpy1, lpy2, hpx1, hpx2, hpy1, hpy2 }) Array.Clear(a);
        }
        // mode 0 = v1 (mono below). mode 1 = the same crossover, mono above (LP4(L) + HP4(M)),
        // written out directly as an independent check of v2's Above mode.
        public void Process(Sample[] o, Sample[] x, int n, int mode = 0)
        {
            for (int i = 0; i < n; i++)
            {
                double sL = x[i].L, sR = x[i].R;
                double lpL = LP(1, 0, LP(0, 0, sL)), lpR = LP(1, 1, LP(0, 1, sR));
                double hpL = HP(1, 0, HP(0, 0, sL)), hpR = HP(1, 1, HP(0, 1, sR));
                if (mode == 0)
                {
                    double mono = (lpL + lpR) * 0.5;
                    o[i].L = (float)(mono + hpL); o[i].R = (float)(mono + hpR);
                }
                else
                {
                    double mono = (hpL + hpR) * 0.5;
                    o[i].L = (float)(lpL + mono); o[i].R = (float)(lpR + mono);
                }
            }
        }
    }

    // Independent LR2 reference from cascaded first-order bilinear sections (prewarped).
    public sealed class LR2
    {
        readonly double G; double[] l = new double[6], h = new double[6];
        public LR2(double fc, int sr) { double g = Math.Tan(Math.PI * fc / sr); G = g / (1 + g); }
        double Lp(double[] s, int i, double x) { double v = (x - s[i]) * G, y = v + s[i]; s[i] = y + v; return y; }
        double Hp(double[] s, int i, double x) { double v = (x - s[i]) * G, y = v + s[i]; s[i] = y + v; return x - y; }
        public void Process(Sample[] o, Sample[] x, int n, bool above)
        {
            for (int i = 0; i < n; i++)
            {
                double L = x[i].L, R = x[i].R;
                double lpL = Lp(l, 1, Lp(l, 0, L)), lpR = Lp(l, 3, Lp(l, 2, R));
                double hpL = Hp(h, 1, Hp(h, 0, L)), hpR = Hp(h, 3, Hp(h, 2, R));
                // LR2: the high band is inverted so that LP - HP is an all-pass
                if (!above) { double m = (lpL + lpR) * 0.5; o[i].L = (float)(m - hpL); o[i].R = (float)(m - hpR); }
                else        { double m = (hpL + hpR) * 0.5; o[i].L = (float)(lpL - m); o[i].R = (float)(lpR - m); }
            }
        }
    }
}
