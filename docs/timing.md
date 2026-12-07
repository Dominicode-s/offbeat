# Timing

Offbeat measures when a player hit a key relative to when a beat sounded. This document describes how both
times are obtained, what can go wrong, and what has been measured. Keep it up to date when the timing code changes.

## One clock

Every timestamp is `Clock.Now`: nanoseconds from `Stopwatch.GetTimestamp`, which on Windows is
QueryPerformanceCounter (QPC). Typical resolution is 100 ns and a read costs about 15 ns.
`DateTime` and `Environment.TickCount` are not used for timing: their resolution on Windows can be as coarse as the system timer.

WASAPI reports QPC positions in 100 ns units, not raw ticks; `Clock.HundredNanosToNanos` converts those.
The two only coincide on 10 MHz counters, so mixing them up passes testing on most PCs and fails on others.

## Input: when the key went down

`RawInputListener` (`src/Offbeat.Desktop/Input`) runs on its own high-priority thread with a message-only window
registered for keyboard and mouse Raw Input. Each `WM_INPUT` is stamped with `Clock.Now` immediately after
`GetMessage` returns. Raw Input carries no hardware timestamp of its own (`GetMessageTime` is a millisecond tick
count), so this is as early as user mode can see the event.

What sits between the physical key and our stamp, and isn't measured separately:

| Stage | Typical | Notes |
|---|---|---|
| Keyboard scan + debounce | 1–5 ms | Varies by keyboard; part of the player's offset |
| USB polling | 0.125–8 ms | 1000 Hz keyboards: up to 1 ms |
| Windows input stack to our thread | < 0.5 ms | Measured: injected input is stamped 0.2–0.6 ms after `SendInput` |
| .NET GC pause, if one is running | 0–2 ms | Events whose wait overlapped a GC are flagged `GcDuringWait` |

All of these are either constant for a given setup (absorbed into the player's calibrated offset) or small
compared with human timing variance (UR 70–150, i.e. a standard deviation of 7–15 ms). The GC risk is reduced
with `SustainedLowLatency` and an allocation-free listener thread; how often the flag fires in practice is shown
on the debug screen.

SDL (inside osu-framework) would otherwise claim the process's Raw Input keyboard registration, so
`SDL_WINDOWS_RAW_KEYBOARD=0` is set before SDL loads and relative mouse mode is kept off. A watchdog restores the
registration if anything takes it and logs that it happened.

## Audio: when the beat sounded

`Metronome` (`src/Offbeat.Game/Audio`) is its own BASS stream at the output device's sample rate (no resampling),
on the same BASS device osu-framework is using (matched by name; the framework doesn't free devices it switched
away from, so "first initialised device" would be wrong after a switch). It starts with the app and runs silently,
so its clock is settled long before any test begins. Clicks are written into the stream at exact sample frames
(`ClickTrack`), so a beat's position in the audio is known to the sample.

A sampler thread reads the stream's playback position every ~2 ms and fits a line from frame to `Clock` time over
the last ~4 s (`AudioClockFit`). A beat's time is the fitted time of its first sample. Details:

- Reads taken before the position starts advancing (the first ~40 ms after the stream starts) are ignored: they'd
  anchor the fit to a moment the frame wasn't actually playing.
- The fit is only used once it spans 2 s of audio. Single reads jitter by ~0.3 ms, and a shorter span leaves the
  rate uncertain enough to misplace a beat one second ahead by about a millisecond.
- Reads more than 2 ms from the fit are rejected; 50 in a row (or the position jumping backwards) mean the mapping
  itself changed, e.g. after an underrun, and the fit starts over.
- After a step the device's rate is unchanged, so the fit keeps the measured rate and is ready again after 16 reads
  (~30 ms); only a cold start needs the full 2 s. Measured rates more than 1000 ppm from nominal are not believed:
  that size of difference means the window contains a step, not a rate.
- A few rejections in a row make the fit report not ready at once, before the reset threshold is reached.
- Known limits: steps just under the 2 ms outlier threshold aren't detected and are absorbed over the ~4 s window, and
  the first one or two reads after a larger step are still answered from the old mapping. Both are rare (they need an
  audio glitch) and bounded by the step size.
- Beat times are only available through `TryGetBeatTime`, which refuses while the fit isn't ready or the metronome
  is stopped.

The slope of the fit is the device's sample rate measured in QPC time, which corrects any drift between the audio
device's clock and QPC. On the development machine the estimates from successive runs ranged from about −45 to
+50 ppm. That spread is mostly estimator noise over a 4 s window, so the real drift can't be pinned down this way;
either way the effect on a beat one second ahead is around 0.05 ms, and refitting keeps it from accumulating.

### What the beat time includes, and what it doesn't

BASS's playback position already accounts for BASS's own buffering: it trails the data rendered into the stream by
about 35 ms, the position being handed to Windows. So the fitted beat time is when the click leaves BASS.

It does not include the latency after BASS: the Windows audio engine, driver, DAC and headphones or speakers. That is
constant for a given device and setup, and it's exactly what the offset test measures (a player tapping along to
clicks hits "late" by the output latency, plus their own bias). `AudioClockStats.BassLatencyMs` reports BASS's own
latency figure for information; it overlaps with the buffering the position already accounts for, so it must never
be added to beat times.

### Output mode

osu-framework plays through BASS on the user's selected device (WASAPI shared mode on current Windows) with a
10 ms device buffer. Its optional "experimental WASAPI" mode routes the framework's own audio through a separate
path with different latency, and exclusive mode isn't offered. Offbeat forces experimental WASAPI off and uses the
framework default:

- Absolute latency doesn't matter for accuracy: it's calibrated out by the offset test, per hardware profile.
- What matters is stability, measured below.
- It matches osu!'s default output, so an offset measured here transfers to the game.

Exclusive mode and experimental WASAPI have not been measured; they aren't used.

## Measurements

Development machine: Windows 11, i9-12900K, onboard audio, 48 kHz device.

| What | Result |
|---|---|
| QPC resolution / read cost | 100 ns / ~15 ns |
| Injected key press to timestamp | 0.2–0.6 ms |
| Raw input load test | 1000 presses at ~500/s, 0 dropped, in order |
| BASS position granularity | 1 frame (~0.02 ms), interpolated by BASS |
| Single position read vs fitted line | sd ~0.3 ms, worst 0.7–1.0 ms (BASS's own read jitter) |
| Audio clock fit vs synthetic truth, ±300 ppm drift, 5 min | worst 0.044 ms |
| Audio clock on real device, 15 s | worst systematic error (200-read average vs fit) 0.30–0.40 ms; 0 rejected, 0 resets |
| Whole chain, no human (`TapChainTest`): F24 injected at each predicted beat, scored like the tap test. Proves consistency and measures input-stack latency; can't see a constant mapping error | mean +0.26 to +0.46 ms, sd 0.12–0.21 ms (UR 1.2–2.1), three run means within 0.2 ms |
| Metronome `BufferedMs` (audio rendered but not yet played, smoothed) | ~36 ms |
| Audio clock on real device, 5 min | 129,351 reads, 0 rejected, 0 resets; worst systematic error 0.53 ms (under the 1 ms target); worst single read 0.92 ms |

The systematic error on real hardware (0.3–0.5 ms) is larger than the synthetic model predicts, so BASS's position
has some slow structured wobble rather than pure white jitter. It is well inside the 1 ms budget and far below
human timing variance, but it's the number to watch on other hardware.

Repeat these on new hardware with `dotnet test tests/Offbeat.Desktop.Tests` (the audio tests run silently at zero
volume), the explicit five-minute test, and the explicit probe `BassPositionProbe`.