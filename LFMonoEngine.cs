// Pedal LFmono — mono below (or above) a frequency, nothing else.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// Mid/side form of a Linkwitz-Riley crossover. With M = (L+R)/2, S = (L-R)/2:
//
//   "mono below fc":  L' = LP(M) + HP(L)  =  AP(M) + HP(S)     (R' = AP(M) - HP(S))
//   "mono above fc":  L' = HP(M) + LP(L)  =  AP(M) + LP(S)
//
// where AP = LP + HP is the crossover's all-pass sum. So only the side needs the
// crossover filters, and the mid needs one all-pass to stay in phase with it.
//
//   24 dB/oct (LR4): AP2(s) = (s²-√2s+1)/(s²+√2s+1), LP4 = (1/(s²+√2s+1))²,
//                    HP4 = AP2 - LP4 = s⁴/(s²+√2s+1)²  (exact, also after the bilinear
//                    transform, because every section shares the same g).
//                    → 3 SVFs per sample: AP2 on M, SVF on S (gives AP2 and LP2),
//                      SVF on LP2(S) (gives LP4); HP4 = AP2(S) - LP4(S).
//   12 dB/oct (LR2): LP2 = 1/(s+1)², HP2 = s²/(s+1)², LP2 - HP2 = (1-s)/(1+s) = AP1
//                    (the high-pass is inverted in an LR2 crossover).
//                    → one SVF (k = 2) on S and a one-pole all-pass on M.
//
// "Below" at 24 dB/oct is the same response as v1.x at LF/HF Level 100 %.
// v1.x ran 8 biquads per sample; this runs 3 SVFs (24 dB) or 1 SVF + 1 one-pole (12 dB).
//
// Changes are click-free: the frequency glides (log domain, ~20 ms) with coefficients
// updated every 16 samples and no state reset; a Mode or Slope change crossfades the
// two settings over 10 ms.

using System;
using System.Runtime.CompilerServices;
using Buzz.MachineInterface;

namespace LFMono
{
    public sealed class LFMonoEngine
    {
        // ── Frequency law: parameter step 0..1000 → 20 Hz .. 20 kHz, logarithmic ──
        public const int FreqSteps = 1000;
        public static double StepToHz(int v) => 20.0 * Math.Pow(1000.0, v / (double)FreqSteps);
        public static int HzToStep(double hz) =>
            (int)Math.Round(FreqSteps * Math.Log(Math.Clamp(hz, 20.0, 20000.0) / 20.0) / Math.Log(1000.0));

        const int    ControlStep   = 16;     // samples between coefficient updates while gliding
        const double GlideSeconds  = 0.020;  // log-frequency glide time constant
        const double XfadeSeconds  = 0.010;  // Mode / Slope change crossfade
        const double DrainSeconds  = 0.050;  // minimum silence before sleeping
        const double SleepLevel    = 1e-6;   // filter state below this (abs) → clear and sleep
        const double Sqrt2         = 1.4142135623730951;

        // ── Targets (written from the parameter setters) ─────────────────────────
        public double TargetHz = 120.0;
        public bool   Above;          // false = mono below the frequency
        public bool   Slope12;        // false = 24 dB/oct

        // ── Running settings ─────────────────────────────────────────────────────
        int    _sr;
        double _hz;                   // current (gliding) frequency
        double _g;                    // tan(π·hz/sr)
        double _dg;                   // per-sample g increment while gliding (0 when still)
        bool   _curAbove, _curSlope12;
        bool   _prevAbove, _prevSlope12;
        int    _xfLeft, _xfLen;       // crossfade samples left / total

        // ── Filter state ─────────────────────────────────────────────────────────
        // 24 dB path
        double _m1, _m2;              // AP2 on mid
        double _a1, _a2;              // SVF on side
        double _b1, _b2;              // SVF on LP2(side)
        // 12 dB path
        double _c1, _c2;              // SVF (k = 2) on side
        double _z;                    // one-pole all-pass on mid

        int _silent;                  // consecutive silent samples

        public int SampleRate => _sr;
        public double CurrentHz => _hz;

        public void Reset()
        {
            _m1 = _m2 = _a1 = _a2 = _b1 = _b2 = 0;
            _c1 = _c2 = _z = 0;
        }

