using System.Buffers;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.IngressControl;
using Percolator.Apps.FileTransfer.Features.SwarmCoordination;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;
using INetworkEndpointDiscoveryPort = Percolator.Apps.FileTransfer.Ports.INetworkEndpointDiscoveryPort;

namespace Percolator.Apps.FileTransfer.Features.TransferNegotiation;

public sealed class FileTransferActionHandler : IFileTransferActionHandler
{
    private readonly ITransferSessionRepository _sessionRepository;
    private readonly IDesktopFileStorage _fileStorage;
    private readonly IPayloadSender _payloadSender;
    private readonly IPayloadSerializer _serializer;
    private readonly IDistributedTrackerPort _trackerPort;
    private readonly IDateTimeProvider _clock;
    private readonly IBlobStorageService _blobStorage;
    private readonly INetworkEndpointDiscoveryPort _endpointDiscovery;
    private readonly ITransferSessionRuntime _runtime;
    private readonly ITransferSessionCertificateStore _certificateStore;
    private readonly FileTransferIngressFilter _ingressFilter;
    private readonly ITransferSessionTransportStore _transportStore;
    private readonly IRelayTransferCredentialClient _relayTransferCredentialClient;
    private readonly IChannelRelayLookup _channelRelayLookup;
    private readonly IRelayBlobClient _relayBlobClient;
    private readonly ILogger<FileTransferActionHandler> _logger;

