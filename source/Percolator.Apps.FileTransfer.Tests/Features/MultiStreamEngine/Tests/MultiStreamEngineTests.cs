using System.Security.Cryptography;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.MultiStreamEngine;
using Percolator.Apps.FileTransfer.Features.Storage;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Tests.TestDoubles;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.FileTransfer.Tests.Features.MultiStreamEngine.Tests;

[TestFixture]
public sealed class MultiStreamEngineTests
{
    private FakeDateTimeProvider _clock = null!;
    private InMemoryDesktopFileStorage _fileStorage = null!;
    private ChunkPipelineScheduler _scheduler = null!;
    private DiskChunkAssembler _assembler = null!;
    private RecordingTransferRateLimiter _rateLimiter = null!;
    private TransferSessionCoordinator _coordinator = null!;

    [SetUp]
    public void SetUp()
    {
        _clock = new FakeDateTimeProvider();
        _fileStorage = new InMemoryDesktopFileStorage();
        _scheduler = new ChunkPipelineScheduler();
        _assembler = new DiskChunkAssembler(_fileStorage);
        _rateLimiter = new RecordingTransferRateLimiter();
        _coordinator = new TransferSessionCoordinator(_scheduler, _assembler, _clock, _rateLimiter);
    }

    [Test]
    public async Task UT_MSE_02_InFlightRequestQueueBoundingPerPeer()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId peerId = PublicIdentityId.New();

        TransferSession session = CreateActiveSession(sessionId, peerId, chunkCount: 50);
        FakeTransferStream stream = new();
        RootDirectoryPath root = RootDirectoryPath.Parse(@"C:\Source");

        // Remote peer sends 32 consecutive requests
        for (int i = 0; i < ChunkPipelineScheduler.MaxPendingRequestsPerPeer; i++)
        {
            _scheduler.TryRecordInboundRequest(peerId).Should().BeTrue();
        }

        _scheduler.GetInboundPendingCount(peerId).Should().Be(32);

        // 33rd request exceeds limit
        DomainResult result = await _coordinator.HandleRequestChunkAsync(
            session,
            peerId,
            new RequestChunkFrame(ChunkIndex.FromInt(33)),
            stream,
            _fileStorage,
            root);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MultiStream.QueueFull");

