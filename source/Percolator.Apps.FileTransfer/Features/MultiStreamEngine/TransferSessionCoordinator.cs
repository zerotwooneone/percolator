using System.Buffers;
using System.Security.Cryptography;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.Storage;
using Percolator.Apps.FileTransfer.Features.SwarmCoordination;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.FileTransfer.Features.MultiStreamEngine;

public sealed class TransferSessionCoordinator
{
    private readonly ChunkPipelineScheduler _scheduler;
    private readonly DiskChunkAssembler _assembler;
    private readonly IDateTimeProvider _clock;
    private readonly ITransferRateLimiter _rateLimiter;
    private readonly object _sessionSync;
    private readonly Dictionary<PublicIdentityId, int> _peerOffenses = [];

    public ChunkPipelineScheduler Scheduler => _scheduler;

    public TransferSessionCoordinator(
        ChunkPipelineScheduler scheduler,
        DiskChunkAssembler assembler,
        IDateTimeProvider clock,
        ITransferRateLimiter rateLimiter,
        object? sessionSync = null)
    {
        _scheduler = scheduler;
        _assembler = assembler;
        _clock = clock;
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        _sessionSync = sessionSync ?? new object();
    }

    public int GetPeerOffenses(PublicIdentityId peerId)
    {
        lock (_sessionSync)
        {
            return _peerOffenses.TryGetValue(peerId, out int count) ? count : 0;
        }
    }

    public async ValueTask<bool> AuthenticateHandshakeAsync(
        HandshakeFrame handshake,
        StreamAuthToken expectedAuthToken,
        TransferSessionId expectedSessionId,
        IReadOnlyDictionary<CertSha256Fingerprint, PublicIdentityId> authorizedCertToPeerMap,
        CertSha256Fingerprint authenticatedCertSha256,
        ITransferStream stream,
        CancellationToken ct = default)
    {
        bool certificateMatchesSender = authorizedCertToPeerMap.TryGetValue(authenticatedCertSha256, out PublicIdentityId authenticatedPeerId)
                                        && authenticatedPeerId == handshake.SenderPeerId;

        if (handshake.SessionId != expectedSessionId ||
            !CryptographicOperations.FixedTimeEquals(handshake.AuthToken.Span, expectedAuthToken.Span) ||
            !certificateMatchesSender)
        {
            if (!certificateMatchesSender)
            {
                System.Diagnostics.Trace.WriteLine("HANDSHAKE_CERT_PEER_MISMATCH");
            }

            await stream.DisposeAsync();
            return false;
        }

        return true;
    }