    public FileTransferActionHandler(
        ITransferSessionRepository sessionRepository,
        IDesktopFileStorage fileStorage,
        IPayloadSender payloadSender,
        IPayloadSerializer serializer,
        IDistributedTrackerPort trackerPort,
        IDateTimeProvider clock,
        FileTransferIngressFilter ingressFilter,
        IBlobStorageService blobStorage,
        INetworkEndpointDiscoveryPort endpointDiscovery,
        ITransferSessionRuntime runtime,
        ITransferSessionCertificateStore certificateStore,
        ITransferSessionTransportStore transportStore,
        IRelayTransferCredentialClient relayTransferCredentialClient,
        IChannelRelayLookup channelRelayLookup,
        IRelayBlobClient relayBlobClient,
        ILogger<FileTransferActionHandler> logger)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _fileStorage = fileStorage ?? throw new ArgumentNullException(nameof(fileStorage));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        _trackerPort = trackerPort ?? throw new ArgumentNullException(nameof(trackerPort));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _ingressFilter = ingressFilter ?? throw new ArgumentNullException(nameof(ingressFilter));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _endpointDiscovery = endpointDiscovery ?? throw new ArgumentNullException(nameof(endpointDiscovery));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _certificateStore = certificateStore ?? throw new ArgumentNullException(nameof(certificateStore));
        _transportStore = transportStore ?? throw new ArgumentNullException(nameof(transportStore));
        _relayTransferCredentialClient = relayTransferCredentialClient ?? throw new ArgumentNullException(nameof(relayTransferCredentialClient));
        _channelRelayLookup = channelRelayLookup ?? throw new ArgumentNullException(nameof(channelRelayLookup));
        _relayBlobClient = relayBlobClient ?? throw new ArgumentNullException(nameof(relayBlobClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult<TransferSessionId>> InitiateTransferAsync(
        ChannelId channelId,
        PublicIdentityId localInitiator,
        IReadOnlyList<PublicIdentityId> recipients,
        RootDirectoryPath sourceRoot,
        IReadOnlyList<SanitizedRelativePath> filePaths,
        DirectWanPolicy wanPolicy,
        RootBundleName? customBundleName = null,
        SeedRatio? targetSeedRatio = null,
        bool isGroupTransfer = false,
        IProgress<TransferPreparationProgress>? preparationProgress = null,
        CancellationToken ct = default)
    {
        if (!_ingressFilter.IsEnabled)
        {
            return DomainResult<TransferSessionId>.Failure(
                new DomainError(FileTransferIngressFilter.PolicyDisabledErrorCode, FileTransferIngressFilter.PrivacyNotice));
        }

        if (recipients == null || recipients.Count == 0)
            return DomainResult<TransferSessionId>.Failure(new DomainError("Transfer.NoRecipients", "Must specify at least one recipient."));

        if (filePaths == null || filePaths.Count == 0)
            return DomainResult<TransferSessionId>.Failure(new DomainError("Transfer.NoFiles", "Must specify at least one file to transfer."));

        if (filePaths.Count > IngressTransferOfferValidator.MaxFilesPerBundle)
            return DomainResult<TransferSessionId>.Failure(new DomainError("Transfer.FileLimitExceeded", $"File count ({filePaths.Count}) exceeds maximum allowed ({IngressTransferOfferValidator.MaxFilesPerBundle})."));

        // Scan files via IDesktopFileStorage and build contiguous FileEntries
        List<FileEntry> entries = new(filePaths.Count);
        long cumulativeOffset = 0;
        for (int i = 0; i < filePaths.Count; i++)
        {
            SanitizedRelativePath relPath = filePaths[i];
            ResolvedFilePath absPath = ResolvedFilePath.Resolve(sourceRoot, relPath);
            FileMetadataResult metadata = await _fileStorage.GetFileMetadataAsync(absPath, ct).ConfigureAwait(false);
            if (!metadata.Exists)
                return DomainResult<TransferSessionId>.Failure(new DomainError("Transfer.FileNotFound", $"File not found: '{relPath.Value}'."));

            BundleByteOffset startOffset = BundleByteOffset.FromOffset(cumulativeOffset);
            entries.Add(new FileEntry(FileIndex.FromInt(i), relPath, metadata.Size, startOffset, metadata.LastModifiedUtc));
            cumulativeOffset += metadata.Size.Bytes;

            preparationProgress?.Report(new TransferPreparationProgress(
                FilesScanned: i + 1,
                TotalFiles: filePaths.Count,
                ChunksHashed: 0,
                TotalChunks: 0));
        }

        if (cumulativeOffset > IngressTransferOfferValidator.MaxBundleSizeBytes)
            return DomainResult<TransferSessionId>.Failure(new DomainError("Transfer.SizeLimitExceeded", "Bundle total size exceeds 16 TB."));

        TotalBundleBytes totalBundleBytes = TotalBundleBytes.FromBytes(cumulativeOffset);
        ChunkSizeBytes chunkSize = ChunkSizeBytes.SelectOptimalForBundle(totalBundleBytes);
        int chunkCount = (int)Math.Max(1, (cumulativeOffset + chunkSize.Bytes - 1) / chunkSize.Bytes);
        if (chunkCount > IngressTransferOfferValidator.MaxChunksPerBundle)
            return DomainResult<TransferSessionId>.Failure(new DomainError("Transfer.ChunkLimitExceeded", "Bundle total chunk count exceeds 1,000,000."));

        // File-sequential streaming reader + bounded parallel SHA-256 hashing stage
        ChunkHash[] leafHashes = new ChunkHash[chunkCount];
        int chunksHashed = 0;

        if (cumulativeOffset == 0)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(chunkSize.Bytes);
            try
            {
                leafHashes[0] = MerkleTreeBuilder.HashLeaf(ReadOnlySpan<byte>.Empty);
                preparationProgress?.Report(new TransferPreparationProgress(
                    FilesScanned: filePaths.Count,
                    TotalFiles: filePaths.Count,
                    ChunksHashed: 1,
                    TotalChunks: 1));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
        else
        {
            int maxWorkers = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
            var hashChannel = Channel.CreateBounded<(int ChunkIdx, byte[] Buffer, int Length)>(
                new BoundedChannelOptions(maxWorkers * 2)
                {
                    SingleReader = false,
                    SingleWriter = true,
                    FullMode = BoundedChannelFullMode.Wait
                });

            Task[] workers = new Task[maxWorkers];
            for (int w = 0; w < maxWorkers; w++)
            {
                workers[w] = Task.Run(async () =>
                {
                    while (await hashChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                    {
                        while (hashChannel.Reader.TryRead(out (int ChunkIdx, byte[] Buffer, int Length) item))
                        {
                            try
                            {
                                leafHashes[item.ChunkIdx] = MerkleTreeBuilder.HashLeaf(item.Buffer.AsSpan(0, item.Length));
                                int hashed = Interlocked.Increment(ref chunksHashed);
                                preparationProgress?.Report(new TransferPreparationProgress(
                                    FilesScanned: filePaths.Count,
                                    TotalFiles: filePaths.Count,
                                    ChunksHashed: hashed,
                                    TotalChunks: chunkCount));
                            }
                            finally
                            {
                                ArrayPool<byte>.Shared.Return(item.Buffer, clearArray: true);
                            }
                        }
                    }
                }, ct);
            }

            int currentChunkIdx = 0;
            byte[] currentChunkBuf = ArrayPool<byte>.Shared.Rent(chunkSize.Bytes);
            int currentChunkOffset = 0;
            int expectedBytesForChunk = (int)Math.Min((long)chunkSize.Bytes, cumulativeOffset - ((long)currentChunkIdx * chunkSize.Bytes));

            try
            {
                for (int f = 0; f < entries.Count; f++)
                {
                    FileEntry entry = entries[f];
                    if (entry.FileSize.Bytes == 0)
                    {
                        continue;
                    }

                    long fileOffset = 0;
                    long fileRemaining = entry.FileSize.Bytes;
                    ResolvedFilePath filePath = ResolvedFilePath.Resolve(sourceRoot, entry.RelativePath);

                    while (fileRemaining > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        int spaceInChunk = expectedBytesForChunk - currentChunkOffset;
                        int bytesToRead = (int)Math.Min(fileRemaining, (long)spaceInChunk);

                        int bytesRead = await _fileStorage.ReadChunkIntoAsync(
                            filePath,
                            FileByteOffset.FromOffset(fileOffset),
                            currentChunkBuf.AsMemory(currentChunkOffset, bytesToRead),
                            ct).ConfigureAwait(false);

                        if (bytesRead < bytesToRead)
                        {
                            throw new EndOfStreamException(
                                $"Unexpected end of stream while reading '{entry.RelativePath.Value}'. Expected {bytesToRead} bytes, read {bytesRead}.");
                        }

                        fileOffset += bytesRead;
                        fileRemaining -= bytesRead;
                        currentChunkOffset += bytesRead;

                        if (currentChunkOffset == expectedBytesForChunk)
                        {
                            await hashChannel.Writer.WriteAsync(
                                (currentChunkIdx, currentChunkBuf, expectedBytesForChunk),
                                ct).ConfigureAwait(false);

                            currentChunkIdx++;
                            if (currentChunkIdx < chunkCount)
                            {
                                currentChunkBuf = ArrayPool<byte>.Shared.Rent(chunkSize.Bytes);
                                currentChunkOffset = 0;
                                expectedBytesForChunk = (int)Math.Min((long)chunkSize.Bytes, cumulativeOffset - ((long)currentChunkIdx * chunkSize.Bytes));
                            }
                            else
                            {
                                currentChunkBuf = null!;
                            }
                        }
                    }
                }

                hashChannel.Writer.Complete();
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                hashChannel.Writer.TryComplete(ex);
                try
                {
                    await Task.WhenAll(workers).ConfigureAwait(false);
                }
                catch
                {
                }

                if (currentChunkBuf != null)
                {
                    ArrayPool<byte>.Shared.Return(currentChunkBuf, clearArray: true);
                }
                while (hashChannel.Reader.TryRead(out (int ChunkIdx, byte[] Buffer, int Length) remaining))
                {
                    ArrayPool<byte>.Shared.Return(remaining.Buffer, clearArray: true);
                }
                throw;
            }
        }

        MerkleTreeIndex merkleTree = MerkleTreeBuilder.BuildFromLeaves(leafHashes);
        TransferSessionId sessionId = TransferSessionId.New();
        string fallbackName = Path.GetFileName(sourceRoot.Value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(fallbackName)) fallbackName = "Transfer";
        RootBundleName bundleTitle = customBundleName ?? RootBundleName.Parse(fallbackName);
        TransferManifest manifest = TransferManifest.Create(sessionId, bundleTitle, chunkSize, merkleTree, entries);

        SwarmRendezvousId rendezvousId = SwarmRendezvousId.Generate();
        EphemeralSwarmPeerId ephemeralPeerId = EphemeralSwarmPeerId.Generate();
        StreamAuthToken streamAuthToken = StreamAuthToken.Generate();
        SeedRatio enforcedSeedRatio = targetSeedRatio ?? SeedRatio.Unlimited;
        bool effectiveIsGroup = isGroupTransfer || recipients.Count > 1;

        TransferSession session = effectiveIsGroup
            ? TransferSession.CreateOutgoingMultiPeer(sessionId, localInitiator, recipients, manifest, enforcedSeedRatio, _clock)
            : TransferSession.CreateOutgoing1to1(sessionId, localInitiator, recipients[0], manifest, enforcedSeedRatio, _clock);

        IReadOnlyList<DirectEndpointCandidate> rawCandidates = await _endpointDiscovery.DiscoverLocalCandidatesAsync(wanPolicy, ct);
        IReadOnlyList<DirectEndpointCandidate> candidates = PexRateLimiter.FilterAndDeduplicate(rawCandidates, wanPolicy);

        // All swarm coordination endpoints resolve locally from the channel's anchored relay;
        // peer-supplied relay URIs are never dialed.
        var relayResolve = await _channelRelayLookup.ResolveRelayAsync(channelId, ct).ConfigureAwait(false);
        if (relayResolve.IsFailure)
            return DomainResult<TransferSessionId>.Failure(relayResolve.Error);
        RelayEndpoint relayEndpoint = relayResolve.Value;

        DomainResult<RelayTransferCredential> credentialResult = await _relayTransferCredentialClient.GetTransferCredentialAsync(
            relayEndpoint,
            localInitiator,
            ct).ConfigureAwait(false);
        if (credentialResult.IsFailure)
            return DomainResult<TransferSessionId>.Failure(credentialResult.Error);
        RelayTransferCredential transferCredential = credentialResult.Value;

        ReadOnlyMemory<byte> serializedManifest = _serializer.Serialize(manifest);
        ManifestDistribution manifestDist;
        BlobReference? uploadedManifestBlob = null;
        if (serializedManifest.Length <= IngressTransferOfferValidator.MaxInlineManifestBytes)
        {
            manifestDist = ManifestDistribution.FromInline(InlineManifestData.FromSpan(serializedManifest.Span));
        }
        else
        {
            using MemoryStream manifestStream = new(serializedManifest.ToArray(), writable: false);
            var uploadRequest = new BlobUploadRequest(
                manifestStream,
                "application/x-percolator-manifest",
                serializedManifest.Length,
                channelId);

            DomainResult<BlobUploadResult> uploadResult = await _blobStorage.UploadBlobAsync(uploadRequest, ct: ct);
            if (uploadResult.IsFailure)
                return DomainResult<TransferSessionId>.Failure(uploadResult.Error);

            BlobReference blobRef = uploadResult.Value.Reference;
            if (string.IsNullOrWhiteSpace(blobRef.RelayEndpointUri))
                return DomainResult<TransferSessionId>.Failure(new DomainError("Transfer.MissingRelayEndpoint", "Manifest blob upload did not return a relay endpoint URI."));

            uploadedManifestBlob = blobRef;
            manifestDist = ManifestDistribution.FromBlob(new ManifestBlobDescriptor(
                blobRef.Id,
                ChunkHash.FromBytes(blobRef.CiphertextSha256),
                TotalBundleBytes.FromBytes(serializedManifest.Length),
                RelayPipeEndpointUri.Parse(blobRef.RelayEndpointUri),
                blobRef.EncryptionKey,
                blobRef.BaseNonce));
        }

        // Cert minted last so early failures leave zero persisted artifacts.
        using TransferSessionCertificateMaterial certMaterial = await _certificateStore.GetOrCreateAsync(sessionId, ct);

        // Announce as Seeder to the blinded Exchange swarm tracker (zero Persona IDs, zero IP candidates)
        var announceOutcome = await _trackerPort.AnnounceAsync(
            rendezvousId,
            ephemeralPeerId,
            SwarmPeerRole.Seeder,
            relayEndpoint,
            transferCredential,
            ct: ct);
        if (announceOutcome.IsFailure)
        {
            // The uploaded manifest blob would be orphaned remotely — best-effort delete;
            // never mask the original announce error.
            if (uploadedManifestBlob is { } orphanBlob)
            {
                try
                {
                    await _relayBlobClient.DeleteBlobAsync(new Uri(orphanBlob.RelayEndpointUri!), orphanBlob.Id, ct).ConfigureAwait(false);
                }
                catch (Exception deleteEx)
                {
                    _logger.LogWarning(deleteEx, "Failed to delete orphaned manifest blob {BlobId} after announce failure.", orphanBlob.Id);
                }
            }

            await _runtime.StopSessionAsync(sessionId, deleteCertificate: true, ct);
            session.MarkFailed(TransferTerminationReason.NetworkError, _clock);
            await _sessionRepository.SaveSessionAsync(session, ct);
            return DomainResult<TransferSessionId>.Failure(announceOutcome.Error);
        }

        SwarmAnnounceResult announceResult = announceOutcome.Value;

        var transportContext = new TransferSessionTransportContext(
            sessionId,
            channelId,
            localInitiator,
            rendezvousId,
            ephemeralPeerId,
            streamAuthToken,
            wanPolicy,
            RelayRendezvous: null,
            candidates,
            sourceRoot,
            IsGroupTransfer: effectiveIsGroup,
            SenderCertSha256: certMaterial.Fingerprint);

        await _sessionRepository.SaveSessionAsync(session, ct);
        await _transportStore.SaveTransportContextAsync(transportContext, ct);
        await _runtime.StartOrUpdateSessionAsync(
            session,
            transportContext,
            sourceRoot,
            announceResult.StunEndpoint,
            announceResult.SupportsTransferPipe,
            announceResult.ExchangeEndpoint,
            ct);

        FileTransferOfferPayload offerPayload = new(
            sessionId,
            TransferBundleSummary.Create(bundleTitle, manifest.TotalSize, manifest.TotalFiles, chunkSize, manifest.TotalChunks, merkleTree.Root),
            manifestDist,
            rendezvousId,
            streamAuthToken,
            RelayRendezvous: null,
            candidates,
            certMaterial.Fingerprint,
            effectiveIsGroup);

        byte[] inBandBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Offer, offerPayload);
        OutboundPayloadContext outboundContext = FileTransferControlFraming.BuildOutboundContext(
            channelId,
            localInitiator,
            effectiveIsGroup ? null : recipients[0],
            effectiveIsGroup,
            inBandBytes);

        DomainResult sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct);
        if (sendResult.IsFailure)
        {
            await _runtime.StopSessionAsync(sessionId, deleteCertificate: true, ct);
            session.MarkFailed(TransferTerminationReason.NetworkError, _clock);
            await _sessionRepository.SaveSessionAsync(session, ct);
            return DomainResult<TransferSessionId>.Failure(sendResult.Error);
        }

        return DomainResult<TransferSessionId>.Success(sessionId);
    }

    public async ValueTask<DomainResult> AcceptTransferAsync(
        TransferSessionId sessionId,
        RootDirectoryPath destinationFolder,
        SelectedFileIndices? selectedFiles = null,
        CancellationToken ct = default)
    {
        if (!_ingressFilter.IsEnabled)
        {
            return DomainResult.Failure(
                new DomainError(FileTransferIngressFilter.PolicyDisabledErrorCode, FileTransferIngressFilter.PrivacyNotice));
        }

        TransferSession? session = await _sessionRepository.GetSessionByIdAsync(sessionId, ct);
        if (session == null)
            return DomainResult.Failure(new DomainError("Transfer.NotFound", "Transfer session was not found."));

        if (session.State != TransferSessionState.PendingConsent)
            return DomainResult.Failure(new DomainError("Transfer.InvalidState", $"Cannot accept transfer in state '{session.State}'."));

        SelectedFileIndices chosenFiles = selectedFiles ?? SelectedFileIndices.All(session.Manifest.TotalFiles);
        if (chosenFiles.SelectedCount == 0)
            return DomainResult.Failure(new DomainError("Transfer.EmptySelection", "At least one file must be selected."));

        TransferSessionTransportContext? transportContext = await _transportStore.GetTransportContextAsync(sessionId, ct);
        if (transportContext == null)
        {
            return DomainResult.Failure(new DomainError(
                "Transfer.TransportContextNotFound",
                $"Transport context for transfer session '{sessionId}' was not found."));
        }

        // Resolve + credential before the AcceptTransfer mutation: failure leaves PendingConsent intact.
        var relayResolve = await _channelRelayLookup.ResolveRelayAsync(transportContext.ChannelId, ct).ConfigureAwait(false);
        if (relayResolve.IsFailure)
            return DomainResult.Failure(relayResolve.Error);
        RelayEndpoint relayEndpoint = relayResolve.Value;

        DomainResult<RelayTransferCredential> credentialResult = await _relayTransferCredentialClient.GetTransferCredentialAsync(
            relayEndpoint,
            transportContext.LocalIdentityId,
            ct).ConfigureAwait(false);
        if (credentialResult.IsFailure)
            return DomainResult.Failure(credentialResult.Error);
        RelayTransferCredential transferCredential = credentialResult.Value;

        // Selective Disk Space Pre-flight Check
        long requiredBytes = 0;
        foreach (FileIndex idx in chosenFiles.Indices)
        {
            requiredBytes += session.Manifest.Files[idx.Value].FileSize.Bytes;
        }

        DiskSpacePreflightResult diskCheck = await _fileStorage.CheckDiskSpaceAsync(
            destinationFolder,
            TotalBundleBytes.FromBytes(requiredBytes),
            ct);

        if (!diskCheck.HasSufficientSpace)
            return DomainResult.Failure(new DomainError("Storage.InsufficientSpace", $"Insufficient disk space. Required: {requiredBytes} bytes."));

        // Scan existing partial files on disk to compute resumption bitfield (fast-path if directory is empty)
        bool hasExistingFiles = await _fileStorage.HasAnyExistingTransferFilesAsync(
            destinationFolder,
            session.Manifest,
            chosenFiles,
            ct).ConfigureAwait(false);

        Bitfield resumptionBitfield = hasExistingFiles
            ? await _fileStorage.ScanAndComputeBitfieldAsync(
                destinationFolder,
                session.Manifest,
                chosenFiles,
                ct).ConfigureAwait(false)
            : Bitfield.Empty(session.Manifest.TotalChunks);

        DomainResult acceptResult = session.AcceptTransfer(chosenFiles, _clock, resumptionBitfield);
        if (acceptResult.IsFailure)
            return acceptResult;

        session.RegisterSwarmMember(
            session.InitiatorId,
            Bitfield.Full(session.Manifest.TotalChunks),
            _clock,
            peerChokingUs: PeerChokeStatus.Unchoked,
            weChokingPeer: PeerChokeStatus.Unchoked);

        // Immediate Finalization for Zero-Byte or Already-Verified Resumed Files
        foreach (FileIndex idx in chosenFiles.Indices)
        {
            FileEntry file = session.Manifest.Files[idx.Value];
            if (file.FileSize.Bytes == 0 || session.IsFileComplete(file))
            {
                ResolvedFilePath path = ResolvedFilePath.Resolve(destinationFolder, file.RelativePath);
                await _fileStorage.FinalizeFileAsync(path, file.LastModifiedUtc, ct);
            }
        }

        // Pre-allocate remaining non-empty files
        await _fileStorage.PreAllocateFilesAsync(destinationFolder, session.Manifest, chosenFiles, ct);
        await _sessionRepository.SaveSessionAsync(session, ct);

        using TransferSessionCertificateMaterial certMaterial = await _certificateStore.GetOrCreateAsync(sessionId, ct);

        DirectWanPolicy wanPolicy = transportContext.WanPolicy;
        bool relayOnlyActive = transportContext.RelayRendezvous != null && transportContext.DirectCandidates.Count == 0;

        IReadOnlyList<DirectEndpointCandidate> rawReceiverCandidates = relayOnlyActive
            ? []
            : await _endpointDiscovery.DiscoverLocalCandidatesAsync(wanPolicy, ct);
        IReadOnlyList<DirectEndpointCandidate> receiverCandidates = relayOnlyActive
            ? []
            : PexRateLimiter.FilterAndDeduplicate(rawReceiverCandidates, wanPolicy);

        ChannelId channelId = transportContext.ChannelId;
        PublicIdentityId localSenderId = transportContext.LocalIdentityId;

        TransferSessionTransportContext updatedContext = transportContext with { LocalRootPath = destinationFolder };
        await _transportStore.SaveTransportContextAsync(updatedContext, ct);

        // Announce to blinded Exchange swarm tracker (zero Persona IDs, zero IP candidates)
        SwarmPeerRole role = session.IsDownloadComplete ? SwarmPeerRole.Seeder : SwarmPeerRole.Leecher;
        var announceOutcome = await _trackerPort.AnnounceAsync(
            updatedContext.SwarmRendezvousId,
            updatedContext.EphemeralPeerId,
            role,
            relayEndpoint,
            transferCredential,
            ct: ct);
        if (announceOutcome.IsFailure)
        {
            await _runtime.StopSessionAsync(sessionId, deleteCertificate: false, ct);
            session.MarkFailed(TransferTerminationReason.NetworkError, _clock);
            await _sessionRepository.SaveSessionAsync(session, ct);
            return DomainResult.Failure(announceOutcome.Error);
        }

        SwarmAnnounceResult announceResult = announceOutcome.Value;

        await _runtime.StartOrUpdateSessionAsync(
            session,
            updatedContext,
            destinationFolder,
            announceResult.StunEndpoint,
            announceResult.SupportsTransferPipe,
            announceResult.ExchangeEndpoint,
            ct);

        if (updatedContext.SenderCertSha256 != null)
        {
            await _runtime.RegisterPinnedPeerCertificateAsync(
                sessionId,
                session.InitiatorId,
                updatedContext.SenderCertSha256,
                ct: ct);
        }

        TransportRoutingPreference routingPref = (transportContext.DirectCandidates.Count > 0 || receiverCandidates.Count > 0)
            ? TransportRoutingPreference.DirectPreferred
            : TransportRoutingPreference.RelayOnly;

        if (transportContext is { IsGroupTransfer: true })
        {
            // Group V2 SenderKey broadcast: all group members pin our cert fingerprint and swarm directly
            FileTransferPeerJoinPayload peerJoinPayload = new(
                sessionId,
                transportContext.EphemeralPeerId,
                certMaterial.Fingerprint);

            byte[] peerJoinBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.PeerJoin, peerJoinPayload);
            OutboundPayloadContext groupJoinContext = FileTransferControlFraming.BuildOutboundContext(
                channelId,
                localSenderId,
                directRecipientId: null,
                isGroupTransfer: true,
                peerJoinBytes);

            DomainResult sendResult = await _payloadSender.SendPayloadAsync(groupJoinContext, ct);
            if (sendResult.IsFailure)
            {
                await _runtime.StopSessionAsync(sessionId, deleteCertificate: false, ct);
                session.MarkFailed(TransferTerminationReason.NetworkError, _clock);
                await _sessionRepository.SaveSessionAsync(session, ct);
                return sendResult;
            }
        }
        else
        {
            // Send in-band 1:1 accept payload over Double Ratchet from local recipient back to session.InitiatorId
            FileTransferAcceptPayload acceptPayload = new(
                sessionId,
                receiverCandidates,
                routingPref,
                session.LocalBitfield,
                certMaterial.Fingerprint);

            byte[] inBandBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Accept, acceptPayload);
            OutboundPayloadContext outboundContext = FileTransferControlFraming.BuildOutboundContext(
                channelId,
                localSenderId,
                directRecipientId: session.InitiatorId,
                isGroupTransfer: false,
                inBandBytes);

            DomainResult sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct);
            if (sendResult.IsFailure)
            {
                await _runtime.StopSessionAsync(sessionId, deleteCertificate: false, ct);
                session.MarkFailed(TransferTerminationReason.NetworkError, _clock);
                await _sessionRepository.SaveSessionAsync(session, ct);
                return sendResult;
            }
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> PauseTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)
    {
        TransferSession? session = _runtime.GetActiveSession(sessionId)
            ?? await _sessionRepository.GetSessionByIdAsync(sessionId, ct);
        if (session == null) return DomainResult.Failure(new DomainError("Transfer.NotFound", "Session not found."));

        DomainResult result = session.Pause(_clock);
        if (result.IsSuccess)
        {
            await _sessionRepository.SaveSessionAsync(session, ct);
            bool wasActiveInRuntime = _runtime.HasActiveSession(sessionId);
            await _runtime.StopSessionAsync(sessionId, deleteCertificate: false, ct);

            if (!wasActiveInRuntime)
            {
                TransferSessionTransportContext? transportContext = await _transportStore.GetTransportContextAsync(sessionId, ct);
                if (transportContext != null)
                {
                    await UnregisterFromTrackerAsync(transportContext, ct).ConfigureAwait(false);
                }
            }
        }
        return result;
    }

