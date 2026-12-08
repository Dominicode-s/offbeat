using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Input;

namespace Offbeat.Core.Hardware
{
    /// <summary>One key or button's results in a <see cref="KeyCheck"/>.</summary>
    /// <param name="Device">The device it's on.</param>
    /// <param name="Code">Its virtual-key code, or <see cref="MouseButton"/> for buttons.</param>
    /// <param name="ScanCode">Its scan code (tells left and right Shift apart, which share a virtual-key code); 0 for buttons.</param>
    /// <param name="IsButton">A mouse button or pen tip rather than a key.</param>
    /// <param name="Presses">Presses seen.</param>
    /// <param name="Chatter">Presses that look like the switch bouncing: straight after a release, far quicker than a finger.</param>
    /// <param name="ShortestGapNanos">The shortest time from a release to the next press, if there's been one.</param>
    /// <param name="ShortestHoldNanos">The shortest press (down to up), if there's been one.</param>
    public sealed record KeyReport(nint Device, ushort Code, ushort ScanCode, bool IsButton, int Presses, int Chatter, long? ShortestGapNanos, long? ShortestHoldNanos);

    /// <summary>
    /// Watches presses for chatter (a worn or dirty switch registering one press as two) and keeps what's needed to
    /// estimate each device's polling rate.
    /// </summary>
    public sealed class KeyCheck
    {
        /// <summary>A release followed by a press this soon is a bounce, not a finger: even a fast tapper's gap is 20 ms or more.</summary>
        public const long CHATTER_GAP_NANOS = 10_000_000;

        /// <summary>Event times kept per device for the polling estimate: the most recent.</summary>
        public const int MAX_TIMES = 1000;

        private readonly Dictionary<(nint, int), KeyState> keys = new Dictionary<(nint, int), KeyState>();
        private readonly Dictionary<nint, List<long>> times = new Dictionary<nint, List<long>>();
        private readonly Dictionary<nint, (int Count, long Last, PollingEstimate Estimate)> estimates = new Dictionary<nint, (int, long, PollingEstimate)>();

        public void Add(TimedInputEvent e)
        {
            var identity = e.Identity;
            if (!keys.TryGetValue(identity, out var s))
                keys[identity] = s = new KeyState(e.Code, e.ScanCode, !e.IsKey);

            if ((e.Caveats & TimedInputCaveats.SyntheticRelease) != 0)
            {
                // The real release was lost: the key's up, but when isn't known, so no hold or gap is measured from it.
                s.Down = null;
                s.Up = null;
                return;
            }

            if (e.Device != 0)
            {
                if (!times.TryGetValue(e.Device, out var list))
                    times[e.Device] = list = new List<long>();
                if (list.Count >= MAX_TIMES)
                    list.RemoveAt(0);
                list.Add(e.Time);
            }

            if (e.IsPress)
            {
                if (s.Down != null)
                    return; // a repeat while held: not a new press

                s.Presses++;
                if (s.Up is long up)
                {
                    long gap = e.Time - up;
                    s.ShortestGap = Math.Min(s.ShortestGap ?? long.MaxValue, gap);
                    if (gap < CHATTER_GAP_NANOS)
                        s.Chatter++;
                }

                s.Down = e.Time;
            }
            else if (s.Down is long down)
            {
                s.ShortestHold = Math.Min(s.ShortestHold ?? long.MaxValue, e.Time - down);
                s.Down = null;
                s.Up = e.Time;
            }
        }

        /// <summary>Forgets which keys are down (when events stop being watched for a while, releases may be missed).</summary>
        public void ForgetHeld()
        {
            foreach (var s in keys.Values)
                s.Down = s.Up = null;
        }

        public void Reset()
        {
            keys.Clear();
            times.Clear();
            estimates.Clear();
        }

        /// <summary>Every key and button seen, most pressed first.</summary>
        public IReadOnlyList<KeyReport> Keys => keys
                                                 .Select(k => new KeyReport(k.Key.Item1, k.Value.Code, k.Value.ScanCode, k.Value.IsButton, k.Value.Presses, k.Value.Chatter,
                                                     k.Value.ShortestGap, k.Value.ShortestHold))
                                                 .OrderByDescending(k => k.Presses).ThenBy(k => k.Code).ToList();

        /// <summary>Each device's polling estimate from its recent events (worked out again only when there are new ones).</summary>
        public IReadOnlyDictionary<nint, PollingEstimate> Polling
        {
            get
            {
                foreach (var (device, list) in times)
                {
                    if (!estimates.TryGetValue(device, out var cached) || cached.Count != list.Count || cached.Last != list[^1])
                        estimates[device] = (list.Count, list[^1], PollingEstimate.From(list));
                }

                return estimates.ToDictionary(e => e.Key, e => e.Value.Estimate);
            }
        }

        private sealed class KeyState
        {
            public KeyState(ushort code, ushort scanCode, bool isButton)
            {
                Code = code;
                ScanCode = scanCode;
                IsButton = isButton;
            }

            public ushort Code { get; }
            public ushort ScanCode { get; }
            public bool IsButton { get; }
            public int Presses, Chatter;
            public long? Down, Up, ShortestGap, ShortestHold;
        }
    }