    public async ValueTask<DomainResult> HandleRequestChunkAsync(
        TransferSession session,
        PublicIdentityId requesterId,
        RequestChunkFrame request,
        ITransferStream stream,
        IDesktopFileStorage fileStorage,
        RootDirectoryPath rootPath,
        CancellationToken ct = default)
    {
        if (!_scheduler.TryRecordInboundRequest(requesterId))
        {
            lock (_sessionSync)
            {
                session.SetWeChokingPeer(requesterId, PeerChokeStatus.Choked);
            }
            return DomainResult.Failure(new DomainError("MultiStream.QueueFull", $"Peer '{requesterId}' exceeded in-flight request limit."));
        }

        byte[]? rentedPlaintext = null;
        try
        {
            lock (_sessionSync)
            {
                if (!session.LocalBitfield.HasChunk(request.ChunkIndex))
                {
                    return DomainResult.Failure(new DomainError("MultiStream.ChunkNotAvailable", $"Local node does not possess chunk {request.ChunkIndex.Value}."));
                }
            }

            ChunkSizeBytes chunkSize = session.Manifest.ChunkSize;
            ChunkIndex chunkIdx = request.ChunkIndex;
            long startOffset = (long)chunkIdx.Value * chunkSize.Bytes;
            long remainingBytes = session.Manifest.TotalSize.Bytes - startOffset;
            int length = (int)Math.Min((long)chunkSize.Bytes, Math.Max(0, remainingBytes));
            ChunkByteLength actualLength = ChunkByteLength.FromBytes(length);

            await _rateLimiter.ThrottleUploadAsync(session.Id, TransferByteLength.FromBytes(length), ct);

            IReadOnlyList<FileChunkSlice> slices = ChunkBoundaryCalculator.CalculateSlices(session.Manifest, chunkIdx, actualLength);
            rentedPlaintext = ArrayPool<byte>.Shared.Rent(length);

            foreach (FileChunkSlice slice in slices)
            {
                FileEntry entry = session.Manifest.Files[slice.FileIndex.Value];
                PlaintextChunkData? sliceData = null;

                if (session.SelectedFiles != null && !session.SelectedFiles.Contains(slice.FileIndex))
                {
                    sliceData = await fileStorage.ReadBoundarySliceAsync(session.Id, chunkIdx, slice.FileIndex, slice.SliceLength, ct).ConfigureAwait(false);
                }

                if (sliceData != null)
                {
                    sliceData.Span.CopyTo(rentedPlaintext.AsSpan(slice.BufferOffset, slice.SliceLength.Bytes));
                }
                else
                {
                    ResolvedFilePath filePath = ResolvedFilePath.Resolve(rootPath, entry.RelativePath);
                    await fileStorage.ReadChunkIntoAsync(
                        filePath,
                        slice.OffsetInFile,
                        rentedPlaintext.AsMemory(slice.BufferOffset, slice.SliceLength.Bytes),
                        ct).ConfigureAwait(false);
                }
            }

            PlaintextChunkData plaintextChunk = PlaintextChunkData.FromMemory(rentedPlaintext.AsMemory(0, length));
            var owner = new ArrayPoolBufferOwner(rentedPlaintext);
            var chunkFrame = new ChunkDataFrame(chunkIdx, plaintextChunk, owner);
            rentedPlaintext = null;
            await stream.SendFrameAsync(chunkFrame, ct).ConfigureAwait(false);

            lock (_sessionSync)
            {
                session.RecordUploadedBytes(TransferByteLength.FromBytes(length), _clock);
            }
            return DomainResult.Success();
        }
        finally
        {
            if (rentedPlaintext != null)
            {
                ArrayPool<byte>.Shared.Return(rentedPlaintext);
            }
            _scheduler.DecrementInboundRequest(requesterId);
        }
    }

    public async ValueTask<DomainResult> HandleIncomingChunkDataAsync(
        TransferSession session,
        PublicIdentityId senderId,
        ChunkDataFrame chunkFrame,
        ITransferStream stream,
        RootDirectoryPath destinationFolder,
        ITransferStreamPool? streamPool = null,
        CancellationToken ct = default)
    {
        // 1. Unsolicited check: if chunk was not scheduled/in-flight, drop immediately without disk write
        if (!_scheduler.IsChunkInFlight(chunkFrame.ChunkIndex))
        {
            return DomainResult.Failure(new DomainError("MultiStream.UnsolicitedChunk", $"Received unsolicited chunk index {chunkFrame.ChunkIndex.Value}."));
        }

        await _rateLimiter.ThrottleDownloadAsync(session.Id, TransferByteLength.FromBytes(chunkFrame.Data.Length), ct);

        // 2. Verify Merkle leaf hash ONCE inside session.VerifyAndRecordChunk (via DiskChunkAssembler) BEFORE writing to disk
        DomainResult assembleResult = await _assembler.AssembleChunkAsync(
            session,
            destinationFolder,
            chunkFrame.ChunkIndex,
            chunkFrame.Data,
            _clock,
            _sessionSync,
            ct);

        if (assembleResult.IsSuccess)
        {
            _scheduler.MarkCompleted(chunkFrame.ChunkIndex);
            if (streamPool != null)
            {
                await streamPool.BroadcastFrameAsync(new HaveFrame(chunkFrame.ChunkIndex), ct);
            }
            return assembleResult;
        }

        if (assembleResult.Error.Code == "Transfer.CryptographicVerificationFailed")
        {
            await HandlePeerHashFailureAsync(session, senderId, chunkFrame.ChunkIndex, stream);
            return DomainResult.Failure(new DomainError("MultiStream.CorruptedChunk", "Merkle leaf hash mismatch."));
        }

        _scheduler.ReleaseChunk(chunkFrame.ChunkIndex);
        return assembleResult;
    }