        // Coordinator choked the peer and pending count remains at 32
        SwarmMember member = session.SwarmMembers.First(m => m.PeerId == peerId);
        member.WeChokingPeer.Should().Be(PeerChokeStatus.Choked);
        _scheduler.GetInboundPendingCount(peerId).Should().Be(32);
    }

    [Test]
    public async Task UT_MSE_03_UnsolicitedChunkDataFrameDrop()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId peerId = PublicIdentityId.New();

        TransferSession session = CreateActiveSession(sessionId, peerId, chunkCount: 50);
        FakeTransferStream stream = new();
        RootDirectoryPath dest = RootDirectoryPath.Parse(@"C:\Dest");

        // Chunk 42 was never scheduled by local node
        PlaintextChunkData fakeData = PlaintextChunkData.FromBytes(new byte[64]);
        ChunkDataFrame frame = new(ChunkIndex.FromInt(42), fakeData);

        DomainResult result = await _coordinator.HandleIncomingChunkDataAsync(
            session,
            peerId,
            frame,
            stream,
            dest);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MultiStream.UnsolicitedChunk");

        // Zero disk writes occur
        _fileStorage.FilesOnDisk.Should().BeEmpty();
    }

    [Test]
    public async Task UT_MSE_04_CorruptedChunkVerificationAndPoisonedPeerChoking()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId peerId = PublicIdentityId.New();

        TransferSession session = CreateActiveSession(sessionId, peerId, chunkCount: 10);
        FakeTransferStream stream = new();
        RootDirectoryPath dest = RootDirectoryPath.Parse(@"C:\Dest");

        ChunkIndex chunkIdx = ChunkIndex.FromInt(0);
        _scheduler.TrySchedule(peerId, chunkIdx).Should().BeTrue();

        // Corrupted chunk bytes fail Merkle leaf verification
        byte[] corruptedBytes = new byte[session.Manifest.ChunkSize.Bytes];
        corruptedBytes[0] = 0xFF;

        ChunkDataFrame frame = new(chunkIdx, PlaintextChunkData.FromBytes(corruptedBytes));

        DomainResult result = await _coordinator.HandleIncomingChunkDataAsync(
            session,
            peerId,
            frame,
            stream,
            dest);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MultiStream.CorruptedChunk");

        // Assert peer choked, offenses incremented, stream terminated/disposed, chunk released, and ZERO disk writes occurred
        SwarmMember member = session.SwarmMembers.First(m => m.PeerId == peerId);
        member.WeChokingPeer.Should().Be(PeerChokeStatus.Choked);
        _coordinator.GetPeerOffenses(peerId).Should().Be(1);
        stream.IsDisposed.Should().BeTrue();
        _scheduler.IsChunkInFlight(chunkIdx).Should().BeFalse();
        _fileStorage.FilesOnDisk.Should().BeEmpty();
    }

    [Test]
    public async Task UT_MSE_05_SymmetricStreamHandshakeAuthentication()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        StreamAuthToken token = StreamAuthToken.Generate();
        PublicIdentityId peerId = PublicIdentityId.New();
        FakeTransferStream stream = new();

        CertSha256Fingerprint peerCert = CertSha256Fingerprint.FromBytes(RandomNumberGenerator.GetBytes(32));
        HandshakeFrame handshake = new(token, sessionId, StreamIndex.FromInt(0), peerId);

        bool success = await _coordinator.AuthenticateHandshakeAsync(
            handshake,
            token,
            sessionId,
            new Dictionary<CertSha256Fingerprint, PublicIdentityId> { [peerCert] = peerId },
            peerCert,
            stream);

        success.Should().BeTrue();
        stream.IsDisposed.Should().BeFalse();
    }

    [Test]
    public async Task UT_MSE_06_InvalidHandshakeTokenSocketTermination()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        StreamAuthToken validToken = StreamAuthToken.Generate();
        StreamAuthToken wrongToken = StreamAuthToken.Generate();
        PublicIdentityId peerId = PublicIdentityId.New();
        FakeTransferStream stream = new();

        CertSha256Fingerprint peerCert = CertSha256Fingerprint.FromBytes(RandomNumberGenerator.GetBytes(32));
        HandshakeFrame handshake = new(wrongToken, sessionId, StreamIndex.FromInt(0), peerId);

        bool success = await _coordinator.AuthenticateHandshakeAsync(
            handshake,
            validToken,
            sessionId,
            new Dictionary<CertSha256Fingerprint, PublicIdentityId> { [peerCert] = peerId },
            peerCert,
            stream);

        success.Should().BeFalse();
        stream.IsDisposed.Should().BeTrue();
    }

    [Test]
    public async Task HandshakeAuthentication_CertificateBoundToDifferentPeer_RejectsAndDisposesStream()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        StreamAuthToken token = StreamAuthToken.Generate();
        PublicIdentityId claimedPeerId = PublicIdentityId.New();
        PublicIdentityId certificateOwnerPeerId = PublicIdentityId.New();
        CertSha256Fingerprint authenticatedCert = CertSha256Fingerprint.FromBytes(RandomNumberGenerator.GetBytes(32));
        FakeTransferStream stream = new();

        HandshakeFrame handshake = new(token, sessionId, StreamIndex.FromInt(0), claimedPeerId);

        bool success = await _coordinator.AuthenticateHandshakeAsync(
            handshake,
            token,
            sessionId,
            new Dictionary<CertSha256Fingerprint, PublicIdentityId> { [authenticatedCert] = certificateOwnerPeerId },
            authenticatedCert,
            stream);

        success.Should().BeFalse();
        stream.IsDisposed.Should().BeTrue();
    }

    [Test]
    public async Task UT_MSE_07_OutOfOrderParallelChunkReassembly()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId peerId = PublicIdentityId.New();

        TransferSession session = CreateActiveSession(sessionId, peerId, chunkCount: 5);
        RootDirectoryPath dest = RootDirectoryPath.Parse(@"C:\Dest");

        // Stream 1 delivers Chunk 4, Stream 2 delivers Chunk 1 out of order
        byte[] chunk1Bytes = new byte[session.Manifest.ChunkSize.Bytes];
        byte[] chunk4Bytes = new byte[session.Manifest.ChunkSize.Bytes];

        DomainResult r1 = await _assembler.AssembleChunkAsync(
            session,
            dest,
            ChunkIndex.FromInt(4),
            PlaintextChunkData.FromBytes(chunk4Bytes),
            _clock);

        DomainResult r2 = await _assembler.AssembleChunkAsync(
            session,
            dest,
            ChunkIndex.FromInt(1),
            PlaintextChunkData.FromBytes(chunk1Bytes),
            _clock);

        r1.IsSuccess.Should().BeTrue();
        r2.IsSuccess.Should().BeTrue();

        session.LocalBitfield.HasChunk(ChunkIndex.FromInt(1)).Should().BeTrue();
        session.LocalBitfield.HasChunk(ChunkIndex.FromInt(4)).Should().BeTrue();
        session.LocalBitfield.HasChunk(ChunkIndex.FromInt(0)).Should().BeFalse();
    }

    [Test]
    public async Task UT_MSE_08_MultiStreamConcurrentPumpWithRateLimiting()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId peerId = PublicIdentityId.New();
        RootDirectoryPath dest = RootDirectoryPath.Parse(@"C:\DestPump");

        int chunkCount = 8;
        TransferSession session = CreateActiveSession(sessionId, peerId, chunkCount);

        // Unchoke peer so RarestFirstChunkSelector selects chunks from this peer
        session.RecordPeerChokingUs(peerId, PeerChokeStatus.Unchoked);

        FakeTransferStreamPool pool = new();
        for (int s = 0; s < 4; s++)
        {
            var stream = new FakeTransferStream
            {
                Index = StreamIndex.FromInt(s),
                AutoResponder = frame =>
                {
                    if (frame is RequestChunkFrame req)
                    {
                        byte[] zeroPlaintext = new byte[session.Manifest.ChunkSize.Bytes];
                        return new ChunkDataFrame(req.ChunkIndex, PlaintextChunkData.FromBytes(zeroPlaintext));
                    }
                    return null;
                }
            };
            pool.Streams.Add(stream);
        }

        DomainResult pumpResult = await _coordinator.PumpPeerStreamsAsync(
            session,
            peerId,
            pool,
            dest);

        pumpResult.IsSuccess.Should().BeTrue();
        session.IsDownloadComplete.Should().BeTrue();
        session.State.Should().Be(TransferSessionState.Completed);
        _rateLimiter.TotalDownloadedBytes.Should().Be((long)chunkCount * session.Manifest.ChunkSize.Bytes);
        pool.BroadcastFrames.OfType<HaveFrame>().Should().HaveCount(chunkCount);
        _fileStorage.FinalizedFiles.Should().ContainSingle();
    }

    [Test]
    public async Task UT_MSE_09_PeerAwareRarestFirstAndDynamicHaveFrameHandling()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId peerA = PublicIdentityId.New();
        PublicIdentityId peerB = PublicIdentityId.New();
        PublicIdentityId localRecipient = PublicIdentityId.New();
        RootDirectoryPath dest = RootDirectoryPath.Parse(@"C:\DestSwarm");

        // 2 chunks total: Peer A initially only has Chunk 0, Peer B has Chunk 1
        List<ChunkHash> leaves =
        [
            MerkleTreeBuilder.HashLeaf(new byte[ChunkSizeBytes.Default.Bytes]),
            MerkleTreeBuilder.HashLeaf(new byte[ChunkSizeBytes.Default.Bytes])
        ];
        TransferManifest manifest = TransferManifest.Create(
            sessionId,
            RootBundleName.Parse("SwarmTest"),
            ChunkSizeBytes.Default,
            MerkleTreeBuilder.BuildFromLeaves(leaves),
            [new FileEntry(FileIndex.FromInt(0), SanitizedRelativePath.Parse("swarm.bin"), FileSizeBytes.FromBytes(2L * ChunkSizeBytes.Default.Bytes), BundleByteOffset.Zero, FileLastModifiedUtc.FromDateTimeOffset(DateTimeOffset.UtcNow))]);

        TransferSession session = TransferSession.Rehydrate(
            sessionId,
            TransferRole.Recipient,
            TransferSessionState.InFlight,
            new TransferTopology.MultiPeer(peerA, [peerB, localRecipient]),
            manifest,
            Bitfield.Empty(ChunkCount.FromInt(2)),
            SelectedFileIndices.All(FileCount.FromInt(1)),
            SeedRatio.Zero,
            TotalBundleBytes.Zero,
            [],
            _clock.UtcNow,
            null);

        Bitfield peerABitfield = Bitfield.Empty(ChunkCount.FromInt(2)).WithChunk(ChunkIndex.FromInt(0));
        Bitfield peerBBitfield = Bitfield.Empty(ChunkCount.FromInt(2)).WithChunk(ChunkIndex.FromInt(1));

        session.RegisterSwarmMember(peerA, peerABitfield, _clock);
        session.RegisterSwarmMember(peerB, peerBBitfield, _clock);
        session.RecordPeerChokingUs(peerA, PeerChokeStatus.Unchoked);
        session.RecordPeerChokingUs(peerB, PeerChokeStatus.Unchoked);

        // Verify Peer-Aware Rarest-First only picks Chunk 0 for Peer A (never Chunk 1) and Chunk 1 for Peer B
        ChunkIndex? choiceForA = RarestFirstChunkSelector.SelectNextChunkForPeer(
            peerA, session.LocalBitfield, Bitfield.Full(ChunkCount.FromInt(2)), session.SwarmMembers, _scheduler.InFlightChunks);
        ChunkIndex? choiceForB = RarestFirstChunkSelector.SelectNextChunkForPeer(
            peerB, session.LocalBitfield, Bitfield.Full(ChunkCount.FromInt(2)), session.SwarmMembers, _scheduler.InFlightChunks);

        choiceForA.Should().Be(ChunkIndex.FromInt(0));
        choiceForB.Should().Be(ChunkIndex.FromInt(1));

        // Pump Peer A: after delivering Chunk 0, Peer A also sends HaveFrame(1), allowing Peer A to serve Chunk 1 too!
        FakeTransferStreamPool poolA = new();
        FakeTransferStream streamA = null!;
        streamA = new FakeTransferStream
        {
            Index = StreamIndex.FromInt(0),
            AutoResponder = frame =>
            {
                if (frame is RequestChunkFrame req)
                {
                    byte[] zeroPlaintext = new byte[session.Manifest.ChunkSize.Bytes];

                    if (req.ChunkIndex.Value == 0)
                    {
                        // Peer A announces it just acquired Chunk 1 right before sending Chunk 0 data
                        streamA.InboundFrames.Enqueue(new HaveFrame(ChunkIndex.FromInt(1)));
                    }
                    return new ChunkDataFrame(req.ChunkIndex, PlaintextChunkData.FromBytes(zeroPlaintext));
                }
                return null;
            }
        };
        poolA.Streams.Add(streamA);

        DomainResult result = await _coordinator.PumpPeerStreamsAsync(session, peerA, poolA, dest);
        result.IsSuccess.Should().BeTrue();
        session.IsDownloadComplete.Should().BeTrue();
        session.State.Should().Be(TransferSessionState.Completed);
    }

    private TransferSession CreateActiveSession(TransferSessionId sessionId, PublicIdentityId peerId, int chunkCount)
    {
        List<ChunkHash> leaves = [];
        for (int i = 0; i < chunkCount; i++)
        {
            byte[] zeroChunk = new byte[ChunkSizeBytes.Default.Bytes];
            leaves.Add(MerkleTreeBuilder.HashLeaf(zeroChunk));
        }

        MerkleTreeIndex merkleTree = MerkleTreeBuilder.BuildFromLeaves(leaves);

        List<FileEntry> files =
        [
            new FileEntry(
                FileIndex.FromInt(0),
                SanitizedRelativePath.Parse("test.bin"),
                FileSizeBytes.FromBytes((long)chunkCount * ChunkSizeBytes.Default.Bytes),
                BundleByteOffset.Zero,
                FileLastModifiedUtc.FromDateTimeOffset(DateTimeOffset.UtcNow))
        ];

        TransferManifest manifest = TransferManifest.Create(
            sessionId,
            RootBundleName.Parse("EngineTest"),
            ChunkSizeBytes.Default,
            merkleTree,
            files);

        TransferSession session = TransferSession.CreateIncomingStaged(sessionId, peerId, manifest, SeedRatio.Zero, _clock);
        session.AcceptTransfer(SelectedFileIndices.All(manifest.TotalFiles), _clock);
        session.RegisterSwarmMember(peerId, Bitfield.Full(manifest.TotalChunks), _clock);
        return session;
    }

    [Test]
    public async Task UT_MSE_08_BoundaryChunkSeeding_FromDiskAndBoundaryPartStorage_ProducesCryptographicallyValidChunk()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId initiatorId = PublicIdentityId.New();
        PublicIdentityId charlieId = PublicIdentityId.New();

        // 2 files: docs/readme.txt (64 KB) and data/dataset.bin (512 KB) -> Chunk 0 is 256 KB spanning both
        int file0Size = 64 * 1024;
        int file1Size = 512 * 1024;
        byte[] file0Bytes = new byte[file0Size];
        byte[] file1Bytes = new byte[file1Size];
        Random.Shared.NextBytes(file0Bytes);
        Random.Shared.NextBytes(file1Bytes);

        List<FileEntry> entries =
        [
            new FileEntry(FileIndex.FromInt(0), SanitizedRelativePath.Parse("docs/readme.txt"), FileSizeBytes.FromBytes(file0Size), BundleByteOffset.FromOffset(0), FileLastModifiedUtc.FromUnixSeconds(1_700_000_000)),
            new FileEntry(FileIndex.FromInt(1), SanitizedRelativePath.Parse("data/dataset.bin"), FileSizeBytes.FromBytes(file1Size), BundleByteOffset.FromOffset(file0Size), FileLastModifiedUtc.FromUnixSeconds(1_700_000_000))
        ];

        ChunkSizeBytes chunkSize = ChunkSizeBytes.FromBytes(256 * 1024);
        int totalBytes = file0Size + file1Size;
        int totalChunks = (totalBytes + chunkSize.Bytes - 1) / chunkSize.Bytes;

        // Build leaf hashes
        byte[] chunk0Bytes = new byte[chunkSize.Bytes];
        file0Bytes.CopyTo(chunk0Bytes, 0);
        Array.Copy(file1Bytes, 0, chunk0Bytes, file0Size, chunkSize.Bytes - file0Size);

        List<ChunkHash> leafHashes = [MerkleTreeBuilder.HashLeaf(chunk0Bytes)];
        for (int c = 1; c < totalChunks; c++)
        {
            int offsetInBundle = c * chunkSize.Bytes;
            int len = Math.Min(chunkSize.Bytes, totalBytes - offsetInBundle);
            byte[] cBytes = new byte[len];
            Array.Copy(file1Bytes, offsetInBundle - file0Size, cBytes, 0, len);
            leafHashes.Add(MerkleTreeBuilder.HashLeaf(cBytes));
        }

        MerkleTreeIndex merkleTree = MerkleTreeBuilder.BuildFromLeaves(leafHashes);
        TransferManifest manifest = TransferManifest.Create(sessionId, RootBundleName.Parse("Bundle"), chunkSize, merkleTree, entries);

        // Bob accepts ONLY File 0 (docs/readme.txt)
        TransferSession bobSession = TransferSession.CreateIncomingStaged(sessionId, initiatorId, manifest, SeedRatio.Zero, _clock);
        bobSession.AcceptTransfer(SelectedFileIndices.FromIndices([FileIndex.FromInt(0)], manifest.TotalFiles), _clock);
        bobSession.RegisterSwarmMember(charlieId, Bitfield.Empty(manifest.TotalChunks), _clock);

        RootDirectoryPath bobRoot = RootDirectoryPath.Parse(@"C:\Bob");

        // Bob receives Chunk 0 (which spans both files)
        DomainResult assembleResult = await _assembler.AssembleChunkAsync(
            bobSession,
            bobRoot,
            ChunkIndex.FromInt(0),
            PlaintextChunkData.FromBytes(chunk0Bytes),
            _clock);

        assembleResult.IsSuccess.Should().BeTrue();

        // Verify Bob's disk storage: file 0 exists, file 1 does NOT exist on disk
        ResolvedFilePath file0Path = ResolvedFilePath.Resolve(bobRoot, entries[0].RelativePath);
        ResolvedFilePath file1Path = ResolvedFilePath.Resolve(bobRoot, entries[1].RelativePath);
        _fileStorage.GetFileBytes(file0Path).Should().NotBeNull();
        _fileStorage.GetFileBytes(file0Path)!.Should().Equal(file0Bytes);
        _fileStorage.GetFileBytes(file1Path).Should().BeNull();

        // Charlie requests Chunk 0 from Bob
        FakeTransferStream stream = new();

        DomainResult serveResult = await _coordinator.HandleRequestChunkAsync(
            bobSession,
            charlieId,
            new RequestChunkFrame(ChunkIndex.FromInt(0)),
            stream,
            _fileStorage,
            bobRoot);

        serveResult.IsSuccess.Should().BeTrue();
        stream.SentFrames.Should().ContainSingle(f => f is ChunkDataFrame);

        ChunkDataFrame sentFrame = (ChunkDataFrame)stream.SentFrames.Single(f => f is ChunkDataFrame);
        sentFrame.ChunkIndex.Value.Should().Be(0);

        // Verify Charlie receives exact bytes and verifies Merkle leaf hash of Bob's seeded chunk
        sentFrame.Data.Span.ToArray().Should().Equal(chunk0Bytes);
        manifest.MerkleTree.VerifyLeaf(sentFrame.ChunkIndex, sentFrame.Data.Span).Should().BeTrue();
    }

    private sealed class TrackingMemoryOwner : System.Buffers.IMemoryOwner<byte>
    {
        private readonly byte[] _buffer;
        public bool IsDisposed { get; private set; }

        public TrackingMemoryOwner(int size) => _buffer = new byte[size];

        public Memory<byte> Memory => _buffer;

        public void Dispose()
        {
            IsDisposed = true;
        }
    }

    [Test]
    public void UT_MSE_08_ZeroCopyBufferOwner_ReleasesCleanly()
    {
        var owner = new TrackingMemoryOwner(1024);
        var frame = new ChunkDataFrame(ChunkIndex.FromInt(5), PlaintextChunkData.FromMemory(owner.Memory), owner);

        frame.BufferOwner.Should().BeSameAs(owner);
        owner.IsDisposed.Should().BeFalse();

        frame.ReleaseBuffer();
        owner.IsDisposed.Should().BeTrue();

        // ReleaseBuffer should be idempotent
        Action act = () => frame.ReleaseBuffer();
        act.Should().NotThrow();
    }

    [Test]
    public async Task UT_MSE_09_AssembleChunkAsync_OffLockHashVerification_WithSessionSync()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId initiatorId = PublicIdentityId.New();
        object sessionSync = new();

        TransferSession session = CreateActiveSession(sessionId, initiatorId, chunkCount: 2);
        RootDirectoryPath root = RootDirectoryPath.Parse(@"C:\Dest");
        DiskChunkAssembler assembler = new(_fileStorage);

        byte[] chunk0Bytes = new byte[session.Manifest.ChunkSize.Bytes];
        BitConverter.GetBytes(0).CopyTo(chunk0Bytes, 0);

        DomainResult result = await assembler.AssembleChunkAsync(
            session,
            root,
            ChunkIndex.FromInt(0),
            PlaintextChunkData.FromBytes(chunk0Bytes),
            _clock,
            sessionSync: sessionSync);

        result.IsSuccess.Should().BeTrue();
        session.LocalBitfield.HasChunk(ChunkIndex.FromInt(0)).Should().BeTrue();
    }
}

