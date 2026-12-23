// Pedal LFmono — makes everything below (or above) a frequency mono.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// The DSP lives in LFMonoEngine.cs; this file is the ReBuzz surface only.

using System.Collections.Generic;
using System.Windows;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using BuzzGUI.Common;

namespace LFMono
{
    [MachineDecl(Name = "Pedal LFMono", ShortName = "LFMono", Author = "thepedal", MaxTracks = 0)]
    public class LFMonoMachine : IBuzzMachine
    {
        internal const string Version = "2.0.1";

        readonly IBuzzMachineHost host;
        readonly LFMonoEngine engine = new LFMonoEngine();

        public LFMonoMachine(IBuzzMachineHost host)
        {
            this.host = host;
            engine.TargetHz = LFMonoEngine.StepToHz(frequency);
        }

        // ── Parameters ──────────────────────────────────────────────────────────
        // v2.0 replaces all three v1.x parameters (Crossover Hz, LF Level %, HF Level %).
        // ReBuzz 1850+ matches saved parameters by name, so a v1.x song opens with
        // these at their defaults and the old values are dropped.

        int frequency = DefFrequency;
        const int DefFrequency = 259;   // ≈ 120 Hz

        [ParameterDecl(Name = "Frequency", Description = "Mono below (or above) this frequency, 20 Hz to 20 kHz",
                       MinValue = 0, MaxValue = LFMonoEngine.FreqSteps, DefValue = DefFrequency)]
        public int Frequency
        {
            get => frequency;
            set { frequency = value; engine.TargetHz = LFMonoEngine.StepToHz(value); }
        }

        [ParameterDecl(Name = "Mode", Description = "Which side of the frequency is made mono",
                       ValueDescriptions = new[] { "Mono below", "Mono above" }, DefValue = 0)]
        public int Mode
        {
            get => engine.Above ? 1 : 0;
            set => engine.Above = value == 1;
        }

        [ParameterDecl(Name = "Slope", Description = "Crossover slope (Linkwitz-Riley)",
                       ValueDescriptions = new[] { "24 dB/oct", "12 dB/oct" }, DefValue = 0)]
        public int Slope
        {
            get => engine.Slope12 ? 1 : 0;
            set => engine.Slope12 = value == 1;
        }

        public string DescribeValue(IParameter parameter, int value)
        {
            if (parameter?.Name != "Frequency") return null;   // Mode and Slope use ValueDescriptions
            double hz = LFMonoEngine.StepToHz(value);
            return hz < 1000 ? $"{hz:0} Hz" : $"{hz / 1000:0.00} kHz";
        }

        // ── Work ────────────────────────────────────────────────────────────────
        public bool Work(Sample[] output, Sample[] input, int n, WorkModes mode)
        {
            if (mode == WorkModes.WM_NOIO) return false;
            // false passes the (silent) input on: only returned for an all-zero input
            return engine.Process(output, input, n, host.MasterInfo.SamplesPerSec);
        }

        public void Stop() { }

        // ── Right-click menu ────────────────────────────────────────────────────
        public IEnumerable<IMenuItem> Commands
        {
            get
            {
                yield return new MenuItemVM()
                {
                    Text = "About...",
                    Command = new SimpleCommand()
                    {
                        CanExecuteDelegate = p => true,
                        ExecuteDelegate = p => MessageBox.Show(
                            $"Pedal LFmono   v{Version}\n\n" +
                            "Makes everything below (or above) a frequency mono.\n" +
                            "Mid/side Linkwitz-Riley crossover, 12 or 24 dB/oct.\n\n" +
                            "thepedal\n" +
                            "github.com/thepedal/pedal-LFmono\n" +
                            "GNU General Public License v3.0",
                            "About Pedal LFmono")
                    }
                };
            }
        }
    }
}