    public async ValueTask<DomainResult> PumpPeerStreamsAsync(
        TransferSession session,
        PublicIdentityId peerId,
        ITransferStreamPool streamPool,
        RootDirectoryPath destinationFolder,
        IDesktopFileStorage? fileStorage = null,
        SwarmCoordinator? swarmCoordinator = null,
        DirectWanPolicy wanPolicy = DirectWanPolicy.DisabledByDefault,
        TransportRoutingPreference routingPreference = TransportRoutingPreference.DirectPreferred,
        CancellationToken ct = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int streamCount = streamPool.ActiveStreams.Count;
        Task<DomainResult>[] workerTasks = new Task<DomainResult>[streamCount];

        for (int i = 0; i < streamCount; i++)
        {
            ITransferStream stream = streamPool.GetStream(StreamIndex.FromInt(i));
            workerTasks[i] = PumpSingleStreamAsync(
                session,
                peerId,
                stream,
                streamPool,
                destinationFolder,
                fileStorage,
                swarmCoordinator,
                wanPolicy,
                routingPreference,
                linkedCts,
                linkedCts.Token);
        }

        DomainResult[] results = await Task.WhenAll(workerTasks);
        foreach (DomainResult result in results)
        {
            if (result.IsFailure)
            {
                return result;
            }
        }

        return DomainResult.Success();
    }

