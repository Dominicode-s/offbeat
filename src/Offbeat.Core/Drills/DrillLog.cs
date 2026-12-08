using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Offbeat.Core.Drills
{
    /// <summary>The taps of one set of a run, as recorded.</summary>
    public sealed record DrillLogSet(int Set, IReadOnlyList<DrillTap> Taps);

    /// <summary>
    /// A run's raw record: which sets were played and every tap, nothing computed. With the spec and OD it's all that's
    /// needed to re-score the run (<see cref="Rescore"/>), so it's what's stored and, later, submitted.
    /// </summary>
    /// <remarks>
    /// Binary, little-endian: "OBDL", format version (1 byte), set count (int32); per set: set index (int32), tap count
    /// (int32), then per tap its time (int64 nanoseconds from the chart's first note) and key (1 byte).
    /// </remarks>
    public static class DrillLog
    {
        public const byte FORMAT_VERSION = 1;

        /// <summary>Most sets a log can hold (a ladder's limit).</summary>
        public const int MAX_SETS = 50;

        /// <summary>Most taps in one set: the judge's limit, so whatever was recorded can be read back.</summary>
        public const int MAX_TAPS_PER_SET = DrillJudge.MAX_TAPS;

        private static ReadOnlySpan<byte> magic => "OBDL"u8;

        public static byte[] Write(DrillRun run)
        {
            ArgumentNullException.ThrowIfNull(run);

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);

            writer.Write(magic);
            writer.Write(FORMAT_VERSION);
            writer.Write(run.Sets.Count);

            foreach (var set in run.Sets)
            {
                writer.Write(set.Set);
                writer.Write(set.Judge.Taps.Count);
                foreach (var tap in set.Judge.Taps)
                {
                    writer.Write(tap.TimeNanos);
                    writer.Write((byte)tap.Key);
                }
            }

            writer.Flush();
            return stream.ToArray();
        }

        /// <summary>Reads a log.</summary>
        /// <exception cref="FormatException">It isn't a valid log.</exception>
        public static IReadOnlyList<DrillLogSet> Read(ReadOnlySpan<byte> data)
        {
            if (data.Length < 9 || !data[..4].SequenceEqual(magic))
                throw new FormatException("Not a drill log.");
            if (data[4] != FORMAT_VERSION)
                throw new FormatException($"Unknown drill log version {data[4]}.");

            int position = 5;
            int setCount = readInt32(data, ref position);
            if (setCount is < 0 or > MAX_SETS)
                throw new FormatException("Bad set count.");

            var sets = new List<DrillLogSet>(setCount);

            for (int s = 0; s < setCount; s++)
            {
                int index = readInt32(data, ref position);
                int count = readInt32(data, ref position);

                if (index is < 0 or >= MAX_SETS || count is < 0 or > MAX_TAPS_PER_SET)
                    throw new FormatException("Bad set.");
                if (data.Length - position < (long)count * 9)
                    throw new FormatException("Truncated.");

                var taps = new DrillTap[count];
                for (int i = 0; i < count; i++)
                {
                    long time = BinaryPrimitives.ReadInt64LittleEndian(data[position..]);
                    byte key = data[position + 8];
                    position += 9;

                    if (key > (byte)TapKey.Secondary)
                        throw new FormatException("Bad key.");
                    if (time is < -DrillJudge.MAX_ABS_TAP_NANOS or > DrillJudge.MAX_ABS_TAP_NANOS)
                        throw new FormatException("Tap time out of range.");
                    if (i > 0 && time < taps[i - 1].TimeNanos)
                        throw new FormatException("Taps out of order.");

                    taps[i] = new DrillTap(time, (TapKey)key);
                }

                sets.Add(new DrillLogSet(index, taps));
            }

            if (position != data.Length)
                throw new FormatException("Trailing data.");

            return sets;
        }

        /// <summary>
        /// Re-scores a run from its spec, OD and log: regenerates each chart and replays the taps through the judge. The
        /// same as the run's own judgements, always (see <see cref="DrillJudge"/>).
        /// </summary>
        /// <exception cref="FormatException">The log doesn't fit the spec (e.g. sets out of order, or a set the drill doesn't have).</exception>
        public static DrillRun Rescore(DrillSpec spec, double overallDifficulty, IReadOnlyList<DrillLogSet> log, bool completed)
        {
            ArgumentNullException.ThrowIfNull(spec);
            ArgumentNullException.ThrowIfNull(log);

            var windows = new HitWindows(overallDifficulty);
            var sets = new List<DrillSetRun>(log.Count);

            for (int i = 0; i < log.Count; i++)
            {
                var entry = log[i];
                DrillChart chart;

                if (spec is BpmLadderDrill ladder)
                {
                    // Sets are climbed in order from the first.
                    if (entry.Set != i || entry.Set >= ladder.MaxSets)
                        throw new FormatException("Ladder sets must run 0, 1, 2… within the ladder.");
                    chart = ladder.GenerateSet(entry.Set);
                }
                else
                {
                    if (entry.Set != 0 || log.Count != 1)
                        throw new FormatException("This drill has one set.");
                    chart = spec.Generate();
                }

                if (spec is SpeedTestDrill)
                    checkSpeedTest(chart, entry.Taps);

                sets.Add(new DrillSetRun(entry.Set, chart, DrillJudge.Replay(chart, windows, entry.Taps)));
            }

            if (spec is BpmLadderDrill l)
                checkLadder(l, sets, completed);
            if (spec is SpeedTestDrill && completed && sets.Count == 1 && sets[0].Chart.TapTarget is int target && sets[0].Judge.Taps.Count != target)
                throw new FormatException("A finished counted speed test has exactly its target of taps.");

            return new DrillRun(spec, overallDifficulty, sets, completed);
        }

        /// <summary>
        /// A ladder only moves on from a set that continues it (see <see cref="DrillRun.LadderContinues"/>), and a finished
        /// ladder ends on a set that doesn't. A stopped one may end anywhere, including in the pause after a set that continued.
        /// </summary>
        private static void checkLadder(BpmLadderDrill ladder, List<DrillSetRun> sets, bool completed)
        {
            for (int i = 0; i < sets.Count - 1; i++)
            {
                if (!DrillRun.LadderContinues(ladder, i, sets[i].Judge.Stats))
                    throw new FormatException($"The ladder carried on after set {i}, which didn't meet the bar.");
            }

            if (completed && (sets.Count == 0 || DrillRun.LadderContinues(ladder, sets.Count - 1, sets[^1].Judge.Stats)))
                throw new FormatException("A finished ladder ends on a set that didn't continue.");
        }

        /// <summary>A speed test is timed from its first tap, and nothing counts past its limit.</summary>
        private static void checkSpeedTest(DrillChart chart, IReadOnlyList<DrillTap> taps)
        {
            if (taps.Count == 0)
                return;
            if (taps[0].TimeNanos != 0)
                throw new FormatException("A speed test starts at its first tap.");
            if (chart.TimeLimitNanos is long limit && taps[^1].TimeNanos > limit)
                throw new FormatException("Taps after the time limit.");
            if (chart.TapTarget is int target && taps.Count > target)
                throw new FormatException("More taps than the target.");
        }

        private static int readInt32(ReadOnlySpan<byte> data, ref int position)
        {
            if (data.Length - position < 4)
                throw new FormatException("Truncated.");

            int value = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
            position += 4;
            return value;
        }
    }
}
