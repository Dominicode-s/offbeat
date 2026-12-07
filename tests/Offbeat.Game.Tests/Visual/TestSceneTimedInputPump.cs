using System.Collections.Generic;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Game.Input;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneTimedInputPump : OffbeatTestScene
    {
        private FakeSource source = null!;
        private TimedInputPump pump = null!;
        private readonly List<TimedInputEvent> received = new List<TimedInputEvent>();

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("create pump", () =>
            {
                received.Clear();
                source = new FakeSource();
                Child = pump = new TimedInputPump(source);
            });
        }

        [Test]
        public void TestDrainsEveryUpdate()
        {
            AddStep("queue events with no listener", () => source.Queue.Add(new TimedInputEvent(1, 0, InputKind.KeyDown, 0x5A, 0x2C)));
            AddUntilStep("drained without a listener", () => source.Queue.Count == 0);

            AddStep("subscribe", () => pump.EventReceived += e => received.Add(e));
            AddStep("queue two events", () =>
            {
                source.Queue.Add(new TimedInputEvent(2, 0, InputKind.KeyDown, 0x5A, 0x2C));
                source.Queue.Add(new TimedInputEvent(3, 0, InputKind.KeyUp, 0x5A, 0x2C));
            });
            AddUntilStep("both delivered in order", () => received.Count == 2 && received[0].Time == 2 && received[1].Time == 3);
            AddAssert("stale event was not delivered", () => !received.Exists(e => e.Time == 1));
        }

        private sealed class FakeSource : ITimedInputSource
        {
            public readonly List<TimedInputEvent> Queue = new List<TimedInputEvent>();

            public void Drain(List<TimedInputEvent> into)
            {
                lock (Queue)
                {
                    into.AddRange(Queue);
                    Queue.Clear();
                }
            }

            public TimedInputStats Stats => default;
        }
    }
}