    private async Task<DomainResult> PumpSingleStreamAsync(
        TransferSession session,
        PublicIdentityId peerId,
        ITransferStream stream,
        ITransferStreamPool streamPool,
        RootDirectoryPath destinationFolder,
        IDesktopFileStorage? fileStorage,
        SwarmCoordinator? swarmCoordinator,
        DirectWanPolicy wanPolicy,
        TransportRoutingPreference routingPreference,
        CancellationTokenSource linkedCts,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool isTerminal;
            lock (_sessionSync)
            {
                isTerminal = session.State == TransferSessionState.Completed ||
                             session.State == TransferSessionState.Cancelled ||
                             session.State == TransferSessionState.Failed;
            }

            if (isTerminal)
            {
                try { linkedCts.Cancel(); } catch (ObjectDisposedException) { }
                return DomainResult.Success();
            }

            // Fill pipeline window on this stream with chunks possessed by THIS peer
            while (_scheduler.CanRequest(peerId))
            {
                ChunkIndex? nextChunk;
                lock (_sessionSync)
                {
                    if (session.IsDownloadComplete)
                    {
                        nextChunk = null;
                    }
                    else
                    {
                        Bitfield required = session.SelectedFiles != null
                            ? session.Manifest.GetRequiredChunks(session.SelectedFiles)
                            : Bitfield.Full(session.Manifest.TotalChunks);

                        nextChunk = RarestFirstChunkSelector.SelectNextChunkForPeer(
                            peerId,
                            session.LocalBitfield,
                            required,
                            session.SwarmMembers,
                            _scheduler.InFlightChunks);

                        if (nextChunk.HasValue && !_scheduler.TrySchedule(peerId, nextChunk.Value))
                        {
                            nextChunk = null;
                        }
                    }
                }

                if (!nextChunk.HasValue)
                {
                    break;
                }

                await stream.SendFrameAsync(new RequestChunkFrame(nextChunk.Value), ct);
            }

            bool isDownloadDone;
            lock (_sessionSync)
            {
                isDownloadDone = session.Role == TransferRole.Recipient &&
                                 session.IsDownloadComplete &&
                                 session.State != TransferSessionState.Seeding;
            }

            if (isDownloadDone)
            {
                try { linkedCts.Cancel(); } catch (ObjectDisposedException) { }
                return DomainResult.Success();
            }

            IStreamFramePayload frame;
            try
            {
                frame = await stream.ReceiveFrameAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return DomainResult.Success();
            }
            catch (Exception) when (ct.IsCancellationRequested || session.State == TransferSessionState.Completed)
            {
                return DomainResult.Success();
            }
            catch (System.Threading.Channels.ChannelClosedException)
            {
                return DomainResult.Success();
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Queue empty") || ex.Message.Contains("closed"))
            {
                return DomainResult.Success();
            }

            swarmCoordinator?.RecordPeerActivity(peerId);

            switch (frame)
            {
                case ChunkDataFrame chunkData:
                {
                    try
                    {
                        DomainResult result = await HandleIncomingChunkDataAsync(
                            session,
                            peerId,
                            chunkData,
                            stream,
                            destinationFolder,
                            streamPool,
                            ct);

                        if (result.IsFailure)
                        {
                            return result;
                        }

                        if (session.Role == TransferRole.Recipient && session.IsDownloadComplete)
                        {
                            try { linkedCts.Cancel(); } catch (ObjectDisposedException) { }
                            return DomainResult.Success();
                        }
                        break;
                    }
                    finally
                    {
                        chunkData.ReleaseBuffer();
                    }
                }

                case RequestChunkFrame reqFrame when fileStorage != null:
                {
                    bool weChokingPeer;
                    lock (_sessionSync)
                    {
                        SwarmMember? member = session.SwarmMembers.FirstOrDefault(m => m.PeerId == peerId);
                        weChokingPeer = member != null && member.WeChokingPeer == PeerChokeStatus.Choked;
                    }

                    if (!weChokingPeer)
                    {
                        DomainResult uploadResult = await HandleRequestChunkAsync(
                            session,
                            peerId,
                            reqFrame,
                            stream,
                            fileStorage,
                            destinationFolder,
                            ct);

                        if (uploadResult.IsFailure && uploadResult.Error.Code == "MultiStream.QueueFull")
                        {
                            return uploadResult;
                        }
                    }
                    break;
                }

                case HaveFrame haveFrame:
                {
                    lock (_sessionSync)
                    {
                        session.RecordPeerHave(peerId, haveFrame.ChunkIndex);
                    }
                    break;
                }

                case BitfieldFrame bitfieldFrame:
                {
                    lock (_sessionSync)
                    {
                        session.RecordPeerBitfield(peerId, bitfieldFrame.Bitfield);
                    }
                    break;
                }

                case UnchokeFrame:
                {
                    lock (_sessionSync)
                    {
                        session.RecordPeerChokingUs(peerId, PeerChokeStatus.Unchoked);
                    }
                    break;
                }

                case ChokeFrame:
                {
                    lock (_sessionSync)
                    {
                        session.RecordPeerChokingUs(peerId, PeerChokeStatus.Choked);
                    }
                    _scheduler.ReleasePeer(peerId);
                    return DomainResult.Success();
                }

                case InterestedFrame:
                {
                    lock (_sessionSync)
                    {
                        session.RecordPeerInterestedInUs(peerId, PeerInterestStatus.Interested);
                        session.SetWeChokingPeer(peerId, PeerChokeStatus.Unchoked);
                    }
                    await stream.SendFrameAsync(new UnchokeFrame(), ct);
                    break;
                }

                case NotInterestedFrame:
                {
                    lock (_sessionSync)
                    {
                        session.RecordPeerInterestedInUs(peerId, PeerInterestStatus.NotInterested);
                    }
                    break;
                }

                case CancelChunkFrame cancelFrame:
                {
                    _scheduler.ReleaseChunk(cancelFrame.ChunkIndex);
                    break;
                }

                case PexPeersFrame pexFrame when swarmCoordinator != null && routingPreference != TransportRoutingPreference.RelayOnly:
                {
                    if (swarmCoordinator.ProcessIncomingPex(peerId, pexFrame.Candidates, wanPolicy, null, out var accepted, routingPreference) &&
                        accepted.Count > 0)
                    {
                        await streamPool.ConnectDirectAsync(accepted, ct);
                    }
                    break;
                }

                case KeepAliveFrame:
                    break;
            }
        }

        return DomainResult.Success();
    }

    private async ValueTask HandlePeerHashFailureAsync(
        TransferSession session,
        PublicIdentityId senderId,
        ChunkIndex chunkIndex,
        ITransferStream stream)
    {
        lock (_sessionSync)
        {
            session.SetWeChokingPeer(senderId, PeerChokeStatus.Choked);
            int current = _peerOffenses.TryGetValue(senderId, out int count) ? count : 0;
            _peerOffenses[senderId] = current + 1;
        }
        _scheduler.ReleaseChunk(chunkIndex);
        await stream.DisposeAsync();
    }

    private sealed class ArrayPoolBufferOwner : IDisposable
    {
        private byte[]? _buffer;
        public ArrayPoolBufferOwner(byte[] buffer) => _buffer = buffer;
        public void Dispose()
        {
            byte[]? b = Interlocked.Exchange(ref _buffer, null);
            if (b != null)
            {
                ArrayPool<byte>.Shared.Return(b);
            }
        }
    }
}
