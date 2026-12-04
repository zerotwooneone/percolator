namespace Percolator.Infrastructure.Tests.Transport.Endpoints;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using NUnit.Framework;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Tests.Fakes;
using Percolator.Infrastructure.Transport.Endpoints;

[TestFixture]
public sealed class AnonymousGroupRelayEndpointTests
{
    private sealed class InMemoryLedgerRepo : IRelayLedgerRepository
    {
        private readonly ConcurrentDictionary<ChannelId, RelayGroupLedger> _ledgers = new();

        public Task<RelayGroupLedger?> GetByChannelIdAsync(ChannelId channelId, CancellationToken cancellationToken = default)
        {
            _ledgers.TryGetValue(channelId, out var ledger);
            return Task.FromResult(ledger);
        }

        public Task<IReadOnlyList<RelayGroupLedger>> GetAllForRelayAsync(Domain.Identities.PublicIdentityId relayIdentityId, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<RelayGroupLedger> list = _ledgers.Values.Where(l => l.RelayIdentityId == relayIdentityId).ToList();
            return Task.FromResult(list);
        }

        public Task SaveAsync(RelayGroupLedger ledger, CancellationToken cancellationToken = default)
        {
            _ledgers[ledger.ChannelId] = ledger;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(ChannelId channelId, CancellationToken cancellationToken = default)
        {
            _ledgers.TryRemove(channelId, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class TestZkGroupVerifier : IZkGroupVerifier
    {
        public bool ReturnValid { get; set; } = true;

        public bool VerifyMutationPresentation(
            EpochNumber epoch,
            ZkPresentationBytes presentation,
            ReadOnlySpan<byte> transcriptChallenge,
            ZkGroupPublicParams publicParams,
            EncryptedEntriesBlob currentRosterBlob,
            GroupLedgerMutationKind mutationKind)
        {
            return ReturnValid;
        }

        public bool VerifyMemberPresentation(
            EpochNumber epoch,
            ZkPresentationBytes presentation,
            ReadOnlySpan<byte> transcriptChallenge,
            ZkGroupPublicParams publicParams)
        {
            return ReturnValid;
        }
    }

    private sealed class FakeIdentityKeyStore : ILocalIdentityKeyStore
    {
        public Task<EphemeralPrivateKey?> GetIdentityPrivateKeyAsync(Domain.Identities.PublicIdentityId identityId, CancellationToken ct = default)
        {
            var keyBytes = new byte[32];
            keyBytes[0] = 1;
            return Task.FromResult<EphemeralPrivateKey?>(EphemeralPrivateKey.FromSpan(keyBytes));
        }

        public Task<IdentityKey?> GetIdentityPublicKeyAsync(Domain.Identities.PublicIdentityId identityId, CancellationToken ct = default)
        {
            return Task.FromResult<IdentityKey?>(null);
        }

        public Task<ProfileKey?> GetProfileKeyAsync(Domain.Identities.PublicIdentityId identityId, CancellationToken ct = default)
        {
            return Task.FromResult<ProfileKey?>(null);
        }

        public Task SaveIdentityKeysAsync(
            Domain.Identities.PublicIdentityId identityId,
            EphemeralPrivateKey privateKey,
            IdentityKey publicKey,
            ProfileKey profileKey,
            CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }

        public Task<ProfileKey> RotateProfileKeyAsync(Domain.Identities.PublicIdentityId identityId, CancellationToken ct = default)
        {
            throw new NotImplementedException();
        }

        public Task DeleteIdentityKeysAsync(Domain.Identities.PublicIdentityId identityId, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class StubCryptoEngine : ICryptoEngine
    {
        public byte[] SignEd25519(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
        {
            // Deterministic stand-in signature: tests only assert presence/non-emptiness.
            var signature = new byte[64];
            System.Security.Cryptography.SHA256.HashData(message, signature.AsSpan(0, 32));
            return signature;
        }

        public (ChainKey NextChainKey, MessageKey DerivedMessageKey) StepRatchet(ChainKey currentChainKey) => throw new NotImplementedException();
        public (ChainKey NextRootKey, ChainKey DerivedChainKey) KdfRk(ChainKey currentRootKey, SharedSecret dhSecret) => throw new NotImplementedException();
        public SharedSecret ComputeDiffieHellman(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> publicKey) => throw new NotImplementedException();
        public (EphemeralPrivateKey PrivateKey, DhPublicKey PublicKey) GenerateEphemeralKeyPair() => throw new NotImplementedException();
        public SharedSecret DeriveX3dhMasterSecret(ReadOnlySpan<byte> dh1, ReadOnlySpan<byte> dh2, ReadOnlySpan<byte> dh3, ReadOnlySpan<byte> dh4 = default) => throw new NotImplementedException();
        public byte[] EncryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData) => throw new NotImplementedException();
        public byte[] DecryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData) => throw new NotImplementedException();
        public bool VerifyEd25519Signature(IdentityKey publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) => throw new NotImplementedException();
        public byte[] HkdfSha256(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, int outputLength) => throw new NotImplementedException();
    }

    private sealed class FixedTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = DateTimeOffset.UtcNow;
    }

    private static AnonymousGroupRelayEndpoint CreateEndpoint(
        InMemoryLedgerRepo repo,
        TestZkGroupVerifier verifier,
        FakeRelayMailboxCapabilityStore mailboxStore,
        FixedTimeProvider timeProvider)
    {
        return new AnonymousGroupRelayEndpoint(
            repo,
            verifier,
            mailboxStore,
            new FakeIdentityKeyStore(),
            new StubCryptoEngine(),
            timeProvider,
            Domain.Identities.PublicIdentityId.New());
    }

    private static async Task<RelayGroupLedger> SeedGenesisAsync(
        InMemoryLedgerRepo repo,
        ChannelId channelId,
        EncryptedEntriesBlob genesisBlob,
        FixedTimeProvider timeProvider)
    {
        var ledger = RelayGroupLedger.CreateGenesis(
            channelId,
            Domain.Identities.PublicIdentityId.New(),
            genesisBlob,
            ZkGroupPublicParams.FromSpan(new byte[32]),
            timeProvider).Value!;
        await repo.SaveAsync(ledger);
        return ledger;
    }

    private static CommitRosterMutationRequest BuildMutationRequest(
        ChannelId channelId,
        uint baseEpoch,
        byte[] newBlob,
        GroupMutationAction action = GroupMutationAction.AddPendingMember)
    {
        return new CommitRosterMutationRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            BaseEpoch = baseEpoch,
            NewRosterBlob = ByteString.CopyFrom(newBlob),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64]),
            MutationAction = action,
            ChangeActions = ByteString.CopyFrom(new byte[] { 9, 9, 9 })
        };
    }

