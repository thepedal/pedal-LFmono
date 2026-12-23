# Pedal LFmono — mono below (or above) a frequency

A ReBuzz effect that makes everything **below** a frequency mono (the usual use:
centred bass and sub for club and mastering mixes), or everything **above** it.
The other side keeps its stereo image. Nothing else: no gain stages, no EQ.

Version 2.0.1 · GPL-3.0 · ReBuzz 1850 or later, .NET 10

---

## Parameters

| Parameter | Range | Default | What it does |
|---|---|---|---|
| Frequency | 20 Hz – 20 kHz (logarithmic, 1000 steps) | 120 Hz | Where the crossover sits |
| Mode | Mono below / Mono above | Mono below | Which side of the frequency is made mono |
| Slope | 24 dB/oct / 12 dB/oct | 24 dB/oct | Linkwitz-Riley crossover order |

All three can be moved while playing without clicks. Frequency glides (about 20 ms);
a Mode or Slope change crossfades over 10 ms.

**Put it before the limiter, not after.** The crossover shifts the phase of the whole
signal, which can raise peaks by about 1 dB without changing how it sounds. After a
limiter that means peaks above the ceiling.

## How it works

The signal is split into mid M = (L+R)/2 and side S = (L−R)/2. Making the band
below fc mono is the same as removing the side below fc. In Linkwitz-Riley terms:

```
mono below:  L' = LP(M) + HP(L) = AP(M) + HP(S)      R' = AP(M) − HP(S)
mono above:  L' = HP(M) + LP(L) = AP(M) + LP(S)      R' = AP(M) − LP(S)
```

AP = LP + HP is the crossover's all-pass sum. So only the side goes through the
crossover filters; the mid goes through a single all-pass so that it stays in
phase with the side. A centred signal comes out at exactly the same level at every
frequency.

- **24 dB/oct (LR4):** three state-variable filters per sample. HP4 is taken as
  AP2 − LP4, which is exact.
- **12 dB/oct (LR2):** one state-variable filter on the side and a one-pole all-pass
  on the mid. In LR2 the high band is inverted, as usual.

The filters are trapezoidal state-variable filters (TPT/ZDF). They take frequency
changes without resetting, and the coefficient ramps sample by sample while the
frequency moves. When the input has been silent for at least 50 ms and the filters
have rung out, the machine sleeps until the input returns.

## Building

```
dotnet build -c Release
```

The project references `BuzzGUI.Interfaces.dll` and `BuzzGUI.Common.dll` from the
ReBuzz install (`C:\Program Files\ReBuzz` by default; override with
`-p:ReBuzzDir=<path>`). A post-build step copies `Pedal LFmono.NET.dll`, and only
that file, to `<ReBuzz>\Gear\Effects\`. Close ReBuzz before building: a running
ReBuzz blocks the copy without failing the build. Afterwards, check the version in
the machine's right-click **About...**.

## Tests

`tests/` is a console project that needs no ReBuzz. Run it with
`dotnet run -c Release` in that folder. It checks:

- Mono below at 24 dB/oct against the v1.0 DSP (agrees to better than −150 dBFS)
- Mono above and both 12 dB modes against independent direct-form references
- Attenuation of the side, flat mid level, and the theoretical band edges
- Clicks (second-difference test) for frequency jumps, a full sweep, and Mode and
  Slope switches
- Recovery from NaN, infinite and huge input samples
- Sleep and wake, and finite output at 22.05–192 kHz and at extreme input
- Speed. On the development machine: v1.0 about 57 ns per stereo sample, v2.0.1
  about 20 ns at 24 dB/oct and 17 ns at 12 dB/oct

## Changes

### 2.0.1 (2026-12-23)
- One NaN or infinite sample from an upstream machine no longer silences it for good.
  NaN and infinity become 0, and anything beyond +60 dBFS is clamped. Normal audio is
  unchanged.

### 2.0.0 (2026-12-08, not released separately)
- **Mono above** mode added (Mode parameter).
- **12 dB/oct slope** added (Slope parameter).
- Frequency range widened from 40–800 Hz to 20 Hz–20 kHz, on a logarithmic scale.
- Mid/side structure: 3 filters per sample instead of 8. About 3.6× faster at the
  same setting (4.7× at 12 dB/oct).
- No more clicks when the frequency changes. v1.0 cleared its filters on every
  change; v2.0 glides.
- Mono below at 24 dB/oct sounds the same as v1.0 at LF/HF Level 100 %.
- **Removed:** LF Level % and HF Level %. Use a gain machine if you need them.
- **Songs saved with v1.x:** ReBuzz matches saved parameters by name, so v1.x's
  Crossover Hz, LF Level % and HF Level % are dropped on load. The machine then
  starts at Frequency 120 Hz, Mono below, 24 dB/oct. Set the frequency again in
  such songs. v1.x's saved state block is ignored.
- Build: `net10.0-windows`, `NoWarn MSB3277`, a deploy target in place of building
  straight into Program Files; GPL-3.0 `LICENSE`; About entry.

### 1.1 (2026-04-29)
- Lower CPU use while the inputs are silent.

### 1.0 (2026-04-16)
- First version: LR4 crossover, mono below 40–800 Hz, LF and HF level.

## Licence

GNU General Public License v3.0 or later. See `LICENSE`.
