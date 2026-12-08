using NUnit.Framework;
using Offbeat.Game.Audio;
using Offbeat.Game.Store;

namespace Offbeat.Game.Tests.Audio
{
    [TestFixture]
    public class AudioOutputIdentityTest
    {
        private static readonly OutputDevice bass_default = new OutputDevice("Default", null, true, false);
        private static OutputDevice speakers(bool isDefault = true, bool enabled = true) => new OutputDevice("Speakers", "{s}", enabled, isDefault);
        private static OutputDevice headphones(bool isDefault = false, bool enabled = true) => new OutputDevice("Headphones", "{h}", enabled, isDefault);

        [TestCase(null)]
        [TestCase("")]
        [TestCase("Default")]
        public void TestDefaultSelectionResolvesToTheRealDevice(string? selected)
        {
            var playing = AudioOutputIdentity.Resolve(selected, new[] { bass_default, speakers(), headphones() });
            Assert.That(playing, Is.EqualTo(new AudioDeviceIdentity("{s}", "Speakers")));
        }

        [Test]
        public void TestFollowsTheSystemDefaultChanging()
        {
            var before = AudioOutputIdentity.Resolve(null, new[] { bass_default, speakers(isDefault: true), headphones(isDefault: false) });
            var after = AudioOutputIdentity.Resolve(null, new[] { bass_default, speakers(isDefault: false), headphones(isDefault: true) });

            Assert.That(before!.Name, Is.EqualTo("Speakers"));
            Assert.That(after!.Name, Is.EqualTo("Headphones"));
            Assert.That(ProfileStore.NeedsRetest(result(before), after), Is.True);
        }

        [Test]
        public void TestNamedDevice()
        {
            var playing = AudioOutputIdentity.Resolve("Headphones", new[] { bass_default, speakers(), headphones() });
            Assert.That(playing!.Name, Is.EqualTo("Headphones"));
        }

        [Test]
        public void TestUnpluggedNamedDeviceFallsBackToTheDefault()
        {
            // The framework and the metronome both fall back to the default: so is what the player hears.
            Assert.That(AudioOutputIdentity.Resolve("Headphones", new[] { bass_default, speakers(), headphones(enabled: false) })!.Name, Is.EqualTo("Speakers"));
            Assert.That(AudioOutputIdentity.Resolve("Headphones", new[] { bass_default, speakers() })!.Name, Is.EqualTo("Speakers"));
        }

        [Test]
        public void TestDisabledDefaultIsUnknown()
        {
            Assert.That(AudioOutputIdentity.Resolve(null, new[] { bass_default, speakers(enabled: false) }), Is.Null);
            Assert.That(AudioOutputIdentity.Resolve(null, new[] { bass_default }), Is.Null);
        }

        [Test]
        public void TestMissingEndpointIdKeepsTheName()
        {
            var playing = AudioOutputIdentity.Resolve(null, new[] { new OutputDevice("Speakers", "", true, true) });
            Assert.That(playing, Is.EqualTo(new AudioDeviceIdentity(null, "Speakers")));
        }

        private static OffsetResult result(AudioDeviceIdentity device) =>
            new OffsetResult(1, 1, System.DateTimeOffset.UnixEpoch, Core.Scoring.OffsetTestMode.Audio, 120, 0, 0, 0, 0, 0, 48, 50, true, -15, -15, device);
    }
}
