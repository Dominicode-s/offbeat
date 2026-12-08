using System;
using NUnit.Framework;
using Offbeat.Core.Scoring;

namespace Offbeat.Core.Tests.Scoring
{
    /// <summary>
    /// Pins each client's convention. If one of these fails, the advice would push players the wrong way: check the sources
    /// in <see cref="OffsetRecommendation"/>'s remarks before changing an expectation.
    /// </summary>
    [TestFixture]
    public class OffsetRecommendationTest
    {
        private const double ms = 1e6;

        /// <summary>
        /// A model of osu!(lazer)'s judging, from its source: the gameplay clock runs ahead of the playback position by the
        /// user's offset plus the Windows platform offset, and hit error = tap time − object time on that clock.
        /// </summary>
        private static double lazerHitError(double offbeatErrorMs, double userOffsetMs) =>
            offbeatErrorMs + userOffsetMs + OffsetRecommendation.WINDOWS_PLATFORM_OFFSET_MS;

        [TestCase(23)]
        [TestCase(-12)]
        [TestCase(0)]
        public void TestLazerSettingZeroesLazersHitError(double offbeatErrorMs)
        {
            int setting = OffsetRecommendation.For(OsuClient.Lazer, offbeatErrorMs * ms);
            Assert.That(lazerHitError(offbeatErrorMs, setting), Is.EqualTo(0).Within(0.5));
        }

        [Test]
        public void TestLazerAgreesWithItsOwnSuggestion()
        {
            // lazer suggests: current offset − hit error. Playing at 0 with an Offbeat error of +23 ms, lazer sees +38 ms and
            // suggests −38: the same as Offbeat recommends.
            double seenByLazer = lazerHitError(23, userOffsetMs: 0);
            Assert.That(OffsetRecommendation.For(OsuClient.Lazer, 23 * ms), Is.EqualTo((int)(0 - seenByLazer)));
        }

        [Test]
        public void TestStableLatePlayerGetsNegativeUniversalOffset()
        {
            // osu! wiki: negative universal offset moves gameplay elements later, which is what a late tapper needs.
            Assert.That(OffsetRecommendation.For(OsuClient.Stable, +23 * ms), Is.EqualTo(-38));
        }

        [Test]
        public void TestStableMatchesLazer()
        {
            // lazer's correction exists to match stable's timing (see remarks): the same number for both.
            foreach (double e in new[] { -40.0, -3, 0, 7, 55 })
                Assert.That(OffsetRecommendation.For(OsuClient.Stable, e * ms), Is.EqualTo(OffsetRecommendation.For(OsuClient.Lazer, e * ms)));
        }

        [TestCase(OsuClient.Stable)]
        [TestCase(OsuClient.Lazer)]
        public void TestRoundsHalfAwayFromZero(OsuClient client)
        {
            Assert.That(OffsetRecommendation.For(client, 12.5 * ms), Is.EqualTo(-28));
            Assert.That(OffsetRecommendation.For(client, -27.5 * ms), Is.EqualTo(13));
        }

        [TestCase(OsuClient.Stable)]
        [TestCase(OsuClient.Lazer)]
        public void TestClampedToASaneRange(OsuClient client)
        {
            Assert.That(OffsetRecommendation.For(client, 450 * ms), Is.EqualTo(-OffsetRecommendation.LIMIT_MS));
        }

        [Test]
        public void TestReliability()
        {
            const double beat = 500 * ms; // 120 BPM
            Assert.That(OffsetRecommendation.IsReliable(40 * ms, beat), Is.True);
            Assert.That(OffsetRecommendation.IsReliable(-140 * ms, beat), Is.True);
            Assert.That(OffsetRecommendation.IsReliable(160 * ms, beat), Is.False, "near half a beat: may be a beat further");
            Assert.That(OffsetRecommendation.IsReliable(-100 * ms, 300 * ms), Is.False, "200 BPM: −100 ms may really be +200");
        }

        [Test]
        public void TestRejectsNonFinite()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => OffsetRecommendation.For(OsuClient.Stable, double.NaN));
        }
    }
}