    [Test]
    public async Task CommitRosterMutation_ValidProofAdvancesEpoch_StaleEpochReturnsConflict()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        // 1. Positive: Valid proof advances epoch from 0 to 1 and returns a server signature
        var mutationResponse = await endpoint.CommitRosterMutation(
            BuildMutationRequest(channelId, 0, new byte[] { 4, 5, 6 }),
            new TestServerCallContext());
        mutationResponse.Committed.Should().BeTrue();
        mutationResponse.NewRevision.Should().Be(1);
        mutationResponse.ServerSignature.IsEmpty.Should().BeFalse("the relay counter-signs every committed change");
        mutationResponse.ChangeActions.ToByteArray().Should().Equal(new byte[] { 9, 9, 9 });

        var updatedLedger = await repo.GetByChannelIdAsync(channelId);
        updatedLedger!.CurrentEpoch.Value.Should().Be(1);

        // 2. Negative: Stale BaseEpoch = 0 (current is now 1) -> EPOCH_CONFLICT
        Func<Task> actStale = async () =>
            await endpoint.CommitRosterMutation(
                BuildMutationRequest(channelId, 0, new byte[] { 7, 8, 9 }),
                new TestServerCallContext());

        var staleEx = await actStale.Should().ThrowAsync<RpcException>();
        staleEx.Which.StatusCode.Should().Be(StatusCode.Aborted);
        staleEx.Which.Status.Detail.Should().Be("EPOCH_CONFLICT");

        // 3. Negative: Invalid ZK proof -> INVALID_ZK_PROOF
        verifier.ReturnValid = false;
        Func<Task> actInvalid = async () =>
            await endpoint.CommitRosterMutation(
                BuildMutationRequest(channelId, 1, new byte[] { 7, 8, 9 }),
                new TestServerCallContext());

        var invalidEx = await actInvalid.Should().ThrowAsync<RpcException>();
        invalidEx.Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
        invalidEx.Which.Status.Detail.Should().Be("INVALID_ZK_PROOF");
    }