    /// <summary>
    /// A device's report (polling) rate, estimated from the gaps between its events: a 125 Hz keyboard's events arrive on
    /// an 8 ms grid, so every gap is a whole number of 8 ms; a 1000 Hz one's gaps are whole milliseconds. Gaps rather than
    /// absolute times, so a slow drift between the USB and system clocks doesn't matter.
    /// </summary>
    /// <param name="Gaps">Gaps it's based on.</param>
    /// <param name="PeriodNanos">The coarsest grid the gaps fit, or null if they fit none (too few, too uneven, or faster than 8000 Hz).</param>
    public readonly record struct PollingEstimate(int Gaps, long? PeriodNanos)
    {
        /// <summary>Gaps needed before guessing: enough that chance can't make a finer grid look like a coarser one.</summary>
        public const int MIN_GAPS = 60;

        /// <summary>Gaps longer than this are left out: over long spans even a small clock drift adds up.</summary>
        public const long MAX_GAP_NANOS = 1_000_000_000;

        /// <summary>The share of gaps that must be within an eighth of a period of a whole number of periods.</summary>
        /// <remarks>
        /// Gaps of a device twice as fast land on a whole number half the time, so with 60 gaps passing 70% by chance is
        /// about 1 in 800; a real grid passes with up to a quarter of its gaps thrown off by delivery delays.
        /// </remarks>
        public const double MIN_SHARE = 0.7;

        /// <summary>Grids tried, coarsest first: 125, 250, 500, 1000, 2000, 4000 and 8000 Hz.</summary>
        public static readonly long[] PERIODS = { 8_000_000, 4_000_000, 2_000_000, 1_000_000, 500_000, 250_000, 125_000 };

        public double? Hz => PeriodNanos is long p ? 1e9 / p : null;

        public bool IsEnough => Gaps >= MIN_GAPS;

        /// <param name="times">Event times, in arrival order.</param>
        public static PollingEstimate From(IReadOnlyList<long> times)
        {
            ArgumentNullException.ThrowIfNull(times);
            var gaps = new List<long>(times.Count);
            for (int i = 1; i < times.Count; i++)
            {
                long gap = times[i] - times[i - 1];
                if (gap > 0 && gap <= MAX_GAP_NANOS)
                    gaps.Add(gap);
            }

            if (gaps.Count < MIN_GAPS)
                return new PollingEstimate(gaps.Count, null);

            foreach (long period in PERIODS)
            {
                if (Share(gaps, period) >= MIN_SHARE)
                    return new PollingEstimate(gaps.Count, period);
            }

            return new PollingEstimate(gaps.Count, null);
        }

        /// <summary>The share of <paramref name="gaps"/> within an eighth of <paramref name="period"/> of a whole number of periods.</summary>
        public static double Share(IReadOnlyList<long> gaps, long period)
        {
            ArgumentNullException.ThrowIfNull(gaps);
            if (gaps.Count == 0)
                return 0;

            long tolerance = period / 8;
            int fit = 0;
            foreach (long gap in gaps)
            {
                long off = gap % period;
                if (off < tolerance || period - off < tolerance)
                    fit++;
            }

            return (double)fit / gaps.Count;
        }
    }

    /// <summary>Which keys are held on each keyboard, for the rollover test: how many one keyboard reports at once.</summary>
    public sealed class RolloverCheck
    {
        private readonly List<(nint Device, int Key, ushort Code, ushort ScanCode)> held = new List<(nint, int, ushort, ushort)>();

        /// <summary>Keys held now, on every keyboard.</summary>
        public IReadOnlyList<(nint Device, ushort Code, ushort ScanCode)> Held => held.Select(h => (h.Device, h.Code, h.ScanCode)).ToList();

        /// <summary>The most keys held at once on one keyboard.</summary>
        public int MostHeld { get; private set; }

        /// <summary>The keys held at that moment (virtual-key and scan codes).</summary>
        public IReadOnlyList<(ushort Code, ushort ScanCode)> MostHeldKeys { get; private set; } = Array.Empty<(ushort, ushort)>();

        public void Add(TimedInputEvent e)
        {
            if (!e.IsKey)
                return;

            var (device, key) = e.Identity;
            int index = held.FindIndex(h => h.Device == device && h.Key == key);

            if (e.IsPress && (e.Caveats & TimedInputCaveats.SyntheticRelease) == 0)
            {
                if (index >= 0)
                    return;

                held.Add((device, key, e.Code, e.ScanCode));
                var onDevice = held.Where(h => h.Device == device).ToList();
                if (onDevice.Count > MostHeld)
                {
                    MostHeld = onDevice.Count;
                    MostHeldKeys = onDevice.Select(h => (h.Code, h.ScanCode)).ToArray();
                }
            }
            else if (index >= 0)
            {
                held.RemoveAt(index);
            }
        }

        public void Reset()
        {
            held.Clear();
            MostHeld = 0;
            MostHeldKeys = Array.Empty<(ushort, ushort)>();
        }
    }
}
