namespace Percolator.Infrastructure.Tests.Security;

using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Hosting;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Security;

/// <summary>
/// Port-conformance coverage for <see cref="ConfigFileRelayServerSecretParamsProvider"/>:
/// the shared Application-side <see cref="IServerSecretParamsProvider"/> port must be
/// satisfiable by the same config-file adapter (T2B).
/// </summary>
[TestFixture]
public sealed class ConfigFileRelayServerSecretParamsProviderPortTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "perc-relay-params-port-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Test]
    public void Provider_IsAssignableToApplicationPort()
    {
        typeof(ConfigFileRelayServerSecretParamsProvider)
            .Should().BeAssignableTo<IServerSecretParamsProvider>();
    }

    [Test]
    public async Task GetOrCreateAsync_ThroughApplicationPort_ServesConfiguredParams()
    {
        var paramsBytes = new ZkgroupCryptographyService().GenerateServerSecretParams().Span.ToArray();
        var path = Path.Combine(_dir, "server-secret-params.bin");
        await File.WriteAllBytesAsync(path, paramsBytes);

        IServerSecretParamsProvider provider = new ConfigFileRelayServerSecretParamsProvider(
            new RelaySecretsOptions { ServerSecretParamsFile = path });

        var served = await provider.GetOrCreateAsync(PublicIdentityId.New());

        served.Span.ToArray().Should().Equal(paramsBytes);
    }
}
