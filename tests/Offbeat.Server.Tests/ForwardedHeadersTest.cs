using System.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public class ForwardedHeadersTest
    {
        private const string unreachable = "Host=127.0.0.1;Port=1;Timeout=1;Database=none;Username=none;Password=none";

        private static ForwardedHeadersOptions options(params string[] proxies)
        {
            var app = Program.Build(new[] { $"--Offbeat:Database={unreachable}", "--Offbeat:MigrateOnStart=false" }
                                        .Concat(proxies.Select((p, i) => $"--Offbeat:TrustedProxies:{i}={p}")).ToArray());
            return app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        }

        [Test]
        public void TestNoProxyMeansNobodysHeaders()
        {
            Assert.That(options().ForwardedHeaders, Is.EqualTo(ForwardedHeaders.None), "rather than everybody's");
        }

        [Test]
        public void TestProxiesAndNetworks()
        {
            var o = options("172.30.0.1", "10.0.0.0/8");
            Assert.That(o.ForwardedHeaders, Is.EqualTo(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto));
            Assert.That(o.KnownProxies.Select(p => p.ToString()), Is.EqualTo(new[] { "172.30.0.1" }));
            Assert.That(o.KnownIPNetworks.Select(n => n.ToString()), Is.EqualTo(new[] { "10.0.0.0/8" }));
        }
    }
}
