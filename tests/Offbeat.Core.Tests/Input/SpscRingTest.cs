using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Offbeat.Core.Input;

namespace Offbeat.Core.Tests.Input
{
    [TestFixture]
    public class SpscRingTest
    {
        [TestCase(1, 2)]
        [TestCase(2, 2)]
        [TestCase(3, 4)]
        [TestCase(4096, 4096)]
        [TestCase(4097, 8192)]
        public void TestCapacityRoundsUpToPowerOfTwo(int requested, int expected)
        {
            Assert.That(new SpscRing<int>(requested).Capacity, Is.EqualTo(expected));
        }

        [Test]
        public void TestFifoOrder()
        {
            var ring = new SpscRing<int>(8);
            for (int i = 0; i < 5; i++)
                Assert.That(ring.TryPush(i), Is.True);

            for (int i = 0; i < 5; i++)
            {
                Assert.That(ring.TryPop(out int v), Is.True);
                Assert.That(v, Is.EqualTo(i));
            }

            Assert.That(ring.TryPop(out _), Is.False);
        }

        [Test]
        public void TestFullRingDropsNewestAndCounts()
        {
            var ring = new SpscRing<int>(4);
            for (int i = 0; i < 4; i++)
                Assert.That(ring.TryPush(i), Is.True);

            Assert.That(ring.TryPush(99), Is.False);
            Assert.That(ring.TryPush(100), Is.False);
            Assert.That(ring.Dropped, Is.EqualTo(2));
            Assert.That(ring.Count, Is.EqualTo(4));

            var drained = new List<int>();
            Assert.That(ring.DrainTo(drained), Is.EqualTo(4));
            Assert.That(drained, Is.EqualTo(Enumerable.Range(0, 4)), "the oldest values survive an overflow");
        }

        [Test]
        public void TestWrapsAround()
        {
            var ring = new SpscRing<int>(4);
            var drained = new List<int>();
            int next = 0;

            for (int round = 0; round < 10; round++)
            {
                for (int i = 0; i < 3; i++)
                    ring.TryPush(next++);
                ring.DrainTo(drained);
            }

            Assert.That(drained, Has.Count.EqualTo(30));
            for (int i = 0; i < 30; i++)
                Assert.That(drained[i], Is.EqualTo(i));
            Assert.That(ring.Dropped, Is.Zero);
        }

        [Test]
        public void TestDrainEmpty()
        {
            var ring = new SpscRing<int>(4);
            var drained = new List<int>();
            Assert.That(ring.DrainTo(drained), Is.Zero);
            Assert.That(drained, Is.Empty);
        }

        [Test]
        [CancelAfter(30_000)]
        public void TestConcurrentProducerAndConsumer()
        {
            // A small ring forces constant wrap-around and full/empty races.
            const int total = 2_000_000;
            var ring = new SpscRing<long>(64);
            var received = new List<long>(total);

            var producer = Task.Run(() =>
            {
                for (long i = 0; i < total; i++)
                {
                    while (!ring.TryPush(i))
                        Thread.SpinWait(1);
                }
            });

            var batch = new List<long>();
            while (received.Count < total)
            {
                batch.Clear();
                if (ring.DrainTo(batch) == 0)
                {
                    Thread.SpinWait(1);
                    continue;
                }

                received.AddRange(batch);
            }

            producer.Wait();

            for (int i = 0; i < total; i++)
            {
                if (received[i] != i)
                    Assert.Fail($"Out of order or corrupted at {i}: got {received[i]}");
            }

            // Every failed push in the producer's retry loop counts as a drop; values were never lost.
            Assert.That(received, Has.Count.EqualTo(total));
        }
    }
}
