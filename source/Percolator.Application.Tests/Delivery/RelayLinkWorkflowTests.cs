using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Delivery;

[TestFixture]
public sealed class RelayLinkWorkflowTests
{
    private static readonly PublicIdentityId Owner = PublicIdentityId.New();
    private static readonly RelayEndpoint Endpoint = RelayEndpoint.Parse("10.0.217.7:5101");

    private static IdentityKey Key(byte seed) =>
        IdentityKey.FromBytes(Enumerable.Repeat(seed, 32).ToArray());

    [Test]
    public async Task Link_ExpectedKeyMismatchOnProbedKey_FailsBeforeRegistering()
    {
        var directory = new RecordingDirectory(entries: Array.Empty<RelayDirectoryEntry>());
        var provisioner = new RecordingProvisioner(probeResult: Key(0x0B));
        var sut = new RelayLinkWorkflow(directory, provisioner);

        var result = await sut.LinkAndBootstrapRemoteRelayAsync(
            Owner, DeviceId.Primary, Endpoint, expectedRelaySigningKey: Key(0x0A));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("RELAY_SIGNING_KEY_MISMATCH");
        directory.RegisterCalls.Should().Be(0,
            "a spoofed relay must not even be registered locally");
        directory.LinkCalls.Should().Be(0);
        provisioner.PublishCalls.Should().Be(0,
            "no account data may reach a relay whose proved key mismatched the invitation");
    }

    [Test]
    public async Task Link_ExpectedKeyMismatchOnPinnedKey_FailsClosedWithoutProbing()
    {
        var pinnedEntry = new RelayDirectoryEntry(
            PublicIdentityId.New(), "Relay", Endpoint, false,
            new List<PublicIdentityId>(), RelaySigningPublicKey: Key(0x0B));
        var directory = new RecordingDirectory(entries: new[] { pinnedEntry });
        var provisioner = new RecordingProvisioner(probeResult: Key(0x0B));
        var sut = new RelayLinkWorkflow(directory, provisioner);

        var result = await sut.LinkAndBootstrapRemoteRelayAsync(
            Owner, DeviceId.Primary, Endpoint, expectedRelaySigningKey: Key(0x0A));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("RELAY_SIGNING_KEY_MISMATCH");
        provisioner.ProbeCalls.Should().Be(0, "the pinned key fails fast — no probe needed");
        directory.LinkCalls.Should().Be(0);
    }

    [Test]
    public async Task Link_ExpectedKeyMatchesProbed_PassesGateToRegistration()
    {
        var directory = new RecordingDirectory(entries: Array.Empty<RelayDirectoryEntry>())
        {
            RegisterResult = DomainResult<RelayDirectoryEntry>.Failure(
                new DomainError("STOP", "gate passed — stopping the chain here"))
        };
        var provisioner = new RecordingProvisioner(probeResult: Key(0x0A));
        var sut = new RelayLinkWorkflow(directory, provisioner);

        var result = await sut.LinkAndBootstrapRemoteRelayAsync(
            Owner, DeviceId.Primary, Endpoint, expectedRelaySigningKey: Key(0x0A));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("STOP");
        directory.RegisterCalls.Should().Be(1,
            "a matching expected key must not block registration");
    }

    [Test]
    public async Task Link_NoExpectedKey_PreservesTofuPinning()
    {
        var directory = new RecordingDirectory(entries: Array.Empty<RelayDirectoryEntry>())
        {
            RegisterResult = DomainResult<RelayDirectoryEntry>.Failure(
                new DomainError("STOP", "gate passed"))
        };
        var provisioner = new RecordingProvisioner(probeResult: Key(0x0A));
        var sut = new RelayLinkWorkflow(directory, provisioner);

        var result = await sut.LinkAndBootstrapRemoteRelayAsync(Owner, DeviceId.Primary, Endpoint);

        result.Error!.Code.Should().Be("STOP");
        directory.RegisterCalls.Should().Be(1,
            "callers that pass no expectation keep the existing trust-on-first-use pinning");
    }

    private sealed class RecordingDirectory : IRelayDirectory
    {
        private readonly IReadOnlyList<RelayDirectoryEntry> _entries;
        public int RegisterCalls { get; private set; }
        public int LinkCalls { get; private set; }
        public DomainResult<RelayDirectoryEntry> RegisterResult { get; set; } =
            DomainResult<RelayDirectoryEntry>.Failure(new DomainError("UNEXPECTED", "register not stubbed"));

        public RecordingDirectory(IReadOnlyList<RelayDirectoryEntry> entries) => _entries = entries;

        public Task<IReadOnlyList<RelayDirectoryEntry>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult(_entries);

        public Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(
            RelayEndpoint endpoint, IdentityKey relaySigningPublicKey,
            CertificatePin? pinnedCertificate = null, CancellationToken ct = default)
        {
            RegisterCalls++;
            return Task.FromResult(RegisterResult);
        }

        public Task<DomainResult<RelayMailboxBinding>> LinkIdentityAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId,
            DrainToken? drainToken = null, CancellationToken ct = default)
        {
            LinkCalls++;
            return Task.FromResult(DomainResult<RelayMailboxBinding>.Failure(
                new DomainError("UNEXPECTED", "link not stubbed")));
        }

        public Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(
            string displayName, RelayEndpoint endpoint,
            IEnumerable<PublicIdentityId> initialLinkedOwnerIds, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DomainResult> UnlinkIdentityAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<DomainResult> SetMailboxBindingStatusAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId,
            RelayBindingStatus status, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<DomainResult<MailboxTokenTriad>> GetMailboxTokensAsync(
            PublicIdentityId ownerIdentityId, DeviceId deviceId, PublicIdentityId relayIdentityId,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<DomainResult> EnsureMailboxProvisionedAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<DomainResult> ProvisionLinkedMailboxesAsync(
            PublicIdentityId ownerIdentityId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DomainResult> UpdateLocalRelayHostEndpointAsync(
            PublicIdentityId relayIdentityId, RelayEndpoint endpoint, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingProvisioner : IRelayMailboxProvisioner
    {
        private readonly IdentityKey _probeResult;
        public int ProbeCalls { get; private set; }
        public int PublishCalls { get; private set; }

        public RecordingProvisioner(IdentityKey probeResult) => _probeResult = probeResult;

        public Task<DomainResult<IdentityKey>> ProbeRelayIdentityAsync(
            RelayEndpoint endpoint, CancellationToken ct = default)
        {
            ProbeCalls++;
            return Task.FromResult(DomainResult<IdentityKey>.Success(_probeResult));
        }

        public Task<DomainResult> PublishPreKeyBundleAsync(
            PublicIdentityId ownerIdentityId, DeviceId deviceId, RelayEndpoint endpoint,
            MailboxTokenTriad tokens, uint newOneTimePreKeyCount, uint newPqOneTimePreKeyCount,
            CancellationToken ct = default)
        {
            PublishCalls++;
            return Task.FromResult(DomainResult.Success());
        }

        public Task<DomainResult<MailboxProvisioningStatus>> ProvisionMailboxAsync(
            PublicIdentityId ownerIdentityId, PublicIdentityId relayIdentityId,
            RelayEndpoint endpoint, MailboxTokenTriad tokens, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DomainResult<RelayPreKeyStatus>> GetPreKeyStatusAsync(
            DeviceId deviceId, RelayEndpoint endpoint, MailboxTokenTriad tokens,
            CancellationToken ct = default) => throw new NotSupportedException();
    }
}
