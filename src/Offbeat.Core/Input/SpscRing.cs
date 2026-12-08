using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Offbeat.Core.Input
{
    /// <summary>
    /// A bounded single-producer, single-consumer queue that never blocks and never allocates after creation.
    /// The input thread pushes and the game pops; neither waits on the other.
    /// </summary>
    /// <remarks>
    /// When full, <see cref="TryPush"/> drops the new value and counts it rather than overwriting values the
    /// consumer may be reading. A drop means the consumer isn't draining often enough.
    /// </remarks>
    public sealed class SpscRing<T> where T : struct
    {
        private readonly T[] buffer;
        private readonly long mask;
        private SpscRingIndices indices;
        private long dropped;

        public SpscRing(int capacity)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
            int size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(capacity, 2));
            buffer = new T[size];
            mask = size - 1;
        }

        public int Capacity => buffer.Length;

        public long Dropped => Volatile.Read(ref dropped);

        /// <summary>A snapshot of how many values are queued.</summary>
        public int Count
        {
            get
            {
                // Read head first: tail read afterwards is never behind it.
                long head = Volatile.Read(ref indices.Head);
                long tail = Volatile.Read(ref indices.Tail);
                return (int)(tail - head);
            }
        }

        /// <summary>Adds a value. Only one thread may call this.</summary>
        /// <returns>False, and counts a drop, if the ring is full.</returns>
        public bool TryPush(in T value)
        {
            long tail = indices.Tail; // only this thread writes Tail
            if (tail - Volatile.Read(ref indices.Head) == buffer.Length)
            {
                Interlocked.Increment(ref dropped);
                return false;
            }

            buffer[tail & mask] = value;
            Volatile.Write(ref indices.Tail, tail + 1); // release: publishes the slot to the consumer
            return true;
        }

        /// <summary>Removes the oldest value. Only one thread may call this or <see cref="DrainTo"/>.</summary>
        public bool TryPop(out T value)
        {
            long head = indices.Head; // only this thread writes Head
            if (head == Volatile.Read(ref indices.Tail))
            {
                value = default;
                return false;
            }

            value = buffer[head & mask];
            Volatile.Write(ref indices.Head, head + 1); // hands the slot back to the producer
            return true;
        }

        /// <summary>Appends every queued value to <paramref name="into"/>, oldest first.</summary>
        /// <returns>How many values were appended.</returns>
        public int DrainTo(List<T> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            long head = indices.Head;
            long tail = Volatile.Read(ref indices.Tail);

            for (long i = head; i != tail; i++)
                into.Add(buffer[i & mask]);

            Volatile.Write(ref indices.Head, tail);
            return (int)(tail - head);
        }
    }

    /// <summary>
    /// Keeps the producer's and consumer's indices of an <see cref="SpscRing{T}"/> on separate cache lines.
    /// Outside the generic class because nested types of generics are generic, and those can't use explicit layout.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    internal struct SpscRingIndices
    {
        [FieldOffset(64)]
        public long Head;

        [FieldOffset(128)]
        public long Tail;
    }
}