    [Test]
    public async Task CommitRosterMutation_ConcurrentSameBaseCommits_ExactlyOneWins()
    {
        // Regression for the revision-check race: without per-channel serialization, two
        // concurrent mutations at the same base epoch could both pass the in-memory
        // baseEpoch == CurrentEpoch check and silently overwrite each other. The loser must
        // deterministically observe the winner's bumped revision and fail with EPOCH_CONFLICT.
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        var commitA = Task.Run(async () =>
        {
            try
            {
                var response = await endpoint.CommitRosterMutation(
                    BuildMutationRequest(channelId, 0, new byte[] { 4, 5, 6 }),
                    new TestServerCallContext());
                return (Outcome: "committed", Revision: (int)response.NewRevision);
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Aborted)
            {
                return (Outcome: "conflict", Revision: -1);
            }
        });

        var commitB = Task.Run(async () =>
        {
            try
            {
                var response = await endpoint.CommitRosterMutation(
                    BuildMutationRequest(channelId, 0, new byte[] { 7, 8, 9 }),
                    new TestServerCallContext());
                return (Outcome: "committed", Revision: (int)response.NewRevision);
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Aborted)
            {
                return (Outcome: "conflict", Revision: -1);
            }
        });

        var outcomes = await Task.WhenAll(commitA, commitB);

        outcomes.Count(o => o.Outcome == "committed").Should().Be(1,
            "exactly one concurrent same-base mutation may commit");
        outcomes.Count(o => o.Outcome == "conflict").Should().Be(1,
            "the loser must observe the winner's revision and fail with EPOCH_CONFLICT");
        outcomes.Single(o => o.Outcome == "committed").Revision.Should().Be(1);

        var ledger = await repo.GetByChannelIdAsync(channelId);
        ledger!.CurrentEpoch.Value.Should().Be(1,
            "the ledger advances exactly once despite two concurrent commit attempts");
    }

    [Test]
    public async Task CommitRosterMutation_UnspecifiedMutationAction_ThrowsInvalidArgument()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        var request = BuildMutationRequest(channelId, 0, new byte[] { 4, 5, 6 }, GroupMutationAction.Unspecified);
        Func<Task> act = async () => await endpoint.CommitRosterMutation(request, new TestServerCallContext());

