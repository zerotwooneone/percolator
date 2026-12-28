namespace Percolator.Infrastructure.Postgres.Tests.Options;

using System;
using Npgsql;
using Percolator.Infrastructure.Postgres;

/// <summary>
/// Tier-1 pure-unit coverage for the options gate (§4.2 Options gate): TLS
/// enforcement, loopback-only insecure opt-in, bounds, credential redaction.
/// No server, no Docker.
/// </summary>
[TestFixture]
public sealed class PostgresRelayStorageOptionsTests
{
    private static PostgresRelayStorageOptions Valid() => new()
    {
        Host = "db.internal",
        Port = 5432,
        Database = "relay",
        Username = "svc",
        Password = "s3cret",
    };

    [Test]
    public void Validate_HappyPath_Passes()
    {
        Assert.DoesNotThrow(() => Valid().Validate());
    }

    [Test]
    public void Validate_SslModeDisable_Rejected()
    {
        var o = Valid();
        o.SslMode = SslMode.Disable;
        Assert.Throws<InvalidOperationException>(() => o.Validate());
    }

    [Test]
    public void Validate_InsecureLoopbackOptIn_NonLoopbackHost_FailsClosed()
    {
        var o = Valid();
        o.SslMode = SslMode.Disable;
        o.AllowInsecureLoopback = true;
        o.Host = "db.internal";
        Assert.Throws<InvalidOperationException>(() => o.Validate());
    }

    [TestCase("127.0.0.1")]
    [TestCase("::1")]
    [TestCase("localhost")]
    [TestCase("LOCALHOST")]
    public void Validate_InsecureLoopbackOptIn_LoopbackHost_Passes(string host)
    {
        var o = Valid();
        o.SslMode = SslMode.Disable;
        o.AllowInsecureLoopback = true;
        o.Host = host;
        Assert.DoesNotThrow(() => o.Validate());
    }

    [TestCase("")]
    [TestCase("   ")]
    public void Validate_EmptyHost_Throws(string host)
    {
        var o = Valid();
        o.Host = host;
        Assert.Throws<InvalidOperationException>(() => o.Validate());
    }

    [Test]
    public void Validate_EmptyDatabase_Throws()
    {
        var o = Valid();
        o.Database = "";
        Assert.Throws<InvalidOperationException>(() => o.Validate());
    }

    [Test]
    public void Validate_EmptyUsername_Throws()
    {
        var o = Valid();
        o.Username = "";
        Assert.Throws<InvalidOperationException>(() => o.Validate());
    }

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(65536)]
    public void Validate_PortOutOfRange_Throws(int port)
    {
        var o = Valid();
        o.Port = port;
        Assert.Throws<InvalidOperationException>(() => o.Validate());
    }

    [Test]
    public void Validate_NonPositivePoolOrTimeouts_Throw()
    {
        var o = Valid();
        o.MaxPoolSize = 0;
        Assert.Throws<InvalidOperationException>(() => o.Validate());

        o = Valid();
        o.CommandTimeout = TimeSpan.Zero;
        Assert.Throws<InvalidOperationException>(() => o.Validate());

        o = Valid();
        o.ConnectTimeout = TimeSpan.FromSeconds(-1);
        Assert.Throws<InvalidOperationException>(() => o.Validate());
    }

    [Test]
    public void ToString_NeverEmitsPassword()
    {
        var o = Valid();
        var text = o.ToString();
        text.Should().NotContain("s3cret");
        text.Should().NotContain("Password");
        text.Should().Contain("db.internal");
        text.Should().Contain("svc");
    }

    [Test]
    public void BuildConnectionString_ContainsExpectedParameters()
    {
        var o = Valid();
        var cs = o.BuildConnectionString();
        cs.Should().Contain("Host=db.internal");
        cs.Should().Contain("Database=relay");
        cs.Should().ContainEquivalentOf("SSL Mode=Require");
    }

    [Test]
    public void BuildConnectionString_InvalidOptions_Throws()
    {
        var o = Valid();
        o.Username = "";
        Assert.Throws<InvalidOperationException>(() => o.BuildConnectionString());
    }
}