    public async ValueTask<DomainResult> ResumeTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)
    {
        TransferSession? session = _runtime.GetActiveSession(sessionId)
            ?? await _sessionRepository.GetSessionByIdAsync(sessionId, ct);
        if (session == null) return DomainResult.Failure(new DomainError("Transfer.NotFound", "Session not found."));

        bool resumingFromVaultLock = !_runtime.HasActiveSession(sessionId) &&
            session.State is TransferSessionState.InFlight or TransferSessionState.Seeding or TransferSessionState.Stalled;

        // Resolve + credential before the Resume mutation so failure leaves Paused state intact.
        TransferSessionTransportContext? transportContext = await _transportStore.GetTransportContextAsync(sessionId, ct);
        RelayEndpoint? relayEndpoint = null;
        RelayTransferCredential? transferCredential = null;
        if (transportContext != null)
        {
            var relayResolve = await _channelRelayLookup.ResolveRelayAsync(transportContext.ChannelId, ct).ConfigureAwait(false);
            if (relayResolve.IsFailure)
                return DomainResult.Failure(relayResolve.Error);
            relayEndpoint = relayResolve.Value;

            DomainResult<RelayTransferCredential> credentialResult = await _relayTransferCredentialClient.GetTransferCredentialAsync(
                relayEndpoint,
                transportContext.LocalIdentityId,
                ct).ConfigureAwait(false);
            if (credentialResult.IsFailure)
                return DomainResult.Failure(credentialResult.Error);
            transferCredential = credentialResult.Value;
        }

        DomainResult result = resumingFromVaultLock
            ? DomainResult.Success()
            : session.Resume(_clock);

        if (result.IsSuccess)
        {
            if (transportContext?.LocalRootPath != null &&
                session.Role == TransferRole.Recipient &&
                !session.IsDownloadComplete)
            {
                SelectedFileIndices chosenFiles = session.SelectedFiles ?? SelectedFileIndices.All(session.Manifest.TotalFiles);
                Bitfield scannedBitfield = await _fileStorage.ScanAndComputeBitfieldAsync(
                    transportContext.LocalRootPath,
                    session.Manifest,
                    chosenFiles,
                    ct);

                session.ApplyResumptionBitfield(scannedBitfield, _clock);
            }

            if (transportContext != null && relayEndpoint is { } announceEndpoint && transferCredential is { } announceCredential)
            {
                SwarmPeerRole role = session.Role == TransferRole.Sender || session.IsDownloadComplete
                    ? SwarmPeerRole.Seeder
                    : SwarmPeerRole.Leecher;

                // The tracker client's peer_key seed is RAM-only — after a restart the
                // old slot can't be proven, so resume under a fresh ephemeral peer id.
                // The abandoned slot expires at the relay's 5-min TTL.
                var rotatedPeerId = EphemeralSwarmPeerId.Generate();
                var announceOutcome = await _trackerPort.AnnounceAsync(
                    transportContext.SwarmRendezvousId,
                    rotatedPeerId,
                    role,
                    announceEndpoint,
                    announceCredential,
                    ct: ct);
                if (announceOutcome.IsFailure)
                {
                    // Revert the in-memory transition: the session object may be shared
                    // with _runtime — persisted state never left Paused.
                    if (!resumingFromVaultLock)
                    {
                        session.Pause(_clock);
                    }
                    return DomainResult.Failure(announceOutcome.Error);
                }

                // Persist Resumed state + the rotated peer id only after announce
                // succeeds — a failed announce leaves the saved Paused state intact.
                transportContext = transportContext with { EphemeralPeerId = rotatedPeerId };
                await _sessionRepository.SaveSessionAsync(session, ct);
                await _transportStore.SaveTransportContextAsync(transportContext, ct);

                SwarmAnnounceResult announceResult = announceOutcome.Value;

                if (transportContext.LocalRootPath != null)
                {
                    await _runtime.StartOrUpdateSessionAsync(
                        session,
                        transportContext,
                        transportContext.LocalRootPath,
                        announceResult.StunEndpoint,
                        announceResult.SupportsTransferPipe,
                        announceResult.ExchangeEndpoint,
                        ct);

                    if (transportContext.SenderCertSha256 != null &&
                        session.InitiatorId != transportContext.LocalIdentityId)
                    {
                        await _runtime.RegisterPinnedPeerCertificateAsync(
                            sessionId,
                            session.InitiatorId,
                            transportContext.SenderCertSha256,
                            ct: ct);
                    }
                }

                // Re-announce resumption bitfield + vault-persisted session cert to reconnect after Pause or Vault Lock
                if (session.Role == TransferRole.Recipient && !session.IsDownloadComplete)
                {
                    using TransferSessionCertificateMaterial certMaterial = await _certificateStore.GetOrCreateAsync(sessionId, ct);
                    if (transportContext.IsGroupTransfer)
                    {
                        FileTransferPeerJoinPayload peerJoinPayload = new(
                            sessionId,
                            transportContext.EphemeralPeerId,
                            certMaterial.Fingerprint);

                        byte[] peerJoinBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.PeerJoin, peerJoinPayload);
                        OutboundPayloadContext outboundContext = FileTransferControlFraming.BuildOutboundContext(
                            transportContext.ChannelId,
                            transportContext.LocalIdentityId,
                            directRecipientId: null,
                            isGroupTransfer: true,
                            peerJoinBytes);

                        DomainResult sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct);
                        if (sendResult.IsFailure)
                        {
                            return sendResult;
                        }
                    }
                    else
                    {
                        FileTransferAcceptPayload resumeAccept = new(
                            sessionId,
                            [],
                            TransportRoutingPreference.DirectPreferred,
                            session.LocalBitfield,
                            certMaterial.Fingerprint);

                        byte[] acceptBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Accept, resumeAccept);
                        OutboundPayloadContext outboundContext = FileTransferControlFraming.BuildOutboundContext(
                            transportContext.ChannelId,
                            transportContext.LocalIdentityId,
                            directRecipientId: session.InitiatorId,
                            isGroupTransfer: false,
                            acceptBytes);

                        DomainResult sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct);
                        if (sendResult.IsFailure)
                        {
                            return sendResult;
                        }
                    }
                }
            }
            else
            {
                await _sessionRepository.SaveSessionAsync(session, ct);
            }
        }
        return result;
    }

    public async ValueTask<DomainResult> StopSeedingAsync(TransferSessionId sessionId, CancellationToken ct = default)
    {
        TransferSession? session = _runtime.GetActiveSession(sessionId)
            ?? await _sessionRepository.GetSessionByIdAsync(sessionId, ct);
        if (session == null) return DomainResult.Failure(new DomainError("Transfer.NotFound", "Session not found."));

        DomainResult result = session.StopSeeding(_clock);
        if (result.IsSuccess)
        {
            await _sessionRepository.SaveSessionAsync(session, ct);
            bool wasActiveInRuntime = _runtime.HasActiveSession(sessionId);
            await _runtime.StopSessionAsync(sessionId, deleteCertificate: true, ct);

            if (!wasActiveInRuntime)
            {
                TransferSessionTransportContext? transportContext = await _transportStore.GetTransportContextAsync(sessionId, ct);
                if (transportContext != null)
                {
                    await UnregisterFromTrackerAsync(transportContext, ct).ConfigureAwait(false);
                }
            }
        }

        return result;
    }

    public async ValueTask<DomainResult> CancelTransferAsync(TransferSessionId sessionId, TransferTerminationReason reason, CancellationToken ct = default)
    {
        TransferSession? session = _runtime.GetActiveSession(sessionId)
            ?? await _sessionRepository.GetSessionByIdAsync(sessionId, ct);
        if (session == null) return DomainResult.Failure(new DomainError("Transfer.NotFound", "Session not found."));

        DomainResult result = session.Cancel(reason, _clock);
        if (result.IsSuccess)
        {
            await _sessionRepository.SaveSessionAsync(session, ct);

            TransferSessionTransportContext? transportContext = await _transportStore.GetTransportContextAsync(sessionId, ct);

            bool wasActiveInRuntime = _runtime.HasActiveSession(sessionId);
            await _runtime.StopSessionAsync(sessionId, deleteCertificate: true, ct);

            if (!wasActiveInRuntime && transportContext != null)
            {
                await UnregisterFromTrackerAsync(transportContext, ct).ConfigureAwait(false);
            }

            // Send in-band cancel payload only if a real persisted ChannelId exists
            if (transportContext != null && transportContext.ChannelId.IsValid)
            {
                FileTransferCancelPayload cancelPayload = new(sessionId, reason);
                byte[] inBandBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Cancel, cancelPayload);

                PublicIdentityId localIdentity = transportContext.LocalIdentityId;
                OutboundPayloadContext outboundContext = FileTransferControlFraming.BuildOutboundContext(
                    transportContext.ChannelId,
                    localIdentity,
                    transportContext.IsGroupTransfer ? null : DetermineCancelTarget(session, localIdentity),
                    transportContext.IsGroupTransfer,
                    inBandBytes);

                DomainResult sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct);
                if (sendResult.IsFailure)
                {
                    return sendResult;
                }
            }
        }
        return result;
    }

    private async ValueTask UnregisterFromTrackerAsync(TransferSessionTransportContext transportContext, CancellationToken ct)
    {
        try
        {
            var relayResolve = await _channelRelayLookup.ResolveRelayAsync(transportContext.ChannelId, ct).ConfigureAwait(false);
            if (relayResolve.IsFailure)
            {
                return;
            }

            await _trackerPort.UnregisterAsync(
                transportContext.SwarmRendezvousId,
                transportContext.EphemeralPeerId,
                relayResolve.Value,
                ct: ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best-effort: lookup or tracker failures must not block session teardown.
        }
    }

    private static PublicIdentityId DetermineCancelTarget(TransferSession session, PublicIdentityId localIdentity)
    {
        if (localIdentity != session.InitiatorId)
            return session.InitiatorId;

        return session.Topology switch
        {
            TransferTopology.OneToOne oneToOne => oneToOne.RecipientId,
            TransferTopology.MultiPeer multiPeer when multiPeer.Recipients.Count > 0 => multiPeer.Recipients[0],
            _ => session.InitiatorId
        };
    }
}