        var ex = await act.Should().ThrowAsync<RpcException>();
        ex.Which.StatusCode.Should().Be(StatusCode.InvalidArgument);
    }

    [Test]
    public async Task DispatchGroupMessage_ValidProof_AcceptsAndRejectsReplay()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        var dispatchRequest = new DispatchGroupMessageRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            Epoch = 0,
            Ciphertext = ByteString.CopyFrom(new byte[] { 10, 20, 30, 40 }),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64]),
            SenderKeyIteration = 1
        };

        // 1. First dispatch succeeds
        var response = await endpoint.DispatchGroupMessage(dispatchRequest, new TestServerCallContext());
        response.Accepted.Should().BeTrue();

        // 2. Replayed dispatch with exact same ciphertext & proof throws AlreadyExists
        Func<Task> actReplay = async () =>
            await endpoint.DispatchGroupMessage(dispatchRequest, new TestServerCallContext());

        var replayEx = await actReplay.Should().ThrowAsync<RpcException>();
        replayEx.Which.StatusCode.Should().Be(StatusCode.AlreadyExists);
    }

    [Test]
    public async Task DispatchGroupMessage_InvalidZkProof_ThrowsPermissionDenied()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier { ReturnValid = false };
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        var dispatchRequest = new DispatchGroupMessageRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            Epoch = 0,
            Ciphertext = ByteString.CopyFrom(new byte[] { 10, 20, 30 }),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64])
        };

        Func<Task> actInvalid = async () =>
            await endpoint.DispatchGroupMessage(dispatchRequest, new TestServerCallContext());

        var ex = await actInvalid.Should().ThrowAsync<RpcException>();
        ex.Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
    }

    [Test]
    public async Task SubscribeGroupStream_BroadcastsDispatchedMessage()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        using var cts = new CancellationTokenSource();
        var streamWriter = new TestServerStreamWriter<GroupStreamServerMessage>();

        var subRequest = new GroupStreamClientMessage
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            CurrentEpoch = 0,
            ZkPresentationProof = ByteString.CopyFrom(new byte[64])
        };

        // Start subscription in background
        var subTask = endpoint.SubscribeGroupStream(subRequest, streamWriter, new TestServerCallContext(cts.Token));

        // Dispatch group message
        var dispatchRequest = new DispatchGroupMessageRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            Epoch = 0,
            Ciphertext = ByteString.CopyFrom(new byte[] { 99, 88, 77 }),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64]),
            SenderKeyIteration = 5
        };

        var dispatchResponse = await endpoint.DispatchGroupMessage(dispatchRequest, new TestServerCallContext());
        dispatchResponse.Accepted.Should().BeTrue();

        // Give reader channel a moment to process and cancel subscriber
        await Task.Delay(50);
        cts.Cancel();
        await subTask;

        streamWriter.WrittenMessages.Should().ContainSingle(m =>
            m.PayloadCase == GroupStreamServerMessage.PayloadOneofCase.Broadcast &&
            m.Broadcast.SenderKeyIteration == 5);
    }

    [Test]
    public async Task DispatchGroupMessage_WithOfflineMember_EnqueuesToMailboxStoreWhileStreamingToOnlineMember()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        var tokenOnline = BlindedRoutingToken.New();
        var tokenOffline = BlindedRoutingToken.New();

        using var cts = new CancellationTokenSource();
        var streamWriter = new TestServerStreamWriter<GroupStreamServerMessage>();

        var subRequest = new GroupStreamClientMessage
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            CurrentEpoch = 0,
            SubscriberRoutingToken = ByteString.CopyFrom(tokenOnline.ToByteArray()),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64])
        };

        // Start subscription for online member
        var subTask = endpoint.SubscribeGroupStream(subRequest, streamWriter, new TestServerCallContext(cts.Token));

        // Dispatch group message — the sender supplies transient fan-out targets per
        // dispatch (session-flow §8.3); the relay persists zero routing tables.
        var payloadBytes = new byte[] { 101, 102, 103 };
        var dispatchRequest = new DispatchGroupMessageRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            Epoch = 0,
            Ciphertext = ByteString.CopyFrom(payloadBytes),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64]),
            SenderKeyIteration = 42
        };
        dispatchRequest.TargetRoutingTokens.Add(ByteString.CopyFrom(tokenOnline.ToByteArray()));
        dispatchRequest.TargetRoutingTokens.Add(ByteString.CopyFrom(tokenOffline.ToByteArray()));

        var dispatchResponse = await endpoint.DispatchGroupMessage(dispatchRequest, new TestServerCallContext());
        dispatchResponse.Accepted.Should().BeTrue();

        // Let subscriber process
        await Task.Delay(50);
        cts.Cancel();
        await subTask;

        // 1. Online member received via stream
        streamWriter.WrittenMessages.Should().ContainSingle(m =>
            m.PayloadCase == GroupStreamServerMessage.PayloadOneofCase.Broadcast &&
            m.Broadcast.SenderKeyIteration == 42);

        // 2. Offline member had envelope enqueued to mailbox
        var offlineEnvelopes = await mailboxStore.GetEnvelopesAsync(tokenOffline);
        offlineEnvelopes.Should().HaveCount(1);
        var sealedEnv = SealedEnvelopeProto.Parser.ParseFrom(offlineEnvelopes[0].EnvelopePayload.ToArray());
        sealedEnv.EncryptedPackage.ToByteArray().Should().Equal(payloadBytes);

        // 3. Online member was NOT enqueued to mailbox (received via live stream)
        var onlineEnvelopes = await mailboxStore.GetEnvelopesAsync(tokenOnline);
        onlineEnvelopes.Should().BeEmpty();
    }

    [Test]
    public async Task CreateGroup_ValidRequest_CreatesGenesisAndSavesLedger()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        var request = new CreateGroupRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            EncryptedGenesisBlob = ByteString.CopyFrom(new byte[128]),
            ZkPublicParams = ByteString.CopyFrom(new byte[64]),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64])
        };

        var response = await endpoint.CreateGroup(request, new TestServerCallContext());
        response.Created.Should().BeTrue();
        response.CurrentEpoch.Should().Be(0);

        var saved = await repo.GetByChannelIdAsync(channelId);
        saved.Should().NotBeNull();
        saved!.ChannelId.Should().Be(channelId);
        saved.CurrentEpoch.Value.Should().Be(0);
    }

    [Test]
    public async Task CreateGroup_InvalidParams_ThrowsInvalidArgument()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var invalidIdReq = new CreateGroupRequest
        {
            ConversationId = ByteString.CopyFrom(new byte[10]),
            EncryptedGenesisBlob = ByteString.CopyFrom(new byte[128]),
            ZkPublicParams = ByteString.CopyFrom(new byte[64])
        };
        var act1 = async () => await endpoint.CreateGroup(invalidIdReq, new TestServerCallContext());
        await act1.Should().ThrowAsync<RpcException>().Where(e => e.StatusCode == StatusCode.InvalidArgument);

        var emptyBlobReq = new CreateGroupRequest
        {
            ConversationId = ByteString.CopyFrom(ChannelId.New().ToByteArray()),
            EncryptedGenesisBlob = ByteString.Empty,
            ZkPublicParams = ByteString.CopyFrom(new byte[64])
        };
        var act2 = async () => await endpoint.CreateGroup(emptyBlobReq, new TestServerCallContext());
        await act2.Should().ThrowAsync<RpcException>().Where(e => e.StatusCode == StatusCode.InvalidArgument);

        var shortParamsReq = new CreateGroupRequest
        {
            ConversationId = ByteString.CopyFrom(ChannelId.New().ToByteArray()),
            EncryptedGenesisBlob = ByteString.CopyFrom(new byte[128]),
            ZkPublicParams = ByteString.Empty
        };
        var act3 = async () => await endpoint.CreateGroup(shortParamsReq, new TestServerCallContext());
        await act3.Should().ThrowAsync<RpcException>().Where(e => e.StatusCode == StatusCode.InvalidArgument);
    }

    [Test]
    public async Task FetchGroupState_ValidZkProof_ReturnsState()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier();
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        var request = new FetchGroupStateRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64])
        };

        var response = await endpoint.FetchGroupState(request, new TestServerCallContext());
        response.CurrentEpoch.Should().Be(0);
        response.EncryptedRosterBlob.ToByteArray().Should().Equal(new byte[] { 1, 2, 3 });
        response.ZkPublicParams.Length.Should().Be(32);
    }

    [Test]
    public async Task FetchGroupState_InvalidZkProof_ThrowsPermissionDenied()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier { ReturnValid = false };
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 }), timeProvider);

        var shortProofReq = new FetchGroupStateRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            ZkPresentationProof = ByteString.CopyFrom(new byte[32])
        };
        var actShort = async () => await endpoint.FetchGroupState(shortProofReq, new TestServerCallContext());
        await actShort.Should().ThrowAsync<RpcException>().Where(e => e.StatusCode == StatusCode.PermissionDenied);

        var invalidProofReq = new FetchGroupStateRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64])
        };
        var actInvalid = async () => await endpoint.FetchGroupState(invalidProofReq, new TestServerCallContext());
        await actInvalid.Should().ThrowAsync<RpcException>().Where(e => e.StatusCode == StatusCode.PermissionDenied);
    }

    [Test]
    public async Task SubscribeGroupStream_InvalidZkProof_ThrowsPermissionDenied()
    {
        var repo = new InMemoryLedgerRepo();
        var verifier = new TestZkGroupVerifier { ReturnValid = false };
        var timeProvider = new FixedTimeProvider();
        var mailboxStore = new FakeRelayMailboxCapabilityStore();
        var endpoint = CreateEndpoint(repo, verifier, mailboxStore, timeProvider);

        var channelId = ChannelId.New();
        await SeedGenesisAsync(repo, channelId, EncryptedEntriesBlob.FromSpan(new byte[] { 1 }), timeProvider);

        var streamWriter = new TestServerStreamWriter<GroupStreamServerMessage>();

        var shortReq = new GroupStreamClientMessage
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            ZkPresentationProof = ByteString.CopyFrom(new byte[10])
        };
        var actShort = async () => await endpoint.SubscribeGroupStream(shortReq, streamWriter, new TestServerCallContext());
        await actShort.Should().ThrowAsync<RpcException>().Where(e => e.StatusCode == StatusCode.PermissionDenied);

        var invalidReq = new GroupStreamClientMessage
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            ZkPresentationProof = ByteString.CopyFrom(new byte[64])
        };
        var actInvalid = async () => await endpoint.SubscribeGroupStream(invalidReq, streamWriter, new TestServerCallContext());
        await actInvalid.Should().ThrowAsync<RpcException>().Where(e => e.StatusCode == StatusCode.PermissionDenied);
    }
}
