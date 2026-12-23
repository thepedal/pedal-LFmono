// Offline checks for Pedal LFmono v2.0. Run: dotnet run -c Release
using System;
using System.Diagnostics;
using Buzz.MachineInterface;
using LFMono;

static class Program
{
    const int SR = 48000;
    const int Block = 256;
    static int fails;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what);
        if (!ok) fails++;
    }

    static double Db(double x) => 20 * Math.Log10(Math.Max(x, 1e-30));

    static Sample[] Noise(int n, int seed, double amp = 0.5)
    {
        var r = new Random(seed); var x = new Sample[n];
        for (int i = 0; i < n; i++) x[i] = new Sample((float)((r.NextDouble() * 2 - 1) * amp), (float)((r.NextDouble() * 2 - 1) * amp));
        return x;
    }

    // L = a·sin, R = b·sin
    static Sample[] Tone(int n, double hz, double a, double b)
    {
        var x = new Sample[n];
        for (int i = 0; i < n; i++) { double s = Math.Sin(2 * Math.PI * hz * i / SR); x[i] = new Sample((float)(a * s), (float)(b * s)); }
        return x;
    }

    static LFMonoEngine Engine(double hz, bool above = false, bool s12 = false) =>
        new LFMonoEngine { TargetHz = hz, Above = above, Slope12 = s12 };

    static Sample[] Run(LFMonoEngine e, Sample[] x, Action<int, LFMonoEngine> perBlock = null)
    {
        var o = new Sample[x.Length]; var bi = new Sample[Block]; var bo = new Sample[Block];
        for (int p = 0, b = 0; p < x.Length; p += Block, b++)
        {
            perBlock?.Invoke(b, e);
            int n = Math.Min(Block, x.Length - p);
            Array.Copy(x, p, bi, 0, n);
            if (!e.Process(bo, bi, n, SR)) Array.Copy(bi, bo, n);   // false: host forwards the input
            Array.Copy(bo, 0, o, p, n);
        }
        return o;
    }

    static (double l, double r) Rms(Sample[] o, int from)
    {
        double sl = 0, sr = 0; int c = 0;
        for (int i = from; i < o.Length; i++) { sl += o[i].L * (double)o[i].L; sr += o[i].R * (double)o[i].R; c++; }
        return (Math.Sqrt(sl / c), Math.Sqrt(sr / c));
    }

    static double MaxDiff(Sample[] a, Sample[] b)
    {
        double m = 0;
        for (int i = 0; i < a.Length; i++) m = Math.Max(m, Math.Max(Math.Abs(a[i].L - b[i].L), Math.Abs(a[i].R - b[i].R)));
        return m;
    }

    // Largest |second difference| of (out - smooth reference) in a window: a click shows as a spike.
    static double MaxD2(Sample[] o, int from, int to)
    {
        double m = 0;
        for (int i = Math.Max(2, from); i < Math.Min(o.Length, to); i++)
        {
            double dl = o[i].L - 2 * o[i - 1].L + o[i - 2].L, dr = o[i].R - 2 * o[i - 1].R + o[i - 2].R;
            m = Math.Max(m, Math.Max(Math.Abs(dl), Math.Abs(dr)));
        }
        return m;
    }

    static bool Finite(Sample[] o)
    {
        foreach (var s in o) if (!float.IsFinite(s.L) || !float.IsFinite(s.R)) return false;
        return true;
    }

    static void Main()
    {
        int N = SR * 2;

        // 1. Mode 0 / 24 dB = v1.0 at LF/HF 100 %
        {
            var x = Noise(N, 1);
            foreach (double hz in new[] { 40.0, 120.0, 230.0, 800.0 })
            {
                var v1 = new V1Reference.V1(hz, SR); var o1 = new Sample[N]; v1.Process(o1, x, N);
                var o2 = Run(Engine(hz), x);
                double d = MaxDiff(o1, o2);
                Check(d < 1e-5, $"Below/24 equals v1.0 at {hz} Hz: max diff {Db(d):0.0} dBFS");
            }
        }

        // 2. Above / 24 dB against an independent direct-form reference
        {
            var x = Noise(N, 2);
            foreach (double hz in new[] { 200.0, 2000.0, 8000.0 })
            {
                var v1 = new V1Reference.V1(hz, SR); var o1 = new Sample[N]; v1.Process(o1, x, N, mode: 1);
                var o2 = Run(Engine(hz, above: true), x);
                double d = MaxDiff(o1, o2);
                Check(d < 1e-5, $"Above/24 equals LP4(L)+HP4(M) reference at {hz} Hz: max diff {Db(d):0.0} dBFS");
            }
        }

        // 3. 12 dB, both modes, against cascaded first-order sections
        {
            var x = Noise(N, 3);
            foreach (bool above in new[] { false, true })
                foreach (double hz in new[] { 120.0, 3000.0 })
                {
                    var r = new V1Reference.LR2(hz, SR); var o1 = new Sample[N]; r.Process(o1, x, N, above);
                    var o2 = Run(Engine(hz, above, s12: true), x);
                    double d = MaxDiff(o1, o2);
                    Check(d < 1e-5, $"{(above ? "Above" : "Below")}/12 equals LR2 reference at {hz} Hz: max diff {Db(d):0.0} dBFS");
                }
        }

        // 4. Behaviour: side removed on the mono side of the frequency, kept on the other;
        //    mid untouched in level everywhere (all-pass)
        {
            double fc = 200;
            foreach (bool s12 in new[] { false, true })
            {
                string sl = s12 ? "12" : "24";
                double expect = s12 ? 24 : 48;     // two octaves away
                var side50 = Rms(Run(Engine(fc, false, s12), Tone(N, 50, 0.5, -0.5)), SR);
                var side800 = Rms(Run(Engine(fc, false, s12), Tone(N, 800, 0.5, -0.5)), SR);
                double ref50 = 0.5 / Math.Sqrt(2);
                Check(Db(side50.l / ref50) < -expect + 1, $"Below/{sl}: side at 50 Hz down {-Db(side50.l / ref50):0.0} dB (fc 200)");
                int ord = s12 ? 2 : 4;   // LR high/low band: |H| = r^ord / (1 + r^ord), r = f/fc or fc/f
                double th = Db(Math.Pow(4, ord) / (1 + Math.Pow(4, ord)));
                Check(Math.Abs(Db(side800.l / ref50) - th) < 0.05, $"Below/{sl}: side at 800 Hz {Db(side800.l / ref50):+0.00;-0.00} dB (theory {th:+0.00;-0.00})");
                var a50 = Rms(Run(Engine(fc, true, s12), Tone(N, 50, 0.5, -0.5)), SR);
                var a800 = Rms(Run(Engine(fc, true, s12), Tone(N, 800, 0.5, -0.5)), SR);
                Check(Math.Abs(Db(a50.l / ref50) - th) < 0.05, $"Above/{sl}: side at 50 Hz {Db(a50.l / ref50):+0.00;-0.00} dB (theory {th:+0.00;-0.00})");
                Check(Db(a800.l / ref50) < -expect + 1, $"Above/{sl}: side at 800 Hz down {-Db(a800.l / ref50):0.0} dB");
                double worst = 0;
                foreach (double f in new[] { 30.0, 100, 200, 400, 1000, 5000, 15000 })
                    foreach (bool above in new[] { false, true })
                    {
                        var m = Rms(Run(Engine(fc, above, s12), Tone(N, f, 0.5, 0.5)), SR);
                        worst = Math.Max(worst, Math.Abs(Db(m.l / ref50)));
                    }
                Check(worst < 0.05, $"{sl} dB: centred signal level unchanged at every frequency (worst {worst:0.000} dB)");
            }
        }

        // 5. Clicks: the frequency swept and jumped while a tone plays
        {
            var x = Tone(N, 90, 0.5, 0.2);
            for (int i = 0; i < N; i++) x[i].R += (float)(0.3 * Math.Sin(2 * Math.PI * 330 * i / SR));
            // a click must not exceed what the steady output reaches at the settings involved
            double Steady(double hz, bool ab = false, bool s = false) => MaxD2(Run(Engine(hz, ab, s), x), SR / 2, N);
            double baseD2 = Math.Max(Steady(60), Steady(2000));
            double sweepBase = 0;
            for (int st = 0; st <= 1000; st += 25) sweepBase = Math.Max(sweepBase, Steady(LFMonoEngine.StepToHz(st)));
            var jump = Run(Engine(60), x, (b, e) => { if (b == 200) e.TargetHz = 2000; if (b == 260) e.TargetHz = 60; });
            double jumpD2 = MaxD2(jump, SR / 2, N);
            Check(jumpD2 < baseD2 * 1.5, $"Frequency jumps 60 Hz -> 2 kHz -> 60 Hz: max d2 {jumpD2 / baseD2:0.00}x steady");
            var sweep = Run(Engine(20), x, (b, e) => e.TargetHz = LFMonoEngine.StepToHz((b * 7) % 1001));
            Check(MaxD2(sweep, SR / 2, N) < sweepBase * 1.5 && Finite(sweep), $"Continuous sweep 20 Hz-20 kHz: max d2 {MaxD2(sweep, SR / 2, N) / sweepBase:0.00}x steady");

            // v1.0 on the same jump, for comparison (it cleared its state on every change)
            var v1 = new V1Reference.V1(60, SR); var o1 = new Sample[N]; var bi = new Sample[Block]; var bo = new Sample[Block];
            for (int p = 0, b = 0; p < N; p += Block, b++)
            {
                if (b == 200) { v1 = new V1Reference.V1(2000, SR); }
                if (b == 260) { v1 = new V1Reference.V1(60, SR); }
                Array.Copy(x, p, bi, 0, Block); v1.Process(bo, bi, Block); Array.Copy(bo, 0, o1, p, Block);
            }
            Console.WriteLine($"      (v1.0 on the same jumps: max d2 {MaxD2(o1, SR / 2, N) / baseD2:0.00}x steady)");

            double cfgBase = Math.Max(Math.Max(Steady(150), Steady(150, true)), Math.Max(Steady(150, false, true), Steady(150, true, true)));
            baseD2 = cfgBase;
            foreach (var (name, act) in new (string, Action<LFMonoEngine>)[] {
                ("Mode Below -> Above", e => e.Above = true),
                ("Slope 24 -> 12", e => e.Slope12 = true),
                ("Mode and Slope together", e => { e.Above = true; e.Slope12 = true; }) })
            {
                var o = Run(Engine(150), x, (b, e) => { if (b == 200) act(e); });
                double d2 = MaxD2(o, SR / 2, N);
                Check(d2 < baseD2 * 1.5, $"{name}: max d2 {d2 / baseD2:0.00}x steady");
            }
            var rapid = Run(Engine(150), x, (b, e) => { e.Above = (b & 1) == 1; e.Slope12 = (b & 2) == 2; });
            Check(Finite(rapid) && MaxD2(rapid, SR / 2, N) < baseD2 * 3, $"Mode/Slope toggled every block: finite, max d2 {MaxD2(rapid, SR / 2, N) / baseD2:0.00}x steady");
        }

        // 6. Silence: sleeps (returns false) after the tail, wakes cleanly
        {
            var e = Engine(20); var bi = new Sample[Block]; var bo = new Sample[Block];
            var t = Tone(Block * 40, 30, 0.9, -0.9);
            for (int p = 0; p < t.Length; p += Block) { Array.Copy(t, p, bi, 0, Block); e.Process(bo, bi, Block, SR); }
            Array.Clear(bi); int blocks = 0; bool slept = false;
            while (blocks < 2000) { blocks++; if (!e.Process(bo, bi, Block, SR)) { slept = true; break; } }
            Check(slept, $"Sleeps after {blocks * Block * 1000.0 / SR:0} ms of silence (20 Hz, worst-case tail)");
            var t2 = Tone(Block * 4, 1000, 0.5, 0.5); bool ok = true;
            for (int p = 0; p < t2.Length; p += Block) { Array.Copy(t2, p, bi, 0, Block); ok &= e.Process(bo, bi, Block, SR); }
            Check(ok, "Wakes on the next non-zero input");
        }

        // 7. Extremes: finite at every frequency, sample rate and mode; loud input
        {
            bool ok = true;
            foreach (int sr in new[] { 22050, 44100, 48000, 96000, 192000 })
                foreach (int step in new[] { 0, 500, 1000 })
                    foreach (bool above in new[] { false, true })
                        foreach (bool s12 in new[] { false, true })
                        {
                            var e = new LFMonoEngine { TargetHz = LFMonoEngine.StepToHz(step), Above = above, Slope12 = s12 };
                            var x = Noise(Block * 20, sr + step, 32768); var o = new Sample[Block];
                            for (int p = 0; p < x.Length; p += Block) { e.Process(o, x[p..(p + Block)], Block, sr); foreach (var s in o) ok &= float.IsFinite(s.L) && float.IsFinite(s.R); }
                        }
            Check(ok, "Finite output at 22.05-192 kHz, 20 Hz-20 kHz, all modes, ±32768 input");
            Check(Math.Abs(LFMonoEngine.StepToHz(259) - 120) < 0.5 && LFMonoEngine.HzToStep(120) == 259, $"Default step 259 = {LFMonoEngine.StepToHz(259):0.0} Hz");
        }

        // 8. Bad input: one or many NaN / Inf / huge samples must not latch the filters
        {
            var x = new Sample[Block * 600];
            var noise = Noise(x.Length, 11, 9000);
            foreach (bool above in new[] { false, true })
                foreach (bool s12 in new[] { false, true })
                {
                    var clean = Run(Engine(120, above, s12), noise);
                    bool finite = true; double late = 0, early = 0;
                    foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e30f })
                        foreach (int count in new[] { 1, 4800 })
                        {
                            Array.Copy(noise, x, x.Length);
                            int at = Block * 200;
                            for (int k = 0; k < count; k++) { x[at + k].L = bad; if (count > 1) x[at + k].R = bad; }
                            var o = Run(Engine(120, above, s12), x);
                            finite &= Finite(o);
                            for (int k = 0; k < at; k++) early = Math.Max(early, Math.Abs(o[k].L - clean[k].L));
                            for (int k = x.Length - SR / 4; k < x.Length; k++) late = Math.Max(late, Math.Max(Math.Abs(o[k].L - clean[k].L), Math.Abs(o[k].R - clean[k].R)));
                        }
                    Check(finite && early == 0 && late < 0.01, $"Bad input, {(above ? "above" : "below")}/{(s12 ? 12 : 24)}: finite, recovers (late difference {late:G2} of 32768)");
                }
            var e = Engine(20); var bi = new Sample[Block]; var bo = new Sample[Block];
            bi[5].L = float.NaN; e.Process(bo, bi, Block, SR); Array.Clear(bi);
            int blocks = 0; bool slept = false;
            while (blocks < 2000) { blocks++; if (!e.Process(bo, bi, Block, SR)) { slept = true; break; } }
            Check(slept, "Still goes to sleep after a NaN");
        }

        // 9. Speed (ns per stereo sample, best of 7)
        {
            var x = Noise(SR * 4, 9);
            double Time(Action a) { double best = double.MaxValue; for (int k = 0; k < 7; k++) { var sw = Stopwatch.StartNew(); a(); best = Math.Min(best, sw.Elapsed.TotalMilliseconds * 1e6 / x.Length); } return best; }
            var bo = new Sample[Block]; var bi = new Sample[Block];
            var v1 = new V1Reference.V1(120, SR);
            double t1 = Time(() => { for (int p = 0; p < x.Length; p += Block) { Array.Copy(x, p, bi, 0, Block); v1.Process(bo, bi, Block); } });
            var e24 = Engine(120); var e12 = Engine(120, s12: true);
            double t24 = Time(() => { for (int p = 0; p < x.Length; p += Block) { Array.Copy(x, p, bi, 0, Block); e24.Process(bo, bi, Block, SR); } });
            double t12 = Time(() => { for (int p = 0; p < x.Length; p += Block) { Array.Copy(x, p, bi, 0, Block); e12.Process(bo, bi, Block, SR); } });
            Console.WriteLine($"SPEED v1.0 {t1:0.0} ns/sample | v2.0 24 dB {t24:0.0} ({t1 / t24:0.0}x faster) | v2.0 12 dB {t12:0.0} ({t1 / t12:0.0}x faster)");
            Check(t24 < t1, "v2.0 faster than v1.0");
        }

        Console.WriteLine(fails == 0 ? "ALL PASS" : $"{fails} FAILED");
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
