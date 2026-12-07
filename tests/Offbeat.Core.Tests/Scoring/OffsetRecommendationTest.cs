using System;
using NUnit.Framework;
using Offbeat.Core.Scoring;

namespace Offbeat.Core.Tests.Scoring
{
    /// <summary>
    /// Pins each client's sign convention. If one of these fails, the advice would push players the wrong way: check the
    /// sources in <see cref="OffsetRecommendation"/>'s remarks before changing an expectation.
    /// </summary>
    [TestFixture]
    public class OffsetRecommendationTest
    {
        private const double ms = 1e6;

        [Test]
        public void TestStableLatePlayerGetsNegativeUniversalOffset()
        {
            // osu! wiki: negative universal offset moves gameplay elements later, which is what a late tapper needs.
            Assert.That(OffsetRecommendation.For(OsuClient.Stable, +23 * ms), Is.EqualTo(-23));
        }

        [Test]
        public void TestStableEarlyPlayerGetsPositiveUniversalOffset()
        {
            Assert.That(OffsetRecommendation.For(OsuClient.Stable, -12 * ms), Is.EqualTo(12));
        }

        [Test]
        public void TestLazerMatchesItsOwnSuggestion()
        {
            // lazer: SuggestedGlobalAudioOffset = GlobalAudioOffset − hit error, from an offset of 0.
            double hitError = 17 * ms;
            double current = 0;
            Assert.That(OffsetRecommendation.For(OsuClient.Lazer, hitError), Is.EqualTo((int)(current - hitError / ms)));
        }

        [TestCase(OsuClient.Stable)]
        [TestCase(OsuClient.Lazer)]
        public void TestRoundsHalfAwayFromZero(OsuClient client)
        {
            Assert.That(OffsetRecommendation.For(client, 12.5 * ms), Is.EqualTo(-13));
            Assert.That(OffsetRecommendation.For(client, -12.5 * ms), Is.EqualTo(13));
            Assert.That(OffsetRecommendation.For(client, 12.4 * ms), Is.EqualTo(-12));
        }

        [TestCase(OsuClient.Stable)]
        [TestCase(OsuClient.Lazer)]
        public void TestClampedToASaneRange(OsuClient client)
        {
            Assert.That(OffsetRecommendation.For(client, 450 * ms), Is.EqualTo(-OffsetRecommendation.LIMIT_MS));
        }

        [Test]
        public void TestRejectsNonFinite()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => OffsetRecommendation.For(OsuClient.Stable, double.NaN));
        }
    }
}
