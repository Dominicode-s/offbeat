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

`Metronome` (`src/Offbeat.Game/Audio`) is its own BASS stream at the output device's sample rate (no resampling).
Clicks are written into the stream at exact sample frames (`ClickTrack`), so a beat's position in the audio is
known to the sample. A sampler thread reads the stream's playback position every ~2 ms and fits a line from
frame to `Clock` time over the last ~4 s (`AudioClockFit`). A beat's time is the fitted time of its first sample.

The slope of the fit is the device's real sample rate measured in QPC time. Audio devices drift from their
nominal rate by tens to hundreds of ppm (30–110 ppm measured on the development machine with a resampled
stream), which would add up to 10–30 ms over five minutes. Refitting continuously removes that drift.

What the fitted time does not include is the output latency after BASS: the Windows audio engine, driver, DAC and
headphones. It is constant for a given device and setup, and it's exactly what the offset test measures
(a player tapping along to clicks hits "late" by the output latency). BASS's own estimate is shown on the debug
screen for information only.

### Output mode

osu-framework plays through BASS's default output (WASAPI shared mode on current Windows) with a 10 ms device
buffer. Its optional "experimental WASAPI" mode lowers latency further but changes synchronisation; exclusive
mode isn't offered. Offbeat uses the framework default:

- Absolute latency doesn't matter for accuracy: it's calibrated out by the offset test, per hardware profile.
- What matters is stability, which is measured below and is well within budget.
- Matching what osu! itself does makes the measured offset transferable.

## Measurements

Development machine: Windows 11, i9-12900K, onboard audio, 48 kHz device.

| What | Result |
|---|---|
| QPC resolution / read cost | 100 ns / ~15 ns |
| Injected key press to timestamp | 0.2–0.6 ms |
| Raw input load test | 1000 presses at ~500/s, 0 dropped, in order |
| BASS position granularity | 1 frame (~0.02 ms) |
| Single position read vs fitted line | sd 0.19 ms, worst 0.7 ms (BASS's own jitter) |
| Audio clock fit vs synthetic truth, ±300 ppm drift, 5 min | worst 0.044 ms |
| Audio clock on real device, 5 min | 130,062 position reads, 0 rejected, 0 resets; device drift 40 ppm (12 ms over 5 min if uncorrected); worst single read vs the corrected mapping 0.84 ms |

Repeat these on new hardware with `dotnet test tests/Offbeat.Desktop.Tests` (the audio tests run silently at zero
volume) and the explicit probe `BassPositionProbe`.
