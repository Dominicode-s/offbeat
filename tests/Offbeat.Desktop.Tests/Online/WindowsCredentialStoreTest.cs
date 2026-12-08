using System;
using System.Runtime.Versioning;
using NUnit.Framework;
using Offbeat.Desktop.Online;

namespace Offbeat.Desktop.Tests.Online
{
    [TestFixture]
    [SupportedOSPlatform("windows")]
    public class WindowsCredentialStoreTest
    {
        [Test]
        public void TestRoundTrip()
        {
            if (!OperatingSystem.IsWindows())
                Assert.Ignore("Windows only.");

            // A throwaway credential, removed again whatever happens.
            string key = $"Offbeat test {Guid.NewGuid():N}";
            var store = new WindowsCredentialStore();

            try
            {
                Assert.That(store.Read(key), Is.Null);
                store.Write(key, "sëcret-tøken");
                Assert.That(store.Read(key), Is.EqualTo("sëcret-tøken"));
                store.Write(key, "replaced");
                Assert.That(store.Read(key), Is.EqualTo("replaced"));
            }
            finally
            {
                store.Delete(key);
            }

            Assert.That(store.Read(key), Is.Null);
            Assert.DoesNotThrow(() => store.Delete(key), "deleting what isn't there is fine");
        }
    }
}
