using System;
using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Relay.Adapters.Cli;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Cli;

[TestFixture]
public sealed class ExitCodeMapperTests
{
    [Test]
    public void Map_WithSuccess_ReturnsZero()
    {
        ExitCodeMapper.Map(DomainResult.Success()).Should().Be((int)HostExitCode.Success);
    }

    // The closed table: every RelayHostErrorCodes + RelayLifecycleErrorCodes
    // member maps to its documented HostExitCode — asserted by code, never
    // by description.
    [TestCase(RelayHostErrorCodes.UsageError, "UsageError")]
    [TestCase(RelayHostErrorCodes.ConfigMissing, "ConfigurationError")]
    [TestCase(RelayHostErrorCodes.ConfigInvalid, "ConfigurationError")]
    [TestCase(RelayHostErrorCodes.SecretFileUnreadable, "SecretLoadError")]
    [TestCase(RelayHostErrorCodes.DbUnreachable, "DatabaseUnreachable")]
    [TestCase(RelayHostErrorCodes.StartupFailed, "StartupFailed")]
    [TestCase(RelayLifecycleErrorCodes.StartupFailed, "StartupFailed")]
    [TestCase(RelayLifecycleErrorCodes.IdentityMismatch, "StartupFailed")]
    [TestCase(RelayLifecycleErrorCodes.SecretParamsInvalid, "SecretLoadError")]
    public void Map_WithKnownCode_ReturnsItsHostExitCode(string code, string expectedName)
    {
        var result = DomainResult.Failure(new DomainError(code, "unasserted description"));

        ExitCodeMapper.Map(result).Should().Be((int)Enum.Parse<HostExitCode>(expectedName));
    }

    [TestCase("UNRECOGNIZED_CODE")]
    [TestCase("SOMEONE_ELSES_ERROR")]
    public void Map_WithUnknownCode_ReturnsStartupFailed(string code)
    {
        var result = DomainResult.Failure(new DomainError(code, "unasserted description"));

        ExitCodeMapper.Map(result).Should().Be((int)HostExitCode.StartupFailed);
    }

    [Test]
    public void Map_OfFailedTypedResult_MapsItsErrorCode()
    {
        var result = DomainResult<int>.Failure(new DomainError(RelayHostErrorCodes.UsageError, "bad argv"));

        ExitCodeMapper.Map(result).Should().Be((int)HostExitCode.UsageError);
    }
}
