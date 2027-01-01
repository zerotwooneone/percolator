namespace Percolator.Application.Tests.Hosting;

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class RelayIdentityStepTests
{
    private static readonly IdentityKey LiveKey = MakeKey(0x01);
    private static readonly PublicIdentityId LiveIdentityId = RelayRegistration.DeriveRelayIdentityId(LiveKey);
    private static readonly PublicIdentityId OtherIdentityId = PublicIdentityId.New();

    private static IdentityKey MakeKey(byte seed)
    {
        var bytes = new byte[32];
        bytes[0] = seed;
        return IdentityKey.FromSpan(bytes);
    }

    private static RecordingSigningKeyProvider Keys(IdentityKey key, PublicIdentityId id) =>
        new(id, key, new List<string>());

    [Test]
    public async Task Verify_WhenPinnedMatch_SucceedsWithDerivedIdentity()
    {
        var result = await VerifyRelayIdentity.VerifyAsync(
            Keys(LiveKey, LiveIdentityId),
            LiveIdentityId,
            new RelayIdentityPin.Pinned(LiveIdentityId));

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(LiveIdentityId);
    }

    [Test]
    public async Task Verify_WhenPinnedMismatch_FailsClosed()
    {
        var result = await VerifyRelayIdentity.VerifyAsync(
            Keys(LiveKey, LiveIdentityId),
            LiveIdentityId,
            new RelayIdentityPin.Pinned(OtherIdentityId));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.IdentityMismatch);
    }

    [Test]
    public async Task Verify_WhenUnpinned_SucceedsWithDerivedIdentity()
    {
        var result = await VerifyRelayIdentity.VerifyAsync(
            Keys(LiveKey, LiveIdentityId),
            LiveIdentityId,
            new RelayIdentityPin.Unpinned());

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(LiveIdentityId);
    }

    [Test]
    public async Task Verify_WhenProviderHasNoKeyForComposedIdentity_Fails()
    {
        var result = await VerifyRelayIdentity.VerifyAsync(
            Keys(LiveKey, OtherIdentityId),
            LiveIdentityId,
            new RelayIdentityPin.Unpinned());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.IdentityMismatch);
    }

    [Test]
    public async Task Verify_WhenKeyReDerivesToDifferentIdentity_Fails()
    {
        // The provider serves a key under the composed id that does not canonically match.
        var result = await VerifyRelayIdentity.VerifyAsync(
            Keys(MakeKey(0x02), LiveIdentityId),
            LiveIdentityId,
            new RelayIdentityPin.Unpinned());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.IdentityMismatch);
    }

    [Test]
    public async Task ResolveStep_OnSuccess_LoadsSecretParamsForDerivedIdentity()
    {
        var secretParams = new RecordingServerSecretParamsProvider(new List<string>());
        var step = new ResolveRelayIdentityStep(
            Keys(LiveKey, LiveIdentityId),
            secretParams,
            LiveIdentityId,
            new RelayIdentityPin.Unpinned());

        var result = await step.ExecuteAsync(new RelayLifecycleContext());

        result.IsSuccess.Should().BeTrue();
        secretParams.CallCount.Should().Be(1);
        secretParams.LastRelayIdentityId.Should().Be(LiveIdentityId);
    }

    [Test]
    public async Task ResolveStep_WhenSecretParamsUnreadable_FailsWithSecretParamsInvalid()
    {
        var secretParams = new RecordingServerSecretParamsProvider(new List<string>())
        {
            Fault = new InvalidOperationException("corrupt params file"),
        };
        var step = new ResolveRelayIdentityStep(
            Keys(LiveKey, LiveIdentityId),
            secretParams,
            LiveIdentityId,
            new RelayIdentityPin.Unpinned());

        var result = await step.ExecuteAsync(new RelayLifecycleContext());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.SecretParamsInvalid);
    }

    [Test]
    public async Task ResolveStep_WhenPinMismatches_FailsAndNeverQueriesSecretParams()
    {
        var secretParams = new RecordingServerSecretParamsProvider(new List<string>());
        var step = new ResolveRelayIdentityStep(
            Keys(LiveKey, LiveIdentityId),
            secretParams,
            LiveIdentityId,
            new RelayIdentityPin.Pinned(OtherIdentityId));

        var result = await step.ExecuteAsync(new RelayLifecycleContext());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.IdentityMismatch);
        secretParams.CallCount.Should().Be(0);
    }

    [Test]
    public async Task Startup_WhenIdentityPinMismatches_TransportNeverStarts()
    {
        var log = new List<string>();
        var secretParams = new RecordingServerSecretParamsProvider(log);
        var stun = new RecordingStunPort(log);
        var transport = new RecordingTransportServer(log);

        IRelayLifecycleStep[] steps =
        [
            new ResolveRelayIdentityStep(
                new RecordingSigningKeyProvider(LiveIdentityId, LiveKey, log),
                secretParams,
                LiveIdentityId,
                new RelayIdentityPin.Pinned(OtherIdentityId)),
            new StartStunResponderStep(stun),
            new StartTransportStep(transport, IPAddress.Loopback, null),
        ];

        var result = await new RelayStartupWorkflow(steps, NullLogger<RelayStartupWorkflow>.Instance).RunAsync(new RelayLifecycleContext());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.IdentityMismatch);
        stun.StartCallCount.Should().Be(0);
        transport.StartCallCount.Should().Be(0);
        secretParams.CallCount.Should().Be(0);
    }
}
