using System;

namespace Offbeat.Core.Drills
{
    /// <summary>
    /// The random number generator drills are generated with: xoshiro256** seeded through SplitMix64, both as published by
    /// Blackman and Vigna. Ours rather than <see cref="Random"/>, whose sequence .NET doesn't promise to keep between
    /// versions: a drill generated from a seed today must come out the same on the server, and in years to come.
    /// </summary>
    /// <remarks>Never change what this produces for a seed. If a generator needs something different, add a new method.</remarks>
    public sealed class DrillRandom
    {
        private ulong s0, s1, s2, s3;

        public DrillRandom(ulong seed)
        {
            ulong state = seed;
            s0 = SplitMix64(ref state);
            s1 = SplitMix64(ref state);
            s2 = SplitMix64(ref state);
            s3 = SplitMix64(ref state);
        }

        /// <summary>One step of SplitMix64: advances <paramref name="state"/> and returns the next output.</summary>
        public static ulong SplitMix64(ref ulong state)
        {
            ulong z = state += 0x9E3779B97F4A7C15;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
        }

        /// <summary>The next 64 random bits.</summary>
        public ulong NextUInt64()
        {
            ulong result = rotateLeft(s1 * 5, 7) * 9;
            ulong t = s1 << 17;

            s2 ^= s0;
            s3 ^= s1;
            s1 ^= s2;
            s0 ^= s3;
            s2 ^= t;
            s3 = rotateLeft(s3, 45);

            return result;
        }

        /// <summary>A uniformly distributed integer in [0, <paramref name="maxExclusive"/>), without modulo bias.</summary>
        public int NextInt(int maxExclusive)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExclusive);

            // Lemire's multiply-and-reject: exact, and only integer operations.
            ulong range = (ulong)maxExclusive;
            ulong threshold = (0 - range) % range;

            while (true)
            {
                ulong high = Math.BigMul(NextUInt64(), range, out ulong low);
                if (low >= threshold)
                    return (int)high;
            }
        }

        /// <summary>A uniformly distributed integer in [<paramref name="min"/>, <paramref name="max"/>].</summary>
        public int NextInt(int min, int max)
        {
            if (max < min)
                throw new ArgumentOutOfRangeException(nameof(max), max, "Must be at least min.");

            return min + NextInt(max - min + 1);
        }

        private static ulong rotateLeft(ulong x, int k) => (x << k) | (x >> (64 - k));
    }
}