        /// <summary>Processes one block. Returns false when the input is silent and the
        /// filters have rung out (the caller then lets ReBuzz pass the silent input on).</summary>
        public bool Process(Sample[] output, Sample[] input, int n, int sampleRate)
        {
            if (sampleRate != _sr)
            {
                bool first = _sr == 0;
                _sr = sampleRate;
                _xfLen = Math.Max(1, (int)(XfadeSeconds * sampleRate));
                if (first)
                {
                    _hz = ClampHz(TargetHz);
                    _curAbove = _prevAbove = Above;
                    _curSlope12 = _prevSlope12 = Slope12;
                }
                _g = G(_hz);
            }

            // ── Silence: sleep once the input is zero and the filters have rung out ──
            bool inputSilent = true;
            for (int i = 0; i < n; i++)
                if (input[i].L != 0f || input[i].R != 0f) { inputSilent = false; break; }

            if (inputSilent)
            {
                _silent += n;
                if (_silent >= (int)(DrainSeconds * _sr) && StateBelow(SleepLevel))
                {
                    Reset();
                    SnapSettings();
                    return false;
                }
            }
            else _silent = 0;

            // ── Mode / Slope change → start a crossfade from the current setting ──
            if ((Above != _curAbove || Slope12 != _curSlope12) && _xfLeft == 0)
            {
                _prevAbove = _curAbove; _prevSlope12 = _curSlope12;
                _curAbove = Above;      _curSlope12 = Slope12;
                if (_prevSlope12 != _curSlope12)
                {
                    // the path being switched in starts from rest; the crossfade covers its start
                    if (_curSlope12) { _c1 = _c2 = _z = 0; } else { _m1 = _m2 = _a1 = _a2 = _b1 = _b2 = 0; }
                }
                _xfLeft = _xfLen;
            }

            int pos = 0;
            while (pos < n)
            {
                int len = n - pos;
                double target = ClampHz(TargetHz);
                _dg = 0;
                if (_hz != target)
                {
                    // glide in the log domain; the end point of each 16-sample step is exact,
                    // and g ramps linearly to it sample by sample (no coefficient steps)
                    if (len > ControlStep) len = ControlStep;
                    double r = Math.Exp(-len / (GlideSeconds * _sr));
                    double lt = Math.Log(target);
                    double lh = lt + (Math.Log(_hz) - lt) * r;
                    _hz = Math.Abs(lh - lt) < 1e-4 ? target : Math.Exp(lh);
                    double gEnd = G(_hz);
                    _dg = (gEnd - _g) / len;
                }
                if (_xfLeft > 0)
                {
                    if (len > _xfLeft) len = _xfLeft;
                    RunCrossfade(output, input, pos, len);
                }
                else if (_curSlope12) Run12(output, input, pos, len, _curAbove);
                else                  Run24(output, input, pos, len, _curAbove);
                if (_dg != 0) { _g = G(_hz); _dg = 0; }   // land exactly on the step's end point
                pos += len;
            }

            // Safety net: cannot happen with cleaned input, but never latch.
            if (!StateFinite())
            {
                Reset();
                for (int i = 0; i < n; i++)
                {
                    if (!float.IsFinite(output[i].L)) output[i].L = 0f;
                    if (!float.IsFinite(output[i].R)) output[i].R = 0f;
                }
            }
            return true;
        }

        // ── 24 dB/oct ───────────────────────────────────────────────────────────
        void Run24(Sample[] o, Sample[] x, int start, int len, bool above)
        {
            double g = _g, dg = _dg, k = Sqrt2;
            double a1 = 1.0 / (1.0 + g * (g + k)), a2 = g * a1, a3 = g * a2;
            double m1 = _m1, m2 = _m2, s1 = _a1, s2 = _a2, t1 = _b1, t2 = _b2;
            int end = start + len;
            for (int i = start; i < end; i++)
            {
                if (dg != 0) { g += dg; a1 = 1.0 / (1.0 + g * (g + k)); a2 = g * a1; a3 = g * a2; }
                double L = Clean(x[i].L), R = Clean(x[i].R);
                double M = (L + R) * 0.5, S = (L - R) * 0.5;

                // AP2 on mid
                double v3 = M - m2;
                double v1 = a1 * m1 + a2 * v3;
                double v2 = m2 + a2 * m1 + a3 * v3;
                m1 = 2 * v1 - m1; m2 = 2 * v2 - m2;
                double mo = M - 2 * k * v1;

                // SVF on side: AP2(S) and LP2(S)
                v3 = S - s2;
                v1 = a1 * s1 + a2 * v3;
                v2 = s2 + a2 * s1 + a3 * v3;
                s1 = 2 * v1 - s1; s2 = 2 * v2 - s2;
                double sap = S - 2 * k * v1;

                // SVF on LP2(S): LP4(S)
                v3 = v2 - t2;
                double w1 = a1 * t1 + a2 * v3;
                double w2 = t2 + a2 * t1 + a3 * v3;
                t1 = 2 * w1 - t1; t2 = 2 * w2 - t2;

                double so = above ? w2 : sap - w2;     // LP4 or HP4
                o[i].L = (float)(mo + so);
                o[i].R = (float)(mo - so);
            }
            _m1 = m1; _m2 = m2; _a1 = s1; _a2 = s2; _b1 = t1; _b2 = t2;
        }

