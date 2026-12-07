using System;
using System.Diagnostics;

namespace Offbeat.Core.Timing
{
    /// <summary>
    /// How fine-grained and how cheap a clock is in practice. Shown on the debug timing screen.
    /// </summary>
    /// <param name="ResolutionNanos">Nominal tick length (1 / frequency). 0 if unknown.</param>
    /// <param name="MinStepNanos">Smallest change seen between consecutive reads: the resolution you actually get. 0 if the clock never changed.</param>
    /// <param name="MedianStepNanos">Median change between consecutive reads that differed.</param>
    /// <param name="CallCostNanos">Average time one read takes.</param>
    /// <param name="Steps">How many changes were observed.</param>
    public readonly record struct ClockStats(long ResolutionNanos, long MinStepNanos, long MedianStepNanos, double CallCostNanos, int Steps)
    {
        /// <summary>Measures <see cref="Clock.Now"/>.</summary>
        public static ClockStats MeasureClock(int steps = 10_000, int callCostReads = 100_000) =>
            Measure(() => Clock.Now, steps, callCostReads, TimeSpan.FromMilliseconds(100)) with { ResolutionNanos = Clock.ResolutionNanos };

        /// <summary>
        /// Measures an arbitrary nanosecond clock. Steps are collected until <paramref name="steps"/>
        /// changes are seen or <paramref name="timeout"/> passes; call cost is measured in a separate
        /// tight loop so the bookkeeping of the step pass doesn't inflate it.
        /// </summary>
        public static ClockStats Measure(Func<long> nowNanos, int steps, int callCostReads, TimeSpan timeout)
        {
            ArgumentNullException.ThrowIfNull(nowNanos);
            steps = Math.Max(steps, 1);
            callCostReads = Math.Max(callCostReads, 1);

            // Pass 1: call cost, as the fastest of several batches so a preempted batch doesn't count.
            // Nothing but the reads is inside each timed region (each read includes one delegate call,
            // about 1-2 ns). Caveat: tiered JIT only optimises after a ~100 ms delay, so the first
            // measurement in a fresh process can read ~30% high. The debug screen re-measures
            // periodically rather than trusting its first result.
            const int batches = 8;
            int perBatch = Math.Max(callCostReads / batches, 1);
            double callCost = double.MaxValue;

            for (int b = 0; b < batches; b++)
            {
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < perBatch; i++)
                    nowNanos();
                callCost = Math.Min(callCost, Clock.TicksToNanos(Stopwatch.GetTimestamp() - start) / (double)perBatch);
            }

            // Pass 2: steps.
            long[] diffs = new long[steps];
            int count = 0;
            // .NET saturates out-of-range double to long casts, and the add saturates too,
            // so TimeSpan.MaxValue means "no timeout" rather than wrapping into the past.
            long deadline = Clock.SaturatingAdd(Stopwatch.GetTimestamp(), (long)(timeout.TotalSeconds * Stopwatch.Frequency));
            long last = nowNanos();
            int reads = 0;

            while (count < steps)
            {
                long v = nowNanos();
                if (v != last)
                {
                    diffs[count++] = v - last;
                    last = v;
                }

                // Checking the deadline costs a counter read, so only do it every 64 reads.
                if (++reads % 64 == 0 && Stopwatch.GetTimestamp() > deadline)
                    break;
            }

            return Summarise(diffs.AsSpan(0, count), callCost);
        }

        /// <summary>Builds stats from the non-zero differences between consecutive reads.</summary>
        internal static ClockStats Summarise(ReadOnlySpan<long> diffs, double callCostNanos)
        {
            if (diffs.IsEmpty)
                return new ClockStats(0, 0, 0, callCostNanos, 0);

            long[] sorted = diffs.ToArray();
            Array.Sort(sorted);
            int mid = sorted.Length / 2;
            long median = sorted.Length % 2 == 1 ? sorted[mid] : sorted[mid - 1] + (sorted[mid] - sorted[mid - 1]) / 2;
            return new ClockStats(0, sorted[0], median, callCostNanos, sorted.Length);
        }
    }
}
