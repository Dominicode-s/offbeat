using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public class EndpointsTest
    {
        /// <summary>Nothing listens on port 1: a database that's down.</summary>
        private const string unreachable = "Host=127.0.0.1;Port=1;Timeout=1;Database=none;Username=none;Password=none";

        [Test]
        public async Task TestHealthWhenTheDatabaseIsDown()
        {
            await using var server = new ServerFactory(unreachable);
            using var client = server.CreateClient();

            var response = await client.GetAsync("/healthz");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await response.Content.ReadFromJsonAsync<Health>(), Is.EqualTo(new Health("degraded", "unreachable")));
        }

        [Test]
        public async Task TestHealthWhenItsUp()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString);
            using var client = server.CreateClient();

            var response = await client.GetAsync("/healthz");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await response.Content.ReadFromJsonAsync<Health>(), Is.EqualTo(new Health("ok", "ok")));
        }

        [Test]
        public async Task TestVersion()
        {
            await using var server = new ServerFactory(unreachable);
            using var client = server.CreateClient();

            var version = await client.GetFromJsonAsync<VersionInfo>("/v1/version");
            Assert.That(version!.DrillSpecVersion, Is.EqualTo(DrillSpec.CURRENT_VERSION));
            Assert.That(version.DrillLogVersion, Is.EqualTo(DrillLog.FORMAT_VERSION));
            Assert.That(version.Server, Is.Not.Empty);
        }

        [Test]
        public void TestRefusesToStartWithoutADatabase()
        {
            using var server = new ServerFactory(string.Empty);
            Assert.Throws<OptionsValidationException>(() => _ = server.Services.GetRequiredService<IOptions<ServerOptions>>().Value);
        }
    }
}