        // ── 12 dB/oct ───────────────────────────────────────────────────────────
        void Run12(Sample[] o, Sample[] x, int start, int len, bool above)
        {
            double g = _g, dg = _dg, k = 2.0;
            double a1 = 1.0 / (1.0 + g * (g + k)), a2 = g * a1, a3 = g * a2;
            double G1 = g / (1.0 + g);
            double c1 = _c1, c2 = _c2, z = _z;
            int end = start + len;
            for (int i = start; i < end; i++)
            {
                if (dg != 0) { g += dg; a1 = 1.0 / (1.0 + g * (g + k)); a2 = g * a1; a3 = g * a2; G1 = g / (1.0 + g); }
                double L = Clean(x[i].L), R = Clean(x[i].R);
                double M = (L + R) * 0.5, S = (L - R) * 0.5;

                // one-pole all-pass on mid: AP1 = 2·LP1 - x
                double v = (M - z) * G1;
                double lp = v + z;
                z = lp + v;
                double mo = 2 * lp - M;

                // SVF (k = 2) on side
                double v3 = S - c2;
                double v1 = a1 * c1 + a2 * v3;
                double v2 = c2 + a2 * c1 + a3 * v3;
                c1 = 2 * v1 - c1; c2 = 2 * v2 - c2;

                double so = above ? v2 : -(S - k * v1 - v2);   // LP2 or −HP2
                o[i].L = (float)(mo + so);
                o[i].R = (float)(mo - so);
            }
            _c1 = c1; _c2 = c2; _z = z;
        }

        // ── Crossfade between the previous and current Mode/Slope ────────────────
        // Rare and short, so written for clarity: render both settings into scratch
        // and blend linearly.
        Sample[] _xa = Array.Empty<Sample>(), _xb = Array.Empty<Sample>();

        void RunCrossfade(Sample[] o, Sample[] x, int start, int len)
        {
            if (_xa.Length < start + len) { _xa = new Sample[start + len]; _xb = new Sample[start + len]; }

            if (_prevSlope12 == _curSlope12)
            {
                // same filters, different tap: run the path once per tap on saved state
                SaveState(out var st);
                RunPath(_xa, x, start, len, _prevSlope12, _prevAbove);
                RestoreState(st);
                RunPath(_xb, x, start, len, _curSlope12, _curAbove);
            }
            else
            {
                // both paths run (independent state)
                RunPath(_xa, x, start, len, _prevSlope12, _prevAbove);
                RunPath(_xb, x, start, len, _curSlope12, _curAbove);
            }

            double step = 1.0 / _xfLen;
            double w = (_xfLen - _xfLeft) * step;
            for (int i = start; i < start + len; i++)
            {
                w += step;
                if (w > 1) w = 1;
                o[i].L = (float)(_xa[i].L + (_xb[i].L - _xa[i].L) * w);
                o[i].R = (float)(_xa[i].R + (_xb[i].R - _xa[i].R) * w);
            }
            _xfLeft -= len;
            if (_xfLeft <= 0)
            {
                _xfLeft = 0;
                _prevAbove = _curAbove; _prevSlope12 = _curSlope12;
                // the path switched out is idle from here; clear it so it never holds stale state
                if (_curSlope12) { _m1 = _m2 = _a1 = _a2 = _b1 = _b2 = 0; } else { _c1 = _c2 = _z = 0; }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void RunPath(Sample[] o, Sample[] x, int start, int len, bool slope12, bool above)
        {
            if (slope12) Run12(o, x, start, len, above); else Run24(o, x, start, len, above);
        }

        struct State { public double m1, m2, a1, a2, b1, b2, c1, c2, z; }
        void SaveState(out State s) { s.m1 = _m1; s.m2 = _m2; s.a1 = _a1; s.a2 = _a2; s.b1 = _b1; s.b2 = _b2; s.c1 = _c1; s.c2 = _c2; s.z = _z; }
        void RestoreState(in State s) { _m1 = s.m1; _m2 = s.m2; _a1 = s.a1; _a2 = s.a2; _b1 = s.b1; _b2 = s.b2; _c1 = s.c1; _c2 = s.c2; _z = s.z; }

        // ── Input guard ─────────────────────────────────────────────────────────
        // The filters feed back, so one NaN or infinite sample from upstream would turn
        // their state into NaN for good and silence the machine. NaN and Inf become 0;
        // anything beyond ±32768 × 1024 (+60 dBFS) is clamped. x − x == 0 holds only for
        // finite x. Normal audio passes unchanged.
        const float InLimit = 32768f * 1024f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static double Clean(float x)
        {
            if (x - x != 0f) return 0.0;
            return x > InLimit ? InLimit : (x < -InLimit ? -InLimit : x);
        }

        bool StateFinite() => double.IsFinite(_m1 + _m2 + _a1 + _a2 + _b1 + _b2 + _c1 + _c2 + _z);

        // ── Helpers ─────────────────────────────────────────────────────────────
        void SnapSettings()
        {
            _hz = ClampHz(TargetHz); _g = G(_hz);
            _curAbove = _prevAbove = Above;
            _curSlope12 = _prevSlope12 = Slope12;
            _xfLeft = 0;
        }

        bool StateBelow(double lim) =>
            Math.Abs(_m1) < lim && Math.Abs(_m2) < lim && Math.Abs(_a1) < lim && Math.Abs(_a2) < lim &&
            Math.Abs(_b1) < lim && Math.Abs(_b2) < lim && Math.Abs(_c1) < lim && Math.Abs(_c2) < lim &&
            Math.Abs(_z) < lim;

        double ClampHz(double hz) => Math.Clamp(hz, 20.0, 0.45 * _sr);
        double G(double hz) => Math.Tan(Math.PI * hz / _sr);
    }
}
