using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Application.Tests.Delivery;

[TestFixture]
public sealed class MismatchedDeviceHealerTests
{
    private sealed class RecordingAnonymousPreKeyClient : IRelayAnonymousPreKeyClient
    {
        public GroupSendFullTokenBytes? LastGroupSendToken { get; private set; }
        public PreKeyBundle? BundleToReturn { get; set; }

        public Task<DomainResult<PreKeyBundle>> FetchPreKeyBundleAnonymousAsync(
            RelayEndpoint endpoint,
            PublicIdentityId targetIdentityId,
            DeviceId? deviceId,
            DeliveryToken? unidentifiedAccessKey,
            GroupSendFullTokenBytes? singleMemberGroupSendToken,
            CancellationToken ct = default)
        {
            LastGroupSendToken = singleMemberGroupSendToken;
            return Task.FromResult(BundleToReturn != null
                ? DomainResult<PreKeyBundle>.Success(BundleToReturn)
                : DomainResult<PreKeyBundle>.Failure(new DomainError("NOT_FOUND", "No bundle.")));
        }
    }

    private sealed class TokenIssuingZkProofEngine : IZkProofEngine
    {
        public GroupSendFullTokenBytes TokenToIssue { get; } = GroupSendFullTokenBytes.FromSpan(new byte[32]);

        public DomainResult<AuthCredentialBytes> ReceiveAuthCredential(AuthCredentialResponseBytes response, PublicIdentityId ownerId, ulong redemptionTimeEpochSeconds, ServerPublicParamsBytes serverPublicParams)
            => DomainResult<AuthCredentialBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));
        public ZkPresentationBytes PresentAuthCredential(AuthCredentialBytes credential, ServerPublicParamsBytes serverPublicParams, GroupMasterKey masterKey)
            => throw new NotSupportedException();
        public DomainResult<UuidCiphertextBytes> EncryptUuid(PublicIdentityId identityId, GroupMasterKey masterKey)
            => DomainResult<UuidCiphertextBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));
        public DomainResult<PublicIdentityId> DecryptUuid(UuidCiphertextBytes ciphertext, GroupMasterKey masterKey)
            => DomainResult<PublicIdentityId>.Failure(new DomainError("UNSUPPORTED", "Stub"));
        public DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(GroupSendEndorsementsResponseBytes response, IReadOnlyList<PublicIdentityId> activeMemberIds, DateTimeOffset nowUtc, GroupMasterKey masterKey, ServerPublicParamsBytes serverPublicParams)
            => DomainResult<IReadOnlyList<GroupSendEndorsementBytes>>.Failure(new DomainError("UNSUPPORTED", "Stub"));
        public DomainResult<ulong> GetGroupSendEndorsementsExpiration(GroupSendEndorsementsResponseBytes response)
            => DomainResult<ulong>.Failure(new DomainError("UNSUPPORTED", "Stub"));
        public DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(IReadOnlyList<GroupSendEndorsementBytes> endorsements)
            => DomainResult<GroupSendEndorsementBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));
        public DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(GroupSendEndorsementBytes combined, GroupSendEndorsementBytes toRemove)
            => DomainResult<GroupSendEndorsementBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));
        public DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(GroupSendEndorsementBytes endorsement, GroupMasterKey masterKey, ulong expirationEpochSeconds)
            => DomainResult<GroupSendFullTokenBytes>.Success(TokenToIssue);
    }

    [Test]
    public async Task HealAsync_NonContactGroupCoMember_UsesGroupSendFullTokenAndPersistedIdentityKey()
    {
        var crypto = new ApplicationTestCryptoEngine();
        var time = new TestDateTimeProvider();
        var ownerId = PublicIdentityId.New();
        var targetId = PublicIdentityId.New();
        var groupId = ChannelId.New();
        var endpoint = RelayEndpoint.Parse("percolator://relay.example.com");

        var (targetPriv, targetPub) = crypto.GenerateEphemeralKeyPair();
        var targetIk = IdentityKey.FromSpan(targetPub.Span);
        var (_, spkPub) = crypto.GenerateEphemeralKeyPair();
        var spkSig = DeviceLinkProof.FromBytes(crypto.SignEd25519(targetPriv.Span, spkPub.Span));
        var (pqPriv, pqPub) = crypto.GeneratePqPreKeyPair();
        pqPriv.Dispose();
        var pqSig = DeviceLinkProof.FromBytes(crypto.SignEd25519(targetPriv.Span, pqPub.Span));
        targetPriv.Dispose();

        var relayIdentityId = PublicIdentityId.New();
        var deviceStore = new InMemoryPeerDeviceRegistrationStore();
        var pinStore = new InMemoryPeerIdentityKeyPinStore();
        await pinStore.VerifyOrPinAsync(ownerId, targetId, targetIk, time.UtcNow);

        var endorsementStore = new InMemoryGroupSendEndorsementStore();
        endorsementStore.Set(
            groupId,
            ownerId,
            new GroupSendEndorsementCacheEntry(
                new Dictionary<PublicIdentityId, GroupSendEndorsementBytes> { [targetId] = GroupSendEndorsementBytes.FromSpan(new byte[32]) },
                (ulong)time.UtcNow.AddHours(1).ToUnixTimeSeconds()));

        var credsRepo = new InMemoryGroupCredentialsRepository();
        await credsRepo.SaveAsync(new GroupCredentials(groupId, GroupMasterKey.FromSpan(new byte[32]), ZkGroupPublicParams.FromSpan(new byte[32])));

        var zk = new TokenIssuingZkProofEngine();
        var coordinator = new GroupSendEndorsementCoordinator(endorsementStore, zk, credsRepo, new InMemoryChannelRepository(), time);
        var preKeyClient = new RecordingAnonymousPreKeyClient
        {
            BundleToReturn = new PreKeyBundle(
                new DeviceId(2),
                new RegistrationId(555u),
                targetIk,
                spkPub,
                spkSig,
                SignedPreKeyId.First,
                new PqPreKeyId(1u),
                pqPub,
                pqSig)
        };

        var healer = new MismatchedDeviceHealer(
            deviceStore,
            new InMemoryRatchetSessionRepository(),
            new InMemoryPeerContactRepository(), // zero 1:1 contact!
            new InMemoryPeerMailboxRoutingRepository(), // zero 1:1 UAK!
            preKeyClient,
            coordinator,
            new FakeHandshakeService(),
            crypto,
            new FakeLocalDeviceContext(DeviceId.Primary),
            time,
            pinStore,
            new NoOpChannelLockService(),
            NullLogger<MismatchedDeviceHealer>.Instance);

        var mismatch = new MismatchedDeviceSet(targetId, new[] { new DeviceId(2) }, Array.Empty<DeviceId>(), Array.Empty<DeviceId>());
        await healer.HealAsync(ownerId, mismatch, endpoint, relayIdentityId, groupChannelId: groupId);

        preKeyClient.LastGroupSendToken.Should().NotBeNull();
        var map = await deviceStore.GetDeviceMapAsync(ownerId, targetId, relayIdentityId);
        map.Should().ContainKey(new DeviceId(2));
        map[new DeviceId(2)].Should().Be(new RegistrationId(555u));
    }
}
