using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Input;

namespace Offbeat.Core.Hardware
{
    /// <summary>One key or button's results in a <see cref="KeyCheck"/>.</summary>
    /// <param name="Device">The device it's on.</param>
    /// <param name="Code">Its virtual-key code, or <see cref="MouseButton"/> for buttons.</param>
    /// <param name="IsButton">A mouse button or pen tip rather than a key.</param>
    /// <param name="Presses">Presses seen.</param>
    /// <param name="Chatter">Presses that look like the switch bouncing: straight after a release, far quicker than a finger.</param>
    /// <param name="ShortestGapNanos">The shortest time from a release to the next press, if there's been one.</param>
    /// <param name="ShortestHoldNanos">The shortest press (down to up), if there's been one.</param>
    public sealed record KeyReport(nint Device, ushort Code, bool IsButton, int Presses, int Chatter, long? ShortestGapNanos, long? ShortestHoldNanos);

    /// <summary>
    /// Watches presses for chatter (a worn or dirty switch registering one press as two) and keeps what's needed to
    /// estimate each device's polling rate.
    /// </summary>
    public sealed class KeyCheck
    {
        /// <summary>A release followed by a press this soon is a bounce, not a finger: even a fast tapper's gap is 20 ms or more.</summary>
        public const long CHATTER_GAP_NANOS = 10_000_000;

        /// <summary>Press times kept per device for the polling estimate.</summary>
        public const int MAX_TIMES = 2000;

        private readonly Dictionary<(nint, ushort, bool), KeyState> keys = new Dictionary<(nint, ushort, bool), KeyState>();
        private readonly Dictionary<nint, List<long>> times = new Dictionary<nint, List<long>>();

        public void Add(TimedInputEvent e)
        {
            if ((e.Caveats & TimedInputCaveats.SyntheticRelease) != 0)
                return;

            bool button = !e.IsKey;
            var key = (e.Device, e.Code, button);
            if (!keys.TryGetValue(key, out var s))
                keys[key] = s = new KeyState();

            if (!times.TryGetValue(e.Device, out var list))
                times[e.Device] = list = new List<long>();
            if (list.Count < MAX_TIMES)
                list.Add(e.Time);

            if (e.IsPress)
            {
                if (s.Down != null)
                    return; // a repeat while held (or a lost release): not a new press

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

        public void Reset()
        {
            keys.Clear();
            times.Clear();
        }

        /// <summary>Every key and button seen, most pressed first.</summary>
        public IReadOnlyList<KeyReport> Keys => keys
                                                 .Select(k => new KeyReport(k.Key.Item1, k.Key.Item2, k.Key.Item3, k.Value.Presses, k.Value.Chatter, k.Value.ShortestGap,
                                                     k.Value.ShortestHold))
                                                 .OrderByDescending(k => k.Presses).ThenBy(k => k.Code).ToList();

        /// <summary>Each device's polling estimate from its events so far.</summary>
        public IReadOnlyDictionary<nint, PollingEstimate> Polling => times.ToDictionary(t => t.Key, t => PollingEstimate.From(t.Value));

        private sealed class KeyState
        {
            public int Presses, Chatter;
            public long? Down, Up, ShortestGap, ShortestHold;
        }
    }

    /// <summary>
    /// A device's report (polling) rate, estimated from how its event times line up: a 125 Hz keyboard's events all land
    /// on an 8 ms grid, a 1000 Hz one's on a 1 ms grid. The grid is found by checking which periods the times agree with.
    /// </summary>
    /// <param name="Events">Events it's based on.</param>
    /// <param name="PeriodNanos">The coarsest grid the events fit, or null if they fit none (too few, too jittery, or faster than 8000 Hz).</param>
    public readonly record struct PollingEstimate(int Events, long? PeriodNanos)
    {
        /// <summary>Events needed before guessing.</summary>
        public const int MIN_EVENTS = 30;

        /// <summary>How well the times must agree with a grid (1 is perfectly, 0 not at all).</summary>
        public const double MIN_AGREEMENT = 0.8;

        /// <summary>Grids tried, coarsest first: 125, 250, 500, 1000, 2000, 4000 and 8000 Hz.</summary>
        public static readonly long[] PERIODS = { 8_000_000, 4_000_000, 2_000_000, 1_000_000, 500_000, 250_000, 125_000 };

        public double? Hz => PeriodNanos is long p ? 1e9 / p : null;

        public bool IsEnough => Events >= MIN_EVENTS;

        public static PollingEstimate From(IReadOnlyList<long> times)
        {
            ArgumentNullException.ThrowIfNull(times);
            if (times.Count < MIN_EVENTS)
                return new PollingEstimate(times.Count, null);

            foreach (long period in PERIODS)
            {
                if (Agreement(times, period) >= MIN_AGREEMENT)
                    return new PollingEstimate(times.Count, period);
            }

            return new PollingEstimate(times.Count, null);
        }

        /// <summary>
        /// How tightly the times cluster at one phase of <paramref name="period"/>: the length of the mean of the unit
        /// vectors at each time's angle around the period. 1 if they're all at the same phase, near 0 if spread evenly.
        /// </summary>
        public static double Agreement(IReadOnlyList<long> times, long period)
        {
            ArgumentNullException.ThrowIfNull(times);
            if (times.Count == 0)
                return 0;

            double x = 0, y = 0;
            foreach (long t in times)
            {
                double angle = 2 * Math.PI * (double)(t % period) / period;
                x += Math.Cos(angle);
                y += Math.Sin(angle);
            }

            return Math.Sqrt(x * x + y * y) / times.Count;
        }
    }

    /// <summary>Which keys are held, for the rollover test: how many a keyboard reports at once.</summary>
    public sealed class RolloverCheck
    {
        private readonly List<(nint Device, ushort Code)> held = new List<(nint, ushort)>();

        public IReadOnlyList<(nint Device, ushort Code)> Held => held;

        /// <summary>The most keys held at once.</summary>
        public int MostHeld { get; private set; }

        /// <summary>The keys held at that moment.</summary>
        public IReadOnlyList<ushort> MostHeldKeys { get; private set; } = Array.Empty<ushort>();

        public void Add(TimedInputEvent e)
        {
            if (!e.IsKey)
                return;

            var key = (e.Device, e.Code);
            if (e.IsPress)
            {
                if (held.Contains(key))
                    return;
                held.Add(key);
                if (held.Count > MostHeld)
                {
                    MostHeld = held.Count;
                    MostHeldKeys = held.Select(h => h.Code).ToArray();
                }
            }
            else
            {
                held.Remove(key);
            }
        }

        public void Reset()
        {
            held.Clear();
            MostHeld = 0;
            MostHeldKeys = Array.Empty<ushort>();
        }
    }
}
