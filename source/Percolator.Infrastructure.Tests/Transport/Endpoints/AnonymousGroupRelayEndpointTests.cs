using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Serialization;
using Percolator.Infrastructure.Transport.Endpoints;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Tests.Transport.Endpoints;

[TestFixture]
public class AnonymousGroupRelayEndpointTests
{
    private sealed class InMemoryRelayLedgerRepo : IRelayLedgerRepository
    {
        private readonly Dictionary<ChannelId, RelayGroupLedger> _store = [];
        public Task<RelayGroupLedger?> GetByChannelIdAsync(ChannelId channelId, CancellationToken ct = default) =>
            Task.FromResult(_store.TryGetValue(channelId, out var l) ? l : null);
        public Task<IReadOnlyList<RelayGroupLedger>> GetAllForRelayAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RelayGroupLedger>>(_store.Values.Where(l => l.RelayIdentityId == relayIdentityId).ToList());
        public Task<DomainResult> SaveAsync(RelayGroupLedger ledger, CancellationToken ct = default)
        {
            _store[ledger.ChannelId] = ledger;
            return Task.FromResult(DomainResult.Success());
        }
    }

    private sealed class StubVerifier : IZkGroupVerifier
    {
        public DomainResult<UuidCiphertextBytes> VerifyPresentation(
            ZkPresentationBytes presentation, ServerSecretParamsBytes serverSecretParams, ZkGroupPublicParams groupPublicParams, DateTimeOffset utcNow) =>
            presentation.Length >= 65
                ? DomainResult<UuidCiphertextBytes>.Success(UuidCiphertextBytes.FromSpan(presentation.Span[..65]))
                : DomainResult<UuidCiphertextBytes>.Failure(new DomainError("INVALID_ZK_PROOF", "short"));
        public ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow) => 1000;
        public DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
            ServerSecretParamsBytes serverSecretParams, IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts, ulong expirationEpochSeconds) =>
            DomainResult<GroupSendEndorsementsResponseBytes>.Success(GroupSendEndorsementsResponseBytes.FromSpan(new byte[32]));
        public bool VerifyGroupSendFullToken(
            GroupSendFullTokenBytes fullToken, IReadOnlyList<PublicIdentityId> recipientAcis, DateTimeOffset utcNow, ServerSecretParamsBytes serverSecretParams) => true;
    }

    private sealed class StubServerSecretProvider : IRelayServerSecretParamsProvider
    {
        private readonly ServerSecretParamsBytes _bytes = ServerSecretParamsBytes.FromSpan(new byte[64]);
        public Task<ServerSecretParamsBytes> GetOrCreateAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) => Task.FromResult(_bytes);
        public Task<ServerPublicParamsBytes> GetPublicParamsAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
            Task.FromResult(ServerPublicParamsBytes.FromSpan(new byte[64]));
    }

    private sealed class StubKeyStore : Domain.Identities.Ports.IRelaySigningKeyProvider
    {
        private readonly byte[] _priv;
        public IdentityKey Pub { get; }
        public StubKeyStore(SignalCryptoEngine engine)
        {
            var (p, pub) = engine.GenerateEphemeralKeyPair();
            _priv = p.Span.ToArray();
            p.Zeroize();
            Pub = IdentityKey.FromSpan(pub.Span);
        }
        public Task<EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId id, CancellationToken ct = default) =>
            Task.FromResult<EphemeralPrivateKey?>(EphemeralPrivateKey.FromSpan(_priv));
        public Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId id, CancellationToken ct = default) => Task.FromResult<IdentityKey?>(Pub);
    }

    private sealed class StubTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private static ByteString Proof(byte seed) => ByteString.CopyFrom(Enumerable.Repeat(seed, 65).ToArray());

    private sealed class StubServerCallContext : ServerCallContext
    {
        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "127.0.0.1";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(5);
        protected override Metadata RequestHeadersCore => [];
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore => [];
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(null, []);
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotImplementedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    private static ServerCallContext CreateCallContext() => new StubServerCallContext();

    [Test]
    public async Task CreateCommitAndFetch_StructuredDeltasAndRelayNotarySignature_WorkEndToEnd()
    {
        var crypto = new SignalCryptoEngine(new CryptographyOptions());
        var codec = new ProtobufGroupWireCodec(crypto);
        var keyStore = new StubKeyStore(crypto);
        var endpoint = new AnonymousGroupRelayEndpoint(
            new InMemoryRelayLedgerRepo(),
            new StubVerifier(),
            codec,
            keyStore,
            crypto,
            new StubTimeProvider(),
            new StubServerSecretProvider(),
            new RelayHostingPolicyHolder(),
            PublicIdentityId.New());

        var channelId = ChannelId.New();
        var convBytes = ByteString.CopyFrom(channelId.ToByteArray());

        var createResp = await endpoint.CreateGroup(new CreateGroupRequest
        {
            ConversationId = convBytes,
            ZkPublicParams = ByteString.CopyFrom(new byte[64]),
            ZkPresentationProof = Proof(1),
            EncryptedTitle = ByteString.CopyFrom(new byte[284]),
            EncryptedDisappearingTimer = ByteString.CopyFrom(new byte[33]),
            InitialPendingMembers = { new GenesisPendingMemberProto { UuidCiphertext = Proof(2), Role = (int)ChannelRole.Member } }
        }, CreateCallContext());
        createResp.Created.Should().BeTrue();

        var promoteResp = await endpoint.CommitRosterMutation(new CommitRosterMutationRequest
        {
            ConversationId = convBytes,
            BaseEpoch = 0,
            ZkPresentationProof = Proof(2),
            MutationAction = GroupMutationAction.PromotePendingMember
        }, CreateCallContext());
        promoteResp.Committed.Should().BeTrue();
        promoteResp.NewRevision.Should().Be(1);

        var signed = SignedGroupChangeBytes.FromSpan(new Infrastructure.Serialization.GroupWire.GroupChange
        {
            Actions = promoteResp.ChangeActions,
            ServerSignature = promoteResp.ServerSignature
        }.ToByteArray());
        var verified = codec.VerifyAndDeserializeSignedChangeActions(signed, channelId, keyStore.Pub, crypto);
        verified.IsSuccess.Should().BeTrue();
        verified.Value!.MutationKind.Should().Be(GroupLedgerMutationKind.PromotePending);
        verified.Value.NewRole.Should().Be(ChannelRole.Member);

        var state = await endpoint.FetchGroupState(new FetchGroupStateRequest
        {
            ConversationId = convBytes,
            ZkPresentationProof = Proof(1)
        }, CreateCallContext());
        state.ActiveMembers.Should().HaveCount(2);
    }

    [TestCase(GroupMutationAction.ModifyRole)]
    [TestCase(GroupMutationAction.ModifyTitle)]
    [TestCase(GroupMutationAction.DeleteMember)]
    public async Task CommitRosterMutation_WhenNonAdmin_ReturnsPermissionDenied(GroupMutationAction action)
    {
        var crypto = new SignalCryptoEngine(new CryptographyOptions());
        var codec = new ProtobufGroupWireCodec(crypto);
        var keyStore = new StubKeyStore(crypto);
        var ledgerRepo = new InMemoryRelayLedgerRepo();
        var endpoint = new AnonymousGroupRelayEndpoint(
            ledgerRepo, new StubVerifier(), codec, keyStore, crypto,
            new StubTimeProvider(), new StubServerSecretProvider(),
            new RelayHostingPolicyHolder(), PublicIdentityId.New());

        var channelId = ChannelId.New();
        var convBytes = ByteString.CopyFrom(channelId.ToByteArray());
        var memberCipher = ByteString.CopyFrom(Enumerable.Repeat((byte)2, 65).ToArray());

        await endpoint.CreateGroup(new CreateGroupRequest
        {
            ConversationId = convBytes,
            EncryptedTitle = ByteString.CopyFrom(new byte[284]),
            EncryptedDisappearingTimer = ByteString.CopyFrom(new byte[33]),
            ZkPublicParams = ByteString.CopyFrom(new byte[64]),
            ZkPresentationProof = Proof(1),
            InitialPendingMembers = { new GenesisPendingMemberProto { UuidCiphertext = memberCipher, Role = (int)ChannelRole.Member } }
        }, CreateCallContext());

        await endpoint.CommitRosterMutation(new CommitRosterMutationRequest
        {
            ConversationId = convBytes,
            BaseEpoch = 0,
            ZkPresentationProof = Proof(2),
            MutationAction = GroupMutationAction.PromotePendingMember
        }, CreateCallContext());

        var req = new CommitRosterMutationRequest
        {
            ConversationId = convBytes,
            BaseEpoch = 1,
            ZkPresentationProof = Proof(2),
            MutationAction = action
        };
        if (action == GroupMutationAction.ModifyTitle)
        {
            req.EncryptedField = ByteString.CopyFrom(new byte[284]);
        }
        else
        {
            req.TargetUuidCiphertext = ByteString.CopyFrom(Enumerable.Repeat((byte)1, 65).ToArray());
        }
        if (action == GroupMutationAction.ModifyRole)
        {
            // role is a required field for ModifyRole; set it so the request is
            // shape-valid and reaches the authorization check under test.
            req.Role = (int)ChannelRole.Admin;
        }

        Func<Task> act = () => endpoint.CommitRosterMutation(req, CreateCallContext());
        var ex = await act.Should().ThrowAsync<RpcException>();
        ex.Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
    }

    [Test]
    public async Task Endpoint_WhenOversizedTitleOrShortProof_RejectsPreCrypto()
    {
        var crypto = new SignalCryptoEngine(new CryptographyOptions());
        var codec = new ProtobufGroupWireCodec(crypto);
        var endpoint = new AnonymousGroupRelayEndpoint(
            new InMemoryRelayLedgerRepo(), new StubVerifier(), codec, new StubKeyStore(crypto), crypto,
            new StubTimeProvider(), new StubServerSecretProvider(),
            new RelayHostingPolicyHolder(), PublicIdentityId.New());

        var convBytes = ByteString.CopyFrom(ChannelId.New().ToByteArray());

        Func<Task> shortProofAct = () => endpoint.CreateGroup(new CreateGroupRequest
        {
            ConversationId = convBytes,
            EncryptedTitle = ByteString.CopyFrom(new byte[284]),
            EncryptedDisappearingTimer = ByteString.CopyFrom(new byte[33]),
            ZkPublicParams = ByteString.CopyFrom(new byte[64]),
            ZkPresentationProof = ByteString.CopyFrom(new byte[63])
        }, CreateCallContext());
        (await shortProofAct.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.PermissionDenied);

        Func<Task> oversizedTitleAct = () => endpoint.CreateGroup(new CreateGroupRequest
        {
            ConversationId = convBytes,
            EncryptedTitle = ByteString.CopyFrom(new byte[2077]),
            EncryptedDisappearingTimer = ByteString.CopyFrom(new byte[33]),
            ZkPublicParams = ByteString.CopyFrom(new byte[64]),
            ZkPresentationProof = Proof(1)
        }, CreateCallContext());
        (await oversizedTitleAct.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.ResourceExhausted);
    }

    [Test]
    public async Task Endpoint_WhenGroupsFeatureDisabled_DeniesAllRpcs()
    {
        var crypto = new SignalCryptoEngine(new CryptographyOptions());
        var codec = new ProtobufGroupWireCodec(crypto);
        var endpoint = new AnonymousGroupRelayEndpoint(
            new InMemoryRelayLedgerRepo(), new StubVerifier(), codec, new StubKeyStore(crypto), crypto,
            new StubTimeProvider(), new StubServerSecretProvider(),
            new RelayHostingPolicyHolder(new RelayHostingPolicy(enabledFeatures: RelayFeatureFlags.PreKeys)),
            PublicIdentityId.New());

        var convBytes = ByteString.CopyFrom(ChannelId.New().ToByteArray());

        Func<Task> createAct = () => endpoint.CreateGroup(new CreateGroupRequest(), CreateCallContext());
        (await createAct.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.PermissionDenied);

        Func<Task> fetchAct = () => endpoint.FetchGroupState(new FetchGroupStateRequest
        {
            ConversationId = convBytes
        }, CreateCallContext());
        (await fetchAct.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.PermissionDenied);

        Func<Task> commitAct = () => endpoint.CommitRosterMutation(new CommitRosterMutationRequest
        {
            ConversationId = convBytes
        }, CreateCallContext());
        (await commitAct.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
    }
}
